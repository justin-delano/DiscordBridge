using System.Linq;
using System.Threading.Tasks;
using Newtonsoft.Json;

namespace DiscordBridge
{
    /// <summary>Discord's Forward: the message menu's `message-forward`, then its "Forward To" modal (Scripts.Forward).</summary>
    public sealed partial class DiscordActions
    {
        private sealed class FwdRow { public string id { get; set; } public string label { get; set; } public bool selected { get; set; } }
        private sealed class FwdState { public string search { get; set; } public System.Collections.Generic.List<FwdRow> rows { get; set; } = new System.Collections.Generic.List<FwdRow>(); public bool send { get; set; } }
        private async Task<FwdState> ForwardStateAsync() { try { return JsonConvert.DeserializeObject<FwdState>(await _host.EvalAsync(Scripts.ForwardState())); } catch (JsonException) { return null; } }
        private static int PickRow(FwdState s, ForwardTarget t) => s == null ? Forward.None : Forward.Pick(s.rows.Select(r => r.label).ToList(), s.rows.Select(r => r.id).ToList(), t);

        /// <summary>
        /// The destination row for `to` (by id; listed or found by typing `to.Query` into the modal's search), the optional `text` in the modal's
        /// message box, Send. Done = the modal is gone (Discord closes it once the forward is sent). Anything else closes it again by its Close button.
        /// </summary>
        public Task<string> ForwardAsync(UserGesture g, string messageId, ForwardTarget to, string text) => Guard.Act(g, async () =>
        {
            if (to == null) return "\"forward-target-unknown\"";
            var from = await PathNowAsync();
            var clock = System.Diagnostics.Stopwatch.StartNew(); var phases = new System.Text.StringBuilder();
            void Phase(string name) { phases.Append(' ').Append(name).Append(' ').Append(clock.ElapsedMilliseconds); clock.Restart(); }
            if (!await MessageMenuAsync(messageId, "message-forward")) { await ScrollBackAsync(); return "\"forward-not-available (not forwardable, or not rendered)\""; }
            if (!await UntilJsAsync(Scripts.ForwardOpen(), 2000)) { await ScrollBackAsync(); return "\"forward-modal-not-open\""; }
            Phase("menu+modal");
            async Task<string> Abort(string why) { Log?.Invoke("forward " + messageId + ": " + why + " [perf]" + phases); await CloseForwardAsync(); await ScrollBackAsync(); return "\"" + why + "\""; }

            // the recent destinations: a listed target is taken at once; otherwise the list may still be filling → settled, asked again, then searched
            var (state, i) = await FindRowAsync(to, 1500);
            if (i == Forward.None && !string.IsNullOrEmpty(to.Query))
            {
                var listed = await _host.EvalAsync(Scripts.ForwardRowsKey());
                if (!await ClickStillAsync(Scripts.CenterOfForwardSearch()) || !await UntilJsAsync(Scripts.ForwardSearchFocused(), 900)) return await Abort("search-not-focused");
                await _host.InsertTextAsync(to.Query);
                if (!await Wait.UntilAsync(async () => (await ForwardStateAsync())?.search == to.Query, 1500)) return await Abort("typing-unconfirmed");
                // Discord keeps the old list for a while after typing (its search is debounced): read only once it re-listed
                await Wait.UntilAsync(async () => await _host.EvalAsync(Scripts.ForwardRowsKey()) != listed, 2000);
                (state, i) = await FindRowAsync(to, 2500);
            }
            Phase("find");
            if (i == Forward.Ambiguous) return await Abort("forward-target-ambiguous");
            if (i == Forward.None) return await Abort("forward-target-not-found");

            if (!await ClickStillAsync(Scripts.CenterOfForwardRow(i))) return await Abort("forward-target-not-found");
            // exactly this row selected (a row press toggles; another selected one would get the forward too), Send enabled
            var picked = await Wait.UntilAsync(async () =>
            {
                var s = await ForwardStateAsync(); var k = PickRow(s, to);
                return k >= 0 && s.rows[k].selected && s.rows.Count(r => r.selected) == 1 && s.send;
            }, 1500);
            if (!picked) return await Abort("forward-not-selected");
            Phase("pick");

            if (!string.IsNullOrWhiteSpace(text))
            {
                var focused = false;
                for (var pass = 0; pass < 2 && !focused; pass++)
                {
                    if (!await ClickStillAsync(Scripts.CenterOfLayer(Scripts.ForwardEditor))) return await Abort("message-box-not-found");
                    focused = await UntilJsAsync(Scripts.FocusedIs(Scripts.ForwardEditor), 600);
                }
                if (!focused) return await Abort("message-box-not-focused");
                await TypeAsync(text, Scripts.ForwardEditor);
                if (await _host.EvalAsync(Scripts.TextIs(Scripts.ForwardEditor, text)) != "true") return await Abort("typing-unconfirmed");
            }

            if (!await ClickStillAsync(Scripts.CenterOfForwardSend())) return await Abort("send-not-enabled");
            Phase("text+send");
            if (!await UntilJsAsync("!(" + Scripts.ForwardOpen() + ")", 4000)) return await Abort("forward-unconfirmed");
            Phase("closed");
            // Discord then jumps to the destination, after the modal is gone: done only once it did (≤ 2 s; a 1:1 DM row's id is the user's, so
            // the path is not known ahead). A DM opened right after the forward was "open already", then Discord moved and the next
            // delete/send ran in the destination (regress dm, web)
            var jumped = await Wait.UntilAsync(async () => await PathNowAsync() != from, 2000);
            Phase(jumped ? "jumped" : "stayed");
            Log?.Invoke("forwarded " + messageId + " to " + to + " [perf]" + phases);
            if (!jumped) await ScrollBackAsync();
            return "\"ok(forward)\"";
        });

        /// <summary>
        /// The row for `to` as soon as the list shows it; otherwise the answer once the list held still ≥ 300 ms with rows in it (or at `capMs`):
        /// `Forward.None` then means it is not listed. Polled every 50 ms.
        /// </summary>
        private async Task<(FwdState, int)> FindRowAsync(ForwardTarget to, int capMs)
        {
            var clock = System.Diagnostics.Stopwatch.StartNew(); FwdState s = null; var i = Forward.None; string key = null; var since = 0L;
            while (true)
            {
                s = await ForwardStateAsync(); i = PickRow(s, to);
                if (i != Forward.None || clock.ElapsedMilliseconds >= capMs) return (s, i);
                var now = s == null ? null : string.Join(",", s.rows.Select(r => r.id));
                if (now != key) { key = now; since = clock.ElapsedMilliseconds; }
                else if (s != null && s.rows.Count > 0 && clock.ElapsedMilliseconds - since >= 300) return (s, i);
                await Task.Delay(50);   // a poll interval
            }
        }

        /// <summary>The modal closed by its Close button (Escape closed it only seconds later), then gone; Escape only when no button is found.</summary>
        private async Task CloseForwardAsync()
        {
            if (await _host.EvalAsync(Scripts.ForwardOpen()) != "true") return;
            if (!await ClickStillAsync(Scripts.CenterOfForwardClose())) await _host.PressEscapeAsync();
            if (!await UntilJsAsync("!(" + Scripts.ForwardOpen() + ")", 3000)) Log?.Invoke("forward: the modal stayed open");
        }
    }
}

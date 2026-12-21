using System.Collections.Generic;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using Newtonsoft.Json;

namespace DiscordBridge
{
    /// <summary>Threads of a text channel (Scripts.Threads): the box under a message, the header's Threads popout. Both end in Discord's full view of
    /// the thread, so every reader keeps reading one chat list.</summary>
    public sealed partial class DiscordActions
    {
        private static readonly Regex SidePanel = new Regex(@"^/channels/\d+/\d+/threads/(\d+)", RegexOptions.Compiled);
        public sealed class ThreadRow { public string name { get; set; } public string section { get; set; } }

        /// <summary>The box under `messageId` pressed (Discord opens the side panel), then the panel's title (full view). The thread's path, null when
        /// either step did not land.</summary>
        public Task<string> OpenThreadAsync(UserGesture g, string messageId) => Guard.Act(g, async () =>
        {
            if (!await EnsureRenderedAsync(messageId)) return null;
            string side = null; var opened = false;
            for (var i = 0; i < 2 && !opened; i++)   // a press right after the row scrolled into view can be lost: once more
            {
                if (!await ClickStillAsync(Scripts.CenterOfThreadBox(messageId))) { Log?.Invoke("thread box of " + messageId + ": not found"); await ScrollBackAsync(); return null; }
                opened = await Wait.UntilAsync(async () => SidePanel.IsMatch(side = await PathNowAsync()), i == 0 ? 1200 : 2000);
            }
            if (!opened) { Log?.Invoke("thread box of " + messageId + ": no side panel"); return null; }
            return await FullViewAsync(SidePanel.Match(side).Groups[1].Value);
        });

        /// <summary>The side panel's title pressed: done = the path is the thread's own.</summary>
        private async Task<string> FullViewAsync(string thread)
        {
            if (!await ClickStillAsync(Scripts.CenterOfThreadPanelTitle())) { Log?.Invoke("thread " + thread + ": no panel title"); return null; }
            string path = null;
            var ok = await Wait.UntilAsync(async () => (path = await PathNowAsync()).EndsWith("/" + thread) && !SidePanel.IsMatch(path), 2000);
            Log?.Invoke("thread " + thread + (ok ? " in full view" : ": still " + path));
            return ok ? path : null;
        }

        /// <summary>The open channel's Threads popout: its rows, after scrolling its end `pages` times (each waits for new rows ≤ 2 s); closed again.
        /// Null when the channel has no Threads button.</summary>
        public Task<List<ThreadRow>> ThreadsAsync(UserGesture g, int pages) => Guard.Act(g, async () =>
        {
            if (!await OpenThreadsPopoutAsync()) return null;
            try
            {
                // rows arrive from Discord's server after the popout shows (open = its button's state): the first one (≤ 1.5 s; a channel without
                // threads has none), then steady
                await UntilJsAsync("(" + Scripts.ThreadRows() + ").length>0", 1500);
                await SteadyAsync(Scripts.ThreadRows(), 1500);
                for (var i = 0; i < pages; i++)
                {
                    var before = await _host.EvalAsync(Scripts.ThreadRows());
                    if (await _host.EvalAsync(Scripts.ThreadsToEnd()) != "true") break;
                    if (!await Wait.UntilAsync(async () => await _host.EvalAsync(Scripts.ThreadRows()) != before, 2000)) break;   // nothing older
                }
                try { return JsonConvert.DeserializeObject<List<ThreadRow>>(await _host.EvalAsync(Scripts.ThreadRows())); } catch (JsonException) { return null; }
            }
            finally { await CloseThreadsPopoutAsync(); }
        });

        /// <summary>The popout's row named exactly `name` pressed (scrolled for up to `pages` pages): the thread's path in full view; null when absent,
        /// ambiguous or the page did not move.</summary>
        public Task<string> OpenListedThreadAsync(UserGesture g, string name, int pages) => Guard.Act(g, async () =>
        {
            if (!await OpenThreadsPopoutAsync()) { Log?.Invoke("threads popout: did not open"); return null; }
            await UntilJsAsync("(" + Scripts.ThreadRows() + ").length>0", 1500);   // as ThreadsAsync: the first row, then steady
            await SteadyAsync(Scripts.ThreadRows(), 1500);
            var before = await PathNowAsync();
            for (int i = 0, ends = 0; ; i++)
            {
                var c = await StillAsync(Scripts.CenterOfThreadRow(name), i == 0 ? 25 : 5);   // the first: through the popout's scale-in
                if (c.ok) { await _host.ClickAtAsync(c.x, c.y); break; }
                // step by step (a jump to the end skips the rows between); the end counts as a page: Discord loads older threads there
                var step = c.why == "ambiguous" || i >= 200 ? "none" : (await _host.EvalAsync(Scripts.ThreadsStep())).Trim('"');
                if (step == "none" || step == "end" && ends++ >= pages) { Log?.Invoke("threads popout: " + (c.why ?? "no row") + " named " + name); await CloseThreadsPopoutAsync(); return null; }
                var rows = await _host.EvalAsync(Scripts.ThreadRows());
                await Wait.UntilAsync(async () => await _host.EvalAsync(Scripts.ThreadRows()) != rows, step == "end" ? 2000 : 600);
            }
            string path = null;
            var moved = await Wait.UntilAsync(async () => (path = await PathNowAsync()) != before, 2000);
            if (!moved && (await StillAsync(Scripts.CenterOfThreadRow(name), 5)) is Center again && again.ok)
            {   // a press right after the popout scrolled is lost (live, both tiers): once more
                Log?.Invoke("threads popout: " + name + " pressed, the page did not move — pressed again");
                await _host.ClickAtAsync(again.x, again.y);
                moved = await Wait.UntilAsync(async () => (path = await PathNowAsync()) != before, 2000);
            }
            if (moved && SidePanel.Match(path) is Match m && m.Success)
            {
                var full = await FullViewAsync(m.Groups[1].Value);
                if (full == null) Log?.Invoke("threads popout: " + name + " opened beside the channel, its full view did not open");
                return full;
            }
            if (!moved) { Log?.Invoke("threads popout: " + name + " pressed, the page did not move"); await CloseThreadsPopoutAsync(); }
            return moved ? path : null;
        });

        private async Task<bool> OpenThreadsPopoutAsync()
        {
            if (await _host.EvalAsync(Scripts.ThreadsOpen()) == "true") return true;
            if (!await ClickStillAsync(Scripts.CenterOfThreadsButton(), 10)) { Log?.Invoke("threads: no Threads button here"); return false; }
            return await UntilJsAsync(Scripts.ThreadsOpen(), 2000);
        }
        private Task<bool> CloseThreadsPopoutAsync() => EscapeJsAsync(Scripts.ThreadsClosed(), "threads popout");
        private async Task<string> PathNowAsync() => Unquote(await _host.EvalAsync("location.pathname")) ?? "";
    }
}

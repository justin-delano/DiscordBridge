using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Newtonsoft.Json;

namespace DiscordBridge
{
    /// <summary>Who reacted: Discord's "Reactions" modal, one page at a time.</summary>
    public sealed partial class DiscordActions
    {
        private sealed class RxTab { public bool selected { get; set; } public string code { get; set; } public string emoji { get; set; } public string url { get; set; } public int count { get; set; } }
        private sealed class RxRow { public string name { get; set; } public string username { get; set; } public string avatar { get; set; } }
        private sealed class RxState { public List<RxTab> tabs { get; set; } public List<RxRow> rows { get; set; } }

        /// <summary>
        /// Who reacted with one emoji, one page: the message menu's `#message-reactions` (only on a message with reactions) → the modal
        /// (Scripts.ReactionsC), the tab whose character or :code: is `emoji` (null: the first; trusted click, open once its class says so), its
        /// people once they switched from the previous tab's and held still, scrolled (last person into view) until people not in `have` render;
        /// those are the page. Escape at the end: the modal never stays open between commands. Null when the menu or the modal could not be read.
        /// </summary>
        public Task<List<ReactorInfo>> ReactorsAsync(UserGesture g, string messageId, string emoji, IList<ReactorInfo> have) => Guard.Act(g, async () =>
        {
            if (!await EnsureRenderedAsync(messageId)) return null;
            // the pill's tooltip first: its "N others" link opens the modal on that emoji (exact, no tab switch); else the message menu
            var direct = emoji != null && await ReactionOthersAsync(messageId, emoji); var opened = direct;
            // the view-model asks only for a message showing reactions, so the item is there: a miss is a lost right-click (seen right after a
            // conversation opened, the page still settling) → one more pass, then a failure (never "nobody reacted")
            for (var pass = 0; pass < 2 && !opened; pass++) opened = await MessageMenuAsync(messageId, "message-reactions") && await UntilJsAsync(Scripts.ReactionsOpen(), 2000);
            if (!opened) { Log?.Invoke("reactors: modal did not open"); await CloseMenusAsync(); await ScrollBackAsync(); return null; }
            async Task<RxState> Read() => JsonConvert.DeserializeObject<RxState>(await _host.EvalAsync(Scripts.ReactionsRead()));
            string Of(RxTab t) => string.IsNullOrEmpty(t.emoji) ? t.code : t.emoji;
            try
            {
                var st = await Read(); if (st?.tabs == null) return null;
                var i = Emoji.PickTab(st.tabs.Select(t => (t.emoji, t.code, t.url)).ToList(), emoji);
                if (i < 0) { Log?.Invoke("reactors: no one tab for " + emoji + " among " + string.Join(" ", st.tabs.Select(t => t.code))); return null; }
                var tab = st.tabs[i];
                var rows = await PeoplePageAsync(async () => { var x = await Read(); return (x?.tabs?.ElementAtOrDefault(i)?.selected == true, x?.rows); }, tab.selected, st.rows, tab.count,
                    Scripts.CenterOfReactionTab(i), Scripts.ReactorRowCount(), Scripts.ScrollReactorsDown(), have, "reactors: tab " + tab.code);
                return rows?.Select(r => new ReactorInfo
                { Emoji = Of(tab), EmojiCount = tab.count, EmojiUrl = string.IsNullOrEmpty(tab.url) ? null : tab.url, Name = r.name, Username = r.username, AvatarUrl = r.avatar }).ToList();
            }
            finally
            {
                // Escape closes the top layer first: the pill's tooltip when the modal came from it
                await EscapeJsAsync(Scripts.ReactionsClosed(), "reactors", 3, 1000);
                if (direct) await _host.HoverAtAsync(1, 1);   // off the pill: its tooltip does not come back
                await ScrollBackAsync();
            }
        });

        /// <summary>The pill hovered (CDP: a real hover), its tooltip's "N others" pressed; true once the Reactions modal is up.</summary>
        private async Task<bool> ReactionOthersAsync(string messageId, string key)
        {
            // the tooltip shows after Discord's hover delay (live: 0.4–0.8 s); right after the last modal closed a hover can be lost (live: 2 of 5) →
            // the pointer leaves and comes back once. A pill with few people has no link.
            var shown = false;
            for (var pass = 0; pass < 2 && !shown; pass++)
            {
                var pill = await StillAsync(Scripts.CenterOfReactionPill(messageId, key)); if (!pill.ok) { Log?.Invoke("reactors: pill " + key + " not still (pass " + pass + ")"); return false; }
                if (pass > 0) Log?.Invoke("reactors: no tooltip on " + key + ", hovering again");
                await _host.HoverAtAsync(1, 1);   // a new hover: the pointer may still rest on this pill
                await _host.HoverAtAsync(pill.x, pill.y);
                shown = await UntilJsAsync(Scripts.ReactionOthersShown(), 1500);
            }
            if (!shown) { Log?.Invoke("reactors: no others link on " + key + ", the message menu"); return false; }
            var link = await ClickStillAtAsync(Scripts.CenterOfReactionOthers(), 12);
            if (!link.ok) { Log?.Invoke("reactors: others link on " + key + " not pressable (" + link.why + "), the message menu"); return false; }
            return await UntilJsAsync(Scripts.ReactionsOpen(), 2000);
        }

        /// <summary>
        /// One page of a people dialog's tab (who reacted, who voted): the tab opened unless `selected` (trusted click, open once the dialog says so),
        /// its people once they switched from the previous tab's and held still, scrolled (last person into view) until people not in `have` render;
        /// those are the page. `read` = (the tab is open, the rendered people). Null when the tab did not open.
        /// </summary>
        private async Task<List<RxRow>> PeoplePageAsync(Func<Task<(bool open, List<RxRow> rows)>> read, bool selected, List<RxRow> rows, int count,
            string centerOfTab, string rowCountJs, string scrollDownJs, IList<ReactorInfo> have, string what)
        {
            string Key(List<RxRow> r) => string.Join("|", r?.Select(x => x.username) ?? new string[0]);
            if (!selected)
            {
                var before = Key(rows);
                if (!await ClickStillAsync(centerOfTab)) return null;
                if (!await Wait.UntilAsync(async () => (await read()).open, 1500)) { Log?.Invoke(what + " did not open"); return null; }
                await Wait.UntilAsync(async () => { var x = (await read()).rows; return count == 0 || x?.Count > 0 && (x.Count == count || Key(x) != before); }, 1500);
            }
            // the people arrive from Discord's server after the dialog opens: some first (an empty read right after a channel opened; the three a
            // pill's tooltip named, fetched for it), then the rest, then steady
            if (count > 0) await Wait.UntilAsync(async () => (await read()).rows?.Count >= Math.Min(count, 4), 3000);
            await SteadyAsync(rowCountJs, 1000);
            var seen = new HashSet<string>((have ?? new ReactorInfo[0]).Select(r => r.Username), StringComparer.OrdinalIgnoreCase);
            // past `have`: the last person into view until someone new renders, or the list stops moving (its end)
            for (var s = 0; s < 60; s++)
            {
                var x = (await read()).rows;
                if (x == null || x.Any(r => !seen.Contains(r.username))) break;
                var last = JsonConvert.DeserializeObject<string>(await _host.EvalAsync(scrollDownJs)); if (last == null) break;
                if (!await Wait.UntilAsync(async () => (await read()).rows?.LastOrDefault()?.username != last, 800)) break;
            }
            return ((await read()).rows ?? new List<RxRow>()).Where(r => !seen.Contains(r.username)).ToList();
        }
    }
}

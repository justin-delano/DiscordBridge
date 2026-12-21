using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Newtonsoft.Json;

namespace DiscordBridge
{
    /// <summary>A message's poll (`Scripts.pollOf` / `pollPart`): vote, remove the vote, Discord's results / voting view.</summary>
    public sealed partial class DiscordActions
    {
        private async Task<PollInfo> PollAsync(string messageId) { try { return JsonConvert.DeserializeObject<PollInfo>(await _host.EvalAsync(Scripts.PollState(messageId))); } catch { return null; } }
        private Task<bool> PressPollAsync(string messageId, string part, int n = 0) => ClickStillAsync(Scripts.CenterOfPollPart(messageId, part, n));

        /// <summary>Discord's flow: the voting view (Go back to vote from the results), tick exactly `answers` (1-based), Vote; done = an answer drawn as yours.
        /// A poll you voted in refuses (`already-voted`: Remove Vote first, as in Discord).</summary>
        public Task<string> VotePollAsync(UserGesture g, string messageId, IList<int> answers) => Guard.Act(g, async () =>
        {
            if (!await EnsureRenderedAsync(messageId)) return "\"message-not-rendered\"";
            try
            {
                var p = await PollAsync(messageId); if (p == null) return "\"no-poll\"";
                if (p.Closed) return "\"poll-closed\"";
                if (p.Voted) return "\"already-voted\"";
                if (p.Results)
                {
                    if (!await PressPollAsync(messageId, "switch") || !await Wait.UntilAsync(async () => (await PollAsync(messageId))?.Results == false, 1500)) return "\"voting-view-not-shown\"";
                    p = await PollAsync(messageId);
                }
                if (answers.Count == 0 || answers.Any(i => i < 1 || i > p.Answers.Count) || p.Multi == false && answers.Count > 1) return "\"bad-answers\"";
                // the wanted answers first: a radio unticks the others itself (pressing a ticked radio would not untick it)
                foreach (var a in p.Answers.OrderByDescending(x => answers.Contains(x.Index)).ToList())
                {
                    var want = answers.Contains(a.Index); var idx = a.Index - 1;
                    if ((await PollAsync(messageId))?.Answers[idx].Selected == want) continue;
                    if (!await PressPollAsync(messageId, "answer", a.Index) || !await Wait.UntilAsync(async () => (await PollAsync(messageId))?.Answers[idx].Selected == want, 1000)) return "\"tick-failed\"";
                }
                if (!await PressPollAsync(messageId, "vote")) return "\"vote-disabled\"";
                var ok = await Wait.UntilAsync(async () => (await PollAsync(messageId))?.Voted == true, 3000);
                Log?.Invoke("poll " + messageId + ": vote " + string.Join(",", answers) + (ok ? "" : " unconfirmed"));
                return ok ? "\"ok(vote)\"" : "\"vote-unconfirmed\"";
            }
            finally { await ScrollBackAsync(); }
        });

        /// <summary>Discord's Remove Vote (the voted poll's `button_` + `secondary_`); done = no answer drawn as yours.</summary>
        public Task<string> UnvotePollAsync(UserGesture g, string messageId) => Guard.Act(g, async () =>
        {
            if (!await EnsureRenderedAsync(messageId)) return "\"message-not-rendered\"";
            try
            {
                var p = await PollAsync(messageId); if (p == null) return "\"no-poll\"";
                if (p.Closed) return "\"poll-closed\"";
                if (!p.Voted) return "\"not-voted\"";
                if (!await PressPollAsync(messageId, "switch")) return "\"no-remove-vote\"";
                var ok = await Wait.UntilAsync(async () => (await PollAsync(messageId))?.Voted == false, 3000);
                Log?.Invoke("poll " + messageId + ": vote removed" + (ok ? "" : " unconfirmed"));
                return ok ? "\"ok(unvote)\"" : "\"unvote-unconfirmed\"";
            }
            finally { await ScrollBackAsync(); }
        });

        private sealed class VxTab { public bool selected { get; set; } public string text { get; set; } public string emoji { get; set; } public int count { get; set; } }
        private sealed class VxState { public List<VxTab> tabs { get; set; } public List<RxRow> rows { get; set; } }

        /// <summary>
        /// Who voted for answer `answer`, one page past `have`: the footer's total opens Discord's voters dialog (Scripts.VotersC), the answer's tab
        /// (trusted click, open once aria-selected says so), its voters once they switched from the previous tab's and held still, scrolled (last voter
        /// into view) until voters not in `have` render. Escape at the end: the dialog never stays open between commands. Null when it could not be read.
        /// </summary>
        public Task<List<ReactorInfo>> PollVotersAsync(UserGesture g, string messageId, int answer, IList<ReactorInfo> have) => Guard.Act(g, async () =>
        {
            if (!await EnsureRenderedAsync(messageId)) return null;
            async Task<VxState> Read() => JsonConvert.DeserializeObject<VxState>(await _host.EvalAsync(Scripts.VotersRead()));
            try
            {
                // the results view's "N votes" of an answer opens the dialog on that answer's tab; the footer's total on the first
                var direct = (await CenterAsync(Scripts.CenterOfPollPart(messageId, "votes", answer))).why != "no votes";
                if (!await PressPollAsync(messageId, direct ? "votes" : "total", answer) || !await UntilJsAsync(Scripts.VotersOpen(), 2000)) { Log?.Invoke("voters: dialog did not open"); return null; }
                var st = await Read(); var i = answer - 1;
                if (st?.tabs == null || i < 0 || i >= st.tabs.Count) { Log?.Invoke("voters: no tab " + answer + " among " + (st?.tabs?.Count ?? 0)); return null; }
                var tab = st.tabs[i];
                var rows = await PeoplePageAsync(async () => { var x = await Read(); return (x?.tabs?.ElementAtOrDefault(i)?.selected == true, x?.rows); }, tab.selected, st.rows, tab.count,
                    Scripts.CenterOfVoterTab(i), Scripts.VoterRowCount(), Scripts.ScrollVotersDown(), have, "voters: tab " + answer);
                return rows?.Select(r => new ReactorInfo
                { Emoji = tab.text, EmojiCount = tab.count, EmojiUrl = string.IsNullOrEmpty(tab.emoji) ? null : tab.emoji, Name = r.name, Username = r.username, AvatarUrl = r.avatar }).ToList();
            }
            finally
            {
                await EscapeAsync(async () => await _host.EvalAsync(Scripts.VotersOpen()) != "true", "voters", 3, 1000);
                await ScrollBackAsync();
            }
        });

        /// <summary>Discord's "Show results" (`results`) or "Go back to vote": only the view changes. A poll you voted in always shows its results.</summary>
        public Task<string> PollViewAsync(UserGesture g, string messageId, bool results) => Guard.Act(g, async () =>
        {
            if (!await EnsureRenderedAsync(messageId)) return "\"message-not-rendered\"";
            try
            {
                var p = await PollAsync(messageId); if (p == null) return "\"no-poll\"";
                if (p.Results == results) return "\"ok(already)\"";
                if (p.Closed) return "\"poll-closed\"";
                if (p.Voted) return "\"voted\"";
                if (!await PressPollAsync(messageId, results ? "results" : "switch")) return "\"no-view-button\"";
                return await Wait.UntilAsync(async () => (await PollAsync(messageId))?.Results == results, 1500) ? "\"ok\"" : "\"view-unchanged\"";
            }
            finally { await ScrollBackAsync(); }
        });
    }
}

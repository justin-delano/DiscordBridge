using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;

namespace DiscordBridge
{
    /// <summary>
    /// Polls: `poll.tick` is our own state (Discord's checkboxes before Vote; one answer for a single-choice poll), `poll.vote` sends the ticked answers
    /// (or the ones given) in one action, `poll.unvote` = Remove Vote, `poll.results` / `poll.back` switch Discord's view on the data tier.
    /// </summary>
    public sealed partial class BridgeViewModel
    {
        private readonly Dictionary<string, HashSet<int>> _pollTicks = new Dictionary<string, HashSet<int>>();

        /// <summary>Message id and ticks onto a shown poll (every live row, both tiers; a stored row's poll gets neither).</summary>
        private void PollState(MessageInfo m)
        {
            if (m.Poll == null) return;
            var id = m.Stored ? null : m.Id; HashSet<int> t = null; if (id != null) _pollTicks.TryGetValue(id, out t);
            m.Poll.MessageId = id;
            foreach (var a in m.Poll.Answers) { a.MessageId = id; a.Selected = !m.Poll.Voted && t != null && t.Contains(a.Index); }
            m.Poll.TicksChanged();
        }

        /// <summary>poll.tick:&lt;message&gt;|&lt;n&gt; — flips answer n for the next vote; nothing reaches Discord.</summary>
        private void Tick(string arg)
        {
            var bar = arg.IndexOf('|'); var mid = bar < 0 ? arg : arg.Substring(0, bar);
            var m = Messages.FirstOrDefault(x => x.Id == mid);
            if (m?.Poll == null || bar < 0 || !int.TryParse(arg.Substring(bar + 1), out var n) || n < 1 || n > m.Poll.Answers.Count) { Status = Failed(F("LOCDiscordBridge_Msg_NotFound", arg)); return; }
            if (m.Poll.Closed) { Status = Refused(L("LOCDiscordBridge_Msg_PollClosed")); return; }
            if (m.Poll.Voted) { Status = Refused(L("LOCDiscordBridge_Msg_PollVoted")); return; }
            if (!_pollTicks.TryGetValue(mid, out var t)) _pollTicks[mid] = t = new HashSet<int>();
            if (!t.Remove(n)) { if (m.Poll.Multi == false) t.Clear(); t.Add(n); }
            PollState(m);   // the row redraws through the answers' and poll's change notifications
        }

        /// <summary>The answers poll.vote sends: the argument's list (1,3), else the ticks.</summary>
        private List<int> VoteFor(string mid, string list) =>
            list.Length > 0 ? list.Split(',').Select(s => int.TryParse(s.Trim(), out var v) ? v : 0).ToList()
                            : (_pollTicks.TryGetValue(mid, out var t) ? t.OrderBy(x => x).ToList() : new List<int>());

        private async Task PollAsync(IDiscordBackend b, string verb, string mid, string list, System.Func<Caps, Task<bool>> can)
        {
            if (verb == "poll.results" || verb == "poll.back")
            {   // the view of the tier that reads the poll (the data tier), so the next read shows it
                if (!b.Has(Caps.Polls) && !await can(Caps.Polls)) return;
                Status = Reply(await b.PollViewAsync(mid, verb == "poll.results")); await RefreshOpenMessagesAsync(b); return;
            }
            if (Messages.FirstOrDefault(m => m.Id == mid)?.Poll?.Closed == true) { Status = Refused(L("LOCDiscordBridge_Msg_PollClosed")); return; }
            if (!await can(Caps.Polls)) return;
            if (verb == "poll.unvote") { Status = Reply(await b.UnvotePollAsync(mid)); await RefreshOpenMessagesAsync(b); return; }
            var answers = VoteFor(mid, list);
            if (answers.Count == 0) { Status = Refused(L("LOCDiscordBridge_Msg_PollTickFirst")); return; }
            Status = Reply(await b.VotePollAsync(mid, answers));
            if (Succeeded(Status)) _pollTicks.Remove(mid);
            await RefreshOpenMessagesAsync(b);
        }

        /// <summary>The answer Reactors lists the voters of (1-based); 0 = Reactors lists who reacted.</summary>
        private int _votersOf;
        private void VotersOf(int answer) { if (_votersOf == answer) return; _votersOf = answer; N(nameof(ReactorsVoters)); N(nameof(ReactorsHeading)); }
        public bool ReactorsVoters => _votersOf > 0;
        public string ReactorsHeading => L(ReactorsVoters ? "LOCDiscordBridge_PollVoters" : "LOCDiscordBridge_Reactors");

        /// <summary>
        /// poll.voters:&lt;message&gt;[|n] — who voted for answer n (else the first), one page, in the who-reacted popout: Emoji = the answer's text,
        /// EmojiUrl its emoji, EmojiCount its votes. `reactors.more` pages on. Discord's voters dialog (the footer's total), read and closed.
        /// </summary>
        private async Task VotersAsync(IDiscordBackend b, bool more, string mid, string n, System.Func<Caps, Task<bool>> can)
        {
            var answer = more ? _votersOf : n.Length == 0 ? 1 : int.TryParse(n, out var v) ? v : 0;
            if (more) mid = _reactorsOf;
            var row = ShownMessage(mid); var shown = row?.Poll;
            if (string.IsNullOrEmpty(mid) || answer < 1 || shown != null && answer > shown.Answers.Count || more && ReactorsDone) { Status = Failed(L("LOCDiscordBridge_Msg_VotersUnavailable")); return; }
            if (!more && ReactorsKept(mid, answer, null, row)) { Status = F("LOCDiscordBridge_Msg_VotersCount", Reactors.Count); return; }
            var counts = CountsOf(row);
            if (!more)
            {
                ReactorsFor(mid, answer, TabKey(mid, answer, null, row)); ReactorsEmoji = shown?.Answers[answer - 1].Text;
                if (shown?.TotalVotes == 0) { Status = F("LOCDiscordBridge_Msg_VotersCount", 0); return; }
            }
            var ask = _reactorsAsk;
            if (!await can(Caps.Polls)) return;
            var page = await b.PollVotersAsync(mid, answer, more ? Reactors.ToList() : null);
            if (page == null) { if (!more) _reactorsFailed = mid + "|#" + answer; Status = Failed(L("LOCDiscordBridge_Msg_VotersUnavailable")); return; }
            if (ask != _reactorsAsk) return;   // another message, answer or reaction was chosen meanwhile
            foreach (var r in page) Reactors.Add(r);
            if (page.Count > 0) ReactorsEmoji = page[0].Emoji;
            if (!more) _reactorsRead = counts;
            ReactorsDone = more && page.Count == 0 || Reactors.Count >= (Reactors.FirstOrDefault()?.EmojiCount ?? 0);
            Status = F("LOCDiscordBridge_Msg_VotersCount", Reactors.Count);
        }
    }
}

using System.Collections.Generic;
using System.Linq;
using Newtonsoft.Json;

namespace DiscordBridge
{
    /// <summary>
    /// A message's poll as Discord draws it (both tiers, `pollContainer_`): the question, the answers in Discord's order, the footer. Counts render only
    /// in Discord's results view; else they come from Discord's HTTP cache (as last loaded) or stay null.
    /// </summary>
    public sealed class PollInfo : Notifying
    {
        [JsonProperty("question")] public string Question { get => _question; set => Set(ref _question, value); }
        private string _question;
        [JsonProperty("answers")] public List<PollAnswer> Answers { get; set; } = new List<PollAnswer>();
        /// <summary>Several answers may be chosen (Discord's checkboxes; radios = one); null when the view shows no choice (results).</summary>
        [JsonProperty("multi")] public bool? Multi { get; set; }
        [JsonProperty("total")] public int? TotalVotes { get; set; }
        /// <summary>The footer's time text as Discord shows it ("6d left"), never parsed.</summary>
        [JsonProperty("footer")] public string Footer { get; set; }
        /// <summary>Discord shows the results view (counts and percentages) instead of the choices.</summary>
        [JsonProperty("results")] public bool Results { get; set; }
        /// <summary>You voted (an answer drawn with `votedStyles_`); Discord then offers Remove Vote and no choices.</summary>
        [JsonProperty("voted")] public bool Voted { get; set; }
        /// <summary>The poll ended: results only, no Vote / Remove Vote / Go back to vote (live: a results view without Discord's `button_`s; cache: `is_finalized`).</summary>
        [JsonProperty("closed")] public bool Closed { get => _closed; set => Set(ref _closed, value); }
        private bool _closed;
        /// <summary>Set by the view-model on every live row (readers and stored rows leave it empty: no command then).</summary>
        [JsonIgnore] public string MessageId { get; set; }
        private string Cmd(string verb) => string.IsNullOrEmpty(MessageId) ? null : verb + MessageId;
        /// <summary>Votes for the ticked answers (`poll.tick` on an answer first); a poll you voted in: Remove Vote first, like Discord.</summary>
        public string VoteCommand => Cmd("poll.vote:");
        public string UnvoteCommand => Cmd("poll.unvote:");
        /// <summary>Discord's "Show results" / "Go back to vote": which view Discord draws (fresh counts in the results view).</summary>
        public string ResultsCommand => Cmd("poll.results:");
        public string BackCommand => Cmd("poll.back:");
        /// <summary>Discord's voters dialog (the footer's total): who voted for the first answer, in the who-reacted popout (`Reactors`).</summary>
        public string VotersCommand => Cmd("poll.voters:");
        [JsonIgnore] public ItemVerbs Do => new ItemVerbs(this);
        [JsonIgnore] public bool AnyTicked => Answers.Any(a => a.Selected);
        /// <summary>A tick changes the shown poll in place.</summary>
        internal void TicksChanged() => Raise(nameof(AnyTicked));
        /// <summary>Counts filled in place (Discord's HTTP cache).</summary>
        internal void CountsChanged() => Raise(nameof(HasCounts));
        [JsonIgnore] public bool HasCounts => Answers.Any(a => a.Votes != null);
        [JsonIgnore] public string TotalText => TotalVotes?.ToString();
        /// <summary>What a pager compares: a changed count, choice or footer swaps the row.</summary>
        [JsonIgnore] public string Key => Question + "|" + string.Join(",", Answers.Select(a => a.Votes + "/" + a.Percent + (a.Selected ? "*" : "") + (a.Mine ? "!" : ""))) + "|" + TotalVotes + "|" + Footer + "|" + Results + "|" + Closed;
        public override string ToString() => Question + " [" + string.Join(" | ", Answers.Select(a => a.ToString())) + "] " + TotalVotes + " " + Footer;
    }

    public sealed class PollAnswer : Notifying
    {
        /// <summary>1-based position (Discord's answer ids are 1..n in the order shown).</summary>
        [JsonProperty("index")] public int Index { get; set; }
        [JsonProperty("text")] public string Text { get; set; }
        [JsonProperty("emoji")] public string EmojiUrl { get; set; }
        [JsonProperty("votes")] public int? Votes { get => _votes; set { if (Set(ref _votes, value)) Raise(nameof(VotesText)); } }
        [JsonProperty("percent")] public int? Percent { get => _percent; set { if (Set(ref _percent, value)) Raise(nameof(PercentText)); } }
        private int? _votes, _percent;
        /// <summary>Ticked for the next vote (`poll.tick`, the plugin's own state, like Discord's checkbox before Vote).</summary>
        [JsonProperty("selected")] public bool Selected { get => _selected; set => Set(ref _selected, value); }
        private bool _selected;
        /// <summary>Your vote: drawn with `votedStyles_` (both tiers), else Discord's HTTP cache `me_voted` as last loaded.</summary>
        [JsonProperty("mine")] public bool Mine { get; set; }
        [JsonIgnore] public string MessageId { get; set; }
        /// <summary>Ticks or unticks this answer for the next `poll.vote` (nothing reaches Discord until the vote).</summary>
        public string TickCommand => string.IsNullOrEmpty(MessageId) ? null : "poll.tick:" + MessageId + "|" + Index;
        /// <summary>Who voted for this answer (Discord's voters dialog on its tab), in the who-reacted popout.</summary>
        public string VotersCommand => string.IsNullOrEmpty(MessageId) ? null : "poll.voters:" + MessageId + "|" + Index;
        [JsonIgnore] public ItemVerbs Do => new ItemVerbs(this);
        [JsonIgnore] public string VotesText => Votes?.ToString();
        [JsonIgnore] public string PercentText => Percent == null ? null : Percent + "%";
        public override string ToString() => Text + (Votes != null ? " " + Votes : "") + (Percent != null ? " (" + Percent + "%)" : "") + (Mine ? " *" : "");
    }
}

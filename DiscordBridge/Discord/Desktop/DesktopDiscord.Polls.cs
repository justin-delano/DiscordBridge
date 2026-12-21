using System.Collections.Generic;
using System.Linq;
using FlaUI.Core.AutomationElements;
using FlaUI.Core.Definitions;

namespace DiscordBridge
{
    /// <summary>
    /// A message's poll by posted clicks (focus-free, `Press`): the web's flow and parts (Scripts `pollPart`). The poll container is no control element:
    /// its buttons sit under `message-accessories-&lt;mid&gt;` in document order — the answers' count Buttons (results view), the total, Show results
    /// (`textButton_`), Vote (`button_` + `primary_`), Go back to vote / Remove Vote (`button_` + `secondary_`).
    /// </summary>
    public sealed partial class DesktopDiscord
    {
        private PollInfo PollNow(string messageId) { var li = Row(messageId); return li == null ? null : PollOf(SnapOf(li)); }

        private AutomationElement PollPart(string messageId, string part, int n = 0)
        {
            var li = Row(messageId); if (li == null) return null;
            var all = li.FindAllDescendants();
            if (part == "answer") return all.Where(e => HasClass(e, "answer_")).ElementAtOrDefault(n - 1);
            // neither the container nor message-accessories is a control element: the footer's Buttons are the answers box's control-view siblings
            var box = all.FirstOrDefault(e => HasClass(e, "answersContainer_")); if (box == null) return null;
            var walker = _uia.TreeWalkerFactory.GetControlViewWalker(); var footer = new List<AutomationElement>();
            for (var s = walker.GetNextSibling(box); s != null; s = walker.GetNextSibling(s)) if (s.ControlType == ControlType.Button) footer.Add(s);   // [total, Show results | Vote | switch]
            switch (part)
            {
                case "total": return footer.FirstOrDefault();
                case "results": return footer.Skip(1).FirstOrDefault(e => HasClass(e, "textButton_"));
                case "vote": return footer.FirstOrDefault(e => HasClass(e, "button_") && HasClass(e, "primary_"));
                case "switch": return footer.FirstOrDefault(e => HasClass(e, "button_") && HasClass(e, "secondary_"));
            }
            return null;
        }

        public string VotePoll(string messageId, IList<int> answers)
        {
            if (!Ready()) return "not-running";
            var p = PollNow(messageId); if (p == null) return "no-poll";
            if (p.Closed) return "poll-closed";
            if (p.Voted) return "already-voted";
            if (p.Results)
            {
                if (!Press(PollPart(messageId, "switch"), "desktop poll back", () => PollNow(messageId)?.Results == false)) return "voting-view-not-shown";
                p = PollNow(messageId);
            }
            if (answers.Count == 0 || answers.Any(i => i < 1 || i > p.Answers.Count) || p.Multi == false && answers.Count > 1) return "bad-answers";
            // the wanted answers first: a radio unticks the others itself (pressing a ticked radio would not untick it)
            foreach (var a in p.Answers.OrderByDescending(x => answers.Contains(x.Index)).ToList())
            {
                var want = answers.Contains(a.Index); var idx = a.Index - 1;
                if (PollNow(messageId)?.Answers[idx].Selected == want) continue;
                if (!Press(PollPart(messageId, "answer", a.Index), "desktop poll answer " + a.Index, () => PollNow(messageId)?.Answers[idx].Selected == want)) return "tick-failed";
            }
            return Twice(() => Press(PollPart(messageId, "vote"), "desktop poll vote", () => PollNow(messageId)?.Voted == true, 3000)) ? "ok(vote)" : "vote-unconfirmed";
        }

        public string UnvotePoll(string messageId)
        {
            if (!Ready()) return "not-running";
            var p = PollNow(messageId); if (p == null) return "no-poll";
            if (p.Closed) return "poll-closed";
            if (!p.Voted) return "not-voted";
            return Twice(() => Press(PollPart(messageId, "switch"), "desktop poll remove vote", () => PollNow(messageId)?.Voted == false, 3000)) ? "ok(unvote)" : "unvote-unconfirmed";
        }

        /// <summary>
        /// A click posted right after `PostClick` scrolled the footer into view was lost once (live: Vote, then the same press alone voted). A second
        /// press only while the button is still there: once the vote is in, Vote / Remove Vote is gone and `PollPart` finds nothing to press.
        /// </summary>
        private static bool Twice(System.Func<bool> press) => press() || press();

        /// <summary>
        /// Who voted for answer `answer`, one page past `have` (the web's flow, `DiscordActions.PollVotersAsync`): the footer's total opens the voters
        /// dialog (a `Window`), tabs = TabItems `voteSelected_` / `voteDefault_` in answer order (`voteCount_` Text = the votes), voters = `voter_`
        /// Buttons with `name_` + `username_` Texts. The list is virtualized: the last voter into view until new ones render. Escape at the end.
        /// </summary>
        public List<ReactorInfo> PollVoters(string mid, int answer, IList<ReactorInfo> have) => WithShown("desktop poll voters", (List<ReactorInfo>)null, (h, ghost) =>
        {
            // the tabs' answer text is aria-hidden (UIA names a tab "N votes for <answer>", localized): the answer comes from the poll by position
            var answerOf = PollNow(mid)?.Answers.ElementAtOrDefault(answer - 1);
            var total = PollPart(mid, "total"); if (total == null) { Log?.Invoke("desktop voters: no total on " + mid); return null; }
            if (!PostClick(h, total, "desktop poll total")) return null;
            try
            {
                if (Settled(VotersModal, 2000) == null) { Log?.Invoke("desktop voters: dialog did not open"); return null; }
                var tabs = VoterTabs(); var i = answer - 1;
                if (i < 0 || i >= tabs.Count) { Log?.Invoke("desktop voters: no tab " + answer + " among " + tabs.Count); return null; }
                var info = TabOf(tabs[i]);
                if (!info.selected)
                {
                    var before = VoterKeys();
                    if (!PostClick(h, tabs[i], "desktop voters tab " + answer) || !WaitFor(() => VoterTabs().ElementAtOrDefault(i) is AutomationElement t && TabOf(t).selected, 1500))
                    { Log?.Invoke("desktop voters: tab " + answer + " did not open"); return null; }
                    WaitFor(() => { var n = VoterKeys(); return info.count == 0 || n.Count > 0 && (n.Count == info.count || !n.SequenceEqual(before)); }, 1500);
                }
                if (info.count > 0) WaitFor(() => VoterKeys().Count > 0, 3000);
                Steady(() => VoterKeys().Count, 1000);
                var seen = new HashSet<string>((have ?? new ReactorInfo[0]).Select(r => r.Username), System.StringComparer.OrdinalIgnoreCase);
                for (var s = 0; s < 60; s++)
                {
                    if (VoterKeys().Any(n => !seen.Contains(n))) break;
                    var last = VoterButtons().LastOrDefault(); if (last == null) break;
                    var lastKey = VoterOf(Cached(() => SnapOf(last), null) ?? new Node()).username; ScrollTo(last, "desktop voters page");
                    if (!WaitFor(() => VoterKeys().LastOrDefault() != lastKey, 800)) break;
                }
                return VotersOf(SnapOf(VotersModal()), info, answerOf, seen);
            }
            finally
            {
                Abort.Cleanup(() => Escape(h, () => VotersModal() == null, "desktop voters", 3, 1000));
            }
        });

        private AutomationElement VotersModal() =>
            _win.FindAllDescendants(_cf.ByControlType(ControlType.Window)).FirstOrDefault(w => w.FindAllDescendants(_cf.ByControlType(ControlType.TabItem)).Any(IsVoteTab));
        private static bool IsVoteTab(AutomationElement t) => HasClass(t, "voteSelected_") || HasClass(t, "voteDefault_");
        private List<AutomationElement> VoterTabs() => VotersModal()?.FindAllDescendants(_cf.ByControlType(ControlType.TabItem)).Where(IsVoteTab).ToList() ?? new List<AutomationElement>();
        private List<AutomationElement> VoterButtons() => VotersModal()?.FindAllDescendants(_cf.ByControlType(ControlType.Button)).Where(b => HasClass(b, "voter_")).ToList() ?? new List<AutomationElement>();
        private List<string> VoterKeys() => VoterNodes(SnapOf(VotersModal())).Select(b => VoterOf(b).username).Where(n => n.Length > 0).ToList();
        private static List<Node> VoterNodes(Node modal) => modal?.Desc().Where(b => b.Type == ControlType.Button && b.Has("voter_")).ToList() ?? new List<Node>();
        /// <summary>The rendered voters past `seen`; the answer from the poll by position (the tab's own text is aria-hidden), else the tab's raw text.</summary>
        private static List<ReactorInfo> VotersOf(Node modal, (bool selected, string text, int count) info, PollAnswer answer, ICollection<string> seen) =>
            VoterNodes(modal).Select(VoterOf).Where(v => v.username.Length > 0 && !seen.Contains(v.username))
                .Select(v => new ReactorInfo { Emoji = answer?.Text ?? info.text, EmojiUrl = answer?.EmojiUrl, EmojiCount = info.count, Username = v.username, Name = v.name }).ToList();
        private (bool selected, string text, int count) TabOf(AutomationElement t) => TabOf(SnapOf(t));
        /// <summary>A tab's own name is Discord's localized "N votes for &lt;answer&gt;" and its answer text is aria-hidden: `voteCount_` "(N)" from the raw view.</summary>
        private static (bool selected, string text, int count) TabOf(Node n)
        {
            if (n == null) return (false, "", 0);
            var count = RawFirst(n, x => x.Has("voteCount_"));
            var inCount = count == null ? new HashSet<Node>() : new HashSet<Node>(new[] { count }.Concat(RawAll(count)));
            var text = string.Concat(RawAll(n).Where(x => x.Type == ControlType.Text && !inCount.Contains(x)).Select(x => x.Name)).Trim();
            var digits = count == null ? null : Digits(count.Name.Length > 0 ? count.Name : string.Concat(RawAll(count).Where(x => x.Type == ControlType.Text).Select(x => x.Name)));
            return (n.Has("voteSelected_"), text, digits ?? 0);
        }
        /// <summary>A voter Button's `name_` + `username_` Texts (control view), else its name "&lt;display name&gt; &lt;username&gt;" (usernames hold no spaces).</summary>
        private static (string name, string username) VoterOf(Node b)
        {
            var texts = b.Desc().Where(x => x.Type == ControlType.Text).ToList();
            var user = texts.FirstOrDefault(x => x.Has("username_")); var name = texts.FirstOrDefault(x => x.Has("name_"));
            if (user != null) return (name == null ? user.Name : name.Name, user.Name);
            var n = b.Name; var cut = n.LastIndexOf(' ');
            return (cut < 0 ? n : n.Substring(0, cut), cut < 0 ? n : n.Substring(cut + 1));
        }

        /// <summary>The open voters dialog's selected tab and its rendered voters (one state: no tab press, no paging); null without the dialog.
        /// The answer is the tab's raw text: which message's poll it is, the dialog does not say.</summary>
        internal List<ReactorInfo> RenderedVoters() => Ready() ? VotersIn(SnapOf(VotersModal())) : null;
        /// <summary>`RenderedVoters` over a recorded window tree.</summary>
        internal static List<ReactorInfo> ParseVoters(Node root) => VotersIn(LocateVotersModal(root));
        private static List<ReactorInfo> VotersIn(Node modal)
        {
            var tab = modal?.Desc().FirstOrDefault(t => t.Type == ControlType.TabItem && t.Has("voteSelected_")); if (tab == null) return null;
            return VotersOf(modal, TabOf(tab), null, new string[0]);
        }
        /// <summary>`VotersModal()` in a recorded tree: the first control-view Window holding a vote tab.</summary>
        private static Node LocateVotersModal(Node root) =>
            root.Desc().FirstOrDefault(w => w.Type == ControlType.Window && w.Desc().Any(t => t.Type == ControlType.TabItem && (t.Has("voteSelected_") || t.Has("voteDefault_"))));

        public string PollView(string messageId, bool results)
        {
            if (!Ready()) return "not-running";
            var p = PollNow(messageId); if (p == null) return "no-poll";
            if (p.Results == results) return "ok(already)";
            if (p.Closed) return "poll-closed";
            if (p.Voted) return "voted";
            return Press(PollPart(messageId, results ? "results" : "switch"), "desktop poll " + (results ? "results" : "back"), () => PollNow(messageId)?.Results == results) ? "ok" : "view-unchanged";
        }
    }
}

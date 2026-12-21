using System;
using System.Collections.Generic;
using System.Linq;
using FlaUI.Core.AutomationElements;
using FlaUI.Core.Definitions;

namespace DiscordBridge
{
    public sealed partial class DesktopDiscord
    {
        /// <summary>
        /// Who reacted with one emoji, one page: the message menu's `#message-reactions` (present only when the message has reactions) opens a
        /// `Window` whose emoji tabs are Buttons `reactionSelected_` (open) / `reactionDefault_` (label ":code: N reactions", the emoji's character
        /// as the Image name) and whose people are Buttons `reactorClickable_` named "&lt;display name&gt; &lt;username&gt;" (usernames hold no
        /// spaces: the last word). The tab = the one whose character or :code: is `emoji` (null: the first). The list is virtualized: scrolled
        /// (ScrollItem on its last rendered person) until people not in `have` render; those are the page. Escape at the end: the modal never
        /// stays open between commands.
        /// </summary>
        public List<ReactorInfo> Reactors(string mid, string emoji, IList<ReactorInfo> have) => WithShown("desktop reactors", (List<ReactorInfo>)null, (h, ghost) =>
        {
            var row = Row(mid); if (row == null) { Log?.Invoke("desktop reactors: message " + mid + " not rendered"); return null; }
            var item = MessageMenu(h, row, id => id == "message-reactions");
            if (item == null) { CloseMenu(h); Log?.Invoke("desktop reactors: no View Reactions on " + mid); return null; }   // the view-model asks only for messages showing reactions
            if (!PostClick(h, item, "desktop menu message-reactions")) { CloseMenu(h); return null; }
            try
            {
                if (Settled(ReactionsModal, 2000) == null) { Log?.Invoke("desktop reactors: modal did not open"); return null; }
                (string emoji, string code, int count) Tab(AutomationElement t) => ReactionTab(Cached(() => SnapOf(t), null) ?? new Node());
                var tabs = ReactionTabs();
                var i = Emoji.PickTab(tabs.Select(t => { var x = Tab(t); return (x.emoji, x.code, TabSrc(t, x.code, emoji)); }).ToList(), emoji);
                if (i < 0 || i >= tabs.Count) { Log?.Invoke("desktop reactors: no one tab for " + emoji + " among " + string.Join(" ", tabs.Select(t => Tab(t).code))); return null; }
                var info = Tab(tabs[i]);
                var before = ReactorNames();
                if (!HasClass(tabs[i], "reactionSelected_"))
                {
                    if (!PostClick(h, tabs[i], "desktop reactors tab " + info.code) || !WaitFor(() => ReactionTabs().ElementAtOrDefault(i) is AutomationElement t && HasClass(t, "reactionSelected_"), 1500))
                    { Log?.Invoke("desktop reactors: tab " + info.code + " did not open"); return null; }
                    WaitFor(() => { var n = ReactorNames(); return n.Count > 0 && (n.Count == info.count || !n.SequenceEqual(before)); }, 1500);   // the list switched tabs
                }
                // the people arrive from Discord's server after the modal opens: some first, then steady
                if (info.count > 0) WaitFor(() => ReactorNames().Count > 0, 3000);
                Steady(() => ReactorNames().Count, 1000);
                var seen = new HashSet<string>((have ?? new ReactorInfo[0]).Select(r => r.Username), StringComparer.OrdinalIgnoreCase);
                // past `have`: the last rendered person into view until someone new renders, or the list stops moving (its end)
                for (var s = 0; s < 60; s++)
                {
                    if (ReactorNames().Any(n => !seen.Contains(User(n)))) break;
                    var last = ReactorButtons().LastOrDefault(); if (last == null) break;
                    var lastName = N(last); ScrollTo(last, "desktop reactors page");
                    if (!WaitFor(() => ReactorNames().LastOrDefault() != lastName, 800)) break;
                }
                return ReactorNames().Where(n => !seen.Contains(User(n))).Select(n => ReactorOf(n, info)).ToList();
            }
            finally
            {
                Abort.Cleanup(() => Escape(h, () => ReactionsModal() == null, "desktop reactors", 1, 1000));
            }
        });
        /// <summary>
        /// A custom emoji tab's image address from IA2 (UIA has no image URLs): only for a tab whose :code: is the name asked for, by id or by bare
        /// name; null for standard emoji (their character is the Image's name) and without IA2.
        /// </summary>
        private string TabSrc(AutomationElement tab, string code, string key)
        {
            if (key == null || Emoji.MarkupId(key) == null && !key.Trim(':').All(c => char.IsLetterOrDigit(c) || c == '_' || c == '~' || c == '-')) return null;
            var name = (Emoji.MarkupId(key) != null ? key.Split(':')[1] : key).Trim(':');
            if (!string.Equals(code.Trim(':'), name, StringComparison.Ordinal)) return null;
            try
            {
                var ia2 = Ia2Root(); var img = tab.FindFirstDescendant(_cf.ByControlType(ControlType.Image)); if (ia2 == null || img == null) return null;
                var r = img.BoundingRectangle;
                return Ia2.Src(Ia2.ImageAt(ia2, r.X + r.Width / 2, r.Y + r.Height / 2, n => true));
            }
            catch (Exception) { return null; }
        }
        private static string User(string reactorName) { var cut = reactorName.LastIndexOf(' '); return cut < 0 ? reactorName : reactorName.Substring(cut + 1); }
        private static ReactorInfo ReactorOf(string name, (string emoji, string code, int count) tab)
        {
            var cut = name.LastIndexOf(' ');
            return new ReactorInfo { Emoji = tab.emoji, EmojiCount = tab.count, Username = User(name), Name = cut < 0 ? name : name.Substring(0, cut) };
        }
        /// <summary>A tab: label ":code: N reactions" (the count = its digits), the emoji = its Image's name (the character), else the :code:.</summary>
        private static (string emoji, string code, int count) ReactionTab(Node t)
        {
            var label = t.Name; var code = label.Split(' ')[0];
            var e = t.First(x => x.Type == ControlType.Image)?.Name ?? "";
            var n = int.TryParse(new string(label.Substring(code.Length).Where(char.IsDigit).ToArray()), out var c) ? c : -1;
            return (string.IsNullOrWhiteSpace(e) ? code : e, code, n);
        }

        /// <summary>The open modal's selected tab and its rendered people (one state: no tab press, no paging); null without the modal.</summary>
        internal List<ReactorInfo> RenderedReactors() => Ready() ? ReactorsIn(SnapOf(ReactionsModal())) : null;
        /// <summary>`RenderedReactors` over a recorded window tree.</summary>
        internal static List<ReactorInfo> ParseReactors(Node root) => ReactorsIn(LocateReactionsModal(root));
        private static List<ReactorInfo> ReactorsIn(Node modal)
        {
            if (modal == null) return null;
            var tab = modal.First(b => b.Type == ControlType.Button && b.Has("reactionSelected_")); if (tab == null) return null;
            var info = ReactionTab(tab);
            return modal.Desc().Where(b => b.Type == ControlType.Button && b.Has("reactorClickable_")).Select(b => b.Name).Where(n => n.Length > 0).Select(n => ReactorOf(n, info)).ToList();
        }
        /// <summary>`ReactionsModal()` in a recorded tree: the first control-view Window holding a `reactionSelected_` Button.</summary>
        private static Node LocateReactionsModal(Node root) =>
            root.Desc().FirstOrDefault(w => w.Type == ControlType.Window && w.Desc().Any(b => b.Type == ControlType.Button && b.Has("reactionSelected_")));

        private AutomationElement ReactionsModal() =>
            _win.FindAllDescendants(_cf.ByControlType(ControlType.Window)).FirstOrDefault(w => w.FindAllDescendants(_cf.ByControlType(ControlType.Button)).Any(b => HasClass(b, "reactionSelected_")));
        private List<AutomationElement> ReactionTabs() =>
            ReactionsModal()?.FindAllDescendants(_cf.ByControlType(ControlType.Button)).Where(b => HasClass(b, "reactionSelected_") || HasClass(b, "reactionDefault_")).ToList() ?? new List<AutomationElement>();
        private List<AutomationElement> ReactorButtons() =>
            ReactionsModal()?.FindAllDescendants(_cf.ByControlType(ControlType.Button)).Where(b => HasClass(b, "reactorClickable_")).ToList() ?? new List<AutomationElement>();
        private List<string> ReactorNames() => ReactorButtons().Select(N).Where(n => n.Length > 0).ToList();
    }
}

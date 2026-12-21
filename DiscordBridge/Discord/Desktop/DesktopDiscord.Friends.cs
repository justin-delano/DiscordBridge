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
        /// Friends page: Home → Friends link (href "/channels/@me") → the tab → rows. Same structure as the web: tabs carry no key until selected,
        /// so a press counts once the panel `&lt;key&gt;-tab` (AutomationId) exists; rows are `peopleListItem_` ListItems inside it (friends, pending,
        /// blocked alike). A tab Discord does not render (Pending/Blocked while empty) reads as nothing.
        /// </summary>
        private AutomationElement FriendsList(FriendsTab tab, AutomationElement panel) => FriendRows(tab).FirstOrDefault()?.Parent
            ?? panel?.FindAllDescendants(_cf.ByControlType(ControlType.List)).FirstOrDefault(e => HasClass(e, "peopleList_"));
        public bool? FriendsTop(FriendsTab tab) => ScrollerAtTop(FriendsList(tab, FriendsPanel(tab)));
        /// <summary>The tab's rendered rows with its list's edges; an empty tab counts only with Discord's empty state rendered.</summary>
        private ListWindow<FriendInfo> FriendsWindow(FriendsTab tab)
        {
            var panel = FriendsPanel(tab);
            var rows = ReadFriends(tab, panel);
            if (rows == null) return new ListWindow<FriendInfo>();
            if (rows.Count > 0) return Edged(rows, FriendsList(tab, panel));
            var empty = RawFirst(panel, e => HasClass(e, "emptyStateContainer_")) != null;
            return new ListWindow<FriendInfo>(rows, empty, empty);
        }
        public ListWindow<FriendInfo> Friends(FriendsTab tab = FriendsTab.All, bool more = false)
        {
            if (!Ready()) return new ListWindow<FriendInfo>();
            if (more) return WithShown("desktop friends page", new ListWindow<FriendInfo>(), (h, ghost) => { PageFriends(tab); return FriendsWindow(tab); });
            // shown for the whole read: a minimized window's tree freezes once the ghost hides it again (the old tab's rows read as the new one's)
            return WithShown("desktop friends", new ListWindow<FriendInfo>(), (h, ghost) =>
            {
                if (!FriendsPage(h) || !FriendsTabShown(h, tab)) return new ListWindow<FriendInfo>();
                Steady(() => FriendRows(tab).Count(), 1000);   // rows render in parts
                return FriendsWindow(tab);
            });
        }

        /// <summary>The tab's rendered rows, its panel read in one cached subtree call; null when the read failed.</summary>
        private List<FriendInfo> ReadFriends(FriendsTab tab, AutomationElement panel = null)
        {
            try { return ParseFriends(SnapOf(panel ?? FriendsPanel(tab)), tab); }
            catch (Exception ex) { Log?.Invoke("friends: " + ex.Message); return null; }
        }
        /// <summary>The rows of the tab shown now, no navigation (a regression run's live read).</summary>
        internal List<FriendInfo> FriendsShown()
        {
            if (!Ready()) return new List<FriendInfo>();
            foreach (var t in ListTabs) if (FriendsPanel(t) != null) return ReadFriends(t) ?? new List<FriendInfo>();
            return new List<FriendInfo>();
        }
        /// <summary>The Friends tab Discord shows (its key, null when none) and its window: the poll's read, no navigation.</summary>
        internal (string Tab, ListWindow<FriendInfo> Rows) ShownFriendsWindow()
        {
            if (Ready()) foreach (var tab in ListTabs) if (FriendsPanel(tab) != null) return (tab.Key(), FriendsWindow(tab));
            return (null, new ListWindow<FriendInfo>());
        }
        /// <summary>`FriendsShown()` over a recorded window.</summary>
        internal List<FriendInfo> ParseShownFriends(Node root)
        {
            foreach (var t in ListTabs) if (LocateFriendsPanel(root, t) is Node panel) return ParseFriends(panel, t);
            return new List<FriendInfo>();
        }
        /// <summary>`FriendsPanel(tab)` in a recorded tree (control view, as FindFirstDescendant).</summary>
        private static Node LocateFriendsPanel(Node root, FriendsTab tab) { var id = tab.PanelId(); return root?.First(x => x.Id == id); }
        /// <summary>A tab panel's `peopleListItem_` rows (null panel: none).</summary>
        internal List<FriendInfo> ParseFriends(Node panel, FriendsTab tab)
        {
            var out_ = new List<FriendInfo>(); if (panel == null) return out_;
            foreach (var it in panel.Desc().Where(x => x.Type == ControlType.ListItem && x.Has("peopleListItem_") && x.Name.Length > 0))
            {
                // the row's Name concatenates display name + "Server Tag: X" + status; the pieces are the first Text (display name) and the
                // avatar Image named "username, Status" (same row component as the member list)
                var nm = it.Name; var imgName = it.First(x => x.Type == ControlType.Image)?.Name ?? "";
                var display = it.First(x => x.Type == ControlType.Text)?.Name; if (string.IsNullOrEmpty(display)) display = nm.Split(',')[0].Trim();
                var user = imgName.Split(',')[0].Trim();
                var av = ImageUrlOf(it); var uid = ChromiumCache.UserOfAvatar(av);
                out_.Add(new FriendInfo { Id = uid ?? (user.Length > 0 ? "user:" + user : "name:" + display), Name = display, AvatarUrl = av, Status = StatusWord(imgName.Length > 0 ? imgName : nm), Label = nm, Relation = tab.Relation(), Username = user.Length > 0 ? user : null });
            }
            return out_;
        }

        /// <summary>One step up the tab's list: its rows after it (the top rows at the top; none when the tab is not shown). Shown for the read, as a page down.</summary>
        public ListWindow<FriendInfo> FriendsAbove(FriendsTab tab) => !Ready() ? new ListWindow<FriendInfo>()
            : WithShown("desktop friends up", new ListWindow<FriendInfo>(), (h, ghost) => { ScrollFirst(FriendRows(tab).FirstOrDefault()?.Parent, "desktop friends up"); return FriendsWindow(tab); });
        public bool PageFriends(FriendsTab tab = FriendsTab.All) => Ready() && ScrollLast(FriendRows(tab).LastOrDefault()?.Parent, "desktop friends page");

        private AutomationElement FriendsPanel(FriendsTab tab) => _win.FindFirstDescendant(_cf.ByAutomationId(tab.PanelId()));
        private IEnumerable<AutomationElement> FriendRows(FriendsTab tab) =>
            FriendsPanel(tab)?.FindAllDescendants(_cf.ByControlType(ControlType.ListItem)).Where(it => HasClass(it, "peopleListItem_") && !string.IsNullOrEmpty(N(it))) ?? Enumerable.Empty<AutomationElement>();
        /// <summary>The Friends tab panel shown (`&lt;key&gt;-tab` AutomationId), null when none.</summary>
        private string ShownFriendsPanel() => ListTabs.Select(t => t.PanelId()).Concat(new[] { FriendsTabs.AddFriendPanel })
            .FirstOrDefault(id => _win.FindFirstDescendant(_cf.ByAutomationId(id)) != null);
        private static readonly FriendsTab[] ListTabs = { FriendsTab.Online, FriendsTab.All, FriendsTab.Pending, FriendsTab.Blocked };
        private bool HasFriendsTabs() => _win.FindFirstDescendant(_cf.ByControlType(ControlType.TabItem)) != null;

        /// <summary>Home, then the Friends link; done once the page's tabs exist (the Friends page is the only screen with tabs). Inside WithShown.</summary>
        private bool FriendsPage(IntPtr h)
        {
            if (HasFriendsTabs()) return true;
            if (!GoHome()) return false;
            // a press right after Home's re-render can be lost (the regression run's friends.list after a DM open): once more while no tabs show
            for (var attempt = 0; attempt < 2; attempt++)
            {
                var link = Links().FirstOrDefault(l => PathOf(Href(l)) == "/channels/@me");
                if (link == null) return false;
                if (PostClick(h, link, "desktop friends" + (attempt > 0 ? " again" : "")) && WaitFor(HasFriendsTabs, 2000)) return true;
            }
            return false;
        }

        /// <summary>The tab selected (as the web's `OpenFriendsAsync`: Online, All, then Pending/Blocked among the tabs after them, Add Friend skipped). Inside WithShown.</summary>
        private bool FriendsTabShown(IntPtr h, FriendsTab tab)
        {
            if (FriendsPanel(tab) != null) return true;
            var tabs = _win.FindAllDescendants(_cf.ByControlType(ControlType.TabItem)).Where(t => !HasClass(t, "addFriend_")).ToList();
            var n = tabs.Count;
            IEnumerable<int> order = tab == FriendsTab.Online ? new[] { 0 } : tab == FriendsTab.All ? new[] { 1 }
                : tab == FriendsTab.Pending ? Enumerable.Range(2, Math.Max(0, n - 2)) : Enumerable.Range(2, Math.Max(0, n - 2)).Reverse();
            foreach (var i in order.Where(i => i < n))
                for (var attempt = 0; attempt < 2; attempt++)
                {   // right after an Add Friend refusal the first press is lost (both tiers): again while the same panel stays
                    var before = ShownFriendsPanel();
                    if (PostClick(h, tabs[i], "desktop friends tab " + i) && WaitFor(() => FriendsPanel(tab) != null, 1500)) return true;
                    if (ShownFriendsPanel() != before) break;   // another tab took it: not this one
                }
            Log?.Invoke("desktop friends: no " + tab.Key() + " tab (" + n + " list tabs)");
            return false;
        }

        /// <summary>
        /// A friend request through the Add Friend tab (`addFriend__`; panel `add_friend-tab`): the username Edit (not `friendNoteTextArea_`)
        /// cleared and typed, the `primary_` submit pressed. Refused = `errorWithBg_` on `addFriendInputWrapper_` (raw view) with Discord's message
        /// in the next node; sent = `successWithBg_` (**spike**).
        /// </summary>
        public string AddFriend(string username) => WithShown("desktop add friend", "not-shown", (h, ghost) =>
        {
            username = (username ?? "").Trim().TrimStart('@');
            if (username.Length == 0) return "no-username";
            if (!FriendsPage(h)) return "no-friends-page";
            AutomationElement Panel() => _win.FindFirstDescendant(_cf.ByAutomationId(FriendsTabs.AddFriendPanel));
            if (Panel() == null)
            {
                var tab = _win.FindAllDescendants(_cf.ByControlType(ControlType.TabItem)).FirstOrDefault(t => HasClass(t, "addFriend_"));
                if (tab == null || !PostClick(h, tab, "desktop add friend tab") || !WaitFor(() => Panel() != null, 1500)) return "no-form";
            }
            AutomationElement Input() => Panel()?.FindAllDescendants(_cf.ByControlType(ControlType.Edit)).FirstOrDefault(e => !HasClass(e, "friendNoteTextArea_"));
            var input = Input(); if (input == null) return "no-form";
            var old = Bare(Value(input));
            if (!PostClick(h, input, "desktop add friend input")) return "no-form";
            if (old.Length > 0)
            {   // posted Backspaces queue behind characters already posted (Rewrite): type once the box is empty
                for (var i = 0; i < old.Length + 1; i++) PostKey(h, VK_BACK);
                if (!WaitFor(() => Bare(Value(Input())).Length == 0, 1500)) return "input-not-cleared";
            }
            PostChars(h, username);
            if (!WaitFor(() => Value(Input()) == username, 1500)) return "typing-unconfirmed";
            var submit = Panel()?.FindAllDescendants(_cf.ByControlType(ControlType.Button)).FirstOrDefault(b => HasClass(b, "primary_"));
            if (submit == null || !PostClick(h, submit, "desktop add friend submit")) return "no-submit";
            AutomationElement wrap = null;
            bool Has(string cls) => (wrap = RawFirst(Panel(), e => HasClass(e, "addFriendInputWrapper_"))) != null && HasClass(wrap, cls);
            // Discord answers inline, in a "Friend request failed" dialog (UIA Window: `headerSubtitle_` = its message), or with a captcha
            // (`captchaContainer_`, after several requests): never solved here — closed, the user sends it from Discord itself
            AutomationElement Modal() => _win.FindAllDescendants(_cf.ByControlType(ControlType.Window)).FirstOrDefault(w => RawFirst(w, e => HasClass(e, "outerContainer__")) != null);
            bool Captcha() => Modal() is AutomationElement m && RawFirst(m, e => HasClass(e, "captchaContainer_")) != null;
            string Dialog() { var m = Modal(); var sub = m == null ? null : RawFirst(m, e => HasClass(e, "headerSubtitle_")); if (sub == null) return null; var t = N(sub.FindFirstDescendant(_cf.ByControlType(ControlType.Text))); return string.IsNullOrEmpty(t) ? N(sub) : t; }
            var done = WaitFor(() => Has("errorWithBg_") || Has("successWithBg_") || Captcha() || Dialog() != null, 5000);
            if (!done) { Log?.Invoke("desktop add friend: no answer"); return "unconfirmed"; }
            var captcha = Captcha(); var dialog = captcha ? null : Dialog();
            for (var i = 0; i < 3 && Modal() != null; i++) { PostKey(h, VK_ESCAPE); WaitFor(() => Modal() == null, 800); }   // a modal left open swallows every later press
            if (captcha) { Log?.Invoke("desktop add friend: captcha (closed)"); return "captcha"; }
            if (dialog != null) { Log?.Invoke("desktop add friend refused (dialog): " + dialog); return "error:" + dialog; }
            if (Has("successWithBg_")) return "ok";
            var next = wrap == null ? null : _win.Automation.TreeWalkerFactory.GetRawViewWalker().GetNextSibling(wrap);
            var msg = N(next?.FindFirstDescendant(_cf.ByControlType(ControlType.Text))); if (string.IsNullOrEmpty(msg)) msg = N(next);
            Log?.Invoke("desktop add friend refused: " + msg);
            return "error:" + msg;
        });
    }
}

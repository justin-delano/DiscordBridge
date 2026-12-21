using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;
using FlaUI.Core.AutomationElements;
using FlaUI.Core.Definitions;

namespace DiscordBridge
{
    /// <summary>Paging virtualized lists: scroll the last rendered row into view, then re-read.</summary>
    public sealed partial class DesktopDiscord
    {
        /// <summary>
        /// Older messages: scroll the oldest rendered row into view (Discord loads the previous page on reaching the top), then re-read. Inside
        /// `WithShown`: a covered window is occluded for Chromium, which then lays out and loads nothing (the scroll "worked", the rows stayed 12).
        /// Null = no older row arrived (the channel's start).
        /// </summary>
        /// <param name="read">false: the rows are not read at the end (`BringRow` looks for one row only); an empty list then</param>
        public List<MessageInfo> OlderMessages(bool read = true) => WithShown("desktop older", (List<MessageInfo>)null, (h, ghost) =>
        {
            // the waits read row ids only (one cached call); the rows themselves once, at the end
            List<string> Ids() => ListItemIds().Where(x => x.StartsWith("chat-messages-")).Select(x => x.Substring(x.LastIndexOf('-') + 1)).ToList();
            var oldest = Ids().FirstOrDefault();
            var first = _win.FindAllDescendants(_cf.ByControlType(ControlType.ListItem)).FirstOrDefault(li => Id(li).StartsWith("chat-messages-"));
            if (!ScrollTo(first, "desktop older")) return null;
            if (!WaitFor(() => Ids().FirstOrDefault() is string now && Older(now, oldest), 2500)) return null;
            Steady(() => Ids().Count, 1000);   // the page renders in parts
            return read ? Messages() : new List<MessageInfo>();
        });
        /// <summary>
        /// A message action's row: rendered, else brought into the tree as the web tier does (`EnsureRenderedAsync`) — Jump To Present when
        /// it is newer than every rendered row (a jump left Discord on an older window), else up to 4 older pages. True when it paged up: the
        /// action then goes back to the present.
        /// </summary>
        public bool BringRow(string mid)
        {
            if (string.IsNullOrEmpty(mid) || !mid.All(char.IsDigit) || !Ready() || Row(mid) != null) return false;
            var newest = ListItemIds().Where(x => x.StartsWith("chat-messages-")).Select(x => x.Substring(x.LastIndexOf('-') + 1)).LastOrDefault();
            if (newest != null && Older(newest, mid)) { JumpToPresent(); return false; }
            // null = no older row within its wait: the channel's start, or (live, a short window) a step that only scrolled through rendered rows
            for (int i = 0, empty = 0; i < 4 && Row(mid) == null; i++) if (OlderMessages(read: false) == null && ++empty == 2) break;
            if (Row(mid) == null) Log?.Invoke("desktop message " + mid + ": not within 4 pages up");
            return true;
        }
        /// <summary>The reactors or poll voters dialog is open (an action that pages leaves Discord where it is while it shows).</summary>
        public bool PopoutOpen() => ReactionsModal() != null || VotersModal() != null;
        /// <summary>
        /// Back to the newest messages. After a jump (a message link, older pages) Discord renders an older window under its Jump To Present
        /// bar (`jumpToPresentBar_`): its last Button, pressed like any other (posted click / ghost); done = the bar gone. Without the bar every
        /// loaded row is rendered: the newest one scrolled into view when its bottom lies outside the chat's viewport (IsOffscreen stays false
        /// for a row scrolled out of it). Discord also opens a conversation there by itself: at its first unread row (the `newMessagesBar_`
        /// strip on top, the newest row rendered below the viewport; it marks nothing read until the bottom), or on an older window with the bar.
        /// </summary>
        public bool JumpToPresent()
        {
            if (!Ready()) return false;
            // by its exact id (one cached id read + one search): a live Id() per ListItem of the window cost a call each
            AutomationElement Newest() { var id = ListItemIds().LastOrDefault(x => x.StartsWith("chat-messages-")); return id == null ? null : _win.FindFirstDescendant(_cf.ByAutomationId(id)); }
            bool Shown(AutomationElement li) { var r = li.BoundingRectangle; return UnderPoint(li, r.X + r.Width / 2, r.Bottom - 2, quiet: true); }
            var newest = Newest();
            // a press while Discord still scrolls to the jumped-to message is lost (web: its scroll won, the bar stayed): pressed again
            for (var (bar, i) = (PresentBar(newest), 0); bar != null; bar = PresentBar(), i++)
            {
                if (i == 3) return false;
                if (Press(bar.FindAllDescendants(_cf.ByControlType(ControlType.Button)).LastOrDefault(), "desktop present", () => PresentBar() == null)) { Log?.Invoke("desktop present: bar pressed"); return true; }
            }
            if (newest == null || Shown(newest)) return true;
            Log?.Invoke("desktop present: the newest row lies outside the view");
            return WithShown("desktop present", false, (h, ghost) => ScrollTo(newest, "desktop present") && WaitFor(() => Newest() is AutomationElement n && Shown(n), 1500));
        }
        /// <summary>
        /// Discord's Jump To Present bar: a raw child of the chat's `messagesWrapper_` (4 raw levels above a row: `scrollerInner_` List,
        /// `scrollerContent_`, the scroller, the wrapper; its other children the scroller, `chatGradient_`, `newMessagesBar_` on top) or of
        /// `chatContent_` above it. The wrapper is kept between reads: a window-wide Group search for the bar cost 100–320 ms per poll.
        /// Live: found and pressed in a DM paged two pages up, and again after leaving that DM and coming back (Discord keeps the older window).
        /// </summary>
        /// <param name="row">a chat row already at hand (the wrapper is found from it), else the newest by id</param>
        private AutomationElement PresentBar(AutomationElement row = null)
        {
            try
            {
                var w = _uia.TreeWalkerFactory.GetRawViewWalker();
                if (!HasClass(_chatWrap, "messagesWrapper_"))
                {
                    _chatWrap = null;
                    var e = row;
                    if (e == null) { var id = ListItemIds().LastOrDefault(x => x.StartsWith("chat-messages-")); if (id == null) return null; e = _win.FindFirstDescendant(_cf.ByAutomationId(id)); }
                    for (var hop = 0; e != null && hop < 6 && !HasClass(e, "messagesWrapper_"); hop++) e = w.GetParent(e);
                    if (!HasClass(e, "messagesWrapper_")) return null;
                    _chatWrap = e;
                }
                foreach (var box in new[] { _chatWrap, w.GetParent(_chatWrap) })
                    for (var c = box == null ? null : w.GetFirstChild(box); c != null; c = w.GetNextSibling(c)) if (HasClass(c, "jumpToPresentBar_")) return c;
                return null;
            }
            catch { _chatWrap = null; return null; }
        }
        private AutomationElement _chatWrap;
        /// <summary>Discord shows an older window under its Jump To Present bar: new messages render (and are read) only back at the present.</summary>
        public bool OlderWindow() => Ready() && PresentBar() != null;
        private static bool Older(string id, string than) => than == null || id.Length < than.Length || id.Length == than.Length && string.CompareOrdinal(id, than) < 0;
        /// <summary>Page a virtualized list: scroll its last rendered row into view so the next rows render; the caller re-reads and de-duplicates.</summary>
        private bool ScrollLast(AutomationElement list, string what)
        {
            var last = list?.FindAllChildren().LastOrDefault(c => c.ControlType == ControlType.ListItem || c.ControlType == ControlType.TreeItem);
            if (last == null) { Log?.Invoke(what + ": no rows to page"); return false; }
            if (!ScrollTo(last, what)) return false;
            // the next rows rendered: the list's last row changed (at the list's end it never does: the cap, then the caller sees nothing new)
            var lastName = N(last);
            WaitFor(() => N(list.FindAllChildren().LastOrDefault(c => c.ControlType == ControlType.ListItem || c.ControlType == ControlType.TreeItem)) != lastName, 1000);
            return true;
        }
        /// <summary>
        /// One step up a virtualized list: its first rendered row into view (Discord renders a few rows above the viewport, so the list moves).
        /// False at the top: the first row stays (the owner scrolled Discord down, or "more" pages did, and the plugin's list lost its top).
        /// </summary>
        private bool ScrollFirst(AutomationElement list, string what)
        {
            AutomationElement First() => list?.FindAllChildren().FirstOrDefault(c => c.ControlType == ControlType.ListItem || c.ControlType == ControlType.TreeItem);
            var first = First(); if (first == null) { Log?.Invoke(what + ": no rows"); return false; }
            var name = N(first);
            return ScrollTo(first, what) && WaitFor(() => N(First()) != name, 600);
        }
        public bool SidebarAbove() => Ready() && ScrollFirst(SidebarList(), "desktop sidebar up");
        /// <summary>
        /// A list's scroller (its nearest `scrollerBase_` ancestor: the channels' `#channels`, the DMs' Group, the friends' `peopleList__` List;
        /// Chromium's UIA Scroll pattern, a read, no focus) at its top and bottom: a read of its rows then holds the list's first / last row.
        /// Chromium offers the pattern only while the content overflows (a 10-channel server: none; PS5E's sidebar: 5.7 % right after the open,
        /// Discord keeps its scroll) → none = every row rendered. Exact edges only: 0.5 % of a long list hides many rows. Null = no scroller
        /// (unknown: the caller keeps what it knows).
        /// </summary>
        private static (bool? top, bool? end) ScrollEdges(AutomationElement list)
        {
            for (var e = list; e != null && e.ControlType != ControlType.Window; e = e.Parent)
            {
                try
                {
                    if (!HasClass(e, "scrollerBase_")) continue;
                    if (!e.Patterns.Scroll.IsSupported) return (true, true);
                    var s = e.Patterns.Scroll.Pattern;
                    if (!s.VerticallyScrollable.Value) return (true, true);
                    var at = s.VerticalScrollPercent.Value;
                    return (ScrollEdge(at, false), ScrollEdge(at, true));
                }
                catch { return (null, null); }
            }
            return (null, null);
        }
        private static bool? ScrollerAtTop(AutomationElement list) => ScrollEdges(list).top;
        internal static bool ScrollEdge(double percent, bool end) => percent >= 0 && (end ? percent >= 99.999999 : percent <= 0.000001);
        private static ListWindow<T> Edged<T>(List<T> rows, AutomationElement list) { var (top, end) = ScrollEdges(list); return new ListWindow<T>(rows, top == true, end == true); }
        public bool? SidebarAtTop() => Ready() ? ScrollerAtTop(SidebarList()) : null;
        /// <summary>The open server's rendered channel rows with the sidebar's edges.</summary>
        public ListWindow<ChannelInfo> ChannelsWindow()
        {
            var rows = Channels();
            return rows.Count == 0 ? new ListWindow<ChannelInfo>() : Edged(rows, ChannelList());
        }
        /// <summary>The server's channel list (`#channels`, servers only), else Home's DM list: the List holding the `/channels/@me/` links
        /// (without it "more DMs" found nothing to page and stopped at the first rendered rows).</summary>
        private AutomationElement ChannelList() => _win.FindFirstDescendant(_cf.ByAutomationId("channels"))?.FindFirstDescendant(_cf.ByControlType(ControlType.List));
        private AutomationElement SidebarList() => ChannelList() ?? DmList();
        private AutomationElement DmList()
        {
            var dm = LinkWhere(p => Regex.IsMatch(p, @"^/channels/@me/\d+"));
            if (dm == null) return RawFirst(_win, e => HasClass(e, "privateChannels_"))?.FindFirstDescendant(_cf.ByControlType(ControlType.List));
            for (var p = dm.Parent; p != null && p.ControlType != ControlType.Window; p = p.Parent) if (p.ControlType == ControlType.List) return p;
            return null;
        }
        /// <summary>
        /// A paged sidebar ("more DMs", "more channels": the plugin's lists page as they scroll) no longer renders its first rows, so their links
        /// cannot be pressed (every DM open failed "not found" after paging). Scroll the first rendered row into view, step by step,
        /// until the link renders or the first row stops changing (the top); then the same downwards from the last rendered row to the list's
        /// end (a DM the plugin lists from the store that Discord has not rendered yet). After the quick switcher (`Switch`): for what it cannot
        /// reach (no target aimed, a name shared by two rows, a forum post nobody follows).
        /// </summary>
        /// <param name="steps">scroll steps each way: a few first (a nearby row is cheaper than the switcher), all of them after it failed</param>
        private AutomationElement RevealUp(string href, int steps = 60) => Reveal(() => LinkWhere(p => p == href), "desktop reveal " + href, steps);
        /// <summary>`RevealUp` for any sidebar row `find` returns (a followed thread: a Button without href), or a row of another list (`list`:
        /// the element whose ListItem/TreeItem children are its rows; the friends list), or rows `edges` gives (last: true = the bottom one; its
        /// element and a key that changes when another row is there: the server column's nameless Groups).</summary>
        private AutomationElement Reveal(Func<AutomationElement> find, string what, int steps = 60, Func<AutomationElement> list = null,
                                         Func<bool, (AutomationElement el, string key)> edges = null)
        {
            (AutomationElement el, string key) Edge(bool last)
            {
                if (edges != null) return edges(last);
                var rows = (list ?? SidebarList)()?.FindAllChildren().Where(c => c.ControlType == ControlType.ListItem || c.ControlType == ControlType.TreeItem);
                var r = rows == null ? null : last ? rows.LastOrDefault() : rows.FirstOrDefault();
                return (r, N(r));
            }
            RevealEnds = 0;
            foreach (var down in new[] { false, true })
                for (var i = 0; i < steps; i++)
                {
                    var (edge, name) = Edge(down); if (edge == null) return null;
                    if (!ScrollTo(edge, what)) return null;
                    var moved = WaitFor(() => Edge(down).key != name, 600);
                    Log?.Invoke($"{what}: {(down ? "down" : "up")} from '{name}' → '{Edge(down).key}'{(moved ? "" : " (end)")}");
                    var hit = find();
                    if (hit != null) return hit;
                    if (!moved) { RevealEnds++; break; }   // that end of the list
                }
            return null;
        }
        /// <summary>The list ends the last `Reveal` reached: 2 = it saw the whole list.</summary>
        private int RevealEnds;
        public bool PageServers() => Ready() && ScrollLast(_win.FindFirstDescendant(_cf.ByControlType(ControlType.Tree)), "desktop servers page");
        public bool PageSidebar() => Ready() && ScrollLast(SidebarList(), "desktop sidebar page");
        private bool ScrollTo(AutomationElement el, string what)
        {
            if (el == null) { Log?.Invoke(what + ": nothing to scroll"); return false; }
            try { if (!el.Patterns.ScrollItem.IsSupported) { Log?.Invoke(what + ": no ScrollItem pattern"); return false; } el.Patterns.ScrollItem.Pattern.ScrollIntoView(); Log?.Invoke(what + ": scrolled"); return true; }
            catch (Exception ex) { Log?.Invoke(what + ": " + ex.Message); return false; }
        }
        private static bool IsUnder(AutomationElement el, AutomationElement root)
        {
            if (root == null) return false;
            for (var p = el?.Parent; p != null; p = p.Parent) { if (p.Equals(root)) return true; if (p.ControlType == ControlType.Window) break; }
            return false;
        }
    }
}

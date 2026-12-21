using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Text.RegularExpressions;
using FlaUI.Core.AutomationElements;
using FlaUI.Core.Definitions;

namespace DiscordBridge
{
    /// <summary>Where Discord is (path, open server) and opening servers, channels, posts and categories.</summary>
    public sealed partial class DesktopDiscord
    {
        // ---------- reading ----------
        public string CurrentPath() => CurrentPathOf(DocumentPath(), RowsChannel, LinkHrefs);
        /// <summary>`CurrentPath()` over a recorded window: ListItem ids and hrefs from the raw view, as the cached `ListItemIds`/`LinkHrefs` searches.</summary>
        internal static string ParseCurrentPath(Node root) => root == null ? null : CurrentPathOf(PathIn(root),
            () => RowsChannelOf(RawAll(root).Where(x => x.Type == ControlType.ListItem).Select(x => x.Id)),
            () => RawAll(root).Where(x => x.Type == ControlType.Hyperlink && x.Value.Length > 0).Select(x => x.Value).ToList());
        private static string CurrentPathOf(string doc, Func<string> rowsChannel, Func<List<string>> hrefs)
        {
            if (doc != null) return doc;
            // fallback: channel links offer no SelectionItem (0 of 39): the rendered rows name the channel, the sidebar link with that id gives the path
            var ch = rowsChannel(); if (ch == null) return "";
            var paths = hrefs().Select(PathOf).ToList();
            var exact = paths.FirstOrDefault(p => p.EndsWith("/" + ch)); if (exact != null) return exact;
            // a thread opened from a forum card has no sidebar link: the server most sidebar links name (a link inside a message names another
            // one now and then), Home when they are DM links
            var g = paths.Select(p => Regex.Match(p, @"^/channels/(\d+|@me)/\d+")).Where(m => m.Success).GroupBy(m => m.Groups[1].Value).OrderByDescending(x => x.Count()).FirstOrDefault()?.Key;
            return g != null ? "/channels/" + g + "/" + ch : "";
        }
        /// <summary>
        /// The page's URL path: Chromium exposes it as the Value of the document (`RootWebArea`). Exact where rows say nothing — a voice
        /// channel's call view, an empty channel, a thread without a sidebar link. Null when unreadable.
        /// </summary>
        public string DocumentPath()
        {
            if (_win == null) return null;
            for (var i = 0; i < 2; i++)
            {
                if (_doc == null || _docHwnd != _attachedHwnd) { try { _doc = _win.FindFirstDescendant(_cf.ByAutomationId("RootWebArea")); _docHwnd = _attachedHwnd; } catch { _doc = null; } }
                if (_doc == null) return null;
                var url = Prop<string>(_doc, _uia.PropertyLibrary.Value.Value);
                if (MediaUrls.PathOf(url) is string path) return path;
                _doc = null;   // gone with a reload: find it once more
            }
            return null;
        }
        private AutomationElement _doc; private IntPtr _docHwnd;

        /// <summary>Channel of the rendered message rows (`chat-messages-&lt;channel&gt;-&lt;id&gt;`), null when none are rendered.</summary>
        public string RowsChannel()
        {
            if (_win == null) return null;
            return RowsChannelOf(ListItemIds());
        }
        private static string RowsChannelOf(IEnumerable<string> listItemIds)
        {
            var id = listItemIds.FirstOrDefault(x => x.StartsWith("chat-messages-"));
            if (id == null) return null;
            var parts = id.Split('-'); return parts.Length >= 4 ? parts[parts.Length - 2] : null;
        }

        /// <summary>Thread row by title (desktop threads carry no href): the Button "&lt;title&gt; (thread)" in the sidebar; channel ids go through Open.</summary>
        public bool OpenPost(string guild, string id)
        {
            if (!id.StartsWith("label:")) return Open("/channels/" + guild + "/" + id);
            if (!Ready()) return false;
            var title = id.Substring(6);
            ShowServer(guild);   // its row is in the server's sidebar (Discord on Home: the walk scrolled the DM list)
            // followed thread in the sidebar: its label carries unread/mention tokens
            AutomationElement Row() => SidebarList()?.FindAllDescendants(_cf.ByControlType(ControlType.Button)).FirstOrDefault(e => RowTitle(N(e)) == title);
            var what = "desktop reveal thread '" + title + "'";
            // a sidebar scrolled down (the owner, "more" pages) renders no row above: a step each way, the forum's cards, then the whole walk
            var b = Row() ?? Reveal(Row, what, DiscordBridgePlugin.Consts.RevealStepsBeforeSwitcher);
            if (b == null) b = CardFace(RevealCard(title));   // forum post card
            if (b == null) b = Reveal(Row, what);
            // the open thread's row: `wrapper_ modeSelected_` around its Button; a press there changes nothing and read as a failure
            if (b != null && HasClass(_uia.TreeWalkerFactory.GetRawViewWalker().GetParent(b), "modeSelected_")) { Log?.Invoke("desktop thread '" + title + "': open already"); return true; }
            var before = RowsChannel();
            return Press(b, "desktop thread '" + title + "'", () => RowsChannel() is string c && c != before, 2200);   // done once the thread's rows render
        }
        /// <summary>A post beside its forum (Discord's card press): the forum page, the card with that title; done = the side panel's path names it
        /// (a `label:` id: any post in the panel).</summary>
        public bool OpenPostBeside(string guild, string forum, string id, string title)
        {
            if (!Ready()) return false;
            var forumPath = "/channels/" + guild + "/" + forum; var now = DocumentPath() ?? "";
            if (!id.StartsWith("label:") && now == forumPath + "/threads/" + id) return true;
            if (now != forumPath && !now.StartsWith(forumPath + "/threads/") && !Open(forumPath)) return false;   // the forum's link pressed in a split closes its panel
            var before = PanelThread();
            var card = title == null ? null : RevealCard(title);
            return Press(CardFace(card), "desktop post card '" + title + "'",
                () => PanelThread() is string p && (id.StartsWith("label:") ? p != before : p == id), 2200);
        }
        /// <summary>What a card press clicks: its title Text (`lineClamp2Plus_`, left of any picture; the click reaches the card). The card's center
        /// can be its thumbnail, which opens Discord's Media Viewer Modal (live: every later click then landed in the modal).</summary>
        private AutomationElement CardFace(AutomationElement card)
        {
            try { return card?.FindAllDescendants(_cf.ByControlType(ControlType.Text)).FirstOrDefault(e => HasClass(e, "lineClamp2Plus_")) ?? card?.FindFirstDescendant(_cf.ByControlType(ControlType.Button)); }
            catch { return null; }
        }
        /// <summary>
        /// The forum card with that title; the list is virtualized (a card paged past by `posts.more` is gone), so the edge card is scrolled into
        /// view, up first, then down, until the title renders or the edge stops changing.
        /// </summary>
        private AutomationElement RevealCard(string title)
        {
            AutomationElement card = null;
            // the card Button's label holds the title: a cheap test before the title read
            bool Found() => (card = PostCards().FirstOrDefault(c => N(c.FindFirstDescendant(_cf.ByControlType(ControlType.Button))).Contains(title) && PostTitle(c) == title)) != null;
            return ScrollCards(true, Found) || ScrollCards(false, Found) ? card : null;
        }
        /// <summary>Scrolls the forum's cards toward one end (the edge card into view) until `found`, the top, or the edge stops changing.</summary>
        private bool ScrollCards(bool up, Func<bool> found)
        {
            for (var i = 0; i < 12; i++)
            {
                if (found()) return true;
                var cards = PostCards(); if (cards.Count == 0 || up && AtForumTop(cards[0])) return false;
                var edge = up ? cards.First() : cards.Last(); var mark = N(edge);   // the row's name (its texts) tells cards apart
                if (!ScrollTo(edge, "desktop posts scroll") || !WaitFor(() => { var c = PostCards(); return c.Count > 0 && N(up ? c.First() : c.Last()) != mark; }, 1500)) return found();
            }
            return found();
        }
        /// <summary>The forum's header row ("Search or create a post", `headerRow_`) renders before the first card only at the list's top.</summary>
        private bool AtForumTop(AutomationElement first)
        {
            var walker = _uia.TreeWalkerFactory.GetControlViewWalker();   // the raw view's siblings never reached the header
            for (var s = walker.GetPreviousSibling(first); s != null; s = walker.GetPreviousSibling(s)) if (HasClass(ClassOf(s), "headerRow_")) return true;
            return false;
        }

        // ---------- timing ----------
        /// <summary>Where a navigation's time went (worker thread only), for the backend's [perf] line: `Mark("x")` = ms since the previous mark.</summary>
        private System.Text.StringBuilder _marks; private readonly Stopwatch _markClock = new Stopwatch(); private long _markAt;
        public void BeginMarks() { _marks = new System.Text.StringBuilder(); _markClock.Restart(); _markAt = 0; }
        public string EndMarks() { var s = _marks?.ToString().TrimEnd() ?? ""; _marks = null; return s; }
        private void Mark(string name) { if (_marks == null) return; var now = _markClock.ElapsedMilliseconds; _marks.Append(name).Append(' ').Append(now - _markAt).Append(' '); _markAt = now; }
        public void Perf(string line) => Log?.Invoke("[perf] " + line);
        public void Note(string line) => Log?.Invoke(line);

        // ---------- actions ----------
        /// <summary>
        /// Guild tree items carry names only; a guild's id shows up in channel hrefs while it is open. Remember id → name from every sidebar
        /// read (the selected tree item is the open guild), so a channel link of a guild that is not open can still be reached: switch, then click.
        /// </summary>
        private readonly Dictionary<string, string> _guildNames = new Dictionary<string, string>();
        /// <summary>The open server's id: learned from its sidebar links; null on Home or before any read.</summary>
        public string OpenGuildId() { var name = SelectedGuildName(); if (name == null) return null; lock (_guildNames) return _guildNames.FirstOrDefault(kv => kv.Value == name).Key; }
        private string SelectedGuildName() { var sel = SelectedGuildRow(); return sel != null ? NameOf(sel) : null; }
        private GuildRow SelectedGuildRow() => _win == null ? null : GuildRows().FirstOrDefault(r => r.Selected);
        /// <summary>Guild id of a server name seen open (its channel hrefs carry the id), null before.</summary>
        public string GuildIdOf(string name) { lock (_guildNames) { var ids = _guildNames.Where(kv => kv.Value == name).Select(kv => kv.Key).Take(2).ToList(); return ids.Count == 1 ? ids[0] : null; } }   // two servers sharing a name: neither
        /// <summary>A confirmed id ↔ name pair: learned here (raised) or from the store / the web session (seeded, not raised).</summary>
        public event Action<string, string> GuildLearned;
        public void KnowGuild(string id, string name) { if (!string.IsNullOrEmpty(id) && !string.IsNullOrEmpty(name)) lock (_guildNames) _guildNames[id] = name; }
        /// <param name="id">the server's id: any sidebar channel link carries it (`/channels/&lt;server&gt;/&lt;channel&gt;`); no selected link needed</param>
        private void RememberOpenGuild(string id)
        {
            try
            {
                if (id == null) return;
                var name = SelectedGuildName();   // server tree items keep SelectionItem (19 of 20; links lost theirs)
                if (!string.IsNullOrEmpty(name)) Learn(id, name);
            }
            catch { }
        }
        /// <summary>A pair confirmed here: kept and raised (stored) when new.</summary>
        private void Learn(string id, string name)
        {
            string had; lock (_guildNames) { if (_guildNames.TryGetValue(id, out had) && had == name) return; _guildNames[id] = name; }
            GuildLearned?.Invoke(id, name);
        }
        /// <summary>Opens a conversation by href, switching server or going Home first when its link is not rendered — all in one showing
        /// (a DM from a server view was two ghosts: Home, then the DM).</summary>
        public bool Open(string href)
        {
            var h = Ready() ? MainHwnd() : IntPtr.Zero;
            return h != IntPtr.Zero && !DiscordInFront(h) ? WithShown("desktop open " + href, false, (hw, ghost) => OpenIn(href)) : OpenIn(href);
        }
        private bool OpenIn(string href)
        {
            if (DocumentPath() == href) { Mark("open already"); return true; }   // a press on what Discord shows changes nothing: it read as a failure
            var link = LinkWhere(p => p == href);
            var target = href.Substring(href.LastIndexOf('/') + 1);
            Mark(link != null ? "link" : "no-link");
            if (link == null)
            {
                var m = Regex.Match(href, @"^/channels/(\d+)/"); string name;
                if (m.Success && _guildNames.TryGetValue(m.Groups[1].Value, out name) && OpenGuild(m.Groups[1].Value, untilRows: false))
                {   // the server's links render; the target among them or not rendered at all (a long sidebar). By id: OpenGuild sees an open server
                    var g = "/channels/" + m.Groups[1].Value + "/";
                    WaitFor(() => LinkHrefs().Any(x => PathOf(x).StartsWith(g)), 2000); link = LinkWhere(p => p == href);
                    Mark("server");
                }
                else if (href.StartsWith("/channels/@me/") && GoHome()) { link = LinkWhere(p => p == href); Mark("home"); }   // DM links render only on Home
                // not rendered (a paged list, a long sidebar): a few scroll steps (a nearby row), then the quick switcher, then the whole scroll walk
                if (link == null) { link = RevealUp(href, DiscordBridgePlugin.Consts.RevealStepsBeforeSwitcher); Mark("reveal"); }
                if (link == null && Switch(href)) { Mark("switcher"); var ok = WaitFor(() => RowsChannel() is string c ? c == target : true, 2200); Mark("done"); return ok; }   // the target's rows (an empty channel: none)
                // the switcher opens from Home: a failed pick leaves Discord there, and the walk then scrolled the DM list
                if (link == null && m.Success) ShowServer(m.Groups[1].Value);
                if (link == null) { link = RevealUp(href); Mark("walk"); }
            }
            // a posted click is fire-and-forget: two channel opens said "done" while Discord stayed on a forum thread (whose view
            // selects no link, path "") → done only when the clicked link became the selected one (read while the window is still shown)
            var what = "desktop open " + href;
            if (link == null)
            {
                var gone = href.StartsWith("/channels/@me/") && RevealEnds == 2;   // Home's whole list walked and the switcher had no row: closed or left
                if (gone) lock (_goneDms) _goneDms.Add(target);
                Log?.Invoke(what + ": not found" + (gone ? " (not in the DM list)" : "")); return false;
            }
            var before = RowsChannel();
            // the target's own rows, or (an empty channel) no rows that stay absent: the list is empty for a moment during every switch,
            // which alone must not count as arrived (a DM open "confirmed" while Discord ended on a thread)
            // absent rows count only once absent for 700 ms on end (a blocking 700 ms sleep at the first empty read cost every switch that much)
            var clock = Stopwatch.StartNew(); long emptySince = -1;
            Func<bool> switched = () =>
            {
                var c = RowsChannel(); if (c == target) return true;
                if (c == null && DocumentPath() == href) return true;   // a forum renders no rows: from a view without rows their absence never counted
                if (c != null || before == null) { emptySince = -1; return false; }
                if (emptySince < 0) emptySince = clock.ElapsedMilliseconds;
                return clock.ElapsedMilliseconds - emptySince >= 700;
            };
            var h = MainHwnd();
            bool Go(AutomationElement l, string w) => h != IntPtr.Zero && !DiscordInFront(h) ? GhostClick(() => l, w, switched, 2200) : Press(l, w) && WaitFor(switched, 2200);
            if (Go(link, what)) { Mark("done"); return true; }
            // a press can be lost (a forum's link from another channel of its server, regression run: no change, then searched as a post) → once
            // more while Discord stayed where it was
            if (DocumentPath() == href) { Mark("done"); return true; }
            link = LinkWhere(p => p == href) ?? link; clock.Restart(); emptySince = -1;
            var again = Go(link, what + " again"); Mark("again"); return again;
        }
        /// <summary>Server `g` shown (its sidebar renders), switched to when Discord shows anything else; a `name:` key or "@me" is left alone.</summary>
        private void ShowServer(string g)
        {
            if (string.IsNullOrEmpty(g) || !g.All(char.IsDigit) || (DocumentPath() ?? "").StartsWith("/channels/" + g + "/")) return;
            if (OpenGuild(g, untilRows: false)) WaitFor(() => LinkHrefs().Any(x => PathOf(x).StartsWith("/channels/" + g + "/")), 2000);
            Mark("server");
        }
        /// <param name="untilRows">false: done once the server is selected (an open in it waits for its link instead of the server's last channel's rows: ~0.35 s)</param>
        public bool OpenGuild(string idOrName, bool untilRows = true)
        {
            if (!Ready()) return false;
            // already there: a press on the open server changes nothing, and the wait below for other rows then ran its whole cap (1.5 s in every
            // ch.open of an unrendered channel in the open server)
            if (idOrName.All(char.IsDigit) && (DocumentPath() ?? "").StartsWith("/channels/" + idOrName + "/")) { Mark("open already"); return true; }
            var key = idOrName.StartsWith("name:") ? idOrName.Substring(5) : idOrName;
            lock (_guildNames) if (_guildNames.TryGetValue(key, out var known)) key = known;   // a server id learned earlier (this run or discord_cache.db)
            AutomationElement Find()
            {
                var rows = GuildRows();
                return (rows.FirstOrDefault(r => NameOf(r) == key) ?? rows.FirstOrDefault(r => IdFromUrl(ImageUrlOf(r.El), "icons") == key))?.El;
            }
            var what = "desktop guild " + key;
            var it = Find();
            if (it == null && idOrName.All(char.IsDigit) && OpenFolderOf(idOrName, Find)) it = Find();   // inside a closed folder: not rendered
            if (it != null && it.ControlType == ControlType.TreeItem && IsFolder(it)) { Log?.Invoke(what + ": a folder — expand it in Discord (pressing it would take focus)"); return false; }
            var h = MainHwnd();
            if (it == null || h == IntPtr.Zero || DiscordInFront(h)) return Press(it, what);
            // in the ghost: stay shown until Discord shows the server's channel. Hidden again sooner, the occluded tree keeps the old channel's rows
            // and the tail poll cannot follow (stale messages after a switch). A server whose last channel has no rows (forum) waits the cap.
            var before = RowsChannel();
            var gid = idOrName.All(char.IsDigit) ? idOrName : null;
            bool There() => (DocumentPath() ?? "").StartsWith("/channels/" + gid + "/");
            return WithShown(what, false, (hw, ghost) =>
            {
                var el = Find(); if (el == null) { Log?.Invoke(what + ": not found"); return false; }
                Mark("find");
                if (!PostClick(hw, el, what)) return false;
                Mark("click");
                // app 1.0.9266 offers no selection state: done = the page path. A press right after the column scrolled the server in is lost
                // (live: 4 of 17 servers with a short window; Discord stayed where it was) → pressed once more, then it must be there
                if (gid != null && !WaitFor(There, 1000))
                {
                    Log?.Invoke(what + ": not there after the click — pressed again");
                    if ((el = Find()) == null || !PostClick(hw, el, what) || !WaitFor(There, 1500)) { Log?.Invoke(what + ": not opened"); return false; }
                    Mark("again");
                }
                if (el.Patterns.SelectionItem.IsSupported && !WaitFor(() => IsSelected(el), 800)) { Log?.Invoke(what + ": clicked, not selected"); return false; }
                Mark("selected");
                if (untilRows) { WaitFor(() => RowsChannel() is string c && c != before, 1500); Mark("rows"); }
                return true;
            });
        }
        /// <summary>
        /// Expand / collapse a channel group (id "category:&lt;name&gt;"): a posted click on its header Button (the only sidebar row Button with
        /// ExpandCollapse), in the ghost unless Discord is visible — UIA's Expand/Collapse is an action and takes the foreground, so it is never
        /// called. Done = the Button's state flipped, read while still shown. The state before is read inside the showing (a hidden tree lags).
        /// </summary>
        /// <summary>A channel group's header Button (the only sidebar row Button with ExpandCollapse) by the name the channel list reads.</summary>
        private AutomationElement CategoryButton(string name)
        {
            var list = _win.FindFirstDescendant(_cf.ByAutomationId("channels"))?.FindFirstDescendant(_cf.ByControlType(ControlType.List));
            // the header's name as the channel list reads it (`Channels`): its Text, else the Button's label minus "(category)"
            string NameOf(AutomationElement x) { var t = N(x.FindFirstChild(_cf.ByControlType(ControlType.Text))); return t.Length > 0 ? t : RowTitle(N(x)); }
            return list?.FindAllChildren().Select(r => r.FindFirstChild(_cf.ByControlType(ControlType.Button)))
                       .FirstOrDefault(x => x != null && x.Patterns.ExpandCollapse.IsSupported && NameOf(x) == name);
        }

        public bool ToggleCategory(string id)
        {
            if (!Ready() || id == null || !id.StartsWith("category:")) return false;
            var name = id.Substring(9); var what = "desktop category " + name;
            AutomationElement Find() => CategoryButton(name);
            ExpandCollapseState? State(AutomationElement b) { try { return b?.Patterns.ExpandCollapse.Pattern.ExpandCollapseState.Value; } catch { return null; } }
            if (Find() == null) Reveal(Find, "desktop reveal " + what);   // the sidebar is virtualized: a header far down is not in the tree (web: RevealChannelRowAsync)
            ExpandCollapseState? was = null;
            return GhostClick(() => { var b = Find(); was = State(b); return was == null ? null : b; }, what, () => State(Find()) is ExpandCollapseState s && s != was, 1500);
        }
    }
}

using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;
using FlaUI.Core.AutomationElements;
using FlaUI.Core.Definitions;

namespace DiscordBridge
{
    /// <summary>The member list as far as Discord's panel shows it.</summary>
    public sealed partial class DesktopDiscord
    {
        /// <summary>
        /// Member list, as far as Discord's panel shows it: empty while the panel is closed (owner: the plugin follows Discord's member list toggle,
        /// it never opens the panel to read). Group headers (`membersGroup_` Texts named "&lt;group&gt;, &lt;count&gt; &lt;word&gt;") and member ListItems
        /// (`member_`, avatar Image "username, Status", first Text = display name), in order. Lists are virtualized: UIA sees rendered rows only.
        /// `more` scrolls the last rendered member into view (ScrollItemPattern = scrollIntoView, no focus) so the next rows render; the caller de-duplicates.
        /// </summary>
        public ListWindow<MemberInfo> Members(bool more = false)
        {
            if (!Ready()) return new ListWindow<MemberInfo>();
            try
            {
                var rows = MemberRows();
                if (more && rows.Count > 0 && ScrollTo(rows.Last(), "desktop members page"))
                {   // the next rows render (or the end arrives from Discord's server: the pager re-reads for that)
                    var lastRow = N(rows.Last());
                    WaitFor(() => (rows = MemberRows()).Count > 0 && N(rows.Last()) != lastRow, 1000);
                }
                return MembersEdged();
            }
            catch (Exception ex) { Log?.Invoke("desktop members: " + ex.Message); return new ListWindow<MemberInfo>(); }
        }
        /// <summary>One step up the panel (its first rendered member into view): the rendered window after it (the top rows at the top).</summary>
        public ListWindow<MemberInfo> MembersAbove()
        {
            if (!Ready()) return new ListWindow<MemberInfo>();
            try
            {
                var first = MemberRows().FirstOrDefault(); if (first == null) return new ListWindow<MemberInfo>();
                var name = N(first);
                if (ScrollTo(first, "desktop members up")) WaitFor(() => N(MemberRows().FirstOrDefault()) != name, 600);
                return MembersEdged();
            }
            catch (Exception ex) { Log?.Invoke("desktop members up: " + ex.Message); return new ListWindow<MemberInfo>(); }
        }
        /// <summary>`MemberWindow` with the panel scroller's edges (none found: neither, the rows only update).</summary>
        private ListWindow<MemberInfo> MembersEdged()
        {
            var rows = MemberWindow();
            return rows.Count == 0 ? new ListWindow<MemberInfo>() : Edged(rows, _memberScope);
        }
        /// <summary>
        /// The panel's rendered headers and members, in order (empty = the panel is closed); `poll` = the throttled search. The kept panel is read
        /// in one cached subtree call (`SnapOf`), parsed in memory: per-row live reads (avatar Image, name Text, image) cost ~100 ms a poll.
        /// </summary>
        public List<MemberInfo> MemberWindow(bool poll = false)
        {
            Node Snapped() => _memberScope == null ? null : Cached(() => SnapOf(_memberScope), null);
            var scope = Snapped();
            if (scope == null || !scope.Desc().Any(IsMemberEntry)) { if (MemberEntries(poll).Count == 0) return new List<MemberInfo>(); scope = Snapped(); }
            return ParseMembers(scope);
        }
        private static bool IsMemberEntry(Node n) => (n.Type == ControlType.ListItem || n.Type == ControlType.Group) && n.Has("member_") || n.Type == ControlType.Text && n.Has("membersGroup_");
        /// <summary>
        /// `MemberEntries`' window search in a recorded tree: entries in the raw view (the class-cached search), the panel = the nearest
        /// control-view ancestor of the first holding every entry, below the window; null when none.
        /// </summary>
        private static Node LocateMembers(Node root)
        {
            if (root == null) return null;
            var all = RawAll(root).Count(IsMemberEntry); if (all == 0) return null;
            foreach (var p in Ancestors(root, RawFirst(root, IsMemberEntry)).Where(a => a.Control))
            {
                if (p.Type == ControlType.Window) break;
                if (RawAll(p).Count(IsMemberEntry) == all) return p;
            }
            return null;
        }
        /// <summary>The member panel's headers and members in order (control view; null panel: none).</summary>
        internal List<MemberInfo> ParseMembers(Node scope)
        {
            var out_ = new List<MemberInfo>(); string cat = null;
            foreach (var n in scope?.Desc().Where(IsMemberEntry) ?? Enumerable.Empty<Node>())
            {
                if (n.Type == ControlType.Text) { var g = MemberGroupOf(n.Name); if (g != null) { cat = g.Name; out_.Add(g); } continue; }
                var imgName = n.First(x => x.Type == ControlType.Image)?.Name ?? "";
                var line = MemberLineOf(n);
                var display = n.First(x => x.Type == ControlType.Text && !line.skip.Contains(x))?.Name; if (string.IsNullOrEmpty(display)) display = n.Name;
                var user = HandleOfLabel(imgName);
                out_.Add(new MemberInfo { Id = user != null ? "user:" + user : "name:" + display,   // user: = the unique username (exact cache lookup)
                                            Name = display, Label = n.Name, AvatarUrl = ImageUrlOf(n), Status = n.Has("offline_") ? "offline" : StatusWord(imgName), CategoryName = cat,   // `offline_` on the row; the other statuses only as the avatar's word
                                            Activity = line.activity, ActivityLabel = line.label, CustomStatus = line.custom });
            }
            return out_;
        }
        /// <summary>Discord's member list toggle (header button by order, `HeaderMemberList`; the pack word behind it), pressed only when the panel is not already in the asked state.</summary>
        public bool ShowMembers(bool show)
        {
            if (!Ready()) return false;
            if (MemberEntries().Count > 0 == show) return true;
            var toggle = HeaderMemberList(show); if (toggle == null) { Log?.Invoke("desktop members: memberList button not found"); return false; }
            return Press(toggle, "desktop members " + (show ? "show" : "hide"), () => MemberEntries().Count > 0 == show);
        }
        /// <summary>
        /// The lines under a member's name. UIA flattens the row (app 1.0.9266: no `subText_`/`name_` wrappers, the name's Texts, the server tag's Text,
        /// then): an activity Group `textWithIconContainer_` (Name = Discord's phrase, the name shown in a `truncated_` Text — absent at times, then the
        /// `hiddenVisually_` tooltip copy after it holds the name) and/or `customStatusContent_` (Texts + emoji Images). Emoji Images carry only their alt
        /// ":name:": a standard one becomes its character, a server one stays ":name:" (its id is IA2-only). `skip` = every node of those lines.
        /// TODO: an emoji-only custom status (web: `truncated_` > img, no `customStatusContent_`) — desktop shape unseen.
        /// </summary>
        internal static (string activity, string label, string custom, HashSet<Node> skip) MemberLineOf(Node row)
        {
            var all = RawAll(row).ToList(); var skip = new HashSet<Node>();
            void Skip(Node n) { if (n == null) return; skip.Add(n); foreach (var d in RawAll(n)) skip.Add(d); }
            var ic = all.FirstOrDefault(x => x.Has("textWithIconContainer_")); var cs = all.FirstOrDefault(x => x.Has("customStatusContent_"));
            var tip = ic == null ? null : all.Skip(all.IndexOf(ic) + 1).FirstOrDefault(x => x.Has("hiddenVisually_"));
            Skip(ic); Skip(cs); foreach (var h in all.Where(x => x.Has("hiddenVisually_"))) Skip(h);
            var activity = ic == null ? "" : LineText(ic); if (activity.Length == 0 && tip != null) activity = LineText(tip, hidden: true);
            var custom = cs == null ? "" : LineText(cs);
            return (activity.Length > 0 ? activity : null, activity.Length > 0 && ic.Name.Length > 0 ? ic.Name : null, custom.Length > 0 ? custom : null, skip);
        }
        private static string LineText(Node root, bool hidden = false)
        {
            var sb = new System.Text.StringBuilder();
            void Walk(Node n)
            {
                foreach (var k in n.Raw)
                {
                    if (!hidden && k.Has("hiddenVisually_")) continue;
                    if (k.Type == ControlType.Image) { var e = EmojiCatalog.ByName(k.Name); sb.Append(e?.Char ?? k.Name); continue; }
                    if (k.Type == ControlType.Text && !k.Raw.Any(x => x.Type == ControlType.Text)) { sb.Append(k.Name); continue; }
                    Walk(k);
                }
            }
            Walk(root);
            var s = Regex.Replace(sb.ToString(), @"\s+", " ").Trim();
            return s.Length > 160 ? s.Substring(0, 160) : s;
        }
        private static readonly char[] StatusSeparators = { ',', '、', '，', '،' };
        /// <summary>
        /// A group header's label "&lt;group&gt;, &lt;count&gt; &lt;word&gt;" (Discord's hidden sentence; the word is localized, never read): the group = the text before
        /// the last number, the count = that number (grouping marks dropped: "1,234"). The group name keeps its own digits ("Level 5").
        /// </summary>
        internal static MemberInfo MemberGroupOf(string label)
        {
            var m = Regex.Match(label ?? "", @"^(.*?)[\s\p{P}\p{S}]*(\d(?:[\d.,'\u2019\u00A0\u202F]*\d)?)\D*$");
            var name = m.Success ? m.Groups[1].Value.Trim() : ""; if (name.Length == 0) return null;
            var digits = new string(m.Groups[2].Value.Where(char.IsDigit).ToArray());
            return new MemberInfo { Id = "category:" + name, Name = name, Label = label, Kind = "category", Count = int.TryParse(digits, out var n) ? n : 0, Status = "unknown" };
        }
        /// <summary>The username in an avatar label "&lt;username&gt;[, &lt;Status&gt;]" (usernames: 2–32 of a–z 0–9 _ . — never a separator), else null.</summary>
        internal static string HandleOfLabel(string label)
        {
            if (string.IsNullOrEmpty(label)) return null;
            var cut = label.IndexOfAny(StatusSeparators); var u = (cut >= 0 ? label.Substring(0, cut) : label).Trim();
            return Regex.IsMatch(u, @"^[a-z0-9_.]{2,32}$") ? u : null;
        }
        /// <summary>
        /// Member rows = ListItems carrying an avatar Image named "handle, Status", outside the sidebar (server: Group id=channels; Home: the
        /// list whose rows link to /channels/…) and outside message rows (embeds nest list items). On servers they sit in a List; in a group DM
        /// the panel is plain Groups around the rows — so rows, not a list, are what to look for.
        /// </summary>
        private List<AutomationElement> MemberRows() => MemberEntries().Where(x => !x.header).Select(x => x.e).ToList();
        /// <summary>
        /// Member rows and the group headers between them (`membersGroup_` Texts), in the panel's order. The window-wide search costs 120–260 ms
        /// (every message Text is a candidate), so the panel element it finds is kept and searched alone until it holds nothing (closed or
        /// re-rendered). `throttled` (the poll): with no panel found, the window-wide search runs at most every MemberSearchSeconds.
        /// </summary>
        private List<(AutomationElement e, bool header)> MemberEntries(bool throttled = false)
        {
            if (_memberScope != null) { var hit = EntriesIn(_memberScope); if (hit.Count > 0) return hit; _memberScope = null; }
            if (throttled && DateTime.UtcNow - _memberMiss < TimeSpan.FromSeconds(MemberSearchSeconds)) return new List<(AutomationElement, bool)>();
            var all = EntriesIn(_win);
            if (all.Count == 0) { _memberMiss = DateTime.UtcNow; return all; }
            try
            {   // the panel = the nearest ancestor holding every entry (a List on servers, Groups in group DMs)
                var walker = _uia.TreeWalkerFactory.GetControlViewWalker();
                for (var p = walker.GetParent(all[0].e); p != null && p.ControlType != ControlType.Window; p = walker.GetParent(p))
                    if (EntriesIn(p).Count == all.Count) { _memberScope = p; break; }
            }
            catch { _memberScope = null; }
            return all;
        }
        private AutomationElement _memberScope; private DateTime _memberMiss;
        /// <summary>How long a poll trusts "no member panel" before searching the window again (opening the panel in Discord shows up within it).</summary>
        private const int MemberSearchSeconds = 3;
        private List<(AutomationElement e, bool header)> EntriesIn(AutomationElement root)
        {
            // Member rows (server thread and group DM alike): ListItems carrying Discord's `member_<hash>` class, inside the
            // `members_<hash>` panel (a List in between on servers, none in group DMs). Chromium exposes CSS classes as ClassName; the module name is
            // stable, the hash is not matched. Replaces "containers holding a 'username, Status' row", which read nothing once only the offline
            // end of the list was rendered and could not tell the group's panel from same-named DM rows in the sidebar.
            var out_ = new List<(AutomationElement, bool)>();
            try
            {
                // group DM rows are Groups, not ListItems (app 1.0.9266: only the "Members—4" header was found)
                using (MemberRequest().Activate())   // classes read inside the activation: a class-cached element read after it goes live (Desktop (UIA) → Camera)
                    foreach (var e in root.FindAllDescendants(_cf.ByControlType(ControlType.ListItem).Or(_cf.ByControlType(ControlType.Text)).Or(_cf.ByControlType(ControlType.Group))))
                    {
                        var type = Cached(() => e.Properties.ControlType.ValueOrDefault, ControlType.Unknown);
                        if ((type == ControlType.ListItem || type == ControlType.Group) && HasClass(e, "member_")) out_.Add((e, false));
                        else if (type == ControlType.Text && HasClass(e, "membersGroup_")) out_.Add((e, true));
                    }
            }
            catch (Exception) when (root != _win) { }   // a kept panel that went away
            return out_;
        }
    }
}

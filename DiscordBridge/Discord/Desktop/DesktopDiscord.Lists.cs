using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;
using FlaUI.Core.Definitions;

namespace DiscordBridge
{
    /// <summary>Sidebar lists (DMs, channels, voice rows) and friends read from the rendered tree.</summary>
    public sealed partial class DesktopDiscord
    {
        // Accessible labels are token lists: channel "[unread, ]name (kind)[, N mentions]", guild "[Unread messages, ]name[, N mentions]".
        // The channel name is the token carrying the "(kind)" suffix; the guild name is the first token that is neither the unread term nor
        // a count. Mentions come only from the other tokens — digits inside a name ("Fluent11") are not mentions.
        private static string[] Tokens(string label) => (label ?? "").Split(new[] { ", " }, StringSplitOptions.None);
        /// <summary>A sidebar row's name from its token list ("[unread, ]name (kind)[, N mentions]").</summary>
        internal static string RowTitle(string label) => Title(NameToken(Tokens(label)));
        private static string NameToken(string[] toks) => toks.FirstOrDefault(t => t.EndsWith(")") && t.Contains(" (")) ?? toks.LastOrDefault() ?? "";
        private static int MentionsOf(string[] toks, string nameTok) => toks.Where(t => !ReferenceEquals(t, nameTok) && t != nameTok).Sum(t => Num(t));
        private static bool UnreadOf(string[] toks, string nameTok) => Array.IndexOf(toks, nameTok) > 0 || MentionsOf(toks, nameTok) > 0;

        /// <summary>Home's DM rows from one cached read of their list: id from the link's href, name/unread from its label token list, mentions,
        /// status and avatar from the row (the link's raw parent). Empty outside Home (DM links render there only).</summary>
        public List<DmInfo> Dms() => DmsWindow();
        /// <summary>`Dms()` with the list's edges: one lookup of the List. An empty list counts only once its header rendered (a booting Home
        /// shows neither rows nor header: unknown).</summary>
        public ListWindow<DmInfo> DmsWindow()
        {
            if (!Ready()) return new ListWindow<DmInfo>();
            var el = DmList();
            var list = SnapOf(el);
            var rows = ParseDms(list);
            if (list == null || rows.Count == 0 && !list.Desc().Any(n => n.Has("privateChannelsHeaderContainer_"))) return new ListWindow<DmInfo>(rows);
            return Edged(rows, el);
        }
        /// <summary>`Dms()` over Home's DM List node (null: none).</summary>
        internal List<DmInfo> ParseDms(Node list)
        {
            var out_ = new List<DmInfo>(); var seen = new HashSet<string>();
            if (list == null) return out_;
            // each DM row's ListItem (`dm__`): its name is the row's visible text ("Ann, Ben" + "3 Members"), without the label's unread prefix
            var itemOf = new Dictionary<Node, Node>();
            foreach (var it in list.Desc().Where(n => n.Type == ControlType.ListItem && n.Has("dm__")))
                foreach (var d in it.Desc().Where(d => d.Type == ControlType.Hyperlink)) itemOf[d] = it;
            foreach (var (l, row) in RawPairs(list))
            {
                if (!l.Control || l.Type != ControlType.Hyperlink) continue;
                var path = PathOf(l.Value); if (!path.StartsWith("/channels/@me/")) continue;
                var id = path.Split('/')[3]; if (!Regex.IsMatch(id, @"^\d+$") || !seen.Add(id)) continue;
                // label = token list like channels: "[unread, ]<name> (kind)[, Ongoing Call][, Online]" or, for a group, "[unread, ]Ann, Ben
                // (group message), 3 Members": a group's name holds ", " itself → the tokens up to the "(kind)" one, minus leading tokens until
                // the rest starts the row's own text (the unread prefix is not in it). Language-free.
                var name = l.Name; var toks = Tokens(name);
                var ni = Array.FindIndex(toks, t => t.EndsWith(")") && t.Contains(" ("));
                var rowText = itemOf.TryGetValue(l, out var item) ? item.Name ?? "" : "";
                string dmName = null; var dropped = 0;
                if (ni >= 0)
                    for (var k = 0; k <= ni && dmName == null; k++)
                    {
                        var cand = string.Join(", ", toks.Skip(k).Take(ni - k).Concat(new[] { Title(toks[ni]) }));
                        if (rowText.Length == 0 ? k == ni : rowText.StartsWith(cand)) { dmName = cand; dropped = k; }   // no row text: the "(kind)" token alone, as before
                    }
                dmName = dmName ?? (ni >= 0 ? Title(toks[ni]) : GuildNameOf(name).Trim());
                // a 1:1 row's link holds the person's avatar Image ("<username>, <Status>"); a group's holds none
                var avatar = l.First(d => d.Type == ControlType.Image); var group = avatar == null;
                var members = group && rowText.StartsWith(dmName) ? Num(rowText.Substring(dmName.Length)) : 0;   // "3 Members" after the name
                var text = TextOf(row); var mentions = group ? 0 : Num(text);
                out_.Add(new DmInfo { Id = id, Name = dmName, Label = name, AvatarUrl = ImageUrlOf(row), Mentions = mentions, Unread = mentions > 0 || dropped > 0,
                                      Status = group ? null : StatusWord(name + " " + text), IsGroup = group, MemberCount = members, Username = group ? null : HandleOfLabel(avatar.Name) });
            }
            return out_;
        }

        /// <summary>
        /// Channels of the open server from one cached read of the sidebar (a per-row element walk was one round trip per property). Text
        /// channels are links (href → ids); voice channels are `link_` rows without an href. No word decides a row's shape.
        /// </summary>
        public List<ChannelInfo> Channels()
        {
            if (!Ready()) return new List<ChannelInfo>();
            var root = _win.FindFirstDescendant(_cf.ByAutomationId("channels"));
            var out_ = ParseChannels(SnapOf(root), out var guild);
            // a mention badge shows only as the room it takes (ChannelMention): read again with rects only while some row is unread
            if (out_.Any(c => c.Unread && c.Mentions == 0)) out_ = ParseChannels(SnapWithRects(root), out guild);
            RememberOpenGuild(guild);
            VoiceIds(out_, guild);
            return out_;
        }
        /// <summary>
        /// A channel row's mention badge (app 1.0.9267): the label carries no count and the badge is aria-hidden (neither UIA nor IA2 lists it;
        /// the web has `children_` > `channelInfo_` > `mentionsBadge_` > `numberBadge_`). It only takes room: the link's `children__` box is
        /// 0×0 for a plain unread and 47×27 with the badge, beside Invite/Edit's button groups while hovered or selected → room left over
        /// past the buttons = a badge. No count: 1 (a new mention while one shows raises nothing; the server column's badge counts them).
        /// Needs rects (`SnapWithRects`); without them nothing is found.
        /// </summary>
        private static bool ChannelMention(Node link)
        {
            var box = RawAll(link).FirstOrDefault(n => n.Has("children__"));
            if (box == null || box.Rect.Width <= 0) return false;
            var buttons = box.Raw.Where(g => g.Type == ControlType.Button || RawAll(g).Any(n => n.Type == ControlType.Button)).Sum(g => Math.Max(g.Rect.Width, 27));
            return box.Rect.Width - buttons > 8;
        }
        /// <summary>A voice row's people (`vb` = the row's own `link_` control). Speaking: the person's name Text carries `usernameSpeaking_`
        /// (voiceUser module, live on both tiers; the avatar's ring is an inline style UIA cannot show).</summary>
        private List<VoiceUser> Occupants(Node row, Node vb)
        {
            var inside = new HashSet<Node>(vb.Desc());
            var rawParent = RawPairs(row).ToDictionary(p => p.node, p => p.parent);
            Node Person(Node b) { for (var n = b; rawParent.TryGetValue(n, out var up); n = up) if (up.Has("voiceUser_")) return up; return null; }
            // a Button that is itself `voiceUser_` is a prompt row ("Invite to Voice. Press to dismiss", a timer Image), not a person
            return row.Desc().Where(b => b.Type == ControlType.Button && !ReferenceEquals(b, vb) && b.Name.Length > 0 && !inside.Contains(b) && !b.Has("voiceUser_"))
                .Select(b =>
                {
                    var g = Person(b); if (g == null) return TileUser(b.Name);   // no person group: the label's words
                    var slots = g.Raw.Count(n => n.Has("hiddenVisually_"));
                    var u = new VoiceUser { Name = OccupantName(g, b.Name) ?? TileUser(b.Name).Name, Label = b.Name, Muted = slots >= 1, Deafened = slots >= 2, StateSlots = slots };
                    u.Speaking = RawAll(g).Any(n => n.Has("usernameSpeaking_"));
                    u.Streaming = g.Raw.Any(IsLiveBadge);   // LIVE: a direct `badge_ notification_` Group (Text "LIVE") after the name, as on the web
                    return u;
                }).ToList();
        }
        /// <summary>`Channels()` over the `#channels` node (null: none); `guild` = the server id from the rows' links.</summary>
        internal List<ChannelInfo> ParseChannels(Node channels, out string guild)
        {
            var out_ = new List<ChannelInfo>(); var seen = new HashSet<string>(); guild = null;
            // Sidebar = Group id="channels" > List > ListItem rows, in order: a channel row holds a Hyperlink (href = the id); a followed-thread
            // block is a row without a link holding a Group of ListItems whose only named element is a Button "<title> (thread)" — no href,
            // so threads get "label:<title>" ids and belong to the channel row just before them.
            var sidebar = channels?.First(x => x.Type == ControlType.List);
            string parent = null, cat = null, catName = null;
            bool MutedRow(Node row) => RawAll(row).Any(n => n.Has("modeMuted_"));   // muted in Discord, same class as the web
            foreach (var row in sidebar?.Kids ?? new List<Node>())
            {
                // Category (channel group) header: ListItem "<name>" > Button "<name> (category)" supporting ExpandCollapse > Text "<name>".
                // Structural: no other sidebar row's own Button has the pattern. Collapsed groups render no channel rows.
                var cb = row.Kids.FirstOrDefault(x => x.Type == ControlType.Button);
                if (cb?.Expand != null)
                {
                    var cn = cb.Kids.FirstOrDefault(x => x.Type == ControlType.Text)?.Name ?? ""; if (cn.Length == 0) cn = RowTitle(cb.Name);
                    if (cn.Length == 0 || !seen.Add("category:" + cn)) continue;
                    cat = "category:" + cn; catName = cn; parent = null;
                    out_.Add(new ChannelInfo { Id = cat, GuildId = guild ?? "", Name = cn, Label = cb.Name, Kind = "category", Collapsed = cb.Expand == ExpandCollapseState.Collapsed, Muted = MutedRow(row) });
                    continue;
                }
                var l = row.First(x => x.Type == ControlType.Hyperlink);
                var m = l == null ? Match.Empty : Regex.Match(PathOf(l.Value), @"^/channels/(\d+)/(\d+)$");
                if (m.Success)
                {
                    guild = m.Groups[1].Value; var id = m.Groups[2].Value; if (!seen.Add(id)) continue;
                    var toks = Tokens(l.Name); var nt = NameToken(toks); parent = id;
                    var unread = RawAll(row).Any(n => n.Has("unread_")) || UnreadOf(toks, nt);
                    var mentions = MentionsOf(toks, nt); if (mentions == 0 && unread && ChannelMention(l)) mentions = 1;
                    out_.Add(new ChannelInfo { Id = id, GuildId = guild, Name = Title(nt), Label = l.Name, Kind = KindOf(nt, true), IsVoice = false, Mentions = mentions, Unread = unread, CategoryId = cat, CategoryName = catName, Muted = MutedRow(row) });
                    continue;
                }
                // Voice/stage room = the row's channel link without an href: a Button of class `link_` under the `wrapper_` Group, or (app
                // 1.0.9266, the room we are in, viewed or not) a Hyperlink `link_` with an empty href. Same shape as the web's `a[role=button]`
                // without href; no word (a French user's voice rows vanished while the label suffix was matched). Threads carry `link_` too but
                // sit in inner ListItems (`typeThread_`); Events / Server Guide rows hold a `focusTarget_` Button and a raw `link_
                // basicChannelRowLink_` Group, never a `link_` Button; Browse Channels links to a non-numeric path. Occupants (Hollow Knight
                // server, 4 people): ListItem > Group > Group per person > Button "<name>[, Muted]" + Text name + Text "Server Tag: X" + Text
                // state + Text "LIVE"; no avatar Image. The channel Button's own label also lists the names; never read its children.
                // State by structure (live, app 1.0.9267): the person group's direct `hiddenVisually_` children, one per state icon in order —
                // none; muted 1 ("Muted"); deafened 2 ("Muted", "Deafened"); muted by you 1 ("Muted by you", in the mic slot); deafened and
                // muted by you 2 ("Muted by you", "Deafened"). The icons themselves are aria-hidden (neither UIA nor IA2 shows them).
                var vb = row.First(x => (x.Type == ControlType.Button || x.Type == ControlType.Hyperlink) && x.Has("link_"));
                if (vb != null && string.IsNullOrEmpty(vb.Value) && !row.Desc().Any(x => x.Type == ControlType.ListItem))
                {
                    var ch = RowTitle(vb.Name); if (string.IsNullOrEmpty(ch) || !seen.Add("label:" + ch)) continue;
                    var users = Occupants(row, vb);
                    out_.Add(new ChannelInfo { Id = "label:" + ch, GuildId = guild ?? "", Name = ch, Label = vb.Name, Kind = KindOf(vb.Name, false), IsVoice = true, Users = users, CategoryId = cat, CategoryName = catName, Muted = MutedRow(row) });
                    continue;
                }
                // Thread block = a link-less row holding inner ListItems (category rows and "Browse Channels" hold a Button but no ListItem).
                // Each inner ListItem's Button is the thread.
                foreach (var inner in row.Desc().Where(x => x.Type == ControlType.ListItem))
                {
                    var b = inner.First(x => x.Type == ControlType.Button); if (b == null) continue;
                    var tt = Tokens(b.Name); var tn = NameToken(tt); var title = Title(tn); if (string.IsNullOrEmpty(title) || !seen.Add("label:" + title)) continue;
                    out_.Add(new ChannelInfo { Id = "label:" + title, GuildId = guild ?? "", Name = title, Label = b.Name, Kind = "thread", ParentId = parent, Mentions = MentionsOf(tt, tn), Unread = UnreadOf(tt, tn), CategoryId = cat, CategoryName = catName });
                }
            }
            return out_;
        }

        /// <summary>Discord's LIVE badge on a streaming occupant (badge module; the profile card's Live is the same box).</summary>
        internal static bool IsLiveBadge(Node n) => n.Has("badge_") && n.Has("notification_");

        /// <summary>
        /// Voice rows carry no href. The voice panel's link names the channel we are in ("&lt;channel&gt; / &lt;server&gt;") with its href: its id goes
        /// to the one voice row of that name in the open server, and is kept for that name afterward (two voice rows sharing it: neither).
        /// </summary>
        private void VoiceIds(List<ChannelInfo> rows, string guild)
        {
            if (guild == null) return;
            var voice = rows.Where(c => c.IsVoice).ToList();
            foreach (var c in voice) if (c.GuildId == "") c.GuildId = guild;
            var path = ConnectedPath(out var label);
            var m = path == null ? Match.Empty : Regex.Match(path, @"^/channels/(\d+)/(\d+)$");
            if (m.Success && m.Groups[1].Value == guild)
            {   // the same server by id: the label's server part needs no reading
                var hit = voice.Where(c => label.StartsWith(c.Name + " / ")).ToList();
                if (hit.Count == 1) lock (_voiceIds) _voiceIds[guild + "/" + hit[0].Name] = m.Groups[2].Value;
            }
            KnownVoiceIds(rows, guild);
        }
        /// <summary>The voice ids learned so far (no read): `VoiceIds` without its live step, as a replay applies them.</summary>
        private void KnownVoiceIds(List<ChannelInfo> rows, string guild)
        {
            if (guild == null) return;
            var voice = rows.Where(c => c.IsVoice).ToList();
            foreach (var c in voice)
                if (c.Id.StartsWith("label:") && voice.Count(x => x.Name == c.Name) == 1)
                    lock (_voiceIds) if (_voiceIds.TryGetValue(guild + "/" + c.Name, out var id)) c.Id = id;
        }
        private readonly Dictionary<string, string> _voiceIds = new Dictionary<string, string>();   // "<server>/<voice channel name>" → id

        private Dictionary<string, List<string>> _statusWords = new Dictionary<string, List<string>>();
        private string StatusWord(string text)
        {
            foreach (var kv in _statusWords) if (kv.Value.Any(w => w.Length > 1 && text.IndexOf(w, StringComparison.OrdinalIgnoreCase) >= 0)) { WordFallback("status"); return kv.Key; }
            return "unknown";
        }

        /// <summary>"name (text channel)" / "title (thread)" / zh "名称（文字频道）" → the part before the trailing bracket group; titles may contain parentheses of their own.</summary>
        private static string Title(string label)
        {
            var n = (label ?? "").Trim();
            if (n.EndsWith("）")) { var w = n.LastIndexOf('（'); return w > 0 ? n.Substring(0, w).Trim() : n; }
            var i = n.LastIndexOf(" ("); return n.EndsWith(")") && i > 0 ? n.Substring(0, i).Trim() : n;
        }

        /// <summary>The kind word of a row's label (pack or English LEARN suffixes): refines text/forum/announcement and voice/stage; the row's shape is never decided here.</summary>
        private string KindOf(string label, bool hasHref)
        {
            foreach (var kv in _kinds) if (kv.Value.Any(s => s.Length > 0 && label.IndexOf(s, StringComparison.OrdinalIgnoreCase) >= 0)) { WordFallback("channel kind"); return kv.Key; }
            return hasHref ? "text" : "voice";
        }

        /// <summary>
        /// An occupant's name from its `username_` box (raw view) instead of the Button's label: after a per-person mute the label reads
        /// "&lt;name&gt;, Muted by you", a state no pack carries, and the whole label had become the name (no avatar matched it). An emoji splits the
        /// name's Texts ("[" "]" around "♥") → the label from its start to the end of the last Text; null when the label does not start with them.
        /// </summary>
        private static string OccupantName(Node person, string label)
        {
            var box = RawAll(person).FirstOrDefault(n => n.Has("username_") || n.Has("usernameSpeaking_")); if (box == null) return null;
            return NameFromTexts((box.Type == ControlType.Text ? new[] { box } : RawAll(box)).Where(n => n.Type == ControlType.Text && n.Name.Length > 0).Select(n => n.Name).ToList(), label);
        }
        /// <summary>The label from its start to the end of the last of the name's Texts (an emoji splits them); null when the label does not start with the first.</summary>
        private static string NameFromTexts(IList<string> texts, string label)
        {
            if (texts.Count == 0 || !label.StartsWith(texts[0], StringComparison.Ordinal)) return null;
            var end = texts.Count == 1 ? texts[0].Length : label.IndexOf(texts[texts.Count - 1], texts[0].Length, StringComparison.Ordinal);
            if (end < 0) return null;
            if (texts.Count > 1) end += texts[texts.Count - 1].Length;
            var name = label.Substring(0, end).Trim(); return name.Length > 0 ? name : null;
        }

        /// <summary>Occupants of voice channels in the open server: child rows under each voice row (names only).</summary>
        public Dictionary<string, List<string>> VoiceOccupants() => Channels().Where(c => c.IsVoice).ToDictionary(c => c.Name, c => c.Users.Select(u => u.Name).ToList());
    }
}

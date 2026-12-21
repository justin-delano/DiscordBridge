using System;
using System.Collections.Generic;
using System.Linq;

namespace DiscordBridge
{
    using User = ChromiumCache.User;

    /// <summary>The rows' completion (`Complete`, `Fill`).</summary>
    public sealed partial class DesktopBackend
    {
        // UIA carries names, message ids and channel ids but no user id and no image: IA2 gives a row's own images
        // (DesktopDiscord.Media.cs), Discord's own HTTP cache completes the rest by the deterministic rules in ChromiumCache.Discord.cs — exact or nothing.
        private static ChromiumCache C => ChromiumCache.Shared;
        private string _meHandle;
        private string MeHandle() => _meHandle ?? (_meHandle = _d.Account()?.Item2);
        private string _meName;
        /// <summary>The user panel's display name (MyName; names our own row among a voice channel's occupants).</summary>
        private string MeName() => _meName ?? (_meName = _d.Account()?.Item1);

        /// <summary>Live rows carry Discord's header flag: runs. Extra rules: the member list, then the name across the open server.</summary>
        private List<MessageInfo> Complete(List<MessageInfo> rows, Timer t = null, bool reads = true)
        {
            if (rows == null) return null;
            t = t ?? new Timer();
            if (reads)
            {   // `reads` false: no IA2 / TextPattern reads (an open paints first; the poll after it reads them)
                t.Step("media", () => _d.Media(rows, DiscordBridgePlugin.Consts.MediaBudgetMs, id => C.Store?.Message(id)));   // exact images first (stored or IA2); the cache rules fill what is left
                // a hidden spoiler's text and a timestamp's epoch from the message's raw Markdown (Discord's HTTP cache), else the store's read of it
                t.Step("content", () => { foreach (var m in rows) if (m.Formats != null && m.Formats.Any(s => s.Length == 0 || s.Kind == "time" && s.Epoch == null))
                    { var raw = ChromiumCache.Shared?.ContentOf(m.Id); if (raw != null) Markdown.FromContent(m, raw); else Markdown.SpoilersFrom(m, C.Store?.Message(m.Id)); } });
                t.Step("colors", () => _d.AuthorColors(rows));
            }
            foreach (var m in rows) if (m.ReplyId != null) C.Quoted(m.ReplyId, m.ReplyAvatarUrl);   // reply previews name their quoted message's author
            C.Refresh();
            t.Step("rules", () => C.CompleteRows(rows, true, (ch, name) => FromMemberList(ch, name) ?? C.UserInServer(ch, name, C.ServerOf(ch) == null ? OpenServer(ch) : null)));
            return rows;
        }
        /// <summary>
        /// Rules 4–5 without UIA (the VM's re-completion of shown and stored rows): the channel's member-list pairs, the server's, then the name across
        /// `guild` (the conversation's server when the channel is not linked yet).
        /// </summary>
        public User Identify(string channel, string name, string guild) =>
            FromMemberList(channel, name) ?? C.UserInServer(channel, name, guild) ?? FromServerMembers(C.ServerOf(channel) ?? guild, name);
        /// <summary>
        /// The open server for rows of a channel no sidebar link names yet (a new thread). Read from the server column (~30–180 ms) only when a
        /// rule asks, once per channel: a channel stays in its server.
        /// </summary>
        private string OpenServer(string channel)
        {
            lock (_openServer) if (channel != null && _openServer.TryGetValue(channel, out var known)) return known;
            var id = _d.OpenGuildId();
            if (id != null && channel != null) lock (_openServer) _openServer[channel] = id;
            return id;
        }
        private readonly Dictionary<string, string> _openServer = new Dictionary<string, string>();
        /// <summary>Sidebar channel links carry their server's id: every channel read links channel → server for the server-scope rule.</summary>
        private List<ChannelInfo> Link(List<ChannelInfo> rows)
        {
            foreach (var c in rows) if (c.Id != null && c.Id.All(char.IsDigit) && c.GuildId != null && c.GuildId.All(char.IsDigit)) C.LinkChannel(c.Id, c.GuildId);
            C.FlushLinks();
            foreach (var c in rows.Where(c => c.IsVoice))   // occupants show their name in the server (rule 4, server scope) and the avatar they have there
                foreach (var u in c.Users.Where(u => string.IsNullOrEmpty(u.AvatarUrl)))
                {
                    var who = C.UserInServer(c.Id, u.Name, c.GuildId) ?? FromServerMembers(c.GuildId, u.Name); if (who == null) continue;
                    u.UserId = who.Id; u.AvatarUrl = C.AvatarIn(who.Id, c.GuildId);   // a default avatar's address names nobody: the id is set itself
                }
            // one state slot is the mic slot: "muted by you" when you muted this person (Discord's own store), else muted
            var mutes = VoiceStore.Shared.Current?.LocalMutes;
            if (mutes != null)
                foreach (var u in rows.Where(c => c.IsVoice).SelectMany(c => c.Users))
                    if (u.StateSlots == 1 && u.UserId != null && mutes.Contains(u.UserId)) u.Muted = false;
            Soon("voice", rows.Any(c => c.IsVoice && c.Users.Any(u => string.IsNullOrEmpty(u.AvatarUrl))));
            foreach (var c in rows.Where(c => c.Id != null && c.Id.StartsWith("label:") && !c.IsVoice))
            {   // a sidebar thread has no href: its title under its parent → the one stored thread with that name (threads/search), else it stays `label:`
                var id = C.Store?.ThreadId(c.ParentId, c.Id.Substring(6)); if (id == null) continue;
                lock (_labels) _labels[id] = c.Id; c.Id = id;
            }
            return rows;
        }
        private List<PostInfo> Resolve(List<PostInfo> rows)
        {
            foreach (var p in rows.Where(p => p.Id != null && p.Id.StartsWith("label:")))
            { var id = p.StarterId ?? C.Store?.ThreadId(p.ChannelId, p.Id.Substring(6)); if (id == null) continue; lock (_labels) _labels[id] = p.Id; p.Id = id; }
            return rows;
        }
        /// <summary>Thread id → the `label:` the desktop opens it by (threads carry no href in UIA).</summary>
        private readonly Dictionary<string, string> _labels = new Dictionary<string, string>();
        private string Label(string id) { string l; lock (_labels) return id != null && _labels.TryGetValue(id, out l) ? l : null; }
        /// <summary>A 1:1 DM's avatar = its row's username (rule 3), else the one other user in its responses; a group without an icon stacks two of its other users.</summary>
        private List<DmInfo> Complete(List<DmInfo> rows) { MeHandle(); return Fill(rows); }
        /// <summary>
        /// The cache rules alone (no UIA, any thread): the VM re-fills shown rows still without an avatar when a cache scan learned something
        /// (`ChromiumCache.Learned`), as it does for messages — lists are read on show, not every poll.
        /// </summary>
        public List<DmInfo> Fill(List<DmInfo> rows)
        {
            C.Refresh(); var me = _meHandle;
            foreach (var d in rows.Where(d => string.IsNullOrEmpty(d.AvatarUrl)))
            {
                if (!d.IsGroup && C.UserByUsername(d.Username) is ChromiumCache.User named) { d.AvatarUrl = C.AvatarUrl(named.Id) ?? ""; continue; }
                var others = C.Authors(d.Id).Where(u => me != null && u.Username != me).ToList();
                if (!d.IsGroup && others.Count == 1) d.AvatarUrl = C.AvatarUrl(others[0].Id) ?? "";
                else if (d.IsGroup && others.Count >= 2 && d.AvatarUrls.Count == 0) d.AvatarUrls = others.Take(2).Select(u => C.AvatarUrl(u.Id) ?? "").ToList();
            }
            // a 1:1 DM opened here before: the one author of its stored rows who is not me (the row's username is not stored with the list,
            // and the authors the open resolved need not be in Discord's responses)
            var myId = C.UserByUsername(me)?.Id; var blank = rows.Where(d => !d.IsGroup && string.IsNullOrEmpty(d.AvatarUrl) && d.Id != null).ToList();
            if (myId != null && blank.Count > 0 && C.Store != null)
            {
                var authors = C.Store.AuthorsIn(blank.Select(d => "@me/" + d.Id));
                foreach (var d in blank)
                    if (authors.TryGetValue("@me/" + d.Id, out var ids) && ids.Count(a => a != myId) == 1) d.AvatarUrl = C.AvatarUrl(ids.First(a => a != myId)) ?? "";
            }
            Soon("dms", rows.Any(d => string.IsNullOrEmpty(d.AvatarUrl) && d.AvatarUrls.Count == 0));
            return rows;
        }
        /// <summary>Call tiles are labeled with the username (rule 3).</summary>
        private static VoiceState Complete(VoiceState v)
        {
            if (v?.Participants != null) foreach (var u in v.Participants.Where(u => string.IsNullOrEmpty(u.AvatarUrl))) u.AvatarUrl = C.AvatarUrl(C.UserByUsername(DesktopDiscord.HandleOfLabel(u.Name))?.Id);
            if (v?.Participants?.Any(u => string.IsNullOrEmpty(u.AvatarUrl)) == true) C.RefreshSoon("call");
            return v;
        }
        /// <summary>Rule 3: rows whose id carries the unique username (`user:`).</summary>
        private static string ByUsername(string id) => id != null && id.StartsWith("user:") ? C.AvatarUrl(C.UserByUsername(id.Substring(5))?.Id) : null;
        /// <summary>A list left rows without an avatar: what fills them (profiles, member lists Discord fetched as they showed) is read in seconds.</summary>
        private static void Soon(string list, bool blank) { if (blank) C.RefreshSoon(list); }
        private static List<FriendInfo> Complete(List<FriendInfo> rows) => Fill(rows);
        public static List<FriendInfo> Fill(List<FriendInfo> rows)
        {
            C.Refresh(); foreach (var f in rows.Where(f => string.IsNullOrEmpty(f.AvatarUrl))) f.AvatarUrl = ByUsername(f.Id) ?? "";
            // a default avatar names no user: the cached relationships list has every friend by id (the web's row id), found by username
            foreach (var f in rows.Where(f => f.Id.StartsWith("user:"))) if (C?.UserByUsername(f.Id.Substring(5))?.Id is string id) f.Id = id;
            Soon("friends", rows.Any(f => f.AvatarUrl == "")); return rows;
        }
        private List<MemberInfo> Complete(List<MemberInfo> rows) { Fill(rows); Remember(_d.RowsChannel(), rows); return rows; }
        public static List<MemberInfo> Fill(List<MemberInfo> rows)
        {
            C.Refresh(); foreach (var m in rows.Where(m => string.IsNullOrEmpty(m.AvatarUrl))) m.AvatarUrl = ByUsername(m.Id) ?? "";
            Soon("members", rows.Any(m => m.AvatarUrl == ""));
            return rows;
        }
        /// <summary>
        /// Rule 5: a member row shows the name used in this server (nicknames included) and, in its avatar's label, the unique username
        /// ("Alex" → alrik_vom_berg, where two cached users are named Alex). Per channel, a display name exactly one row carries
        /// → that username → the cached user. Rows accumulate as the list pages; a name on two rows maps to nobody.
        /// </summary>
        private readonly Dictionary<string, Dictionary<string, string>> _memberNames = new Dictionary<string, Dictionary<string, string>>();
        private void Remember(string channel, List<MemberInfo> rows)
        {
            if (channel == null) return;
            Dictionary<string, string> map; lock (_memberNames) { if (!_memberNames.TryGetValue(channel, out map)) _memberNames[channel] = map = new Dictionary<string, string>(); }
            List<KeyValuePair<string, string>> learned;
            lock (map)
            {
                foreach (var m in rows.Where(m => m.Id != null && m.Id.StartsWith("user:") && !string.IsNullOrEmpty(m.Name)))
                { string had; var u = m.Id.Substring(5); map[m.Name] = map.TryGetValue(m.Name, out had) && had != u ? null : u; }
                learned = rows.Where(m => m.Name != null && map.ContainsKey(m.Name)).Select(m => new KeyValuePair<string, string>(m.Name, map[m.Name])).ToList();
            }
            try { C.Store?.PutMemberNames(channel, learned); } catch { }
        }
        /// <summary>Pairs stored by earlier runs, loaded on first use.</summary>
        private void SeedMemberNames()
        {
            if (_memberNamesSeeded || C.Store == null) return; _memberNamesSeeded = true;
            lock (_memberNames) foreach (var g in C.Store.MemberNames().GroupBy(r => r.Channel))
                    if (!_memberNames.ContainsKey(g.Key)) _memberNames[g.Key] = g.ToDictionary(r => r.Name, r => r.Username);
        }
        private bool _memberNamesSeeded;
        private User FromMemberList(string channel, string name)
        {
            Dictionary<string, string> map; string u; SeedMemberNames();
            lock (_memberNames) if (channel == null || name == null || !_memberNames.TryGetValue(channel, out map)) return null;
            lock (map) return map.TryGetValue(name, out u) && u != null ? C.UserByUsername(u) : null;
        }
        /// <summary>
        /// Rule 5, server scope: voice occupants show their name in the server; a nickname changed since the cache saw it matches no profile,
        /// but the member list of any of the server's channels pairs it with a username.
        /// </summary>
        private User FromServerMembers(string guild, string name)
        {
            SeedMemberNames(); var maps = new List<Dictionary<string, string>>();
            lock (_memberNames) foreach (var ch in C.ChannelsOf(guild)) if (_memberNames.TryGetValue(ch, out var map)) maps.Add(map);
            var u = OneUsername(maps, name); return u == null ? null : C.UserByUsername(u);
        }
        /// <summary>The one username `name` pairs with across the maps; none when no map holds it, a map marks it ambiguous (null) or two disagree.</summary>
        internal static string OneUsername(IEnumerable<Dictionary<string, string>> maps, string name)
        {
            if (string.IsNullOrEmpty(name)) return null;
            string one = null;
            foreach (var map in maps) lock (map)
            {
                if (!map.TryGetValue(name, out var u)) continue;
                if (u == null || one != null && one != u) return null;
                one = u;
            }
            return one;
        }
        /// <summary>Server ids from the pairs learned on either tier (a `name:` row becomes its id), icons from Discord's cache, else the web session's URL.</summary>
        private List<ServerInfo> Complete(List<ServerInfo> rows)
        {
            var stored = new Lazy<Dictionary<string, CacheStore.ServerRow>>(() => (C.Store?.Servers() ?? new List<CacheStore.ServerRow>()).ToDictionary(r => r.Id, r => r));   // only for a row the cache has no icon for
            foreach (var s in rows.Where(r => !r.IsFolder))
            {
                var id = s.Id != null && s.Id.StartsWith("name:") ? _d.GuildIdOf(s.Name) : s.Id; if (id == null) continue;
                s.Id = id; CacheStore.ServerRow r;
                if (string.IsNullOrEmpty(s.IconUrl)) s.IconUrl = C.IconUrl(id) ?? (stored.Value.TryGetValue(id, out r) ? r.Icon : null) ?? "";
            }
            return rows;
        }
    }
}

using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using Newtonsoft.Json.Linq;

namespace DiscordBridge
{
    /// <summary>
    /// What the caches tell about Discord (owner: stored responses may be read; the plugin keeps no image cache of its own).
    /// Images by URL path from either cache; avatar/icon images by user/guild id from the keys. Identity comes only from these response kinds,
    /// each read by its endpoint: channel message pages (`/channels/&lt;c&gt;/messages`), message searches, recent mentions, pins, reaction user
    /// lists (`…/messages/&lt;m&gt;/reactions/…`) and profiles (`/users/&lt;u&gt;/profile`). Desktop UIA carries no user id anywhere (2,388 elements scanned), so rows map by
    /// deterministic 1-to-1 rules only — never a guess (owner: "rather simpler deterministic 1-1 rules … than any guessing"):
    /// 1. message id → the cached message's author (exact);
    /// 2. a run under one Discord header has one author: an exact row resolves its run (DesktopBackend);
    /// 3. username (unique on Discord; desktop member/friend rows carry it) → user;
    /// 4. display name → user, only when exactly one user with that name appears in that channel's responses, else in its server's
    ///    (channel → server from sidebar links, thread searches, stream keys; server members from profiles' mutual_guilds, with nicknames);
    /// 5. display name → the username on the one member-list row showing that name in this channel (DesktopBackend) → rule 3.
    /// Anything else stays without an image.
    /// </summary>
    public sealed partial class ChromiumCache
    {
        public static ChromiumCache Shared { get; } = new ChromiumCache(DiscordDesktopDir);
        /// <summary>Our WebView2's cache joins Discord's (same format): one merged view for both tiers.</summary>
        public void AddDir(string dir) { lock (_lock) { if (!_dirList.Contains(dir)) { _dirList.Add(dir); _scanned = DateTime.MinValue; } } }

        public sealed class User { public string Id, Username, GlobalName, Avatar; public DateTime Seen; }
        private sealed class Msg { public string Id, Channel, Author, Content; public DateTime Seen; public List<AttachmentInfo> Attachments = new List<AttachmentInfo>(); public List<EmbedInfo> Embeds = new List<EmbedInfo>(); public List<ButtonInfo> Buttons = new List<ButtonInfo>(); public PollInfo Poll; public SystemInfo Sys; public ThreadInfo Thread; }
        /// <summary>A thread object (threads/search, a message's `thread`): stored as a channel row under its parent.</summary>
        private void AddThread(JToken t)
        {
            var g = (string)t["guild_id"]; LinkChannel((string)t["id"], g); LinkChannel((string)t["parent_id"], g);
            _pending.Channels.Add(new CacheStore.ChannelRow { Id = (string)t["id"], Guild = g, ParentId = (string)t["parent_id"], Name = (string)t["name"], Kind = "thread", Data = t.ToString(Newtonsoft.Json.Formatting.None) });
        }

        private Dictionary<string, Entry> _byPath = new Dictionary<string, Entry>();          // path without extension → largest body
        private Dictionary<string, Entry> _avatar = new Dictionary<string, Entry>(), _icon = new Dictionary<string, Entry>();   // id → newest
        private Dictionary<string, Entry> _guildAvatar = new Dictionary<string, Entry>();                 // server|user → newest server avatar image
        private readonly Dictionary<string, string> _guildAvatarHash = new Dictionary<string, string>();   // server|user → the profile's `guild_member.avatar`
        private readonly Dictionary<string, User> _users = new Dictionary<string, User>();
        private readonly Dictionary<string, string> _byUsername = new Dictionary<string, string>();
        private readonly Dictionary<string, Msg> _msgs = new Dictionary<string, Msg>();
        private readonly Dictionary<string, HashSet<string>> _inChannel = new Dictionary<string, HashSet<string>>();   // channel → user ids seen there
        private readonly Dictionary<string, string> _guildOf = new Dictionary<string, string>();                         // channel → server
        private readonly Dictionary<string, HashSet<string>> _inGuild = new Dictionary<string, HashSet<string>>();       // server → user ids (profiles)
        private readonly Dictionary<string, Dictionary<string, string>> _nicks = new Dictionary<string, Dictionary<string, string>>();   // server → user id → nickname
        private readonly HashSet<string> _parsed = new HashSet<string>();
        private Dictionary<string, List<KeyValuePair<ulong, string>>> _attachments = new Dictionary<string, List<KeyValuePair<ulong, string>>>();   // channel → (attachment id, URL), ascending
        private static readonly Regex AttachmentPath = new Regex(@"^/attachments/(\d+)/(\d+)/", RegexOptions.Compiled);
        private static readonly Regex Messages = new Regex(@"^/api/v\d+/channels/(\d+)/messages(/\d+)?/?$", RegexOptions.Compiled);
        private static readonly Regex Reactions = new Regex(@"^/api/v\d+/channels/(\d+)/messages/\d+/reactions/", RegexOptions.Compiled);
        private static readonly Regex Profile = new Regex(@"^/api/v\d+/users/\d+/profile", RegexOptions.Compiled);
        private static readonly Regex Threads = new Regex(@"^/api/v\d+/channels/\d+/threads/search", RegexOptions.Compiled);
        private static readonly Regex Search = new Regex(@"^/api/v\d+/(?:guilds|channels)/\d+/messages/search/?$", RegexOptions.Compiled);   // {messages:[[message]]}
        private static readonly Regex Mentions = new Regex(@"^/api/v\d+/users/@me/mentions/?$", RegexOptions.Compiled);                     // [message], each with channel_id
        private static readonly Regex Pins = new Regex(@"^/api/v\d+/channels/(\d+)/(?:messages/)?pins/?$", RegexOptions.Compiled);   // old: array of messages; new: {items:[{message}]}
        private static readonly Regex Relationships = new Regex(@"^/api/v\d+/users/@me/relationships/?$", RegexOptions.Compiled);   // [{id, type, user}]: friends, requests, blocked
        /// <summary>The endpoints whose responses name users or messages; everything else at discord.com is skipped unparsed (`users/@me` too: it holds the account's email and phone).</summary>
        private static readonly Regex[] Identity = { Messages, Reactions, Profile, Threads, Search, Mentions, Pins, Relationships };
        private static readonly Regex CustomEmoji = new Regex(@"<(a?):(\w+):(\d+)>", RegexOptions.Compiled);
        private static readonly Regex Stream = new Regex(@"/streams/guild(?:%3A|:)(\d+)(?:%3A|:)(\d+)(?:%3A|:)(\d+)", RegexOptions.Compiled);   // key only: server, channel, user
        private static readonly Regex IdPath = new Regex(@"^/(avatars|icons)/(\d+)/", RegexOptions.Compiled);
        private static readonly Regex GuildAvatarPath = new Regex(@"^/guilds/(\d+)/users/(\d+)/avatars/", RegexOptions.Compiled);

        /// <summary>Rescan when older than 30 s, off the caller's thread: the desktop poll waited for it (3.2 s for the first scan, ~0.5 s for later
        /// ones) and the UI never needs it at once — rows without an avatar or image are completed again on a later poll.</summary>
        public void Refresh() => RefreshInBackground();
        /// <summary>Rescan now if stale, on the caller's thread (tests).</summary>
        public void RefreshNow() => Entries(TimeSpan.FromSeconds(30));
        public void RefreshInBackground() => ScanInBackground(TimeSpan.FromSeconds(30));
        private void ScanInBackground(TimeSpan maxAge)
        {
            if (DateTime.UtcNow - _scanned <= maxAge || System.Threading.Interlocked.Exchange(ref _scanning, 1) == 1) return;
            Task.Run(() => { try { Entries(maxAge); } finally { _scanning = 0; } });
        }
        private int _scanning;
        /// <summary>
        /// Rows seen for the first time resolve only from what Discord fetched as they appeared (a channel's messages page, profiles, member
        /// lists), which is in its disk cache moments later (a scan ≈ 40 ms): rescan after `CacheRescanSoonMs`, not 30 s — avatars took up to 30 s.
        /// `what` = the asking list (a conversation, "dms", "friends"…); its wait doubles per scan that learned nothing (rows no response names),
        /// up to 30 s, and every wait starts over once a scan learned something. Per list: lists asking in turn kept resetting a shared wait.
        /// </summary>
        public void RefreshSoon(string what)
        {
            int wait; what = what ?? "";
            lock (_soonLock) { if (!_soon.TryGetValue(what, out wait)) _soon[what] = wait = SoonMs; _asked.Add(what); }
            ScanInBackground(TimeSpan.FromMilliseconds(wait));
        }
        private static int SoonMs => DiscordBridgePlugin.Consts.CacheRescanSoonMs;
        private readonly object _soonLock = new object();
        private readonly Dictionary<string, int> _soon = new Dictionary<string, int>(); private readonly HashSet<string> _asked = new HashSet<string>();
        /// <summary>A scan parsed new responses: rows shown without an author or image may complete now (the desktop poll runs on it).</summary>
        public event Action Learned;

        partial void OnScanned(List<Entry> all)
        {
            var byPath = new Dictionary<string, Entry>(); var avatar = new Dictionary<string, Entry>(); var icon = new Dictionary<string, Entry>(); var guildAvatar = new Dictionary<string, Entry>();
            var attachments = new Dictionary<string, SortedDictionary<ulong, string>>();
            var sw = System.Diagnostics.Stopwatch.StartNew(); var pages = 0;
            foreach (var e in all)
            {
                Uri u; if (!Uri.TryCreate(e.Url, UriKind.Absolute, out u)) continue;
                var st = Stream.Match(e.Url); if (st.Success) lock (_users) { LinkChannel(st.Groups[2].Value, st.Groups[1].Value); InGuild(st.Groups[1].Value, st.Groups[3].Value); }
                if (e.BodySize <= 0) continue;
                if (IsDiscordMedia(u.Host))
                {
                    var p = PathKey(u.AbsolutePath); Entry have;
                    // a video file's own bytes share its poster's path (the proxy's `format=webp` frame): only the frame is an image
                    if (!MediaUrls.IsVideo(e.Url) && (!byPath.TryGetValue(p, out have) || have.BodySize < e.BodySize)) byPath[p] = e;
                    var m = IdPath.Match(u.AbsolutePath);
                    if (m.Success) { var map = m.Groups[1].Value == "avatars" ? avatar : icon; if (!map.TryGetValue(m.Groups[2].Value, out have) || have.Created < e.Created) map[m.Groups[2].Value] = e; }
                    var ga = GuildAvatarPath.Match(u.AbsolutePath);
                    if (ga.Success) { var k = ga.Groups[1].Value + "|" + ga.Groups[2].Value; if (!guildAvatar.TryGetValue(k, out have) || have.Created < e.Created) guildAvatar[k] = e; }
                    var am = AttachmentPath.Match(u.AbsolutePath); ulong aid;
                    if (am.Success && ulong.TryParse(am.Groups[2].Value, out aid)) { SortedDictionary<ulong, string> l; if (!attachments.TryGetValue(am.Groups[1].Value, out l)) attachments[am.Groups[1].Value] = l = new SortedDictionary<ulong, string>(); l[aid] = e.Url; }
                    continue;
                }
                if (u.Host != "discord.com") continue;
                var path = u.AbsolutePath; Match mm;
                if (!Identity.Any(r => r.IsMatch(path)) && !IsSticker(path) && !IsSoundboard(path)) continue;
                if (!_parsed.Add(e.Url + "|" + e.Created.Ticks)) continue;
                JToken body = Json(Body(e)); if (body == null) continue;
                pages++;
                lock (_users)
                {
                    if (IsSticker(path)) AddStickers(body);   // before profiles: a server sticker names its creator (`user`)
                    else if (IsSoundboard(path)) AddSounds(body);
                    else if ((mm = Messages.Match(path)).Success) foreach (var o in Objects(body)) { AddMessage(mm.Groups[1].Value, o, e.Created); if (o["referenced_message"] is JObject r) AddMessage(mm.Groups[1].Value, r, e.Created); }
                    else if ((mm = Pins.Match(path)).Success)
                    {
                        var pinned = (body is JArray ? Objects(body) : Objects(body["items"]).Select(i => i["message"] as JObject).Where(o => o != null)).ToList();
                        foreach (var o in pinned) AddMessage(mm.Groups[1].Value, o, e.Created, true);
                        _pending.Pins.Add(Tuple.Create(mm.Groups[1].Value, pinned.Select(o => (string)o["id"]).Where(x => x != null).ToList(), Unix(e.Created)));
                    }
                    else if (Search.IsMatch(path)) foreach (var hit in Flat(body["messages"])) AddMessage((string)hit["channel_id"], hit, e.Created);
                    else if (Mentions.IsMatch(path)) foreach (var o in Objects(body)) AddMessage((string)o["channel_id"], o, e.Created);
                    else if ((mm = Reactions.Match(path)).Success) foreach (var o in Objects(body)) AddUser(o, e.Created, mm.Groups[1].Value);
                    else if (Threads.IsMatch(path)) foreach (var t in Objects(body["threads"])) AddThread(t);
                    else if (Relationships.IsMatch(path)) foreach (var r in Objects(body)) { if (r["user"] is JObject ru) AddUser(ru, e.Created, null); }   // every friend's avatar by id, without a profile or a shared channel
                    else if (body["user"] is JObject pu)
                    {   // a profile: the user, and the servers you share with nickname per server
                        var us = AddUser(pu, e.Created, null);
                        if (us != null) foreach (var mg in Objects(body["mutual_guilds"])) { var g = (string)mg["id"]; InGuild(g, us.Id); var nick = (string)mg["nick"]; if (g != null && !string.IsNullOrEmpty(nick)) Nick(g, us.Id, nick); }
                        // asked for one server (`?guild_id=`): the member there, with the nickname that server shows
                        var pg = Regex.Match(u.Query, @"[?&]guild_id=(\d+)").Groups[1].Value;
                        // the member object is the server's word: no nick = none (a removed nickname clears the learned one); its avatar = the server avatar
                        if (us != null && pg != "" && body["guild_member"] is JObject gm)
                        {
                            InGuild(pg, us.Id); Nick(pg, us.Id, (string)gm["nick"]);
                            var ah = (string)gm["avatar"]; if (string.IsNullOrEmpty(ah)) _guildAvatarHash.Remove(pg + "|" + us.Id); else _guildAvatarHash[pg + "|" + us.Id] = ah;
                        }
                    }
                }
            }
            _byPath = byPath; _avatar = avatar; _icon = icon; _guildAvatar = guildAvatar; _attachments = attachments.ToDictionary(kv => kv.Key, kv => kv.Value.ToList());
            Flush();
            Log?.Invoke($"cache: {all.Count} entries, {byPath.Count} images, {avatar.Count} avatars, {icon.Count} icons, {_users.Count} users, {_msgs.Count} messages (+{pages} responses) in {sw.ElapsedMilliseconds} ms");
            lock (_soonLock)
            {
                if (pages > 0) _soon.Clear(); else foreach (var k in _asked) _soon[k] = Math.Min(_soon[k] * 2, 30000);
                _asked.Clear();
            }
            if (pages > 0) Task.Run(() => Learned?.Invoke());   // not under Entries' lock
        }
        private static bool IsDiscordMedia(string host) => host.EndsWith("discordapp.com") || host.EndsWith("discordapp.net");
        /// <summary>Same image at another size or format (`.webp?size=40` vs `.png?size=80`, cdn vs media host) = same key.</summary>
        private static string PathKey(string path) { var dot = path.LastIndexOf('.'); return (dot > path.LastIndexOf('/') ? path.Substring(0, dot) : path).ToLowerInvariant(); }
        private static JToken Json(byte[] b) { if (b == null || b.Length == 0 || (b[0] != '[' && b[0] != '{')) return null; try { return JToken.Parse(Encoding.UTF8.GetString(b)); } catch { return null; } }
        private static IEnumerable<JObject> Objects(JToken t) => t is JArray a ? a.OfType<JObject>() : t is JObject o ? new[] { o } : Enumerable.Empty<JObject>();
        /// <summary>Objects one array level deeper too (search results: `[[message]]`).</summary>
        private static IEnumerable<JObject> Flat(JToken t) => t is JArray a ? a.SelectMany(Objects) : Objects(t);

        /// <summary>Discord's message flag IS_VOICE_MESSAGE: its one audio attachment carries `duration_secs` and `waveform`.</summary>
        internal const long VoiceMessageFlag = 8192;
        internal static AttachmentInfo AttachmentOf(JObject at, bool voice)
        {
            var ct = (string)at["content_type"] ?? ""; var size = (long?)at["size"];
            var audio = ct.StartsWith("audio") || voice;
            return new AttachmentInfo { Url = (string)at["url"], Name = (string)at["filename"], Type = ct.StartsWith("image") ? "image" : ct.StartsWith("video") ? "video" : audio ? "audio" : "file",
                                        Size = size == null ? null : AttachmentInfo.FormatSize(size.Value), Voice = voice && audio,
                                        DurationSecs = (double?)at["duration_secs"], Waveform = (string)at["waveform"] };
        }

        private void AddMessage(string channel, JObject m, DateTime seen, bool pinned = false)
        {
            var id = (string)m["id"]; var au = m["author"] as JObject; if (id == null || au == null) return;
            var ch = (string)m["channel_id"] ?? channel;
            var user = AddUser(au, seen, ch); if (user == null) return;
            foreach (Match em in CustomEmoji.Matches((string)m["content"] ?? "")) _pending.Emojis.Add(new CacheStore.EmojiRow { Id = em.Groups[3].Value, Name = em.Groups[2].Value, Animated = em.Groups[1].Value == "a" });
            foreach (var r in Objects(m["reactions"])) if (r["emoji"] is JObject re && (string)re["id"] != null) _pending.Emojis.Add(new CacheStore.EmojiRow { Id = (string)re["id"], Name = (string)re["name"], Animated = (bool?)re["animated"] ?? false });
            var msg = new Msg { Id = id, Channel = ch, Author = user.Id, Seen = seen };
            var voice = (((long?)m["flags"] ?? 0) & VoiceMessageFlag) != 0;
            foreach (var at in Objects(m["attachments"])) msg.Attachments.Add(AttachmentOf(at, voice));
            foreach (var em in Objects(m["embeds"]))
                if ((string)em["type"] == "poll_result") continue;   // a poll result's fields: SystemOf
                else if ((string)em["type"] == "gifv")   // a "GIF": Discord shows the looping MP4 alone (its proxy address, as the web page plays it), no title or provider
                    msg.Embeds.Add(new EmbedInfo { Url = (string)em["url"], ImageUrl = (string)em["thumbnail"]?["proxy_url"] ?? (string)em["thumbnail"]?["url"],
                                                   VideoUrl = (string)em["video"]?["proxy_url"] ?? (string)em["video"]?["url"], Gifv = true, Inline = true });
                else msg.Embeds.Add(EmbedOf(em));
            msg.Buttons = ButtonsOf(m);
            msg.Poll = PollOf(m["poll"] as JObject);
            AddChatStickers(ch, m);
            msg.Sys = SystemOf(m, user.Id);
            // the thread started from it: the message's `thread` object (a thread started from a message has its id), or a "started a thread"
            // row's (type 18: the thread = `message_reference.channel_id`, its name = `content`)
            if (m["thread"] is JObject th) { AddThread(th); msg.Thread = new ThreadInfo { Id = (string)th["id"], Name = (string)th["name"] }; }
            else if ((int?)m["type"] == 18 && (string)m["message_reference"]?["channel_id"] is string tid) msg.Thread = new ThreadInfo { Id = tid, Name = (string)m["content"] };
            // the newest response wins (entries scan in file order): an older page's signed links expired first
            // a forward's own content is empty; the rows show the forwarded message's (`message_snapshots[0].message.content`)
            msg.Content = (string)m["content"] is string own && own.Length == 0 && (string)m["message_snapshots"]?.FirstOrDefault()?["message"]?["content"] is string fwd ? fwd : (string)m["content"];
            var newest = !_msgs.TryGetValue(id, out var known) || known.Seen <= seen;
            if (newest) _msgs[id] = msg;
            // kept beyond Discord's eviction: who wrote it and its images; the whole message only when pinned (pins.show on desktop)
            var info = new MessageInfo { Id = id, ChannelId = ch, AuthorId = user.Id, Author = ShownName(GuildOfLocked(ch), user), Attachments = msg.Attachments, Embeds = msg.Embeds, Buttons = msg.Buttons,
                                        IsSystem = msg.Sys != null, SystemInfo = msg.Sys };
            if (pinned)
            {
                info.Text = (string)m["content"] ?? ""; info.Formats = Markdown.Parse(info.Text); if (info.Formats.Count == 0) info.Formats = null; info.Edited = m["edited_timestamp"]?.Type == JTokenType.String; info.AvatarUrl = AvatarIn(user.Id, GuildOfLocked(ch)) ?? "";   // raw Markdown: its markers are not drawn
                foreach (var r in Objects(m["reactions"]))
                    info.Reactions.Add(new ReactionInfo { Emoji = (string)r["emoji"]?["name"], Count = (int?)r["count"] ?? 0, Me = (bool?)r["me"] ?? false });
            }
            if (newest || pinned) _pending.Messages.Add(info);
        }
        /// <summary>
        /// A card: a video's or image embed's thumbnail is its picture (`ImageUrl`, as the YouTube card draws it); a rich/article/link embed's is the
        /// small image at its right (`ThumbnailUrl`). Images by the proxy address Discord fetched (the cache holds those bytes), else the original.
        /// The description stays raw Markdown with its spans (`Markdown.Parse`: markers hidden when drawn), as a pinned message's text.
        /// </summary>
        private static EmbedInfo EmbedOf(JObject em)
        {
            var type = (string)em["type"]; var picture = type == "video" || type == "image";
            string Img(JToken t) => (string)t?["proxy_url"] ?? (string)t?["url"];
            var e = new EmbedInfo { Title = (string)em["title"], Description = (string)em["description"], Url = (string)em["url"], Provider = (string)em["provider"]?["name"],
                                    ImageUrl = (string)em["image"]?["url"] ?? (picture ? (string)em["thumbnail"]?["url"] : null), ThumbnailUrl = picture ? null : Img(em["thumbnail"]),
                                    AuthorName = (string)em["author"]?["name"], AuthorUrl = (string)em["author"]?["url"], AuthorIconUrl = (string)em["author"]?["proxy_icon_url"] ?? (string)em["author"]?["icon_url"] };
            if ((int?)em["color"] is int c) e.Color = "#" + (c & 0xFFFFFF).ToString("x6");
            var f = Markdown.Parse(e.Description ?? ""); if (f.Count > 0) e.DescriptionFormats = f;
            return e;
        }
        /// <summary>The message's link buttons (`components`: action rows, type 1, holding buttons, type 2; style 5 = a link), in order.</summary>
        private static List<ButtonInfo> ButtonsOf(JObject m)
        {
            var list = new List<ButtonInfo>();
            foreach (var row in Objects(m["components"]))
                foreach (var b in Objects(row["components"]))
                {
                    if ((int?)b["type"] != 2 || (int?)b["style"] != 5 || string.IsNullOrEmpty((string)b["url"])) continue;
                    var emo = b["emoji"] as JObject; var eid = (string)emo?["id"];
                    list.Add(new ButtonInfo { Label = (string)b["label"] ?? "", Url = (string)b["url"], Emoji = eid == null ? (string)emo?["name"] : null,
                                              EmojiUrl = eid == null ? null : Emoji.CustomUrl(eid, (bool?)emo["animated"] ?? false) });
                }
            return list;
        }
        private User AddUser(JObject o, DateTime seen, string channel)
        {
            var user = new User { Id = (string)o["id"], Username = (string)o["username"], GlobalName = (string)o["global_name"], Avatar = (string)o["avatar"], Seen = seen };
            if (user.Id == null || user.Username == null) return null;
            User have;
            if (!_users.TryGetValue(user.Id, out have) || have.Seen <= seen)
            {
                _users[user.Id] = user;
                if (have == null || have.Seen < seen) _pending.Users.Add(new CacheStore.UserRow { Id = user.Id, Username = user.Username, GlobalName = user.GlobalName, Avatar = user.Avatar, Seen = Unix(seen), Data = o.ToString(Newtonsoft.Json.Formatting.None) });
            }
            else user = have;
            _byUsername[user.Username] = user.Id;
            if (channel != null) { HashSet<string> set; if (!_inChannel.TryGetValue(channel, out set)) _inChannel[channel] = set = new HashSet<string>(); if (set.Add(user.Id)) _pending.ChannelUsers.Add(new KeyValuePair<string, string>(channel, user.Id)); }
            return user;
        }

        /// <summary>The server a channel is linked to, null when none is known (DMs, a thread not linked yet).</summary>
        public string ServerOf(string channel) { string g; lock (_users) return channel != null && _guildOf.TryGetValue(channel, out g) ? g : null; }
        /// <summary>A channel belongs to a server (exact sources only: sidebar links, thread searches, stream keys).</summary>
        public void LinkChannel(string channel, string guild)
        {
            if (string.IsNullOrEmpty(channel) || string.IsNullOrEmpty(guild)) return;
            lock (_users) { string had; if (_guildOf.TryGetValue(channel, out had) && had == guild) return; _guildOf[channel] = guild; _pending.Channels.Add(new CacheStore.ChannelRow { Id = channel, Guild = guild }); }
        }
        private void InGuild(string guild, string user)
        {
            if (guild == null || user == null) return;
            HashSet<string> s; if (!_inGuild.TryGetValue(guild, out s)) _inGuild[guild] = s = new HashSet<string>();
            if (s.Add(user)) _pending.Members.Add(new CacheStore.ServerMember { Guild = guild, User = user, Seen = Unix(DateTime.UtcNow) });
        }
        /// <summary>The name `user` shows in `guild`; null/empty `nick` = none there (stored as "": `CacheStore.PutServerMembers` clears it).</summary>
        private void Nick(string guild, string user, string nick)
        {
            if (guild == null || user == null) return;
            Dictionary<string, string> n; if (!_nicks.TryGetValue(guild, out n)) _nicks[guild] = n = new Dictionary<string, string>();
            string had; var known = n.TryGetValue(user, out had);
            if (string.IsNullOrEmpty(nick)) { if (!known) return; n.Remove(user); nick = ""; }
            else if (known && had == nick) return;
            else n[user] = nick;
            _pending.Members.Add(new CacheStore.ServerMember { Guild = guild, User = user, Nick = nick, Seen = Unix(DateTime.UtcNow) });
        }
        /// <summary>The name a user shows in a server: nickname, else global name, else username (no server: global name, else username). Under `_users`.</summary>
        private string ShownName(string guild, User u)
        {
            Dictionary<string, string> n; string nick;
            return guild != null && _nicks.TryGetValue(guild, out n) && n.TryGetValue(u.Id, out nick) ? nick : string.IsNullOrEmpty(u.GlobalName) ? u.Username : u.GlobalName;
        }
        private string GuildOfLocked(string channel) { string g; return channel != null && _guildOf.TryGetValue(channel, out g) ? g : null; }
        /// <summary>
        /// A live row or voice occupant showed `name` for a known user id in a server: the name that user shows there. Exact sources only (web rows
        /// carry the author id; desktop ids come from the exact rules). Your own nickname is learned this way: Discord sends no profile of yourself.
        /// A name equal to the global name (else username) = no nickname.
        /// </summary>
        public void LearnShownName(string guild, string userId, string name)
        {
            if (string.IsNullOrEmpty(guild) || string.IsNullOrEmpty(userId) || string.IsNullOrEmpty(name)) return;
            lock (_users)
            {
                User u; if (!_users.TryGetValue(userId, out u) || ShownName(guild, u) == name) return;
                InGuild(guild, userId); Nick(guild, userId, name == (string.IsNullOrEmpty(u.GlobalName) ? u.Username : u.GlobalName) ? null : name);
            }
            Flush();
        }
        /// <summary>The name `userId` shows in `guild` (nickname, else global name, else username); null for an unknown user.</summary>
        public string ShownNameIn(string guild, string userId) { User u; lock (_users) return userId != null && _users.TryGetValue(userId, out u) ? ShownName(guild, u) : null; }
    }
}

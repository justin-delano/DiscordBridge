using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using Newtonsoft.Json.Linq;

namespace DiscordBridge
{
    /// <summary>Lookups over what the scans learned (never scan; `Refresh` does): images, files, users, authors, polls, embeds, attachments.</summary>
    public sealed partial class ChromiumCache
    {
        /// <summary>Image bytes for a Discord media URL at any size/format the caches hold, null when none (a cached error answer is none).</summary>
        public byte[] Image(string url) { var e = ImageEntry(url); return e == null ? null : Body(e); }
        private Entry ImageEntry(string url)
        {
            Uri u; Entry e; if (!Uri.TryCreate(url, UriKind.Absolute, out u) || !IsDiscordMedia(u.Host)) return null;
            return _byPath.TryGetValue(PathKey(u.AbsolutePath), out e) && Ok(e) ? e : null;
        }
        /// <summary>
        /// The cached image's own link when it is the same file as `url` under another link (`MediaUrls.Replaces`), transcode parameters dropped
        /// (`RowMedia.Plain`); null when none. Discord fetched it with a valid signature: a link that failed (expired) gives way to it.
        /// </summary>
        public string CachedUrl(string url)
        {
            var e = ImageEntry(url); var plain = e == null ? null : RowMedia.Plain(e.Url);
            return plain != null && MediaUrls.Replaces(url, plain) ? plain : null;
        }
        /// <summary>
        /// A text attachment's bytes as Discord fetched them for its preview (a range request: the first ~50 KB, the same Discord's "View whole file"
        /// shows), decoded as UTF-8 (a character cut at the end dropped); null when no cache holds it.
        /// </summary>
        public string FileText(string url)
        {
            var b = Image(url); if (b == null || b.Length == 0) return null;
            var n = b.Length; var back = 0;
            while (back < 3 && n - back - 1 >= 0 && (b[n - back - 1] & 0xC0) == 0x80) back++;   // continuation bytes of a cut character
            if (n - back - 1 >= 0 && b[n - back - 1] >= 0xC0 && (b[n - back - 1] >= 0xF0 ? 4 : b[n - back - 1] >= 0xE0 ? 3 : 2) > back + 1) n -= back + 1;
            return Encoding.UTF8.GetString(b, 0, n).Replace("\r\n", "\n");
        }
        private static string FileName(string url) { try { return Uri.UnescapeDataString(new Uri(url).Segments.Last()); } catch { return null; } }
        /// <summary>Whether `Image(url)` would find the image, without reading it.</summary>
        public bool HasImage(string url) => ImageEntry(url) != null;
        /// <summary>The user's avatar: a cached image's URL, else the CDN URL from the cached avatar hash.</summary>
        public string AvatarUrl(string userId)
        {
            if (string.IsNullOrEmpty(userId)) return null;
            Entry e; if (_avatar.TryGetValue(userId, out e)) return e.Url;
            var us = UserById(userId); return us == null ? null : AvatarUrl(userId, us.Avatar);
        }
        /// <summary>The avatar `userId` shows in `guild`: the server avatar (a cached image, else the profile's hash), else the user's own. No server = AvatarUrl.</summary>
        public string AvatarIn(string userId, string guild)
        {
            if (string.IsNullOrEmpty(userId)) return null;
            if (guild != null)
            {
                var k = guild + "|" + userId; Entry e; string hash;
                if (_guildAvatar.TryGetValue(k, out e)) return e.Url;
                lock (_users) if (_guildAvatarHash.TryGetValue(k, out hash)) return $"https://cdn.discordapp.com/guilds/{guild}/users/{userId}/avatars/{hash}.webp?size=64";
            }
            return AvatarUrl(userId);
        }
        /// <summary>A known user's avatar from their avatar hash; none → Discord's default for users without one.</summary>
        public static string AvatarUrl(string userId, string hash)
        {
            if (!string.IsNullOrEmpty(hash)) return $"https://cdn.discordapp.com/avatars/{userId}/{hash}.webp?size=64";
            ulong v; return ulong.TryParse(userId, out v) ? $"https://cdn.discordapp.com/embed/avatars/{(v >> 22) % 6}.png" : null;
        }
        public string IconUrl(string guildId) { Entry e; return guildId != null && _icon.TryGetValue(guildId, out e) ? e.Url : null; }
        public User UserById(string id) { User u; lock (_users) return id != null && _users.TryGetValue(id, out u) ? u : null; }
        /// <summary>Rule 1: the cached message's author.</summary>
        public User AuthorOf(string messageId)
        {
            Msg m; lock (_users) if (messageId != null && _msgs.TryGetValue(messageId, out m)) return _users[m.Author];
            return UserById(Store?.AuthorIdOf(messageId));   // evicted from Discord's cache since: what was learned from it
        }
        private User AuthorOf(string messageId, Dictionary<string, CacheStore.Row> stored)
        {
            Msg m; lock (_users) if (messageId != null && _msgs.TryGetValue(messageId, out m)) return _users[m.Author];
            return messageId != null && stored.TryGetValue(messageId, out var r) ? UserById(r.AuthorId) : null;
        }
        /// <summary>Rule 3: usernames are unique on Discord.</summary>
        public User UserByUsername(string username) { string id; lock (_users) return username != null && _byUsername.TryGetValue(username, out id) ? _users[id] : null; }
        /// <summary>
        /// Rule 4: the one user of that channel whose name there is `name` (in a server: its nickname, else global name, else username); none when
        /// zero or several. A global name never stands for someone who shows a nickname in that server ("Bob" the nickname is not "Bob" the global name).
        /// </summary>
        public User UserInChannel(string channel, string name)
        {
            if (string.IsNullOrEmpty(name) || channel == null) return null;
            lock (_users)
            {
                HashSet<string> set; if (!_inChannel.TryGetValue(channel, out set)) return null;
                var g = GuildOfLocked(channel);
                var hits = set.Select(id => _users[id]).Where(u => ShownName(g, u) == name).Take(2).ToList();
                return hits.Count == 1 ? hits[0] : null;
            }
        }
        /// <summary>
        /// Rule 4, server scope: the one user seen anywhere in the channel's server (its channels' responses, profiles sharing it) whose name there
        /// (server nickname, else global name, else username) is `name`. `guild` = the server when the channel is not linked yet (a new thread).
        /// </summary>
        public User UserInServer(string channel, string name, string guild = null)
        {
            if (string.IsNullOrEmpty(name)) return null;
            lock (_users)
            {
                string g; if (channel == null || !_guildOf.TryGetValue(channel, out g)) g = guild; if (g == null) return null;
                var ids = new HashSet<string>(_guildOf.Where(kv => kv.Value == g).SelectMany(kv => _inChannel.TryGetValue(kv.Key, out var s) ? s : Enumerable.Empty<string>()));
                HashSet<string> members; if (_inGuild.TryGetValue(g, out members)) ids.UnionWith(members);
                HashSet<string> here; if (channel != null && _inChannel.TryGetValue(channel, out here)) ids.UnionWith(here);   // a new thread is not linked yet: it still counts
                var hits = ids.Where(_users.ContainsKey).Select(id => _users[id]).Where(u => ShownName(g, u) == name).Take(2).ToList();
                return hits.Count == 1 ? hits[0] : null;
            }
        }
        /// <summary>The channels known to belong to `guild` (sidebar links, cached responses).</summary>
        public List<string> ChannelsOf(string guild) { lock (_users) return guild == null ? new List<string>() : _guildOf.Where(kv => kv.Value == guild).Select(kv => kv.Key).ToList(); }
        /// <summary>Users seen in a channel's responses (a 1:1 DM's partner = the one who is not me).</summary>
        public List<User> Authors(string channel) { lock (_users) { HashSet<string> set; return channel != null && _inChannel.TryGetValue(channel, out set) ? set.Select(id => _users[id]).ToList() : new List<User>(); } }
        /// <summary>
        /// Apply the rules to rows lacking an author id/avatar. `runs`: rows carry Discord's header flag (live reads), so one exact row resolves its
        /// run; rows without it (the plugin's history) are resolved one by one. `extra` = a further exact rule (desktop: the member list).
        /// </summary>
        public void CompleteRows(IList<MessageInfo> rows, bool runs, Func<string, string, User> extra = null)
        {
            var stored = StoredRows(rows); string missing = null;
            for (var i = 0; i < rows.Count; )
            {
                var end = i + 1;
                if (runs && !rows[i].IsSystem) while (end < rows.Count && !rows[end].Header && !rows[end].IsSystem) end++;
                var run = new List<MessageInfo>(); for (var k = i; k < end; k++) run.Add(rows[k]); i = end;
                foreach (var m in run)
                {
                    var slots = m.Attachments.Any(a => string.IsNullOrEmpty(a.Url));
                    var cached = AttachmentsOf(m.Id); var att = cached ?? (slots ? StoredAttachments(m.Id, stored) : null);
                    // the app lists none (a GIF slot UIA lacks): the cached list whole; else blanks by file name, then in order (keeps a read preview);
                    // a link that failed (expired) takes the cached page's link to the same file, never the store's (as old)
                    if (att != null && att.Count > 0 && (m.Attachments.Count == 0 || m.ShortOfAttachments && att.Count == m.AttachmentsShown)) { if (m.FitsAttachments(att.Count)) m.Attachments = att; }   // a cached page from before a removal lists more than the row renders
                    else if (att != null && att.Count == m.Attachments.Count) AttachmentInfo.FillFrom(m.Attachments, att, replaceFailed: cached != null);
                    else { if (att != null) AttachmentInfo.FillFrom(m.Attachments, att, replaceFailed: cached != null); ByTiming(m, rows.IndexOf(m) > 0 ? rows[rows.IndexOf(m) - 1].Id : null); }   // fewer slots (one removed since): files by name
                    foreach (var a in m.Attachments) if (a.UrlFailed && CachedUrl(a.Url) is string u) a.Url = u;   // the image Discord fetched since, by path
                    if (m.Attachments.Any(a => string.IsNullOrEmpty(a.Url) || a.UrlFailed)) missing = missing ?? m.ChannelId ?? "";
                    var em = EmbedsOf(m.Id);
                    if (em != null && em.Count > 0 && em.Count == m.Embeds.Count) for (var k = 0; k < em.Count; k++) m.Embeds[k].FillFrom(em[k]);   // in place, add-only: a placeholder turns into its image; a card takes the color, author, thumbnail, formatting a live read lacks
                    else if (em != null && em.Count > 0 && m.Embeds.All(e => e.Blank) && m.FitsEmbeds(em.Count)) m.Embeds = em;   // none, or IA2's URL-less slots
                    foreach (var e in m.Embeds) if (e.ImageFailed && CachedUrl(e.ImageUrl) is string u) e.ImageUrl = u;
                    m.FillButtons(ButtonsOf(m.Id));   // a live row's labels take their urls
                    if (m.Embeds.Any(e => e.AwaitsUrl || e.ImageFailed)) missing = missing ?? m.ChannelId ?? "";   // a live "GIF": its message reaches the cache once Discord refetches the channel
                }
                var head = run[0]; var guild = ServerOf(head.ChannelId);
                if (!head.IsSystem && head.Header && !string.IsNullOrEmpty(head.AuthorId)) LearnShownName(guild, head.AuthorId, MessageInfo.CleanAuthor(head.Author));   // a live header with its author's id
                if (run[0].IsSystem || run.All(m => !string.IsNullOrEmpty(m.AvatarUrl) && !string.IsNullOrEmpty(m.AuthorId))) continue;
                var quoted = run.Select(m => QuotedAuthor(m.Id)).FirstOrDefault(q => q != null);
                if (quoted != null) { foreach (var m in run) { if (string.IsNullOrEmpty(m.AuthorId)) m.AuthorId = quoted.Item1; if (string.IsNullOrEmpty(m.AvatarUrl)) m.AvatarUrl = quoted.Item2; } continue; }
                var user = run.Select(m => AuthorOf(m.Id, stored)).FirstOrDefault(u => u != null) ?? UserInChannel(run[0].ChannelId, run[0].Author) ?? extra?.Invoke(run[0].ChannelId, run[0].Author);
                if (user == null) { missing = missing ?? run[0].ChannelId ?? ""; continue; }
                foreach (var m in run) { if (string.IsNullOrEmpty(m.AuthorId)) m.AuthorId = user.Id; if (string.IsNullOrEmpty(m.AvatarUrl)) m.AvatarUrl = AvatarIn(user.Id, guild) ?? ""; }
                if (head.Header) LearnShownName(guild, user.Id, MessageInfo.CleanAuthor(head.Author));
            }
            if (missing != null) RefreshSoon(missing);
        }
        /// <summary>
        /// Rule for images of messages Discord did not cache (they arrived live; owner): Discord creates a message's attachments
        /// with it, their ids 0.05–0.1 s before the message's (measured on 7 of 7). A row with N image slots without URL takes the N cached
        /// attachments of its channel whose ids lie after the previous rendered message and at most 2 s before this one — only when exactly N
        /// are there; any other count leaves the slots empty.
        /// </summary>
        private void ByTiming(MessageInfo m, string previousId)
        {
            var slots = m.Attachments.Where(a => string.IsNullOrEmpty(a.Url) && !a.IsAudio).ToList(); ulong id, prev = 0;
            if (slots.Count == 0 || m.ChannelId == null || !ulong.TryParse(m.Id, out id)) return;
            if (previousId != null) ulong.TryParse(previousId, out prev);
            List<KeyValuePair<ulong, string>> list; if (!_attachments.TryGetValue(m.ChannelId, out list)) return;
            var from = Math.Max(prev + 1, id > (2000UL << 22) ? id - (2000UL << 22) : 0);
            var hits = list.Where(kv => kv.Key >= from && kv.Key < id).ToList();
            if (hits.Count != slots.Count) return;
            // a file slot (Discord Desktop's text preview) carries its name: that attachment; the image slots take the rest in order
            var known = hits.Select(kv => new AttachmentInfo { Url = kv.Value, Name = FileName(kv.Value) }).ToList();
            var shown = slots.Select(x => new AttachmentInfo { Name = x.Type == "file" ? x.Name : null }).ToList();
            AttachmentInfo.FillFrom(shown, known);
            for (var i = 0; i < slots.Count; i++) { slots[i].Url = shown[i].Url; if (slots[i].Type != "image" && slots[i].Type != "file" && Regex.IsMatch(shown[i].Url, @"\.(png|jpe?g|gif|webp)(\?|$)", RegexOptions.IgnoreCase)) slots[i].Type = "image"; }
        }
        /// <summary>
        /// Rule 0, exact: a reply preview draws the quoted message's author avatar, whose address carries the user id (`avatars/&lt;user&gt;/` or a
        /// server avatar `guilds/&lt;server&gt;/users/&lt;user&gt;/avatars/`) → that message's author and the avatar Discord shows for them there.
        /// </summary>
        public void Quoted(string messageId, string avatarUrl)
        {
            var user = UserOfAvatar(avatarUrl); if (messageId == null || user == null) return;
            lock (_quoted) { if (_quoted.Count > 5000) _quoted.Clear(); _quoted[messageId] = Tuple.Create(user, avatarUrl); }
        }
        public Tuple<string, string> QuotedAuthor(string messageId) { Tuple<string, string> q; lock (_quoted) return messageId != null && _quoted.TryGetValue(messageId, out q) ? q : null; }
        private readonly Dictionary<string, Tuple<string, string>> _quoted = new Dictionary<string, Tuple<string, string>>();
        private static readonly Regex AvatarOwner = new Regex(@"^https://(?:cdn\.discordapp\.com|media\.discordapp\.net)/(?:guilds/\d+/users/(\d+)/avatars|avatars/(\d+))/", RegexOptions.Compiled);
        /// <summary>The user an avatar address belongs to, null for anything else (default avatars carry none).</summary>
        public static string UserOfAvatar(string url)
        {
            var m = url == null ? Match.Empty : AvatarOwner.Match(url);
            return !m.Success ? null : m.Groups[1].Success ? m.Groups[1].Value : m.Groups[2].Value;
        }
        /// <summary>Discord's poll object: question, answers (ids 1..n), multiselect, counts and your vote as of the response (`results.answer_counts`).</summary>
        internal static PollInfo PollOf(JObject p)
        {
            if (p == null) return null;
            var poll = new PollInfo { Question = (string)p["question"]?["text"] ?? "", Multi = (bool?)p["allow_multiselect"], Closed = (bool?)p["results"]?["is_finalized"] ?? false };
            var counts = Objects(p["results"]?["answer_counts"]).ToDictionary(c => (int?)c["id"] ?? 0);
            foreach (var a in Objects(p["answers"]))
            {
                var id = (int?)a["answer_id"] ?? poll.Answers.Count + 1; counts.TryGetValue(id, out var c);
                var em = a["poll_media"]?["emoji"] as JObject; var emId = (string)em?["id"];
                poll.Answers.Add(new PollAnswer { Index = id, Text = (string)a["poll_media"]?["text"] ?? "", EmojiUrl = emId != null ? Emoji.CustomUrl(emId, (bool?)em["animated"] ?? false) : null,
                                                  Votes = c == null ? (p["results"] != null ? 0 : (int?)null) : (int?)c["count"] ?? 0, Mine = (bool?)c?["me_voted"] ?? false });
            }
            if (poll.HasCounts) { var t = poll.Answers.Sum(a => a.Votes ?? 0); poll.TotalVotes = t; foreach (var a in poll.Answers) a.Percent = t == 0 ? 0 : (int)Math.Round(100.0 * (a.Votes ?? 0) / t); }
            return poll;
        }
        /// <summary>
        /// A system message's facts by its `type`: 3 call (`call.participants`, `ended_timestamp`; the author placed it), 6 pin (`message_reference` =
        /// the pinned message), 46 poll result (`message_reference` = the poll; a `poll_result` embed's fields: question, `victor_answer_*`, `total_votes`;
        /// no `victor_answer_id` = no winner). Null for any other message; other system types are `Other`. People hold ids only (`SystemOf(id)` names them).
        /// </summary>
        internal static SystemInfo SystemOf(JObject m, string authorId)
        {
            var type = (int?)m["type"] ?? 0;
            if (type == 0 || type == 19 || type == 20 || type == 23) return null;   // default, reply, slash command, context menu command: messages
            var s = new SystemInfo { Kind = type == 3 ? SystemKind.Call : type == 6 ? SystemKind.Pin : type == 18 ? SystemKind.Thread : type == 46 ? SystemKind.PollResult : SystemKind.Other };
            if (authorId != null) s.People.Add(new PersonInfo { Id = authorId });
            if (s.Kind == SystemKind.Pin || s.Kind == SystemKind.PollResult) s.TargetId = (string)m["message_reference"]?["message_id"];
            if (s.Kind == SystemKind.Call && m["call"] is JObject call)
            {
                foreach (var id in call["participants"] is JArray ps ? ps.Select(x => (string)x).Where(x => x != null) : Enumerable.Empty<string>())
                {
                    s.Participants.Add(id); if (id != authorId) s.People.Add(new PersonInfo { Id = id });
                }
                var start = Utc(m["timestamp"]); var end = Utc(call["ended_timestamp"]);
                if (end == null) s.Ongoing = true; else if (start != null) s.Seconds = Math.Max(0, (end.Value - start.Value).TotalSeconds);
            }
            if (s.Kind == SystemKind.PollResult)
            {
                var f = Objects(m["embeds"]).Where(e => (string)e["type"] == "poll_result").SelectMany(e => Objects(e["fields"]))
                                            .GroupBy(x => (string)x["name"] ?? "").ToDictionary(g => g.Key, g => (string)g.First()["value"]);
                string V(string k) => f.TryGetValue(k, out var v) && !string.IsNullOrEmpty(v) ? v : null;
                int? N(string k) => int.TryParse(V(k), out var n) ? n : (int?)null;
                s.Question = V("poll_question_text"); s.TotalVotes = N("total_votes"); s.WinnerVotes = N("victor_answer_votes");
                if (V("victor_answer_id") != null)
                {
                    s.Winner = V("victor_answer_text") ?? ""; s.WinnerEmoji = V("victor_answer_emoji_name");
                    if (V("victor_answer_emoji_id") != null) s.WinnerEmojiUrl = Emoji.CustomUrl(V("victor_answer_emoji_id"), V("victor_answer_emoji_animated") == "true");
                }
            }
            return s;
        }
        /// <summary>A JSON time (Newtonsoft may have parsed it into a date already) in UTC.</summary>
        private static DateTime? Utc(JToken t)
        {
            if (t == null || t.Type == JTokenType.Null) return null;
            if (t.Type == JTokenType.Date) return ((DateTime)t).ToUniversalTime();
            return DateTime.TryParse((string)t, System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.AdjustToUniversal | System.Globalization.DateTimeStyles.AssumeUniversal, out var d) ? d : (DateTime?)null;
        }
        /// <summary>A cached system message's facts, its people named from the cached users (a copy: the caller may change it); null when not cached.</summary>
        public SystemInfo SystemOf(string messageId)
        {
            SystemInfo s; lock (_users) { if (messageId == null || !_msgs.TryGetValue(messageId, out var m) || m.Sys == null) return null; s = m.Sys; }
            var c = s.Copy();
            foreach (var p in c.People) { var u = UserById(p.Id); if (u == null) continue; p.Username = u.Username; p.Name = string.IsNullOrEmpty(u.GlobalName) ? u.Username : u.GlobalName; p.AvatarUrl = AvatarUrl(p.Id); }
            return c;
        }
        /// <summary>The thread started from a cached message (id + name, a copy); null when none is cached.</summary>
        public ThreadInfo ThreadOf(string messageId)
        {
            lock (_users) { if (messageId == null || !_msgs.TryGetValue(messageId, out var m) || m.Thread == null) return null; return new ThreadInfo { Id = m.Thread.Id, Name = m.Thread.Name }; }
        }
        /// <summary>A message's raw Markdown as Discord last loaded it (`content`); null when no cached page holds it. An edit since makes it stale:
        /// callers compare it with the live row (`Markdown.Same`).</summary>
        public string ContentOf(string messageId) { Msg m; lock (_users) return messageId != null && _msgs.TryGetValue(messageId, out m) ? m.Content : null; }
        public PollInfo PollOf(string messageId) { Msg m; lock (_users) return messageId != null && _msgs.TryGetValue(messageId, out m) ? m.Poll : null; }
        /// <summary>A shown poll's blanks from the cached one: counts (the voting view has none); what the page shows stays. Your vote is the page's:
        /// Discord draws it in the results view and shows the choices only while you have none (the cache's `me_voted` is stale after a Remove Vote).</summary>
        private static string Fold(string s) => Regex.Replace(s ?? "", @"\s+", " ").Trim();
        internal static void FillPoll(MessageInfo m, PollInfo cached)
        {
            if (cached == null) return;
            if (m.Poll == null) { m.Poll = cached; return; }
            if (m.Poll.Answers.Count != cached.Answers.Count) return;
            m.Poll.Closed |= cached.Closed;   // a finalized poll never reopens
            // UIA names fold the question's line breaks into spaces (the web keeps them): the cached text when it is the same text
            if (cached.Question != null && cached.Question != m.Poll.Question && Fold(cached.Question) == Fold(m.Poll.Question)) m.Poll.Question = cached.Question;
            var counts = false;
            for (var i = 0; i < m.Poll.Answers.Count; i++)
            {
                var a = m.Poll.Answers[i]; var c = cached.Answers[i];
                if (a.Votes == null) { a.Votes = c.Votes; a.Percent = c.Percent; counts |= c.Votes != null; }
            }
            if (counts) m.Poll.CountsChanged();
        }
        public List<ButtonInfo> ButtonsOf(string messageId) { Msg m; lock (_users) return messageId != null && _msgs.TryGetValue(messageId, out m) ? m.Buttons.ToList() : null; }
        public List<EmbedInfo> EmbedsOf(string messageId) { Msg m; lock (_users) return messageId != null && _msgs.TryGetValue(messageId, out m) ? m.Embeds.ToList() : null; }
        /// <summary>Attachment URLs of a cached message (null when not cached).</summary>
        public List<AttachmentInfo> AttachmentsOf(string messageId)
        {
            Msg m; lock (_users) return messageId != null && _msgs.TryGetValue(messageId, out m) ? m.Attachments.Select(a => new AttachmentInfo { Url = a.Url, Name = a.Name, Type = a.Type, Size = a.Size, Voice = a.Voice, DurationSecs = a.DurationSecs, Waveform = a.Waveform }).ToList() : null;
        }
    }
}

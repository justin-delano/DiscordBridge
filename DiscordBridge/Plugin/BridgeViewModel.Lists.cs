using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using System.Threading.Tasks;

namespace DiscordBridge
{
    /// <summary>Lists changed in place (an unchanged row keeps its instance) and their per-account stored copies.</summary>
    public sealed partial class BridgeViewModel
    {
        // ---------- list fills ----------
        private readonly ListPass<DmInfo> _dmPass = new ListPass<DmInfo>(d => d.Id);
        private readonly ListPass<ChannelInfo> _channelPass = new ListPass<ChannelInfo>(c => c.Id);
        private readonly ListPass<MemberInfo> _memberPass = new ListPass<MemberInfo>(MemberKey);
        private readonly ListPass<PostInfo> _postPass = new ListPass<PostInfo>(p => p.Id);
        private void ResetPasses() { _dmPass.Reset(); _friendPass.Reset(); _channelPass.Reset(); _memberPass.Reset(); _postPass.Reset(); }
        private void AddDms(IEnumerable<DmInfo> page, IDiscordBackend b) { foreach (var d in page) Dms.Add(d); DmsDone = b.DmsDone; UnreadDms = Dms.Count(d => d.Unread); }
        /// <summary>
        /// A read over the shown `list`: the whole list once `pass` proved it (`ListPass`), else laid over it (`Overlay`: rows update and move,
        /// none leaves — a row missing from a window may sit outside it). A first read never replaces the stored list: Discord renders a window.
        /// </summary>
        private static List<T> Reconcile<T>(IList<T> list, ListWindow<T> window, ListPass<T> pass, string scope, Func<T, string> key)
        {
            KeepAvatars(list, window, key);
            return pass.Add(scope, window) ?? Overlay(list, window, key, window.AtTop, window.AtEnd);
        }
        /// <summary>
        /// A fresh row without a picture takes the shown row's (same key): desktop rows carry none of their own, the cache rules fill them per
        /// read and miss at times; replaced, the picture went grey until the next cache scan (`Refill`). As `MessagePager.Keep` for messages and
        /// `KeepOccupants` for voice.
        /// </summary>
        internal static void KeepAvatars<T>(IEnumerable<T> list, IEnumerable<T> window, Func<T, string> key)
        {
            if (!typeof(IAvatarRow).IsAssignableFrom(typeof(T))) return;
            var shown = new Dictionary<string, IAvatarRow>(StringComparer.Ordinal);
            foreach (var r in list) { var k = key(r); if (k != null && r is IAvatarRow a && !string.IsNullOrEmpty(a.AvatarUrl) && !shown.ContainsKey(k)) shown[k] = a; }
            foreach (var r in window)
                if (r is IAvatarRow a && string.IsNullOrEmpty(a.AvatarUrl) && key(r) is string k && shown.TryGetValue(k, out var s) && !ReferenceEquals(s, a)) a.AvatarUrl = s.AvatarUrl;
        }
        /// <summary>
        /// A DM the app just made or reopened (`ok:&lt;id&gt;`) is not in our list yet: read the list (Home shows it) so its row and title exist.
        /// Discord sorts DMs by last message, else channel id: one made just now (its snowflake ≤ 60 s old) is first there, whatever window the
        /// read caught; a closed DM opened again keeps its place.
        /// </summary>
        private async Task KnowDm(IDiscordBackend b, string made)
        {
            if (!made.StartsWith("ok:")) return;
            var id = made.Substring(3);
            if (Dms.Any(d => d.Id == id)) return;
            MergeDms(await b.DmsAsync(false), b);
            if (Snowflake.Time(id) is DateTime t && DateTime.Now - t < TimeSpan.FromSeconds(60)) BumpDm(id);
        }

        /// <summary>
        /// A DM list window (a read, a page, the poll's rendered list) over the shown list by `Reconcile`; stored when it changed or a pass proved
        /// the list (a DM closed in Discord leaves the stored list too).
        /// </summary>
        private void MergeDms(ListWindow<DmInfo> read, IDiscordBackend b, bool poll = false)
        {
            if (read == null || !read.Readable) return;
            ListsFor(b); if (Dms.Count == 0) Sync(Dms, Cached<DmInfo>(b, "dms"), d => d.Id);   // a window over nothing would replace the stored list
            var changed = Sync(Dms, Reconcile(Dms, read, _dmPass, "dms", d => d.Id), d => d.Id);
            if (!poll) AddDms(new DmInfo[0], b);
            if (changed || _dmPass.Proved) Save(b, "dms", Dms, d => d.Id);
        }
        /// <summary>
        /// Discord orders DMs by last activity, but renders the list only while Home is open: between list reads a DM that got a message (its
        /// badge rose, a new row in the open one, your send) moves to the top here as it does there. Same instance; unknown ids change nothing.
        /// The next list read puts Discord's own order first (`MergeDms`).
        /// </summary>
        private void BumpDm(string id)
        {
            var i = -1; for (var x = 0; x < Dms.Count; x++) if (Dms[x].Id == id) { i = x; break; }
            if (i <= 0) return;
            Dms.Move(i, 0);
            if (Data is IDiscordBackend b) Save(b, "dms", Dms, d => d.Id);
        }
        /// <summary>
        /// Discord puts only your friends into a group and says nothing about the rest (a dm.creategroup with one friend and one non-friend made a group of two):
        /// the group row's member count read back; fewer than `expected` → `partial` with the counts.
        /// </summary>
        private async Task GroupShort(IDiscordBackend b, string made, int expected)
        {
            if (!made.StartsWith("ok:")) return;
            var id = made.Substring(3);
            var row = Dms.FirstOrDefault(d => d.Id == id);
            var n = (await b.DmsAsync(false)).FirstOrDefault(d => d.Id == id)?.MemberCount ?? 0;   // the count only: a merge here put Discord's order back over the new group's top place
            if (row != null && n > 0) row.MemberCount = n;
            if (n <= 0 || n >= expected) return;
            _outcome = "partial"; Status = F("LOCDiscordBridge_Msg_GroupShort", n, expected);
        }
        /// <summary>A DM closed or a group left: gone from the list and the stored list; the open one leaves for Home (Discord does the same).</summary>
        private async Task ForgetDm(IDiscordBackend b, string id)
        {
            var d = Dms.FirstOrDefault(x => x.Id == id); if (d != null) Dms.Remove(d);
            Save(b, "dms", Dms, x => x.Id);
            if (_openConversation != "@me/" + id) return;
            // Discord Desktop stays on a DM it just closed: Home first (it then shows Friends), never the closed DM again (owner: a closed DM never
            // opens); the close's own answer stays the status
            var said = Status;
            if (KeyOf(await b.PathAsync()) == "@me/" + id) await b.GoHomeAsync();
            Home(true); if (IsFriendsPath(await OpenLandedAsync(b, "@me/"))) ShowPanel("friends", true);   // as Home's button: Discord shows the Friends page or another DM
            if (KeyOf(await b.PathAsync()) != "@me/" + id) Status = said;
        }
        private void BumpOpenDm() { var key = OpenConversation ?? ""; if (key.StartsWith("@me/")) BumpDm(key.Substring(4)); }
        /// <summary>Every channel row read, as Discord renders them (Channels shows the same rows).</summary>
        private readonly List<ChannelInfo> _allChannels = new List<ChannelInfo>();
        private void ClearChannels() { _allChannels.Clear(); _channelPass.Reset(); Channels.Clear(); ClearForum(); }
        private void ClearForum() { Posts.Clear(); OpenForum = null; _postPass.Reset(); }
        /// <summary>
        /// A live read of the server shown over its known list (`Reconcile`: Discord renders a window of its sidebar, scrolled down it has no top
        /// rows; the stored list once shrank to the window and the top channels were gone). Another server's read replaces it.
        /// </summary>
        private void ShowLiveChannels(ListWindow<ChannelInfo> live, IDiscordBackend b)
        {
            if (live == null || !live.Readable) return;
            var server = ServerOf(live) ?? OpenGuildId;
            var same = _allChannels.Count > 0 && ServerOf(_allChannels) == server;
            if (same) { RekeyRooms(_allChannels, live); RekeyRooms(_channelPass.Rows, live); }
            var proven = _channelPass.Add(server, live);
            SetChannels(proven ?? (same ? Overlay(_allChannels, live, c => c.Id, live.AtTop, live.AtEnd) : live), b); SaveChannels(b);
        }
        /// <summary>
        /// `window` laid over `list`: the window's rows replace theirs and go in at its top (`atTop`), its bottom (`atEnd`) or its first row the
        /// list holds (none: below the list, Discord's lists read top-down); every other row stays where it was. Both edges = the window is the
        /// whole list. Removals are `ListPass`'s.
        /// </summary>
        internal static List<T> Overlay<T>(IList<T> list, IList<T> window, Func<T, string> key, bool atTop = false, bool atEnd = false)
        {
            var rows = window.GroupBy(key).Select(g => g.Last()).ToList();
            if (atTop && atEnd) return rows;
            if (rows.Count == 0) return list.ToList();
            var ids = new HashSet<string>(rows.Select(key));
            var at = atTop ? 0 : atEnd ? list.Count : -1;
            if (at < 0) for (var i = 0; i < list.Count; i++) if (ids.Contains(key(list[i]))) { at = i; break; }
            if (at < 0)
            {   // right for a list scrolled past its known part; the same rows under another id form (desktop label:/category: vs the web's ids) show twice
                if (list.Count > 0 && rows.Count >= 3) Logger.Info($"[lists] overlay shares nothing: {typeof(T).Name} {list.Count} ({Shapes(list, key)}) + {rows.Count} ({Shapes(rows, key)})");
                at = list.Count;
            }
            return list.Take(at).Where(x => !ids.Contains(key(x))).Concat(rows).Concat(list.Skip(at).Where(x => !ids.Contains(key(x)))).ToList();
        }
        /// <summary>
        /// Threads with a known parent right under it (after its other threads, in their order), in its group. The rail draws a thread under the
        /// row above it, and an overlaid window moves rows: a desktop sidebar read scrolled elsewhere put forum posts under another forum of the
        /// same group (owner, Playnite server, "Other"). A thread read without a parent (its parent scrolled out) takes the known one by id.
        /// </summary>
        internal static IList<ChannelInfo> ThreadsUnderParents(IList<ChannelInfo> list, IEnumerable<ChannelInfo> known)
        {
            var parentOf = new Dictionary<string, string>();
            foreach (var c in known ?? Enumerable.Empty<ChannelInfo>()) if (c.IsThread && IsSnowflake(c.ParentId) && c.Id != null) parentOf[c.Id] = c.ParentId;
            foreach (var t in list) if (t.IsThread && !IsSnowflake(t.ParentId) && t.Id != null && parentOf.TryGetValue(t.Id, out var p)) t.ParentId = p;
            var parents = list.Where(c => !c.IsThread && !c.IsCategory && c.Id != null).GroupBy(c => c.Id).ToDictionary(g => g.Key, g => g.First());
            var moving = list.Where(c => c.IsThread && c.ParentId != null && parents.ContainsKey(c.ParentId)).ToList();
            if (moving.Count == 0) return list;
            var placed = new HashSet<ChannelInfo>(moving);
            var output = new List<ChannelInfo>(list.Count);
            foreach (var r in list)
            {
                if (placed.Contains(r)) continue;
                output.Add(r);
                if (r.IsThread || r.IsCategory) continue;
                foreach (var t in moving.Where(t => t.ParentId == r.Id)) { t.CategoryId = r.CategoryId; t.CategoryName = r.CategoryName; output.Add(t); }
            }
            return output;
        }
        /// <summary>An id's form without the name in it: snowflake, label:, category:, name:.</summary>
        private static string Shape(string id) => string.IsNullOrEmpty(id) ? "none" : id.All(char.IsDigit) ? "snowflake" : id.IndexOf(':') > 0 ? id.Substring(0, id.IndexOf(':') + 1) : "other";
        private static string Shapes<T>(IEnumerable<T> rows, Func<T, string> key) => string.Join(",", rows.GroupBy(r => Shape(key(r))).Select(g => g.Key + " " + g.Count()));
        /// <summary>The channel list becomes `page` in place: a row that did not change keeps its instance (the list does not re-template it), so the
        /// stored list followed by the live read, or a re-read, changes on screen only what Discord changed.</summary>
        private void SetChannels(IList<ChannelInfo> page, IDiscordBackend b)
        {
            page = ThreadsUnderParents(page, _allChannels);
            var old = _allChannels.GroupBy(c => c.Id).ToDictionary(g => g.Key ?? "", g => g.First());
            for (var i = 0; i < page.Count; i++) if (page[i].IsThread) page[i].LastThread = i + 1 == page.Count || !page[i + 1].IsThread;
            var all = page.GroupBy(c => c.Id).Select(g => g.Last()).Select(c =>
            {
                if (!old.TryGetValue(c.Id ?? "", out var o)) return c;
                if (c.IsVoice && !ReferenceEquals(o, c)) KeepOccupants(o.Users, c.Users);
                return Same(o, c) ? o : c;
            }).ToList();
            // a group Discord collapsed since the last read: its channels as they were, for an expand's first paint (same server: desktop group
            // ids are names)
            if (ServerOf(_allChannels) == ServerOf(all))
                for (var i = 0; i < _allChannels.Count; i++)
                if (_allChannels[i].IsCategory && !_allChannels[i].Collapsed && all.Any(c => c.Id == _allChannels[i].Id && c.Collapsed)) Tuck(_allChannels[i].Id, _allChannels.GetRange(i + 1, SegmentEnd(_allChannels, i) - i - 1));
            _allChannels.Clear(); _allChannels.AddRange(all);
            Sync(Channels, all, c => c.Id);
            ChannelsDone = b.ChannelsDone; UpdateVoiceUsers();
        }
        /// <summary>`target` becomes `items` in place (unchanged rows keep their instance); true when anything changed.</summary>
        internal static bool Sync<T>(ObservableCollection<T> target, IList<T> items, Func<T, string> key) where T : class
        {
            // a key twice in `items` was inserted twice (the search below starts at i): every server shown twice until the next read
            var unique = items.GroupBy(key).Select(g => g.First()).ToList();
            if (unique.Count < items.Count) { Repeated(typeof(T).Name, items.Count - unique.Count); items = unique; }
            var changed = false; var want = new HashSet<string>(items.Select(key));
            for (var i = target.Count - 1; i >= 0; i--) if (!want.Contains(key(target[i]))) { target.RemoveAt(i); changed = true; }
            for (var i = 0; i < items.Count; i++)
            {
                var k = key(items[i]); var j = -1;
                for (var x = i; x < target.Count; x++) if (key(target[x]) == k) { j = x; break; }
                if (j < 0) { target.Insert(i, items[i]); changed = true; continue; }
                if (j != i) { target.Move(j, i); changed = true; }
                if (!Same(target[i], items[i])) { target[i] = items[i]; changed = true; }
            }
            while (target.Count > items.Count) { target.RemoveAt(target.Count - 1); changed = true; }
            return changed;
        }
        private static readonly HashSet<string> _repeatedLogged = new HashSet<string>();
        private static void Repeated(string kind, int n) { if (_repeatedLogged.Add(kind)) Logger.Warn($"[lists] {n} repeated keys in a {kind} read"); }
        /// <summary>Stored pins, then the live read: in place, so equal rows stay put. Reactions learn their message id (the pills toggle).</summary>
        private void ShowPins(List<MessageInfo> pins) { foreach (var m in pins) { foreach (var r in m.Reactions) r.MessageId = m.Id; Emojify(m); Own(m); } Sync(Pinned, pins, m => m.Id); }
        /// <summary>
        /// A forum's cards: the stored ones at once (`posts/&lt;g&gt;/&lt;c&gt;`, per account), then each live page over them (`Reconcile`).
        /// </summary>
        private void ShowStoredPosts(IDiscordBackend b, string forum) { _postPass.Reset(); var stored = Cached<PostInfo>(b, "posts/" + forum); foreach (var p in stored) Picture(p); Sync(Posts, stored, p => p.Id); }
        private void AddPosts(ListWindow<PostInfo> page, IDiscordBackend b)
        {
            foreach (var p in page) Picture(p);
            PostsDone = b.PostsDone;
            if (OpenForum == null || !page.Readable) return;
            if (Sync(Posts, Reconcile(Posts, page, _postPass, OpenForum, p => p.Id), p => p.Id) || _postPass.Proved) Save(b, "posts/" + OpenForum, Posts, p => p.Id);
        }
        /// <summary>
        /// The card's reaction as an image, as message pills get theirs. A thumbnail's signed link expires within hours (Discord Desktop shows its
        /// cached copy); one not in Discord's HTTP cache yet (the card just rendered there) waits for a scan, and `Refill` re-draws its card.
        /// </summary>
        private void Picture(PostInfo p)
        {
            if (!string.IsNullOrEmpty(p.ThumbnailUrl) && !ChromiumCache.Shared.HasImage(p.ThumbnailUrl)) { _thumbsWaiting.Add(p.ThumbnailUrl); ChromiumCache.Shared.RefreshSoon("posts"); }
            if (p.Reaction == null) return;
            if (!string.IsNullOrEmpty(p.Reaction.ImageUrl)) LearnEmoji(p.Reaction); else p.Reaction.ImageUrl = Emoji.ImageOf(p.Reaction.Emoji, CustomEmoji);
        }
        private readonly HashSet<string> _thumbsWaiting = new HashSet<string>();
        private void RefillThumbnails()
        {
            if (_thumbsWaiting.Count == 0) return;
            var ready = new HashSet<string>(_thumbsWaiting.Where(ChromiumCache.Shared.HasImage)); if (ready.Count == 0) { ChromiumCache.Shared.RefreshSoon("posts"); return; }
            _thumbsWaiting.ExceptWith(ready);
            for (var i = 0; i < Posts.Count; i++) if (ready.Contains(Posts[i].ThumbnailUrl ?? "")) Posts[i] = Posts[i];   // a Replace re-templates the card
            if (ready.Contains(OpenPostCard?.ThumbnailUrl ?? "")) { var c = OpenPostCard; OpenPostCard = null; OpenPostCard = c; }
        }
        private void AddFriends(IEnumerable<FriendInfo> page, IDiscordBackend b) { var rows = page.ToList(); Rekey(Friends, rows, f => f.Id, f => f.Username, (f, id) => f.Id = id); Append(Friends, rows, f => f.Id); FriendsDone = b.FriendsDone; N(nameof(OnlineFriends)); N(nameof(FriendsCaption)); }
        private static string MemberKey(MemberInfo m) => m.Id ?? m.Name;
        /// <summary>A member-list window (a page, the poll's panel rows) of conversation `key` over the shown list (`MergeWindow`); stored when it changed or a pass proved the list.</summary>
        private void MergeMembers(ListWindow<MemberInfo> window, string key, IDiscordBackend b)
        {
            MembersDone = b.MembersDone;
            if (window == null || !window.Readable || key == null) return;
            RekeyMembers(_memberPass.Rows, window);
            if (Sync(Members, MergeWindow(Members, window, _memberPass, key), MemberKey) || _memberPass.Proved) Save(b, "members/" + key, Members, m => m.Id);
        }
        /// <summary>
        /// Pages can overlap after a scroll or pager reset. The fresh row wins by id; an equal row keeps its instance.
        /// </summary>
        private static void Append<T>(ObservableCollection<T> list, IEnumerable<T> page, Func<T, string> key) where T : class =>
            Sync(list, list.Concat(page).GroupBy(key).Select(g => g.Last()).ToList(), key);
        /// <summary>
        /// Desktop rows are keyed `user:&lt;username&gt;` until the HTTP cache knows the user, then by the snowflake (the web's rows always are):
        /// a row so keyed, shown or read, takes the id the other list's row of that username carries, so the merge sees one person, not two.
        /// </summary>
        internal static bool Rekey<T>(IList<T> shown, IList<T> live, Func<T, string> id, Func<T, string> username, Action<T, string> set)
        {
            var ids = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            foreach (var r in shown.Concat(live)) if (IsSnowflake(id(r)) && !string.IsNullOrEmpty(username(r))) ids[username(r)] = id(r);
            if (ids.Count == 0) return false;
            var changed = false;
            foreach (var s in shown.Concat(live)) if (id(s) != null && id(s).StartsWith("user:") && ids.TryGetValue(id(s).Substring(5), out var fresh)) { set(s, fresh); changed = true; }
            return changed;
        }
        /// <summary>
        /// Desktop voice rooms are `label:&lt;name&gt;` until a join teaches the room its id (in memory, per Discord run): a stored or shown row and a
        /// read differing only so showed the room twice after a join (users, Auto/Desktop), the poll's swap was never stored and a restart read
        /// `label:` again. A `label:` voice row takes the id of the one id-keyed voice room of that name on either side; two such rooms → nothing.
        /// Threads alike (no href on desktop; an open teaches the id): the stored `label:` row with its old badge and the read's id row both
        /// showed after a server switch (owner). A thread also needs the same parent when both sides know it.
        /// </summary>
        internal static void RekeyRooms(IList<ChannelInfo> shown, IList<ChannelInfo> live)
        {
            var all = shown.Concat(live).ToList();
            var rooms = all.Where(c => c.IsVoice && Digits(c.Id) && !string.IsNullOrEmpty(c.Name))
                .GroupBy(c => c.Name).Where(g => g.Select(c => c.Id).Distinct().Count() == 1).ToDictionary(g => g.Key, g => g.First().Id);
            var threads = all.Where(c => c.IsThread && Digits(c.Id) && !string.IsNullOrEmpty(c.Name)).GroupBy(c => c.Name).ToDictionary(g => g.Key, g => g.ToList());
            foreach (var c in all)
            {
                if (!(c.Id ?? "").StartsWith("label:") || c.Name == null) continue;
                if (c.IsVoice) { if (rooms.TryGetValue(c.Name, out var id)) c.Id = id; continue; }
                if (!c.IsThread || !threads.TryGetValue(c.Name, out var named)) continue;
                var ids = named.Where(t => !Digits(c.ParentId) || !Digits(t.ParentId) || t.ParentId == c.ParentId).Select(t => t.Id).Distinct().ToList();
                if (ids.Count == 1) c.Id = ids[0];
            }
        }
        private static bool Digits(string id) => !string.IsNullOrEmpty(id) && id.All(char.IsDigit);
        internal static void RekeyMembers(IList<MemberInfo> shown, IList<MemberInfo> live) => Rekey(shown, live, m => m.Id, m => m.ExactUsername, (m, id) => m.Id = id);
        /// <summary>
        /// A member window over `list`: a window that starts below its group's header belongs to the group of the row before its first known one
        /// (below the list when none is known), then `Reconcile` — a changed status, group or place is a move, never a departure.
        /// </summary>
        internal static List<MemberInfo> MergeWindow(IList<MemberInfo> list, ListWindow<MemberInfo> window, ListPass<MemberInfo> pass = null, string scope = null)
        {
            if (!window.Readable) return list.ToList();
            RekeyMembers(list, window); KeepAvatars(list, window, MemberKey);
            var keys = new HashSet<string>(window.Select(MemberKey));
            var at = -1; for (var i = 0; i < list.Count; i++) if (keys.Contains(MemberKey(list[i]))) { at = i; break; }
            var before = window.AtTop ? null : at > 0 ? list[at - 1] : at < 0 ? list.LastOrDefault() : null;
            var grouped = window.With(Grouped(window, before));
            return pass == null ? Overlay(list, grouped, MemberKey, grouped.AtTop, grouped.AtEnd) : Reconcile(list, grouped, pass, scope, MemberKey);
        }
        /// <summary>A page that starts below its group's header (scrolled away, or a page of its own) belongs to the group of the row before it.</summary>
        internal static List<MemberInfo> Grouped(IEnumerable<MemberInfo> page, MemberInfo before)
        {
            var cat = before == null ? null : before.IsCategory ? before.Name : before.CategoryName; var out_ = page.ToList();
            foreach (var m in out_) { if (m.IsCategory) cat = m.Name; else if (m.CategoryName == null) m.CategoryName = cat; else cat = m.CategoryName; }
            return out_;
        }

        // ---------- voice users ----------
        /// <summary>Voice channels of the open server, folded groups included.</summary>
        private IEnumerable<ChannelInfo> VoiceRooms => _allChannels.Where(c => c.IsVoice && !c.IsThread && !c.IsCategory);
        /// <summary>The voice channel you are in, when it is in the open server's list (bind ConnectedChannel.Id, .GuildId, .Name); null in a DM call.</summary>
        private ChannelInfo _connected; public ChannelInfo ConnectedChannel { get { return _connected; } private set { if (ReferenceEquals(_connected, value)) return; _connected = value; N(); } }
        private void UpdateVoiceUsers()
        {
            LearnOccupantNames();
            if (Voice.Participants.Count > 0)
            {   // DM call: the tiles are the truth (names, muted, deafened); voice channels use the sidebar rows below
                ConnectedChannel = null; UpdateElsewhere();
                ShowVoiceUsers(Voice.Participants, u => u.Speaking);
                return;
            }
            if (!Voice.Connected && _connected != null) LeftRoom(_connected.Id);
            UpdateElsewhere();   // after LeftRoom: the room just left still lists us until Discord re-renders it
            var text = Voice.ChannelText ?? "";
            // by the panel's link when the tier gives one (web: its text is "…Voice Connected<channel> / <server>", status words first), else by name
            var path = Voice.ChannelPath ?? ""; var cut = path.LastIndexOf('/');
            // desktop voice rows carry `label:` ids until the panel's link names them (VoiceIds): then the name
            var ch = !Voice.Connected ? null : (cut > 0 && path.StartsWith("/channels/") ? VoiceRooms.FirstOrDefault(c => c.Id == path.Substring(cut + 1)) : null)
                   ?? VoiceRooms.FirstOrDefault(c => (path.Length == 0 || path.StartsWith("/channels/" + c.GuildId + "/")) && (text == c.Name || text.StartsWith(c.Name + " ") || text.StartsWith(c.Name + "/")));
            ConnectedChannel = ch;
            ShowVoiceUsers(ch?.Users ?? new List<VoiceUser>(), u => u.Speaking || Voice.Speaking.Contains(u.Name));
        }
        /// <summary>Discord Desktop's speaking read without waiting for the call's voice poll (≥ 2 s apart): a DM call's rings (SpeakingRings, ~10 per
        /// second) onto its participants; a server room's row (`RoomSpeakingMs`) onto the joined room's occupants (the sidebar's, in place) and the shown rows.</summary>
        private void SpeakingRead(HashSet<string> on)
        {
            if (_desktop == null || VoiceBackend != _desktop || !Voice.Connected) { _roomSpeaking = null; return; }
            if (Voice.Participants.Count > 0)
            {
                foreach (var u in Voice.Participants) u.Speaking = on.Contains(u.Name);
                ShowVoiceUsers(Voice.Participants, u => u.Speaking);
                return;
            }
            var ch = ConnectedChannel; if (ch?.Users == null) return;
            _roomSpeaking = on; _roomSpeakingOf = ch.Id;
            foreach (var u in ch.Users) u.Speaking = on.Contains(u.Name);
            ShowVoiceUsers(ch.Users, u => on.Contains(u.Name));
        }
        /// <summary>The server room reader's last set: newer than a poll read that lands after it (the poll's occupants of that room take it).</summary>
        private HashSet<string> _roomSpeaking; private string _roomSpeakingOf;
        private void RoomSpeakingOver(ChannelInfo known, List<VoiceUser> read)
        {
            if (read == null || _roomSpeaking == null || !Voice.Connected || known.Id != _roomSpeakingOf || ConnectedChannel?.Id != known.Id) return;
            foreach (var u in read) u.Speaking = _roomSpeaking.Contains(u.Name);
        }
        /// <summary>
        /// The same people in the same order: their state is written onto the shown rows (they notify), so a speaking ring or a mute badge
        /// changes without re-templating the list; else the rows are replaced. Shown rows are copies: the read's instances are the channel
        /// row's occupants, which the next poll compares against (`SameUsers`). Speaking was once set on those shared instances, so the shown
        /// row (the same instance) compared equal and nothing redrew; the voice-room path compared names and speaking only (a mute never showed).
        /// </summary>
        private void ShowVoiceUsers(List<VoiceUser> users, Func<VoiceUser, bool> speaking)
        {
            if (users.Count != VoiceUsers.Count || users.Where((u, i) => VoiceUsers[i].Name != u.Name).Any())
            {
                // per-person state read from a menu stays with the person: by id (a room shows the server nickname, a call tile the username), else by name
                var kept = new Dictionary<string, VoiceUser>(StringComparer.Ordinal);
                foreach (var v in VoiceUsers) { kept[v.Name ?? ""] = v; if (v.UserId != null) kept["id:" + v.UserId] = v; }
                Replace(VoiceUsers, users.Select(u =>
                {
                    var r = new VoiceUser { Name = u.Name, Speaking = speaking(u), Muted = u.Muted, Deafened = u.Deafened, Streaming = u.Streaming, AvatarUrl = OwnFace(u), Label = u.Label, NameColor = u.NameColor };
                    r.UserId = u.UserId ?? OwnId(u) ?? IdOfUsername(u.Name);   // DM tiles name the handle
                    if (r.UserId != null && kept.TryGetValue("id:" + r.UserId, out var was) || kept.TryGetValue(u.Name ?? "", out was)) { r.LocalMuted = was.LocalMuted; r.Volume = was.Volume; }
                    StampUserVoice(r, StoredVoice); StampEffect(r); return r;
                }));
                UpdateCallAvatars();
                return;
            }
            for (var i = 0; i < users.Count; i++)
            {
                var shown = VoiceUsers[i]; var u = users[i];
                shown.Speaking = speaking(u); shown.Muted = u.Muted; shown.Deafened = u.Deafened; shown.Streaming = u.Streaming; shown.Label = u.Label;
                var face = OwnFace(u); if (!string.IsNullOrEmpty(face)) shown.AvatarUrl = face;   // a read never blanks an avatar the row has
                if (shown.UserId == null) shown.UserId = OwnId(u);
                if (u.NameColor != null) shown.NameColor = u.NameColor;
                StampUserVoice(shown, StoredVoice); StampEffect(shown);
            }
        }
        /// <summary>A voice row's avatar; your own row without one (no cache rule named you: an unlearned server nickname, no message of yours
        /// cached) takes the account's (MyAvatar), by `IsMe` only.</summary>
        private string OwnFace(VoiceUser u) =>
            !string.IsNullOrEmpty(u.AvatarUrl) || MyAvatar == "" || !IsMe(u.Name, u.UserId, ConnectedChannel?.GuildId) ? u.AvatarUrl : MyAvatar;
        /// <summary>
        /// Your own voice row's user id when the read gave none: a web room shows a default avatar as `discord.com/assets/&lt;hash&gt;.png` (no id in
        /// it) and your display name, not your username (seen: an account alone in a room had an id, beside another none). The voice tier's account id,
        /// by `IsMe` only.
        /// </summary>
        private string OwnId(VoiceUser u)
        {
            if (u.UserId != null) return u.UserId;
            var handle = AccountOf(VoiceBackend); var id = handle == null ? null : _cache?.UserIdOf(handle);
            return id != null && IsMe(u.Name, null, ConnectedChannel?.GuildId) ? id : null;
        }
        /// <summary>
        /// We left: our own row goes from the channel's occupants. The sidebar that lists them is not rendered everywhere (Home, a DM), so the
        /// stored row kept us "in" it. Ours = the one occupant `IsMe` takes for us (by id, else the name we show in that server; a namesake: nothing removed).
        /// </summary>
        private void LeftRoom(string id)
        {
            var room = _allChannels.FirstOrDefault(c => c.Id == id); if (room?.Users == null) return;
            var mine = room.Users.Where(u => IsMe(u.Name, u.UserId, room.GuildId)).ToList(); if (mine.Count != 1) return;
            var fresh = Clone(room); fresh.Users = room.Users.Where(u => !ReferenceEquals(u, mine[0])).ToList();
            _allChannels[_allChannels.IndexOf(room)] = fresh; Swap(Channels, room, fresh);
        }

        // ---------- IsOpen ----------
        /// <summary>Open flags notify in place: selecting a row keeps its menu state and rendered content.</summary>
        private bool _marking;
        private void MarkOpen()
        {
            if (_marking) return; _marking = true;
            try
            {
                Mark(Servers, IsOpenRow, s => s.IsOpen, (s, v) => s.IsOpen = v);
                foreach (var d in Dms) d.IsOpen = IsOpenRow(d);   // DmInfo raises IsOpen: in place
                Mark(Posts, IsOpenRow, p => p.IsOpen, (p, v) => p.IsOpen = v);
                for (var i = 0; i < _allChannels.Count; i++)
                {
                    var c = _allChannels[i]; var want = IsOpenRow(c); if (c.IsOpen == want) continue;
                    c.IsOpen = want;
                }
            }
            finally { _marking = false; }
        }
        private bool IsOpenRow(object row)
        {
            var ch = SnowflakeChannel(_openForum ?? _openConversation);
            switch (row)
            {
                case ServerInfo s: return s.Id != null && s.Id == OpenServer?.Id;
                case DmInfo d: return d.Id != null && _openConversation == "@me/" + d.Id;
                case ChannelInfo c: return ch != null && c.Id == ch;
                case PostInfo p: return ch != null && p.Id == ch;
                default: return false;
            }
        }
        /// <summary>A row just added to a list: its flag set in place, before any view built a container for it.</summary>
        private void Stamp(object row)
        {
            StampNotify(row);
            var open = IsOpenRow(row);
            switch (row) { case ServerInfo s: s.IsOpen = open; break; case DmInfo d: d.IsOpen = open; break; case ChannelInfo c: c.IsOpen = open; break; case PostInfo p: p.IsOpen = open; break; }
        }
        private static void Mark<T>(ObservableCollection<T> list, Func<T, bool> open, Func<T, bool> get, Action<T, bool> set) where T : class
        {
            for (var i = 0; i < list.Count; i++)
            {
                var want = open(list[i]); if (get(list[i]) == want) continue;
                set(list[i], want);
            }
        }

        private static void Replace<T>(ObservableCollection<T> target, IEnumerable<T> items) { target.Clear(); foreach (var i in items) target.Add(i); }

        // ---------- cached lists (discord_cache.db, per account) ----------
        /// <summary>The backend's account; before it was read this run, the one it had last time.</summary>
        private string AccountOf(IDiscordBackend b) => b == null ? null : (b == _desktop ? DesktopAccount : WebAccount) ?? _cache?.Account(b.Name);
        private List<T> Cached<T>(IDiscordBackend b, string kind) where T : class
        {
            try { return _cache?.List<T>(AccountOf(b), kind) ?? new List<T>(); } catch (Exception ex) { Logger.Debug("[bridge] cached " + kind + ": " + ex.Message); return new List<T>(); }
        }
        private void Save<T>(IDiscordBackend b, string kind, IEnumerable<T> items, Func<T, string> id)
        {
            if (_cache == null) return;
            var account = AccountOf(b); if (string.IsNullOrEmpty(account)) return;
            var snapshot = CacheStore.Snapshot(account, kind, items, id);
            lock (_writeLock)
            {
                if (_pendingLists == null)
                {
                    var batch = _pendingLists = new Dictionary<(string, string), CacheStore.ListSnapshot>();
                    QueueWrite(() =>
                    {
                        List<CacheStore.ListSnapshot> ready;
                        lock (_writeLock) { ready = batch.Values.ToList(); if (ReferenceEquals(_pendingLists, batch)) _pendingLists = null; }
                        _cache.PutLists(ready);
                    });
                }
                _pendingLists[(account, kind)] = snapshot;
            }
        }
        /// <summary>SQLite commits (each an fsync) run off the UI thread, in order; RunAsync awaits them, so a command reads what the one before stored.
        /// They ran on the UI thread every poll (the account handles twice) and delayed every await resuming there.</summary>
        private void Write(Action a)
        {
            lock (_writeLock) { _pendingLists = null; QueueWrite(a); }
        }
        private void QueueWrite(Action a)
        {
            _writes = _writes.ContinueWith(_ =>
            {
                try { a(); } catch (Exception ex) { HistoryStats = F("LOCDiscordBridge_Msg_HistoryError", ex.Message); Logger.Debug("[bridge] cache write: " + ex.Message); }
            }, TaskScheduler.Default);
        }
        internal Task CacheWrites { get { lock (_writeLock) return _writes; } }
        private Task _writes = Task.CompletedTask; private readonly object _writeLock = new object(); private string _storedWeb, _storedDesktop;
        private Dictionary<(string, string), CacheStore.ListSnapshot> _pendingLists;
        /// <summary>Lists shown belong to one account: another account's (a mode switch with two logins) are dropped before anything is kept or added.</summary>
        private void ListsFor(IDiscordBackend b)
        {
            var account = AccountOf(b); if (account == _listsAccount) return;
            var switched = _listsAccount != null;
            if (switched) { _notifyLevels.Clear(); _notifyFlags.Clear(); Servers.Clear(); ForgetFolders(); ForgetColumn(); ForgetBadges(); Dms.Clear(); Friends.Clear(); SetNewDmFriends(new FriendInfo[0]); NewDmFor(null); ClearChannels(); Members.Clear(); ResetPasses(); QuickReactions.Clear(); OpenGuildId = null; }
            _listsAccount = account;
            // the other account's lists as last stored, at once (a mode flip left the server list empty until a refresh); the poll's column
            // follow (`FollowColumn`) reads it live where Discord's differs; until one live read lands the poll asks it (`_serversLive`)
            if (!switched) return;
            SetServers(Cached<ServerInfo>(b, "servers"), b); AddDms(Cached<DmInfo>(b, "dms"), b);
            // friends too: nothing reads them outside Discord's Friends page (the list stayed empty until the Friends button was pressed again)
            if (!FriendsTabAdd) { Sync(Friends, StoredFriends(b, FriendsTabs.Parse(_friendsTab)), f => f.Id); N(nameof(FriendsCaption)); }
            SetNewDmFriends(Cached<FriendInfo>(b, "friends"));
        }
        private string _listsAccount;
        /// <summary>Channels are kept under the server's id: a desktop `name:` key becomes the id once it is known (the channels' own links carry it).</summary>
        private void SaveChannels(IDiscordBackend b)
        {
            var g = _allChannels.Select(c => c.GuildId).FirstOrDefault(x => !string.IsNullOrEmpty(x) && x.All(char.IsDigit)) ?? GuildKey(OpenGuildId);
            if (g == null) return;
            Save(b, "channels/" + g, _allChannels, c => c.Id);
            // rows with ids (the web's, threads included) are facts for both tiers: a desktop thread without href opens by its stored name
            if (_cache == null || !IsSnowflake(g)) return;
            var rows = _allChannels.Where(c => IsSnowflake(c.Id)).Select(c => new CacheStore.ChannelRow { Id = c.Id, Guild = IsSnowflake(c.GuildId) ? c.GuildId : g, ParentId = IsSnowflake(c.ParentId) ? c.ParentId : null, Name = string.IsNullOrEmpty(c.Name) ? null : c.Name, Kind = string.IsNullOrEmpty(c.Kind) ? null : c.Kind }).ToList();   // the list's kind (a web thread row is `typeThread_` before any other rule): the store's channels carry it
            if (rows.Count > 0) Write(() => _cache.PutChannels(rows));
        }
        /// <summary>
        /// The sidebar of server `g` as last stored, before Discord is asked: an open into another server switches the channel list with it
        /// (the live list follows: `ReadChannelsAsync`). False when that server's list shows already.
        /// </summary>
        private bool ShowStoredServer(IDiscordBackend b, string g)
        {
            if (g == null || g == "@me") return false;
            Home(false);
            if (g == OpenGuildId || g == GuildKey(OpenGuildId)) return false;
            ListsFor(b); var cached = Cached<ChannelInfo>(b, "channels/" + GuildKey(g));
            OpenGuildId = g; ForgetCategories(); ClearForum(); SetChannels(cached, b); _channelPass.Reset();
            return true;
        }
        /// <summary>The live channel page replaces the stored display snapshot; an unreadable list keeps it.</summary>
        private async Task ReadChannelsAsync(IDiscordBackend b, string g) { ShowLiveChannels(await b.ChannelsAsync(g, false), b); _steps?.Mark("channels"); }
        /// <summary>
        /// A channel, else a thread or forum post by its id (a follow or the history names one by the page's id): desktop thread rows carry no
        /// href and the switcher lists no unfollowed post, so `OpenPostAsync` takes over (stored card / thread name → its forum or server → its row).
        /// </summary>
        private async Task<bool> OpenChannelOrPostAsync(IDiscordBackend b, string g, string c)
        {
            if (await b.OpenChannelAsync(g, c)) return true;
            if (!IsSnowflake(c)) return false;
            // a channel the list shows as one was refused for another reason (a sleeping page): the post search would only add ~7 s
            if (Channels.Any(x => x.Id == c && x.Kind != "thread")) return false;
            Logger.Info($"[bridge] {g}/{c}: no channel row → opened as a post");
            return await b.OpenPostAsync(g, c);
        }
        private string StoredGuild(string channel) { try { return _cache?.GuildOf(channel); } catch { return null; } }
        private string GuildKey(string id) => id != null && id.StartsWith("name:") ? AllServers.FirstOrDefault(s => s.Name == id.Substring(5) && s.Id.All(char.IsDigit))?.Id ?? id : id;
        /// <summary>The web session's server rows carry exact ids, names and icons: stored for both tiers (desktop server ids and icons from them).</summary>
        private void LearnServers(IDiscordBackend b)
        {
            if (b != _web || _cache == null) return;
            var known = AllServers.Where(s => s.Id != null && s.Id.All(char.IsDigit)).ToList();
            try { Write(() => { foreach (var s in known) _cache.PutServer(s.Id, s.Name, s.IconUrl); (_desktop as DesktopBackend)?.Seed(); }); }
            catch (Exception ex) { Logger.Debug("[bridge] learn servers: " + ex.Message); }
        }
        private static void Swap<T>(ObservableCollection<T> list, T old, T fresh) where T : class { var i = list.IndexOf(old); if (i >= 0) list[i] = fresh; }
        private static ChannelInfo Clone(ChannelInfo c) => new ChannelInfo { IsOpen = c.IsOpen, Id = c.Id, GuildId = c.GuildId, Name = c.Name, Label = c.Label, IsVoice = c.IsVoice, Kind = c.Kind, ParentId = c.ParentId, CategoryId = c.CategoryId, CategoryName = c.CategoryName, Collapsed = c.Collapsed, Unread = c.Unread, Mentions = c.Mentions, Users = c.Users, LastThread = c.LastThread, Muted = c.Muted, NotifyLevel = c.NotifyLevel, IsListed = c.IsListed, SectionStart = c.SectionStart };
        private static bool SameUsers(List<VoiceUser> a, List<VoiceUser> b) =>
            a.Count == b.Count && a.Where((u, i) => u.Name == b[i].Name && u.Muted == b[i].Muted && u.Deafened == b[i].Deafened && u.Speaking == b[i].Speaking && u.Streaming == b[i].Streaming
                                                    && (u.AvatarUrl ?? "") == (b[i].AvatarUrl ?? "")).Count() == a.Count;   // an avatar the cache resolved later
        /// <summary>
        /// A fresh occupant read never blanks what the shown one resolved (as `MessagePager.Keep` for rows): desktop occupants carry no avatar of
        /// their own, the cache rules fill them per read and miss at times (a name two cached users share). By name, only when one shown occupant
        /// has it.
        /// </summary>
        internal static void KeepOccupants(List<VoiceUser> was, List<VoiceUser> now)
        {
            if (was == null || now == null || was.Count == 0) return;
            foreach (var u in now)
            {
                if (!string.IsNullOrEmpty(u.AvatarUrl) && u.UserId != null) continue;
                var same = was.Where(w => w.Name == u.Name).Take(2).ToList(); if (same.Count != 1) continue;
                if (string.IsNullOrEmpty(u.AvatarUrl)) u.AvatarUrl = same[0].AvatarUrl;
                if (u.UserId == null) u.UserId = same[0].UserId;
                if (u.NameColor == null) u.NameColor = same[0].NameColor;
            }
        }

        /// <summary>
        /// A cache scan learned something (`ChromiumCache.Learned`): shown DMs, friends and members still without an avatar get the cache rules
        /// again (desktop rules, no UIA; web rows carry their URLs) and a resolved row is re-set so it re-templates; MyAvatar while unknown.
        /// Messages: `Recomplete`.
        /// </summary>
        internal void Refill()
        {
            RefillThumbnails(); AccountAvatar(true);
            if (!(_desktop is DesktopBackend d)) return;
            Refill(Dms, x => !string.IsNullOrEmpty(x.AvatarUrl) ? x.AvatarUrl : x.AvatarUrls.Count > 0 ? "stack" : null, r => d.Fill(r));
            Refill(Friends, x => x.AvatarUrl, r => DesktopBackend.Fill(r));
            Refill(Members, x => x.AvatarUrl, r => DesktopBackend.Fill(r));
        }
        /// <summary>
        /// The open conversation's rows resolved an author not seen before: the lists showing people learn it too. A 1:1 DM's partner = the one
        /// author of its rows who is not me (two people write there: exact), at once; friends, members and the other DMs through `Refill`.
        /// </summary>
        private void FromMessages()
        {
            var authors = _shown.All.Where(m => !m.IsSystem && !string.IsNullOrEmpty(m.AuthorId) && !string.IsNullOrEmpty(m.AvatarUrl)).ToList();
            if (authors.All(m => _authorsUsed.Contains(m.AuthorId))) return;
            foreach (var m in authors) _authorsUsed.Add(m.AuthorId);
            var me = MyId(); var key = OpenConversation ?? "";
            if (me != null && key.StartsWith("@me/") && Dms.FirstOrDefault(x => x.Id == key.Substring(4)) is DmInfo dm && !dm.IsGroup && string.IsNullOrEmpty(dm.AvatarUrl))
            {
                var other = authors.Where(m => m.AuthorId != me).GroupBy(m => m.AuthorId).ToList();
                if (other.Count == 1) dm.AvatarUrl = other[0].First().AvatarUrl;
            }
            Refill();
        }
        private readonly HashSet<string> _authorsUsed = new HashSet<string>();
        private static void Refill<T>(ObservableCollection<T> list, Func<T, string> face, Action<List<T>> fill) where T : class
        {
            var blank = list.Where(x => string.IsNullOrEmpty(face(x))).ToList(); if (blank.Count == 0) return;
            fill(blank);   // in place: the rows raise their avatar
        }
    }
}

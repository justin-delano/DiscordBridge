using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading.Tasks;

namespace DiscordBridge
{
    /// <summary>Discord Desktop (UIA) as a backend. UIA calls are synchronous and slow → always off the UI thread.</summary>
    public sealed partial class DesktopBackend : IDiscordBackend
    {
        private readonly DesktopDiscord _d;
        public DesktopBackend(DesktopDiscord d)
        {
            _d = d;
            _d.GuildLearned += (id, name) => { try { C.Store?.PutServer(id, name, null); } catch { } };
            Bg(() => { Seed(); return true; });   // a SQLite read: on the worker, ahead of the first attach, never on Playnite's UI thread
        }
        /// <summary>The word pack (Discord's Local Storage read for the locale, ~5 MB, and the pack's JSON) on the worker, ahead of every read that uses it.</summary>
        public Task LoadWordsAsync(string packDir, Selectors fallback) => Bg(() => { _d.LoadWords(packDir, fallback); return true; });
        /// <summary>Server id ↔ name pairs from discord_cache.db (either tier learned them): server ids, icons and switches work before a server was opened this run.</summary>
        public void Seed() { foreach (var s in C.Store?.Servers() ?? new List<CacheStore.ServerRow>()) _d.KnowGuild(s.Id, s.Name); }
        public DesktopDiscord Desktop => _d;

        public string Name => "desktop";
        // Caps.Pins: the popout opened by a posted click (a UIA Invoke on its button took focus and activated Discord's window).
        // Caps.Images: UIA exposes no image URL (avatars aria-hidden, attachments a Button "Image"); they come from Discord's own HTTP cache (ChromiumCache).
        // Messaging = posted input through the ghost (DesktopDiscord.Actions): a posted click focuses the composer, posted characters type, Enter sends.
        public const Caps Supported = Caps.Read | Caps.Images | Caps.Friends | Caps.Posts | Caps.Members | Caps.Voice | Caps.ToggleReaction | Caps.Poll | Caps.MentionLinks | Caps.Polls | Caps.Volume
                                    | Caps.Send | Caps.Reply | Caps.Edit | Caps.Delete | Caps.RemoveAttachment | Caps.NewReaction | Caps.MarkRead | Caps.Pin | Caps.Pins | Caps.Reactors | Caps.ServerEmojis | Caps.Devices | Caps.StartDm | Caps.Camera | Caps.GroupDm | Caps.Presence | Caps.Attach | Caps.Stickers | Caps.MarkUnread | Caps.Forward | Caps.AddFriend | Caps.Threads | Caps.UserVoice | Caps.Notify | Caps.DmManage | Caps.Folders | Caps.Soundboard | Caps.Favorites;
        public Caps Caps => Supported;
        public bool Has(Caps c) => (Caps & c) == c;
        /// <summary>Installed or running: any control may (re)launch and attach; see DesktopDiscord.EnsureAttached.</summary>
        public bool Available => DesktopDiscord.IsInstalledOrRunning;
        public bool Running => DesktopDiscord.IsRunning;
        /// <summary>Playnite start: attach, restarting Discord once for the occlusion switch (`DesktopDiscord.AttachAtStart`); on the worker, so no poll attaches meanwhile.</summary>
        public Task<bool> AttachAtStartAsync() => Bg(() => _d.AttachAtStart());
        /// <summary>Dispose UIA on its worker after its queued reads, without inheriting a canceled command.</summary>
        public Task DisposeAsync() { StopRoom(); return Abort.CleanupAsync(() => Bg(() => { _d.Dispose(); return true; })); }
        public void ShowWindow(bool show) { if (show) _d.Restore(); else _d.Minimize(); }
        /// <summary>The plugin reads from Discord Desktop: a minimized/tray window is parked off-screen so its tree stays live (DesktopDiscord.Park).</summary>
        /// <summary>Returns "wait <ms queued> run <ms>" for the VM's slow-poll line.</summary>
        public Task<string> KeepLiveAsync(bool on) { var q = Stopwatch.StartNew(); return Bg(() => { var w = q.ElapsedMilliseconds; _d.KeepLive(on); return $"wait {w} run {q.ElapsedMilliseconds - w}"; }); }
        /// <summary>
        /// An action on one message: its row paged into the tree first when Discord trimmed it (`BringRow`, as the web tier pages up), and
        /// Discord back at the newest messages after it (the poll reads what is rendered there). Not while a popout stays open on it (reactors).
        /// </summary>
        private Task<T> OnRow<T>(string id, System.Func<T> f) => Bg(() =>
        {
            var paged = _d.BringRow(id);
            try { return f(); }
            finally { if (paged && !_d.PopoutOpen()) _d.JumpToPresent(); }
        });
        /// <summary>Every UIA call runs on one worker thread, in order: the timer poll and a command's reads never share `_win` at once.</summary>
        private static Task<T> Bg<T>(System.Func<T> f)
        {
            var tcs = new TaskCompletionSource<T>(TaskCreationOptions.RunContinuationsAsynchronously);
            var ct = Abort.Current;   // the command's: a cut command's queued reads never start, a running one stops at its next wait
            var poll = Abort.IsPoll;
            var command = ct.CanBeCanceled && !poll;
            if (command) System.Threading.Interlocked.Increment(ref _commandsWaiting);
            Worker.Add(() =>
            {
                if (command) System.Threading.Interlocked.Decrement(ref _commandsWaiting);
                if (ct.IsCancellationRequested) { tcs.SetCanceled(); return; }
                Abort.Current = ct; Abort.IsPoll = poll;
                try
                {   // a press refused for a held modifier ends the command, also when a catch on the way swallowed it (`NoModifier`)
                    using (var input = new DesktopDiscord.InputScope()) { var r = f(); if (input.Refused) throw new ModifierHeldException("desktop"); tcs.SetResult(r); }
                }
                catch (Exception ex) { if (Abort.Is(ex)) tcs.SetCanceled(); else tcs.SetException(ex); }
                finally { Abort.Current = default; Abort.IsPoll = false; }
            });
            return tcs.Task;
        }
        /// <summary>A navigation on the worker, logged as "[perf] desktop &lt;what&gt; wait &lt;queued ms&gt; run &lt;ms&gt;: &lt;marks&gt;" (what it waited behind, where its time went).</summary>
        private Task<bool> Nav(string what, Func<bool> f)
        {
            var q = Stopwatch.StartNew();
            return Bg(() =>
            {
                var w = q.ElapsedMilliseconds; _d.BeginMarks(); var ok = false;
                try { ok = f(); return ok; }
                finally { _d.Perf($"desktop {what} {(ok ? "ok" : "failed")} wait {w} run {q.ElapsedMilliseconds - w}: {_d.EndMarks()}"); }
            });
        }
        private static readonly System.Collections.Concurrent.BlockingCollection<Action> Worker = StartWorker();
        /// <summary>A command's worker calls queued behind the running one: a poll gives way between its steps (it waited up to 1 s in front of a click).</summary>
        private static int _commandsWaiting;
        private static void YieldToCommand() { if (System.Threading.Volatile.Read(ref _commandsWaiting) > 0) throw new OperationCanceledException("the poll gives way to a command"); }
        private static System.Collections.Concurrent.BlockingCollection<Action> StartWorker()
        {
            var q = new System.Collections.Concurrent.BlockingCollection<Action>();
            new System.Threading.Thread(() => { foreach (var a in q.GetConsumingEnumerable()) a(); }) { IsBackground = true, Name = "DiscordBridge desktop" }.Start();
            return q;
        }

        public Task<bool> IsLoggedInAsync() => Bg(() => DesktopDiscord.IsRunning);
        public Task<string> AccountAsync() => Bg(() => _d.Account()?.Item2);
        public Task<HealthInfo> HealthAsync() => Bg(() =>
        {
            var h = new HealthInfo { LoggedIn = DesktopDiscord.IsRunning, InApp = _d.IsAttached };
            if (!h.LoggedIn) h.Problems.Add("Discord Desktop not running");
            else if (!_d.IsAttached) h.Problems.Add("Discord Desktop window not reachable (UIA)");
            return h;
        });
        public Task<bool> GoHomeAsync() => Nav("home", () => _d.GoHome());
        public Task<string> PathAsync() => Bg(() => _d.CurrentPath());
        /// <summary>Virtualized lists page by scrolling the last rendered row into view (UIA ScrollItemPattern, no focus); the pager keeps what was seen and reports Done when a page adds nothing.</summary>
        private sealed class Pager<T>
        {
            private readonly HashSet<string> _seen = new HashSet<string>();
            public bool Done { get; private set; }
            /// <summary>`again` re-reads without scrolling: rows a scroll reveals render late (the member list's end arrives from Discord's server
            /// after the scroll), so an empty "more" keeps re-reading for up to 2.5 s before the list counts as finished (owner: the
            /// last set of members never loaded; one 0.7 s retry was not enough).</summary>
            public List<T> Take(bool more, bool paged, List<T> rows, System.Func<T, string> id) => Take(more, paged, new ListWindow<T>(rows), id, null);
            /// <summary>The whole rendered window (seen rows too: they anchor it in the list); Done once a page adds nothing or the bottom shows.</summary>
            public ListWindow<T> Take(bool more, bool paged, ListWindow<T> rows, System.Func<T, string> id, System.Func<ListWindow<T>> again)
            {
                if (!more) { _seen.Clear(); Done = false; }
                var fresh = rows.Count(r => _seen.Add(id(r)));
                if (more && paged && fresh == 0 && again != null)
                    Wait.Until(() => (fresh = (rows = again()).Count(r => _seen.Add(id(r)))) > 0, 2500, 100);   // re-read until new rows show
                if (rows.AtEnd || more && (!paged || fresh == 0)) Done = true;
                return rows;
            }
            /// <summary>Rows read above the first page count as seen: a later "more" returns only rows below.</summary>
            public ListWindow<T> Saw(ListWindow<T> rows, System.Func<T, string> id) { foreach (var r in rows) _seen.Add(id(r)); return rows; }
        }
        private readonly Pager<ServerInfo> _servers = new Pager<ServerInfo>();
        private readonly Pager<ChannelInfo> _channels = new Pager<ChannelInfo>();
        private readonly Pager<DmInfo> _dms = new Pager<DmInfo>();
        private readonly Pager<FriendInfo> _friends = new Pager<FriendInfo>();
        private readonly Pager<MemberInfo> _members = new Pager<MemberInfo>();

        public Task<List<ServerInfo>> ServersAsync() => Bg(() => _servers.Take(false, false, Complete(_d.Servers()), s => s.Id));
        public Task<bool> OpenGuildAsync(string id) => Nav("guild.open", () => _d.OpenGuild(id));
        public Task<ListWindow<ChannelInfo>> ChannelsAsync(string guild, bool more) => Bg(() =>
            _channels.Take(more, !more || _d.PageSidebar(), Channels(), c => c.Id, Channels));
        private ListWindow<ChannelInfo> Channels() { var w = _d.ChannelsWindow(); Link(w); return w; }
        public bool ChannelsDone => _channels.Done;
        // a thread (its label learned this run, or stored as a thread) has no href: the href walk could never find it (5.5 s lost)
        public Task<bool> OpenChannelAsync(string g, string c) => Nav("ch.open", () => Label(c) != null || C.Store?.Channel(c)?.Kind == "thread" ? OpenPostIn(g, c) : _d.Open("/channels/" + g + "/" + c));
        public Task<bool> ToggleCategoryAsync(string g, string id) => Bg(() => _d.ToggleCategory(id));
        public Task<bool> ToggleFolderAsync(string folderId) => Bg(() => _d.ToggleFolder(folderId));
        public Task<List<ChannelInfo>> RenderedChannelsAsync(string g) => Bg(() => Link(_d.Channels()));
        /// <summary>The DM list exists only while Home is open; this never navigates (startup/refresh must not move the user's app) — `dms.list` calls GoHomeAsync first.</summary>
        public Task<ListWindow<DmInfo>> DmsAsync(bool more) => Bg(() =>
            _dms.Take(more, !more || _d.PageSidebar(), Dms(), d => d.Id, Dms));
        private ListWindow<DmInfo> Dms() { var w = _d.DmsWindow(); Complete(w); return w; }
        public bool DmsDone => _dms.Done;
        // desktop reads where Discord is scrolled: each window's edges come from its own scroller (`ScrollEdges`)
        public Task<ListWindow<ChannelInfo>> ChannelsAboveAsync(string guild) => Bg(() => { _d.SidebarAbove(); return _channels.Saw(Channels(), c => c.Id); });
        public Task<ListWindow<DmInfo>> DmsAboveAsync() => Bg(() => { _d.SidebarAbove(); return _dms.Saw(Dms(), d => d.Id); });
        public Task<ListWindow<FriendInfo>> FriendsAboveAsync(FriendsTab tab) => Bg(() => _friends.Saw(Friends(_d.FriendsAbove(tab)), f => f.Id));
        public Task<ListWindow<MemberInfo>> MembersAboveAsync() => Bg(() => _members.Saw(Members(_d.MembersAbove()), m => m.Id));
        private ListWindow<MemberInfo> Members(ListWindow<MemberInfo> w) { Complete(w); return w; }
        public Task<bool> OpenDmAsync(string id) => Nav("dm.open", () => _d.Open("/channels/@me/" + id));
        public Task<ListWindow<FriendInfo>> FriendsAsync(FriendsTab tab, bool more) => Bg(() =>
            _friends.Take(more, true, Friends(_d.Friends(tab, more)), f => f.Id, () => Friends(_d.Friends(tab, true))));
        private static ListWindow<FriendInfo> Friends(ListWindow<FriendInfo> w) { Complete(w); return w; }
        public bool FriendsDone => _friends.Done;
        // the Friends page names rows by username only: a user id (from the cache rules or the web's rows) opens by the username it belongs to
        public Task<bool> OpenFriendAsync(string id) => Nav("friend.open", () => _d.OpenFriend(ulong.TryParse(id, out _)
            ? C?.UserById(id)?.Username ?? C?.Store?.UserById(id)?.Username ?? id : id));
        private readonly Pager<PostInfo> _posts = new Pager<PostInfo>();
        public Task<ListWindow<PostInfo>> PostsAsync(string g, string c, bool more) => Bg(() => { var w = _d.Posts(g, c, more); Resolve(w); return _posts.Take(more, true, w, p => p.Id, null); });
        public bool PostsDone => _posts.Done;
        public Task<bool> OpenPostAsync(string g, string id) => Nav("post.open", () => OpenPostIn(g, id));
        private bool OpenPostIn(string g, string id)
        {
            // a post this run has not read (Discord keeps a forum's scroll, the card may never have rendered): its title from the stored forum lists,
            // else the thread's stored name and parent (channels table: the web's channel rows, thread searches) — a followed thread the sidebar shows by title
            // already open: pressing its row changes nothing; beside its forum: the full view. By path: the forum page keeps the last post's rows
            // in the tree (live: an open from the forum read them as open and stayed on the forum)
            if (_d.DocumentPath() == "/channels/" + g + "/" + id) return true;
            if (_d.PanelThread() == id) return _d.LeavePanel(true);
            var stored = C.Store?.ListsStartingWith<PostInfo>(MeHandle(), "posts/" + g + "/").FirstOrDefault(p => p.Id == id);
            var row = stored == null ? C.Store?.Channel(id) : null;
            var title = stored?.Title ?? (string.IsNullOrEmpty(row?.Name) ? null : row.Name);
            var label = Label(id) ?? (title == null ? null : "label:" + title);
            var forum = stored?.ChannelId ?? row?.ParentId;
            // from anywhere else: a card is pressed on its forum page (the forum first), a followed thread in its server's sidebar (the server first)
            var ok = _d.OpenPost(g, label ?? id) || label != null && (forum != null ? _d.Open("/channels/" + g + "/" + forum) : _d.OpenGuild(g)) && _d.OpenPost(g, label);
            // a thread of a text channel (no card, not in the sidebar): its parent's Threads popout, by its exact stored name
            if (!ok && title != null && forum != null && _d.RowsChannel() == forum) ok = _d.OpenListedThread(title, 3)?.EndsWith("/" + id) == true;
            if (ok && _d.PanelThread() != null) ok = _d.LeavePanel(true);   // a card opens the post beside its forum: its title shows it in full view
            if (ok && label != null) LearnThread(g, label, forum);
            return ok;
        }
        public Task<bool> OpenPostBesideAsync(string g, string forum, string id) => Nav("post.side", () =>
        {
            var stored = C.Store?.ListsStartingWith<PostInfo>(MeHandle(), "posts/" + g + "/").FirstOrDefault(p => p.Id == id);
            var label = Label(id) ?? (id.StartsWith("label:") ? id : null);
            var title = label?.Substring(6) ?? stored?.Title ?? C.Store?.Channel(id)?.Name;
            var ok = _d.OpenPostBeside(g, forum, label ?? id, string.IsNullOrEmpty(title) ? null : title);
            if (ok && label != null) LearnThread(g, label, forum);
            return ok;
        });
        public Task<bool> LeavePanelAsync(bool full) => Nav(full ? "post.full" : "post.close", () => _d.LeavePanel(full));
        /// <summary>A `label:` open landed: the page's id is that thread's (stored as a thread, so a ch.open by id takes the thread route next run too).</summary>
        private void LearnThread(string g, string label, string forum)
        {
            var path = _d.DocumentPath() ?? ""; var id = path.Substring(path.LastIndexOf('/') + 1);
            if (!path.StartsWith("/channels/" + g + "/") || id.Length == 0 || !id.All(char.IsDigit)) return;
            lock (_labels) _labels[id] = label;
            try { C.Store?.PutChannels(new[] { new CacheStore.ChannelRow { Id = id, Guild = g, ParentId = forum, Name = label.Substring(6), Kind = "thread" } }); } catch { }
        }

        public Task<List<MessageInfo>> MessagesAsync() => Bg(() => Complete(_d.Messages()));
        /// <summary>The rendered rows with what the caches give, without the IA2 image and role-color reads (0.1–0.9 s an open, 905 ms for one
        /// row seen): an open paints them at once, the poll after it reads the rest.</summary>
        public Task<List<MessageInfo>> RowsAsync() => Bg(() => Complete(_d.Messages(), reads: false));
        /// <summary>Paging through UIA ScrollItemPattern (scrollIntoView without focus): older = the oldest rendered row, members = the last rendered row. Done when a page adds nothing.</summary>
        public Task<List<MessageInfo>> OlderAsync() => Bg(() => Complete(_d.OlderMessages()));
        public Task<ListWindow<MemberInfo>> MembersAsync(bool more) => Bg(() =>
            _members.Take(more, true, Members(_d.Members(more)), m => m.Id, () => Members(_d.Members(false))));
        public bool MembersDone => _members.Done;
        public Task<bool> ShowMembersAsync(bool show) => Bg(() => { _membersChannel = null; return _d.ShowMembers(show); });   // the next poll reads the panel
        /// <summary>The popout read live (DesktopDiscord.PinnedLive); the pins list Discord last sent for the open channel (discord_cache.db) when the popout cannot be read.</summary>
        /// <summary>Avatars by username from Discord's HTTP cache (the modal has none in UIA).</summary>
        /// <summary>The app's picker: names and servers, no ids (the view-model takes ids and images from the store by name and server).</summary>
        public Task<List<EmojiInfo>> ServerEmojisAsync(IProgress<List<EmojiInfo>> found = null) => Bg(() => _d.ServerEmojis(found));
        /// <summary>
        /// The app's picker read (server packs: names, servers; ids only where the HTTP cache knows the sticker by name — a cell has no image in UIA or IA2 —, else `label:` ids) when this
        /// view has an editable message box, then Discord's packs from the HTTP caches; de-duped by id. Server stickers come only from the picker (a
        /// pack there is the server's whole pack): null when the picker did not open (no message box here, a forum post's box has no sticker
        /// button), so the view-model keeps its stored list and reads again at the next showing.
        /// </summary>
        public Task<List<StickerInfo>> StickersAsync() => Bg(() =>
        {
            var read = _d.ServerStickers(() => ChromiumCache.Shared.KnownServerStickers().Concat(C.Store?.ServerStickers() ?? new List<StickerInfo>()));
            if (read == null) return null;
            var ids = new HashSet<string>(read.Select(s => s.Id));
            var l = read.Concat(ChromiumCache.Shared.Stickers().Where(s => !s.IsServer && ids.Add(s.Id))).ToList();
            return l.Count == 0 ? null : l;
        });
        public Task<string> SendStickerAsync(StickerInfo sticker) => Bg(() => _d.SendSticker(sticker));
        public Task<string> FavoriteAsync(FavoriteTarget target, bool on) => Bg(() => _d.Favorite(target, on));
        public Task<List<ReactorInfo>> ReactorsAsync(string messageId, string emoji, IList<ReactorInfo> have) => OnRow(messageId, () =>
        {
            var rows = _d.Reactors(messageId, emoji, have);
            if (rows != null) foreach (var r in rows) r.AvatarUrl = C.AvatarUrl(C.UserByUsername(r.Username)?.Id);
            return rows;
        });
        public Task<List<MessageInfo>> PinnedAsync() => Bg(() => { var live = _d.PinnedLive(); if (live != null) return Complete(live); var ch = _d.RowsChannel(); return ch == null ? null : C.Store?.Pins(ch); });
        public Task<ComposerState> ComposerAsync() => Bg(() => _d.Composer());
        public Task<PollResult> PollAsync(string lastId, string guild) => PollAsync(lastId, guild, null);
        /// <summary>
        /// `early` gets the open conversation's rows (channel, tail, ids, recent) as soon as they are read, before voice, badges and lists (~450–600 ms
        /// of the 760 ms median poll in Playnite): a message shows that much sooner. The rows are complete and never touched here again.
        /// </summary>
        public Task<PollResult> PollAsync(string lastId, string guild, Action<PollResult> early) { var queued = Stopwatch.StartNew(); return Bg(() =>
        {
            var t = new Timer(); t.Note("wait", queued.ElapsedMilliseconds);   // behind a command's UIA work on the worker
            var rows = t.Step("msgs", () => _d.Messages());   // window-wide: a search/pins panel's rows of other channels can be among them → the channel is the majority's
            YieldToCommand();
            var msgs = Complete(rows, t);
            var channel = msgs.GroupBy(m => m.ChannelId).OrderByDescending(g => g.Count()).FirstOrDefault()?.Key;
            var tail = lastId == null ? msgs : msgs.Where(m => Snowflake.Compare(m.Id, lastId) > 0).ToList();
            var ids = msgs.Select(m => m.Id).ToList();
            early?.Invoke(new PollResult { ChannelId = channel, RenderedMessages = msgs.Count, Tail = tail, Ids = ids, Recent = msgs });
            YieldToCommand();
            var voice = t.Step("voice", () => FollowRoom(Complete(_d.Voice(t))));
            YieldToCommand();
            var composer = t.Step("composer", () => _d.Composer());
            // rendered sidebar rows only (no paging): unread badges and voice occupants stay live like on the web tier
            var channels = guild == null ? new List<UnreadRow>() : t.Step("channels", () => Link(_d.Channels()).Select(c => new UnreadRow { Id = c.Id, Unread = c.Unread, Mentions = c.Mentions, Users = c.IsVoice ? c.Users : null, Name = c.IsVoice || c.IsThread ? c.Name : null, Collapsed = c.IsCategory ? c.Collapsed : (bool?)null }).ToList());
            // the server column's mention badges (1.0.9266 exposes no plain unread there): ids as Servers() resolves them
            YieldToCommand();
            var servers = t.Step("servers", () => _d.ServerBadges());
            // the pills live inside Home's row, beside the server stack in the same column: a column read without servers (booting, restarting)
            // drew no pills yet either → absent pills say nothing (a startup burst: every cached DM recorded read, then each pill "rose")
            var pillsRead = false;
            var dms = t.Step("dms", () => _d.UnreadDmPills(out pillsRead));
            var path = t.Step("path", () => _d.DocumentPath());   // the URL: follows a call view or an empty channel, which render no rows
            // the open channel's server even without a sidebar link (a thread): its member-list pairs then count server-wide (voice occupants)
            var at = path == null ? Match.Empty : Regex.Match(path, @"^/channels/(\d+)/(\d+)");
            if (at.Success && C.ServerOf(at.Groups[2].Value) == null) { C.LinkChannel(at.Groups[2].Value, at.Groups[1].Value); C.FlushLinks(); _d.Note($"[desktop] channel {at.Groups[2].Value} linked to server {at.Groups[1].Value} (page path)"); }
            YieldToCommand();
            // Discord's member panel open = its rows render; closed = nothing to poll. A snapshot of a big server's panel costs ~200 ms: read on a
            // conversation change, else every `MembersPollMs` (status and who came online, not messages) — a panel the last read did not find (a 1:1
            // DM has none; the search for it cost 250–440 ms) every `MembersAbsentPollMs`; between reads the VM keeps what it has
            List<MemberInfo> members = null;
            var every = _membersShown ? DiscordBridgePlugin.Consts.MembersPollMs : DiscordBridgePlugin.Consts.MembersAbsentPollMs;
            if (channel != _membersChannel || path != _membersPath || _membersRead.ElapsedMilliseconds >= every)
            { members = t.Step("members", () => _d.MemberWindow(poll: true)); _membersChannel = channel; _membersPath = path; _membersShown = members.Count > 0; _membersRead.Restart(); }
            var away = msgs.Count > 0 && t.Step("present", () => _d.OlderWindow());
            var result = new PollResult { AwayFromPresent = away, LoggedIn = DesktopDiscord.IsRunning, Path = path, Me = MeName(), MemberList = members == null ? (bool?)null : members.Count > 0, Members = members?.Count > 0 ? Complete(members) : null, ChannelId = channel, Voice = voice, Composer = composer, RenderedMessages = msgs.Count,
                                    Tail = tail, Ids = ids, Recent = msgs, Channels = channels, Servers = servers, Dms = dms, DmPillsRead = pillsRead && servers.Count > 0, Timings = t.ToString(), Finished = Stopwatch.GetTimestamp() };
            // Home's rendered DM list and Friends tab, no scrolling: removals Discord shows reach the lists without a refresh
            if (path == "/channels/@me" || path?.StartsWith("/channels/@me/") == true)
            {
                var dmList = t.Step("dm list", Dms);
                if (dmList.Readable) result.DmWindow = dmList;
                if (path == "/channels/@me")
                {
                    var shown = t.Step("friends", _d.ShownFriendsWindow);
                    if (shown.Tab != null && shown.Rows.Readable) { result.FriendsWindow = Friends(shown.Rows); result.FriendsTab = shown.Tab; }
                }
            }
            result.Timings = t.ToString(); result.Finished = Stopwatch.GetTimestamp();
            return result;
        }); }
        private string _membersChannel, _membersPath; private bool _membersShown; private readonly Stopwatch _membersRead = Stopwatch.StartNew();
        /// <summary>"name ms" per step, for the VM's slow-poll line (BridgeLog lives in Plugin\).</summary>
        public sealed class Timer
        {
            private readonly System.Text.StringBuilder _s = new System.Text.StringBuilder();
            public T Step<T>(string name, System.Func<T> f) { var sw = System.Diagnostics.Stopwatch.StartNew(); try { return f(); } finally { _s.Append(name).Append(' ').Append(sw.ElapsedMilliseconds).Append(' '); } }
            public void Step(string name, System.Action f) => Step(name, () => { f(); return 0; });
            public void Note(string name, long ms) => _s.Append(name).Append(' ').Append(ms).Append(' ');
            public override string ToString() => _s.ToString().TrimEnd();
        }

        public Task<VoiceState> VoiceAsync() => Bg(() => FollowRoom(Complete(_d.Voice())));
        public Task<string> JoinVoiceAsync(ChannelInfo ch) => Bg(() => _d.JoinVoice(ch.Name, ch.Id != null && ch.Id.All(char.IsDigit) ? ch.Id : null, ch.GuildId));
        public Task<bool> LeaveVoiceAsync() => Bg(() => _d.Leave());
        public Task<bool> ToggleMuteAsync() => Bg(() => _d.ToggleMute());
        public Task<bool> ToggleDeafenAsync() => Bg(() => _d.ToggleDeafen());
        public Task<bool?> SetMuteAsync(bool on) => Bg(() => _d.SetSwitch("mute", on, "desktop mute"));
        public Task<bool?> SetDeafenAsync(bool on) => Bg(() => _d.SetSwitch("deafen", on, "desktop deafen"));
        public Task<bool> CallAsync() => Bg(() => _d.Call());
        public Task<bool> AnswerAsync() => Bg(() => _d.Answer());
        public Task<bool> DismissAsync() => Bg(() => _d.Dismiss());
        public Task<List<ShareSource>> ShareSourcesAsync() => Bg(() => _d.ShareSources());
        public Task<bool> ShareAsync(string id, bool audio) => Bg(() => _d.ShareSource(id));   // Discord Desktop has its own sound handling
        public Task<bool> StopShareAsync() => Bg(() => _d.StopShare());
        public Task<bool> CancelShareAsync() => Bg(() => _d.CancelShare());
        public Task<bool> WatchStreamAsync(string username) => Bg(() => _d.WatchStream(username));
        public Task<bool> FocusVideoAsync(string username, bool stream, bool on) => Bg(() => _d.FocusVideo(username, stream, on));
        public void LargeVideo(bool on) => _d.ParkLarge(on);
        public Task<bool> CallChatAsync(bool hide) => Bg(() => _d.CallChat(hide));
        public Task<List<VideoFeed>> VideosAsync() => Bg(() => _d.Videos());   // applied by the next poll's KeepLive (parked windows only)
        public Task<string> CameraAsync(bool on) => Bg(() => _d.Camera(on));
        public Task<List<DeviceInfo>> DevicesAsync(DeviceKind kind, string pick) => Bg(() => _d.Devices(kind, pick));
        /// <summary>Discord's own input / output level (its menu sliders, 0–100), the same controls the web tier drives.</summary>
        public Task<int?> VolumeAsync(bool output, int? set) => Bg(() => _d.Level(output, set));
        public Task<AudioMenu[]> AudioAsync() => Bg(() => _d.Audio());
        public Task<UserVoiceState> UserVoiceAsync(string name, string userId, bool? mute, int? volume, ChannelInfo room = null) => Bg(() => _d.UserVoice(name, mute, volume, room?.Name));
        public Task<NotifyState> NotifyAsync(string target, string mute, string level, string flag = null, bool on = false) => Bg(() => _d.Notify(target, mute, level, flag, on));
        public Task<List<SoundInfo>> SoundsAsync() => Bg(() => _d.Sounds());
        public Task<string> PlaySoundAsync(SoundInfo sound) => Bg(() => _d.PlaySound(sound));
        public Task<int?> SoundboardVolumeAsync(int? set) => Bg(() => _d.SoundboardVolume(set));

        /// <summary>The channel the VM has open, checked by the actions that act on whatever Discord shows (DesktopDiscord.ExpectedChannel).</summary>
        public void Expect(string channel) => _d.ExpectedChannel = channel;
        public Task<string> SendAsync(string text) => Bg(() => _d.Send(text));
        public Task<string> SendFilesAsync(string text, IList<string> paths) => Bg(() => _d.SendFiles(text, paths));
        public Task<string> ReplyAsync(string id, string text, bool ping = true) => OnRow(id, () => _d.Reply(id, text, ping));
        /// <summary>An existing pill toggles (the menu's quick reactions only add); a new one goes through the picker.</summary>
        public Task<string> ReactAsync(string id, string emoji) => OnRow(id, () => _d.ToggleReaction(id, emoji) ?? _d.React(id, emoji));
        public Task<string> EditAsync(string id, string text) => OnRow(id, () => _d.Edit(id, text));
        public Task<string> EditLastAsync(string text) => Bg(() => _d.EditLast(text));
        public Task<string> DeleteAsync(string id) => OnRow(id, () => _d.Delete(id));
        public Task<string> RemoveAttachmentAsync(string id, AttachmentInfo a) => OnRow(id, () => _d.RemoveAttachment(id, a));
        public Task<string> PinAsync(string id, bool pin) => OnRow(id, () => _d.Pin(id, pin));
        public Task<bool> MarkReadAsync(bool server) => Bg(() => _d.MarkRead(server));
        public Task<string> MarkUnreadAsync(string id) => OnRow(id, () => _d.MarkUnread(id));
        public Task<string> QuickReactAsync(string id, int slot) => OnRow(id, () => _d.QuickReact(id, slot));
        public QuickReactRead TakeQuickReactions() => _d.TakeQuickReactions();
        public Task<string> ForwardAsync(string id, ForwardTarget to, string text) => OnRow(id, () => _d.Forward(id, to, text));
        public Task<string> VotePollAsync(string id, IList<int> answers) => OnRow(id, () => _d.VotePoll(id, answers));
        public Task<string> UnvotePollAsync(string id) => OnRow(id, () => _d.UnvotePoll(id));
        public Task<string> PollViewAsync(string id, bool results) => OnRow(id, () => _d.PollView(id, results));
        public Task<List<ReactorInfo>> PollVotersAsync(string id, int answer, IList<ReactorInfo> have) => OnRow(id, () =>
        {
            var rows = _d.PollVoters(id, answer, have);
            if (rows != null) foreach (var r in rows) if (string.IsNullOrEmpty(r.AvatarUrl)) r.AvatarUrl = C.AvatarUrl(C.UserByUsername(r.Username)?.Id);
            return rows;
        });
        public Task<bool> OpenMentionAsync(string id, int index) => OnRow(id, () => _d.OpenMention(id, index));
        public Task<string> OpenThreadAsync(string id) => OnRow(id, () => _d.OpenThread(id));
        public Task<List<ChannelInfo>> ThreadsAsync(int pages) => Bg(() => _d.Threads(pages));
        public Task<string> OpenListedThreadAsync(string name, int pages) => Bg(() => _d.OpenListedThread(name, pages));
        public Task<bool> RevealSpoilerAsync(string id, int hidden) => OnRow(id, () => _d.RevealSpoiler(id, hidden));
        public Task<string> ReplyTargetAsync(string id) => OnRow(id, () => _d.ReplyTarget(id));
        public Task<bool> JumpToPresentAsync() => Bg(() => _d.JumpToPresent());
        /// <summary>The support bundle's tree (structure only) and the attached app's version.</summary>
        public Task<List<string>> DumpTreeAsync() => Bg(() => _d.DumpTree());
        public string AppVersion => _d.AppVersion;
        /// <summary>Anyone Discord's New Message modal lists (friends, server members): their DM, new or existing.</summary>
        public Task<string> StartDmAsync(string name) => Bg(() => _d.StartDm((name ?? "").Trim().TrimStart('@')));
        public Task<string> CreateGroupDmAsync(IList<string> names) => Bg(() => _d.CreateGroupDm(names));
        public Task<string> CloseDmAsync(string id) => Bg(() => _d.CloseDm(id));
        public bool TakeGoneDm(string id) => _d.TakeGoneDm(id);
        public Task<string> LeaveGroupAsync(string id) => Bg(() => _d.LeaveGroup(id));
        public Task<string> AddToDmAsync(string id, IList<string> names) => Bg(() => _d.AddToDm(id, names));
        public Task<string> RemoveFromGroupAsync(string id, string name) => Bg(() => _d.RemoveFromGroup(id, (name ?? "").Trim().TrimStart('@')));
        public Task<string> AddFriendAsync(string username) => Bg(() => _d.AddFriend(username));
        /// <summary>UIA shows no status mask: the presses, then Discord's stored settings (~6 s after a change on the app) confirm it.</summary>
        public async Task<string> SetStatusAsync(string status)
        {
            var r = await Bg(() => _d.SetStatus(status)); if (r != "clicked") return r;
            // what Discord shows first: the user panel's avatar names the status at once (Local Storage came later than 12 s in regression runs)
            if (await Bg(() => Wait.Until(() => _d.PanelStatus() == status, 4000, 250))) return "ok";
            // Chromium commits Local Storage in batches: read every 250 ms
            return await Task.Run(() => Wait.Until(() => Presence.Parse(LocalStorage.Read(VoiceStore.DesktopDir, "https://discord.com", "UserSettingsProtoStore-Cache"), DateTimeOffset.UtcNow.ToUnixTimeMilliseconds())?.Status == status, 12000, 250))
                ? "ok" : "unconfirmed";
        }
        public Task<string> SetCustomStatusAsync(string text) => Bg(() => _d.SetCustomStatus(text));
    }

    /// <summary>Discord ids are snowflakes: time-ordered, so numeric comparison orders messages.</summary>
    public static class Snowflake
    {
        public static int Compare(string a, string b)
        {
            a = a ?? ""; b = b ?? "";
            return a.Length != b.Length ? a.Length.CompareTo(b.Length) : string.CompareOrdinal(a, b);
        }
        /// <summary>Creation time (local): ms = (id &gt;&gt; 22) + Discord epoch. Null for anything that is not a snowflake.</summary>
        public static System.DateTime? Time(string id)
        {
            ulong v; if (!ulong.TryParse(id, out v)) return null;
            return System.DateTimeOffset.FromUnixTimeMilliseconds((long)(v >> 22) + 1420070400000L).LocalDateTime;
        }
    }
}

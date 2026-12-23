using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Playnite.SDK;

namespace DiscordBridge
{
    /// <summary>Refresh, the poll, following what Discord shows, health and web sync.</summary>
    public sealed partial class BridgeViewModel
    {
        /// <summary>
        /// The web session follows the desktop's open conversation before a web-only action on it. Refused for conversations the web
        /// session cannot address (desktop thread rows carry `label:` ids; `?` keys are unresolved), and verified by the web path afterward,
        /// so nothing is ever sent to whatever the web view happened to show. Nothing open = nothing to mirror.
        /// </summary>
        private async Task<bool> SyncWebAsync()
        {
            var key = OpenConversation;
            if (key == null) return true;
            if (key.EndsWith("?") || key.Contains("label:") || WebWouldJoin(key)) return false;
            if (KeyOf(await _web.PathAsync()) == key) return true;                              // already there (a message link's path ends in the message): no re-open (+0.7 s)
            using (Logger.Span("sync web"))
            {
                Aim(_web, key);
                var ok = key.StartsWith("@me/") ? await _web.OpenDmAsync(key.Substring(4)) : await _web.OpenChannelAsync(key.Split('/')[0], key.Split('/')[1]);
                return ok && await Wait.UntilAsync(async () => KeyOf(await _web.PathAsync()) == key, 3000);
            }
        }
        /// <summary>Handles of both sessions, read once each when they become reachable; a change of login clears them (LoggedIn flips, desktop restarts).</summary>
        private async Task ReadAccountsAsync()
        {
            try
            {
                if (WebUsable && WebAccount == null) WebAccount = await _web.AccountAsync();
                if (!WebUsable) WebAccount = null;
                if (_desktop != null && _desktop.Running && DesktopAccount == null) DesktopAccount = await _desktop.AccountAsync();
                if (_desktop == null || !_desktop.Running) DesktopAccount = null;
                if (_cache != null && WebAccount != null && WebAccount != _storedWeb) { var a = _storedWeb = WebAccount; Write(() => _cache.PutAccount("web", a)); }
                if (_cache != null && DesktopAccount != null && DesktopAccount != _storedDesktop) { var a = _storedDesktop = DesktopAccount; Write(() => _cache.PutAccount("desktop", a)); }
            }
            catch (Exception ex) { Logger.Debug("[bridge] accounts: " + ex.Message); }
        }
        /// <summary>
        /// MyAvatar when the poll carries none (the app: UIA exposes no image sources): the data tier's account username → its user (Discord's
        /// HTTP cache, else the store) → the avatar the identity rules give (no hash → Discord's default). Never by display name; a web value for
        /// the same account stays. Asked once per account, again after a cache scan learned something (`Refill`) while still unknown.
        /// </summary>
        private void AccountAvatar(bool learned)
        {
            var handle = Data == _web ? WebAccount : DesktopAccount; if (handle == null) return;
            bool Same(string a) => string.Equals(a, handle, StringComparison.OrdinalIgnoreCase);
            if (MyAvatar != "" && Same(_myAvatarOf) || !learned && Same(_myAvatarTried)) return;
            _myAvatarTried = handle;
            var c = ChromiumCache.Shared; var u = c.UserByUsername(handle); CacheStore.UserRow row;
            var url = u != null ? c.AvatarUrl(u.Id) : (row = _cache?.UserOf(handle)) != null ? ChromiumCache.AvatarUrl(row.Id, row.Avatar) : null;
            if (url != null) { _myAvatarOf = handle; MyAvatar = url; }
            else if (MyAvatar != "" && !Same(_myAvatarOf)) { _myAvatarOf = null; MyAvatar = ""; }   // another account's face never stands in
        }
        private string _myAvatarOf, _myAvatarTried;
        // ---------- full refresh ----------
        public Task RefreshListsAsync() => Work(RefreshListsCoreAsync);
        private async Task RefreshListsCoreAsync()
        {
            RefreshDesktopAvailable();
            if (_web != null && _web.Available) LoggedIn = await _web.IsLoggedInAsync();
            var b = Data;
            if (b == null || !b.Available) { Status = L("LOCDiscordBridge_Msg_NotLoggedIn") + (DesktopAvailable ? "" : L("LOCDiscordBridge_Msg_OrStartDesktop")); return; }
            // the lists as last seen at once (optimistic), each replaced by its live read; an empty read (desktop DMs outside Home) keeps them
            // each step's own time (a start showed one 0.6–1.2 s block on the UI thread somewhere in here): "[perf] refresh steps"
            var steps = new BridgeLog.Steps();
            ListsFor(b);
            ShowStoredQuickReactions(b); steps.Mark("account");
            // the stored lists are read (SQLite + JSON per row) off the UI thread; shown only where nothing arrived meanwhile
            var voice = VoiceBackend as IDiscordBackend; var kinds = new[] { DeviceKind.Input, DeviceKind.Output, DeviceKind.Camera };
            var needServers = Servers.Count == 0; var needDms = Dms.Count == 0;
            var stored = await Task.Run(() => Tuple.Create(needServers ? Cached<ServerInfo>(b, "servers") : null, needDms ? Cached<DmInfo>(b, "dms") : null,
                voice == null ? null : kinds.Select(k => Cached<DeviceInfo>(voice, "devices/" + k)).ToList()));
            steps.Mark("stored");
            if (Data == b)
            {
                if (stored.Item1 != null && Servers.Count == 0) SetServers(stored.Item1, b);
                if (stored.Item2 != null && Dms.Count == 0) AddDms(stored.Item2, b);
                if (stored.Item3 != null && VoiceBackend == voice) for (var i = 0; i < kinds.Length; i++) if (DevicesOf(kinds[i]).Count == 0) Replace(DevicesOf(kinds[i]), stored.Item3[i]);
            }
            steps.Mark("shown");
            await ReadServersAsync(b); steps.Mark("servers");
            var dms = await b.DmsAsync(false); steps.Mark("dms");
            MergeDms(dms, b); steps.Mark("merge");
            var cache = _cache; var stats = cache == null ? null : await Task.Run(() => { try { return cache.Stats(); } catch (ObjectDisposedException) { return null; } });   // its first count walks the messages table
            if (stats != null) SetHistoryStats(stats);
            steps.Mark("stats");
            Logger.Info("[perf] refresh steps: " + steps.Line);
            Status = F("LOCDiscordBridge_Msg_Loaded", b.Name, Servers.Count, Dms.Count) + (DmsDone ? "" : L("LOCDiscordBridge_Msg_More"));
        }

        // ---------- light poll: one round trip ----------
        private bool _polling, _notifiedLoggedOut;
        /// <summary>Completes when the running poll ends (a command's tail poll waits on it, not on a timer).</summary>
        private Task PollEnded => _pollEnded.Task;
        private TaskCompletionSource<bool> _pollEnded = Ended();
        private static TaskCompletionSource<bool> Ended() { var t = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously); t.SetResult(true); return t; }
        private int _loginMisses; private const int LoggedOutPolls = 3;   // ~6 s at the 2 s poll
        private IDiscordBackend _lastPollSource;
        private DateTime _serversRetryAt;
        /// <summary>The last `refresh` the poll queued for an empty server list (tests await it).</summary>
        internal Task ServersRetry { get; private set; }
        private string _unannounced;   // a background command of the poll's: queued without a "busy" Status
        public Task RefreshLightAsync() => Work(RefreshLightCoreAsync);
        private async Task RefreshLightCoreAsync()
        {
            if (_polling) return;
            Abort.Current = _lifetime.Token; Abort.IsPoll = true;   // a newer command cannot cut a poll; shutdown can
            _polling = true; _lastPollAt = DateTime.UtcNow; _pollEnded = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            VoiceStore.Shared.Follow(_desktop != null && VoiceBackend == _desktop);   // the stored voice settings of the tier carrying voice
            var sw = System.Diagnostics.Stopwatch.StartNew(); var phases = new System.Text.StringBuilder(); long mark = 0;
            void Phase(string name) { var now = sw.ElapsedMilliseconds; phases.Append(name).Append(' ').Append(now - mark).Append(' '); mark = now; }
            PollResult r = null; Task<bool> early = null;
            // minimized/tray trees are frozen: KeepLive is queued ahead of the read on the one worker and awaited after it (no UI round trip of its own)
            Task<string> keep = null; var shownRead = false;
            async Task Kept()
            {
                var k = keep; keep = null;
                if (k != null) phases.Append("(keeplive ").Append(await k).Append(") ");
                if (!shownRead) { shownRead = true; ReadDesktopShown(); }
            }
            try
            {
                RefreshDesktopAvailable();
                if (_desktop is DesktopBackend db && db.Running) keep = db.KeepLiveAsync(Mode != BackendMode.Web);
                await WebLikeDesktopAsync();
                if (_web != null && _web.Available && !LoggedIn) LoggedIn = await _web.IsLoggedInAsync();
                await ReadAccountsAsync();
                await WebCoverAsync();
                Phase("accounts");
                var b = Data;
                var deskStore = _desktop != null && b == _desktop;
                PresenceFrom((deskStore ? "desktop:" : "web:") + AccountOf(b));
                PresenceStore.Shared.Follow(deskStore);   // your status as the data tier's account stored it
                if (b != _lastPollSource) { _lastPollSource = b; ForgetBadges(); Logger.Info($"[bridge] poll source → {b?.Name ?? "none"} (mode={Mode} desktop={DesktopAvailable} running={_desktop?.Running} web={_web?.Available} loggedIn={LoggedIn})"); }
                if (b == null || !b.Available || !b.Has(Caps.Poll)) { if (UsingDesktop) Status = L("LOCDiscordBridge_Msg_DesktopNotRunning"); return; }
                ListsFor(b);   // a mode flip changes the account: its own lists before its badges
                // desktop rows arrive before the rest of the read (UI thread, in order ahead of the poll's own continuation); one landing after it is ignored
                var read = false;
                var handOver = new Progress<PollResult>(e => { if (read) return; phases.Append("(early ").Append(sw.ElapsedMilliseconds).Append(") "); early = EarlyRowsAsync(b, e); });
                r = await (b == _desktop && b is DesktopBackend dp ? dp.PollAsync(_shown.NewestId, OpenGuildId, ((IProgress<PollResult>)handOver).Report) : b.PollAsync(_shown.NewestId, OpenGuildId));
                read = true;
                var mergedEarly = early != null && await early;
                await Kept();
                Phase("read"); _steps?.Mark("poll read"); if (r.Finished != 0) phases.Append("(resume ").Append((System.Diagnostics.Stopwatch.GetTimestamp() - r.Finished) * 1000 / System.Diagnostics.Stopwatch.Frequency).Append(") ");   // UI thread busy → late
                if (b == _web)
                {
                    // A page that is still booting (a full navigation, e.g. opening a forum post without a sidebar link) has no home button / DM
                    // links yet and read as logged out ("logged out" 1.5 s after such a navigation). Only the login page itself, or
                    // LoggedOutPolls misses in a row, mean logged out; a single miss leaves everything as it was.
                    if (!r.LoggedIn && !(r.Path ?? "").StartsWith("/login") && ++_loginMisses < LoggedOutPolls) return;
                    LoggedIn = r.LoggedIn; if (!string.IsNullOrEmpty(r.Me)) MyName = r.Me;
                    if (!string.IsNullOrEmpty(r.MeAvatar)) { _myAvatarOf = WebAccount; if (r.MeAvatar != MyAvatar) MyAvatar = r.MeAvatar; }
                    if (!r.LoggedIn)
                    {
                        if (!_notifiedLoggedOut) { _notifiedLoggedOut = true; _api?.Notifications.Add(new NotificationMessage("discordbridge-login", L("LOCDiscordBridge_Notify_LoggedOut"), NotificationType.Error)); }
                        Status = L("LOCDiscordBridge_Msg_LoggedOut"); return;
                    }
                    _notifiedLoggedOut = false; _loginMisses = 0;
                }
                else if (!string.IsNullOrEmpty(r.Me)) MyName = r.Me;
                if (b != _web || string.IsNullOrEmpty(r.MeAvatar)) AccountAvatar(false);
                var wasRinging = Voice.IncomingCall && Voice.Ringing;
                Voice = Held(VoiceOnDesktop && _desktop.Running && b != _desktop ? await _desktop.VoiceAsync() : r.Voice);
                // a call that rings, not one that merely goes on in the open DM (after you left it, its panel offers Join: not an incoming call)
                if (Voice.IncomingCall && Voice.Ringing && !wasRinging) IncomingCall();
                await WebCallAudioAsync();
                ShowComposer(b, r.Composer);
                TotalMentions = r.HomeMentions;
                if (r.MemberList.HasValue) MemberListShown = r.MemberList.Value;
                ReconcileLists(b, r);

                var rose = new List<string>(); var unmatched = new HashSet<string>();
                foreach (var d in r.Dms)
                {
                    if (d.Id.StartsWith("name:")) { var one = OnlyOne(Dms.Where(x => x.Name == d.Id.Substring(5))); if (one == null) { unmatched.Add(d.Id.Substring(5)); continue; } d.Id = one.Id; }   // desktop pills: a display name, one exact DM or none
                    var known = Dms.FirstOrDefault(x => x.Id == d.Id);
                    var status = d.Status ?? known?.Status;   // a DM parked in the server column carries no status
                    if (known != null && (known.Unread != d.Unread || known.Mentions != d.Mentions || known.Status != status)) { known.Unread = d.Unread; known.Mentions = d.Mentions; known.Status = status; }   // the row notifies
                    if (BadgeDm(d)) rose.Add(d.Id);
                }
                for (var i = rose.Count - 1; i >= 0; i--) BumpDm(rose[i]);   // last first: several in one poll keep the order Discord renders them in
                if (b == _web) { if (r.Dms.Count > 0) UnreadDms = Dms.Count(d => d.Unread); }
                else { if (r.DmPillsRead) PillsRead(r.Dms, unmatched); UnreadDms = r.Dms.Count(d => !d.Id.StartsWith("name:")); }
                var foldersMoved = false; var serversRose = new List<ServerInfo>();
                foreach (var s in r.Servers)
                {
                    var known = Servers.FirstOrDefault(x => x.Id == s.Id); if (known == null) continue;
                    foldersMoved |= FolderMoved(known, s);
                    if (known.Unread != s.Unread || known.Mentions != s.Mentions) { known.Unread = s.Unread; known.Mentions = s.Mentions; }   // the row notifies (a same-instance replace never redrew: a read server kept its badge)
                    if (!known.IsFolder && ServerRose(known)) serversRose.Add(known);
                }
                if (foldersMoved) Save(b, "servers", ColumnOrder(), s => s.Id);
                FollowColumn(r.Servers);
                // the startup refresh can fail or read the column before Discord rendered it: a first run then shows nothing (→ refresh again,
                // DMs too), a later one the stored list, kept for good while the ids still match (→ the column read) — the poll sees servers,
                // nothing live was applied yet → read (throttled)
                if (!_serversLive && r.Servers.Count > 0 && DateTime.UtcNow >= _serversRetryAt && _serversFollow?.IsCompleted != false && ServersRetry?.IsCompleted != false)
                {
                    _serversRetryAt = DateTime.UtcNow.AddMilliseconds(DiscordBridgePlugin.Consts.EmptyServersRetryMs);
                    if (Servers.Count == 0)
                    {
                        Logger.Info($"[bridge] server list empty, the poll sees {r.Servers.Count}: refresh");
                        _unannounced = "refresh"; ServersRetry = RunAsync("refresh");
                    }
                    else FollowServers(null, $"server list stored, never read live ({Servers.Count} shown, {r.Servers.Count} polled)");
                }
                bool occupantsMoved = false, rowLearned = false; List<string> groupsMoved = null; var channelsTold = new HashSet<string>();
                foreach (var c in r.Channels)
                {
                    var known = _allChannels.FirstOrDefault(x => x.Id == c.Id) ?? RoomByName(c); if (known == null) continue;
                    if (CategoryMoved(known, c)) { (groupsMoved = groupsMoved ?? new List<string>()).Add(c.Id); continue; }
                    RoomSpeakingOver(known, c.Users);
                    HeldOccupants(known, c.Users);   // a join settling: you in the joined room before Discord lists you
                    if (c.Users != null) KeepOccupants(known.Users, c.Users);
                    var users = c.Users != null && !SameUsers(known.Users, c.Users);
                    var learned = known.Id.StartsWith("label:") && !c.Id.StartsWith("label:");   // a desktop room (a join) or thread (an open) learned its id: the row takes it
                    if (known.Unread == c.Unread && known.Mentions == c.Mentions && !users && !learned) { if (BadgeChannel(known)) channelsTold.Add(known.GuildId); continue; }
                    known.Unread = c.Unread; known.Mentions = c.Mentions; if (users) { known.Users = c.Users; occupantsMoved = true; }
                    // a new ChannelInfo instance: the lists re-template the row (ChannelInfo raises no PropertyChanged)
                    var fresh = Clone(known); if (learned) { fresh.Id = c.Id; occupantsMoved = rowLearned = true; }
                    var ai = _allChannels.IndexOf(known); _allChannels[ai] = fresh; Swap(Channels, known, fresh);
                    if (fresh.Id == OpenChannel?.Id) N(nameof(OpenChannel));   // the list selects by instance
                    if (BadgeChannel(fresh)) channelsTold.Add(fresh.GuildId);
                }
                // one mention raises its channel's badge and its server's: the channel's entry says more (the open server's rows only)
                foreach (var s in serversRose) if (!channelsTold.Contains(s.Id)) NotifyServer(s);
                if (occupantsMoved) UpdateVoiceUsers();
                if (rowLearned) SaveChannels(b);   // the stored list keeps the id: a later read over it saw `label:` and the id as two rows
                if (groupsMoved != null) await CategoriesMovedAsync(b, groupsMoved);   // toggled in Discord: its rendered rows (one read, only then)
                // The user switched conversation in Discord itself. Rows carry their channel (`chat-messages-<ch>-<mid>`, both tiers), so this
                // costs nothing per poll; both tiers carry the URL (desktop: the document's Value). No rows (empty channel, call view) → the path.
                var panel = BesideOf(b, r.Path);   // a post beside its forum: the post is the conversation, the forum's cards stay
                var pathKey = panel.post ?? KeyOf(r.Path);
                if (panel.post == null && r.ChannelId != null && IsForumKey(b, pathKey))
                {   // a forum renders no rows: what is rendered is the last post's view Discord keeps behind it (both tiers, live), never a switch
                    r.ChannelId = null; r.Tail = new List<MessageInfo>(); r.Recent = new List<MessageInfo>();
                }
                if (OpenConversation == null) { var d = $"nothing open: rows {r.ChannelId ?? "none"}, path {pathKey ?? "none"}, forum {OpenForum ?? "none"}, left {_leftChannel ?? "none"}"; if (d != _lastNothingOpen) { _lastNothingOpen = d; Logger.Info("[bridge] " + d); } }
                if (OpenConversation == null && OpenForum != null && pathKey == OpenForum) _openSeen = true;   // a forum renders no rows: its path is the evidence
                var settling = !_openSeen && DateTime.UtcNow - _openedAt < FollowGrace;    // our own open: Discord may still show what was open before
                if (OpenConversation != null && r.ChannelId != null && _openChannel == null && !(settling && r.ChannelId == _leftChannel)) _openChannel = r.ChannelId;   // `label:` keys learn their channel
                if (OpenConversation != null && OpenConversation.EndsWith("?") && pathKey != null && SnowflakeChannel(pathKey) == _openChannel) { ResolveOpen(pathKey); TouchConversation(pathKey, null); }
                if (PostBeside && !settling && panel.post == null && pathKey == OpenConversation) { Logger.Info("[bridge] follow: " + OpenConversation + " in full view"); ClearForum(); }   // Discord's panel title
                var elsewhere = (OpenConversation != null || OpenForum != null) && r.ChannelId != null && _openChannel != null && r.ChannelId != _openChannel;
                if (!elsewhere) _followCandidate = null;
                if (elsewhere)
                {   // a switch counts when the web URL names the rows' channel, or when two polls in a row see it; never while our own open settles
                    var confirmed = SnowflakeChannel(pathKey) == r.ChannelId || _followCandidate == r.ChannelId;
                    if (!settling) { if (confirmed) await FollowAsync(b, r, pathKey); else _followCandidate = r.ChannelId; }
                }
                else if (r.ChannelId == null && pathKey != null && OpenConversation != null && pathKey != OpenConversation && !OpenConversation.EndsWith("?"))
                {   // never while our own open settles: an open shows its target before Discord switched (OpenStoredFirstAsync)
                    if (!settling) await FollowAsync(b, r, pathKey);
                }
                else if (OpenConversation == null && OpenForum == null && (r.ChannelId != null && r.ChannelId != _leftChannel || r.ChannelId == null && pathKey != null))
                    await FollowAsync(b, r, pathKey);                                                        // nothing open yet (startup): show where Discord is
                else if (OpenConversation == null && r.ChannelId == null && pathKey != null && pathKey != OpenForum && !settling)
                    await FollowAsync(b, r, pathKey);                                                        // a forum shown, another page without rows (a forum, Friends)
                else if (OpenConversation != null)
                {
                    if (!mergedEarly && !await MergeOpenRowsAsync(b, r)) return;
                    await PresentOwedAsync(b, r);
                    DiscordBar(r.AwayFromPresent);
                    // Discord's member panel open: what it renders now (status, who came online, counts) replaces those rows; closed: no poll, the stored list stays
                    MembersFromPoll(b, r);
                }
            }
            catch (Exception ex) when (Abort.Is(ex)) { _changedDuringPoll = true; phases.Append("(gave way to a command) "); }   // read again once it ends
            catch (Exception ex) { Status = F("LOCDiscordBridge_Msg_UpdateFailed", ex.Message); }
            finally
            {
                try { await Kept(); } catch (Exception ex) { Logger.Debug("[bridge] keeplive: " + ex.Message); }   // a poll that ended early
                try { if (early != null) await early; } catch (Exception ex) { Logger.Debug("[bridge] early rows: " + ex.Message); }   // a read cut after its rows merged
                Phase("merge"); _polling = false; _pollEnded.TrySetResult(true); _lastPollAt = DateTime.UtcNow; ApplyPollClock();   // the floor counts from the end: a slow poll never runs back to back
                if (_changedDuringPoll) { _changedDuringPoll = false; DiscordChanged(); }
                if (sw.ElapsedMilliseconds >= 500) Logger.Info($"[perf] poll {sw.ElapsedMilliseconds} ms: {phases}({r?.Timings})");
                if (_pollAfter != null && r != null && !Busy)
                {   // the poll that completes an open: members, images and role colors arrive with it
                    Logger.Info($"[perf] poll after {_pollAfter}: started +{_pollAfterAt.ElapsedMilliseconds - sw.ElapsedMilliseconds} ms after the command, {sw.ElapsedMilliseconds} ms; members {Members.Count}, rows without avatar {Messages.Count(m => !m.IsSystem && string.IsNullOrEmpty(m.AvatarUrl))}, colored {Messages.Count(m => !string.IsNullOrEmpty(m.AuthorColor))}");
                    _pollAfter = null;
                }
            }
        }
        /// <summary>
        /// The desktop poll's rows, handed over before its voice, badge and list reads: merged at once when they are the open conversation's and no
        /// open of ours is settling; otherwise the full result decides (follows, forums). False = not merged.
        /// </summary>
        private async Task<bool> EarlyRowsAsync(IDiscordBackend b, PollResult e)
        {
            if (b != Data || OpenConversation == null || _openChannel == null || e.ChannelId != _openChannel) return false;
            if (!_openSeen && DateTime.UtcNow - _openedAt < FollowGrace) return false;
            await MergeOpenRowsAsync(b, e);
            return true;
        }
        /// <summary>The poll's rows into the open conversation: new rows, edits/reactions in place, vanished rows out, notifications, store. False = another conversation opened meanwhile.</summary>
        private async Task<bool> MergeOpenRowsAsync(IDiscordBackend b, PollResult r)
        {
            LearnNameColors(r.Recent.Concat(r.Tail));                                                // header role colors as read (before Merge carries shown ones)
            var polledKey = OpenConversation;                                                        // an open during the web fill below changes it: these rows stay this one's
            var newest = _shown.All.Select(m => ulong.TryParse(m.Id, out var v) ? v : 0UL).DefaultIfEmpty(0UL).Max();
            var fresh = r.Tail.Count > 0 ? _shown.Merge(Here(r.Tail)) : new List<MessageInfo>();
            var recent = r.Recent.Count > 0 ? Here(r.Recent) : new List<MessageInfo>();                // every rendered row, prepared once
            if (recent.Count > 0) MessagesLive = true;                                                // the page shows this conversation's rows
            var before = r.Recent.Count > 0 ? _shown.All.ToDictionary(m => m.Id, m => m) : null;
            if (r.Recent.Count > 0) _shown.Merge(recent);                                             // reactions / edits on rows already shown (in place)
            var changed = before == null ? new List<MessageInfo>() : _shown.All.Where(m => before.TryGetValue(m.Id, out var was) && !ReferenceEquals(was, m) && !fresh.Contains(m)).ToList();
            // temporary-id rows after the ack, deletions; another channel's rows in the window (a switch mid-read) never widen the range
            var elsewhereIds = new HashSet<string>(r.Recent.Concat(r.Tail).Where(m => m.ChannelId != null && m.ChannelId != _openChannel).Select(m => m.Id));
            DropVanished(elsewhereIds.Count == 0 ? r.Ids : r.Ids.Where(id => !elsewhereIds.Contains(id)).ToList());
            SyncMessages(fresh);
            Recomplete();
            if (b == _desktop) await FillFromWebAsync();                                             // what the app's rows lack, from the mirrored web session
            if (OpenConversation != polledKey) return false;   // another conversation opened meanwhile: its rows were filed under it (a user saw one DM's messages in another)
            NewMessageCount += fresh.Count;
            var incoming = fresh.LastOrDefault(m => !m.IsSystem && NotMine(m)); if (incoming != null) LatestMessage = incoming;   // author known and not us: never a guess
            NotifyRows(fresh);
            // the open DM shows no badge: a message that just arrived moves it up — never rows the open's first polls render (a click
            // moved a group to the top, the next list read put it back)
            if (fresh.Any(m => ulong.TryParse(m.Id, out var v) && v > newest && Snowflake.Time(m.Id) is DateTime t && DateTime.Now - t < TimeSpan.FromMinutes(2))) BumpOpenDm();
            if (fresh.Count + changed.Count > 0 && _cache != null && !OpenConversation.EndsWith("?")) Persist(OpenConversation, fresh.Concat(changed).ToList());
            return true;
        }
        /// <summary>Show what Discord shows now: the new key (poll path, else the backend's path, else unresolved `?`), its server's channels or the DM list, its rows at once.</summary>
        private string _lastNothingOpen;
        private async Task FollowAsync(IDiscordBackend b, PollResult r, string pathKey)
        {
            var ch = r.ChannelId;
            var key = ch == null || SnowflakeChannel(pathKey) == ch ? pathKey : null;
            if (key == null) { var p = KeyOf(Norm(await b.PathAsync())); if (SnowflakeChannel(p) == ch) key = p; }
            // a thread opened from a forum card has no selected link on desktop; its server from the list or the store (at startup nothing is open yet)
            if (key == null) key = (_allChannels.FirstOrDefault(c => c.Id == ch)?.GuildId ?? StoredGuild(ch) ?? OpenGuildId ?? "@me") + "/" + ch + "?";
            if (ch == null && IsForumKey(b, key)) { await FollowForumAsync(b, key); return; }
            var was = OpenConversation ?? OpenForum;
            var guessed = key == _guessKey; _guessKey = null;   // the store's rows of this conversation are on screen already (server switch): keep them, no flash; once (a later follow to it kept unfiltered rows)
            var forum = BesideOf(b, r.Path).forum; var cards = forum != null && forum != OpenForum;   // Discord's panel on a forum: the post beside it
            Logger.Info($"[bridge] follow {was} → {key}{(forum != null ? " beside " + forum : "")}{(guessed ? " (as guessed)" : "")}");
            OpenForum = forum; if (cards) ShowStoredPosts(b, forum);
            OpenConversation = key; Arrived(ch ?? SnowflakeChannel(key)); _openSeen = true;
            ShowStoredMembers(b, key); ShowStoredPins(key);
            var g = key.Split('/')[0];
            if (!guessed)
            {
                _shown = new MessagePager(MaxMessagesKept); Messages.Clear(); NewMessageCount = 0; HistoryDone = false;
                if (_cache != null && !key.EndsWith("?"))
                {   // older rows from the store, the rendered ones on top; read off the UI thread (600 rows + JSON at Playnite's start)
                    var cache = _cache; var cached = await Task.Run(() => cache.Recent(key, MaxMessagesKept));
                    if (cached.Count > 0 && OpenConversation == key) ShowMessages(cached, false);
                }
            }
            ShowMessages(r.Recent.Count > 0 ? r.Recent : r.Tail, true, rendered: true); _steps?.At("live");
            if (g == "@me") { if (was != null && !was.StartsWith("@me/") || Dms.Count == 0) MergeDms(await b.DmsAsync(false), b); }
            else if (g != OpenGuildId && g != GuildKey(OpenGuildId))
            {   // a desktop `name:` key of the same server is the same server
                OpenGuildId = g; ForgetCategories(); if (forum == null) ClearForum();
                var cached = Cached<ChannelInfo>(b, "channels/" + GuildKey(g)); SetChannels(cached, b); _channelPass.Reset();   // as last seen, then the live read
                ShowLiveChannels(await b.ChannelsAsync(g, false), b);
            }
            TouchConversation(key, _allChannels.FirstOrDefault(c => c.Id == _openChannel));
            if (cards) AddPosts(await b.PostsAsync(g, SnowflakeChannel(forum), false), b);   // the forum's live cards beside the post
            _steps?.Mark("follow lists");
            MembersFromPoll(b, r);   // guild.open, startup and switches made in Discord arrive here: the panel as this poll read it
        }
        /// <summary>Discord shows a forum alone (its link, a post's panel closed): its cards, no conversation.</summary>
        private async Task FollowForumAsync(IDiscordBackend b, string key)
        {
            Logger.Info($"[bridge] follow {OpenConversation ?? OpenForum} → forum {key}");
            var g = key.Split('/')[0]; var fresh = OpenForum != key;
            var server = g != OpenGuildId && g != GuildKey(OpenGuildId);
            if (server) { OpenGuildId = g; ForgetCategories(); SetChannels(Cached<ChannelInfo>(b, "channels/" + GuildKey(g)), b); _channelPass.Reset(); }
            ShowStoredForum(b, key); _openSeen = true;   // a follow, not our open: no settling grace
            if (server) ShowLiveChannels(await b.ChannelsAsync(g, false), b);
            if (fresh) AddPosts(await b.PostsAsync(g, SnowflakeChannel(key), false), b);
        }

        // ---------- health ----------
        private string _lastProblems = "";
        public Task HealthCheckAsync(bool force = false) => Work(() => HealthCheckCoreAsync(force));
        private async Task HealthCheckCoreAsync(bool force)
        {
            var b = Data; if (b == null || !b.Available) return;
            HealthInfo h;
            try { h = await b.HealthAsync(); }
            catch (Exception ex)
            {
                Healthy = false; HealthMessage = F("LOCDiscordBridge_Msg_UpdateFailed", ex.Message);
                Logger.Warn(ex, "[bridge] health check"); return;
            }
            Healthy = h.Healthy; HealthMessage = h.ToString();
            if (!h.Healthy && NotifyOnProblems && (force || HealthMessage != _lastProblems))
                _api?.Notifications.Add(new NotificationMessage("discordbridge-health", F("LOCDiscordBridge_Notify_Health", HealthMessage), h.LoggedIn ? NotificationType.Info : NotificationType.Error));
            _lastProblems = HealthMessage;
            // the web session's notifications are this account's: Discord's per-device switch on, once per session (a command running keeps its page)
            if (_web is WebBackend wb && wb.Available && LoggedIn && WebCarriesYou && _webNotifications != "on" && !Busy)
            {
                _webNotifications = await wb.EnsureNotificationsAsync();
                Logger.Info("[notify] web session desktop notifications: " + _webNotifications);
            }
        }
        private string _webNotifications;
        /// <summary>The web session is the account the plugin shows: Web mode, or Auto with the same account on both tiers.</summary>
        private bool WebCarriesYou => Mode == BackendMode.Web || Mode == BackendMode.Auto && !AccountMismatch;

        /// <summary>
        /// A desktop voice room or thread whose poll row and shown row differ only in key: `label:&lt;name&gt;` on one side, the id it learned on a
        /// join / an open on the other (the poll matched by id alone: a user's join never showed them in the room until a list read; an opened
        /// thread kept its mention badge and showed twice after a server switch). The one voice or thread row of that name.
        /// </summary>
        private ChannelInfo RoomByName(UnreadRow c)
        {
            if (string.IsNullOrEmpty(c.Name)) return null;
            var hits = _allChannels.Where(x => (x.IsVoice || x.IsThread) && x.Name == c.Name && (x.Id.StartsWith("label:") || c.Id.StartsWith("label:"))).Take(2).ToList();
            return hits.Count == 1 ? hits[0] : null;
        }
    }
}

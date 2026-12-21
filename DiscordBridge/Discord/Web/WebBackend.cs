using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Newtonsoft.Json;

namespace DiscordBridge
{
    /// <summary>The hidden web session as a backend. Pagers live here so the view-model only sees lists + Done flags.</summary>
    public sealed class WebBackend : IDiscordBackend, IWebAudio, IWebMemory, IWebCover
    {
        private readonly DiscordHost _host;
        private readonly DiscordReader _r;
        private readonly DiscordActions _a;
        private DiscordReader.ListPager<DmInfo> _dms;
        private DiscordReader.ListPager<ChannelInfo> _channels; private string _channelsGuild;
        private DiscordReader.ListPager<FriendInfo> _friends; private FriendsTab? _friendsTab;
        private DiscordReader.ListPager<PostInfo> _posts; private string _postsKey;
        private DiscordReader.ListPager<MemberInfo> _members;
        private MessagePager _msgs;

        private readonly SharePicker _picker;
        public WebBackend(DiscordHost host, DiscordReader reader, DiscordActions actions) { _host = host; _r = reader; _a = actions; _msgs = _r.NewMessagePager(); _picker = new SharePicker(() => host.HostHwnd); _picker.Log += host.Note; }

        public string Name => "web";
        public Caps Caps => Caps.Read | Caps.Images | Caps.Friends | Caps.Posts | Caps.Pins | Caps.Reactors | Caps.ServerEmojis | Caps.Members | Caps.Voice | Caps.Camera |
                            Caps.Send | Caps.Reply | Caps.NewReaction | Caps.ToggleReaction | Caps.Edit | Caps.Delete | Caps.RemoveAttachment | Caps.Pin | Caps.MarkRead | Caps.StartDm | Caps.GroupDm | Caps.Poll | Caps.Polls | Caps.MentionLinks |
                            Caps.Devices | Caps.Volume | Caps.Presence | Caps.Attach | Caps.Stickers | Caps.MarkUnread | Caps.Forward | Caps.AddFriend | Caps.Threads | Caps.UserVoice | Caps.Notify | Caps.DmManage | Caps.Folders | Caps.Soundboard | Caps.Favorites;
        public bool Has(Caps c) => (Caps & c) == c;
        public bool Available => _host.IsReady && !_host.IsSuspended;
        /// <summary>The page's sound (notifications, call audio); the view-model decides (BridgeViewModel.WebMuted).</summary>
        public bool Muted { get => _host.Muted; set { if (_host.Muted != value) _host.Muted = value; } }
        public async Task<bool> InVoiceAsync() => await _host.EvalAsync(Scripts.VoicePanelShown()) == "true";
        public async Task<string> AudioFactsAsync()
        {
            var f = Newtonsoft.Json.Linq.JObject.Parse(await _host.EvalAwaitAsync(Scripts.AudioFacts()));
            string List(string k) => f[k] is Newtonsoft.Json.Linq.JArray a && a.Count > 0 ? string.Join("+", a.Select(t => (string)t)) : "none";
            // the mixer: every msedgewebview2 session on the default output (this page's among them once it played a sound)
            var mixer = await Task.Run(() => AppVolume.Describe("msedgewebview2"));
            return $"page muted={Muted} visible={(string)f["visible"]} focus={(bool?)f["focus"]} | permission mic={(string)f["mic"]} camera={(string)f["cam"]} | devices in={(int?)f["inputs"]} out={(int?)f["outputs"]}"
                 + $" | panel={(bool?)f["panel"]} rtc={List("rtc")} quality={List("quality")} | mute={(string)f["mute"] ?? "?"} deafen={(string)f["deafen"] ?? "?"} | mixer {mixer}";
        }
        /// <summary>WebView2's low memory target for the page (`DiscordHost.LowMemory`); the view-model decides (nobody looks, no voice here).</summary>
        public bool LowMemory { get => _host.LowMemory; set => _host.LowMemory = value; }
        public Task<WebMemory> MemoryAsync() => _host.MemoryAsync();
        public Task<WebCover> CoverAsync() => _r.CoverAsync();
        /// <summary>Render as many rows as Discord Desktop shows (its window height, screen pixels).</summary>
        public void MatchHeight(int px) => _host.SetOffscreenHeight(px);
        public bool Running => Available;
        public void ShowWindow(bool show) { }                 // the plugin owns the web window (DiscordWindow)
        private static UserGesture G => UserGesture.FromUi("backend");

        public Task<bool> IsLoggedInAsync() => _r.IsLoggedInAsync(true);
        public async Task<string> AccountAsync() { var h = (await _r.EvalRawAsync(Scripts.MeHandle())).Trim('"'); return h.Length > 0 ? h : null; }
        public Task<HealthInfo> HealthAsync() => _r.HealthAsync();
        /// <summary>Discord's "Enable Desktop Notifications" in this session (its notifications feed the plugin's): on, else switched on.</summary>
        public Task<string> EnsureNotificationsAsync() => SettingsNav.EnsureDesktopNotificationsAsync(_host, _host.Note);
        public Task<bool> GoHomeAsync() => _a.GoHomeAsync(G);
        public async Task<string> PathAsync() => (await _host.EvalAsync("location.pathname")).Trim('"');
        public async Task<List<ServerInfo>> ServersAsync()
        {
            var rows = await _r.GetServersAsync(true);
            if (rows.Any(r => r.IsFolder) && VoiceStore.Shared.Web is string dir) GuildFolders.Fill(rows, GuildFolders.Read(dir));
            return rows;
        }
        public Task<bool> OpenGuildAsync(string id) => _a.OpenGuildAsync(G, id);

        public async Task<ListWindow<ChannelInfo>> ChannelsAsync(string guild, bool more)
        {
            if (!more || _channels == null || _channelsGuild != guild) { _channels = _r.NewChannelPager(guild); _channelsGuild = guild; }
            await _r.NextPageAsync(_channels); return Window(_channels);
        }
        public bool ChannelsDone => _channels == null || _channels.Done;
        private static ListWindow<T> Window<T>(DiscordReader.ListPager<T> pager) => new ListWindow<T>(pager.Window, pager.AtTop, pager.AtEnd);
        public Task<bool> OpenChannelAsync(string g, string c) => _a.OpenChannelAsync(G, g, c);
        public Task<bool> ToggleCategoryAsync(string g, string id) => _a.ToggleCategoryAsync(G, id);
        public Task<bool> ToggleFolderAsync(string folderId) => _a.ToggleFolderAsync(G, folderId);
        public Task<List<ChannelInfo>> RenderedChannelsAsync(string g) => _r.RenderedChannelsAsync(g);

        public async Task<ListWindow<DmInfo>> DmsAsync(bool more)
        {
            if (!await _r.IsHomeAsync()) await _a.GoHomeAsync(G);
            if (!more || _dms == null) _dms = _r.NewDmPager();
            await _r.NextPageAsync(_dms); return Window(_dms);
        }
        public bool DmsDone => _dms == null || _dms.Done;
        // every first read scrolls its list to the top (`NextPageAsync`, page 0)
        public Task<ListWindow<ChannelInfo>> ChannelsAboveAsync(string guild) => Task.FromResult<ListWindow<ChannelInfo>>(null);
        public Task<ListWindow<DmInfo>> DmsAboveAsync() => Task.FromResult<ListWindow<DmInfo>>(null);
        public Task<ListWindow<FriendInfo>> FriendsAboveAsync(FriendsTab tab) => Task.FromResult<ListWindow<FriendInfo>>(null);
        public Task<ListWindow<MemberInfo>> MembersAboveAsync() => Task.FromResult<ListWindow<MemberInfo>>(null);
        public Task<bool> OpenDmAsync(string id) => _a.OpenDmAsync(G, id);

        public async Task<ListWindow<FriendInfo>> FriendsAsync(FriendsTab tab, bool more)
        {
            if (more && _friendsTab == tab && _friends == null) return new ListWindow<FriendInfo>();   // the tab is not rendered: nothing to page
            if (!more || _friends == null || _friendsTab != tab)
            {
                _friendsTab = tab; _friends = null;
                if (!await _a.OpenFriendsAsync(G, tab)) return new ListWindow<FriendInfo>();
                _friends = _r.NewFriendPager();
            }
            await _r.NextPageAsync(_friends); var rows = Window(_friends); foreach (var f in rows) f.Relation = tab.Relation();
            return rows;
        }
        public Task<string> AddFriendAsync(string username) => _a.AddFriendAsync(G, username);
        public bool FriendsDone => _friends == null || _friends.Done;
        public Task<bool> OpenFriendAsync(string id) => _a.OpenFriendDmAsync(G, id);

        public async Task<ListWindow<PostInfo>> PostsAsync(string g, string c, bool more)
        {
            var key = g + "/" + c;
            if (!more || _posts == null || _postsKey != key) { _posts = _r.NewPostPager(g, c); _postsKey = key; }
            await _r.NextPageAsync(_posts); return Window(_posts);
        }
        public bool PostsDone => _posts == null || _posts.Done;
        /// <summary>A post by its link or the switcher, else its card on its forum page: the forum from this account's stored forum lists, else the store's thread row.</summary>
        public async Task<bool> OpenPostAsync(string g, string id)
        {
            var store = ChromiumCache.Shared.Store; var me = store == null ? null : await AccountAsync();
            var forum = (me == null ? null : store.ListsStartingWith<PostInfo>(me, "posts/" + g + "/").Find(p => p.Id == id)?.ChannelId) ?? store?.Channel(id)?.ParentId;
            var pager = forum == null ? null : _r.NewPostPager(g, forum);
            if (await _a.OpenPostAsync(G, g, id, forum, pager == null ? (Func<Task<bool>>)null : async () => (await _r.NextPageAsync(pager)).Count > 0 || !pager.Done)) return true;
            // a thread of a text channel (no card, not in the sidebar or the switcher): its parent's Threads popout, by its exact stored name
            var name = store?.Channel(id)?.Name;
            return forum != null && !string.IsNullOrEmpty(name) && await _a.OpenChannelAsync(G, g, forum) && (await _a.OpenListedThreadAsync(G, name, 3))?.EndsWith("/" + id) == true;
        }
        public Task<bool> OpenPostBesideAsync(string g, string forum, string id)
        {
            var pager = _r.NewPostPager(g, forum);
            return _a.OpenPostBesideAsync(G, g, forum, id, async () => (await _r.NextPageAsync(pager)).Count > 0 || !pager.Done);
        }
        public Task<bool> LeavePanelAsync(bool full) => _a.LeavePanelAsync(G, full);

        public async Task<List<MessageInfo>> MessagesAsync() { _msgs = _r.NewMessagePager(); _members = null; await _r.ReadMessagesAsync(_msgs); return _msgs.All; }
        public async Task<List<MessageInfo>> OlderAsync() { if (_msgs.Exhausted) return null; await _r.OlderMessagesAsync(_msgs); return _msgs.All; }
        public async Task<ListWindow<MemberInfo>> MembersAsync(bool more)
        {
            if (!more || _members == null) _members = _r.NewMemberPager();
            await _r.NextPageAsync(_members); return Window(_members);
        }
        public bool MembersDone => _members == null || _members.Done;
        public async Task<bool> ShowMembersAsync(bool show) => await Guard.Act(G, async () => { await _r.EnsureMemberListAsync(show); return true; }) && await _r.MemberListShownAsync() == show;
        public Task<List<ReactorInfo>> ReactorsAsync(string messageId, string emoji, IList<ReactorInfo> have) => _a.ReactorsAsync(G, messageId, emoji, have);
        public Task<List<EmojiInfo>> ServerEmojisAsync(IProgress<List<EmojiInfo>> found = null) => _a.ServerEmojisAsync(G, found);
        public Task<List<StickerInfo>> StickersAsync() => _a.StickersAsync(G);
        public Task<string> SendStickerAsync(StickerInfo sticker) => _a.SendStickerAsync(G, sticker);
        public Task<string> FavoriteAsync(FavoriteTarget target, bool on) => _a.FavoriteAsync(G, target, on);
        public async Task<List<MessageInfo>> PinnedAsync()
        {
            // a popout already open (the owner's, a regression stage) is read as it is: pressing the button again would close it
            var wasOpen = await _r.PinsOpenAsync();
            if (!wasOpen && !await _a.OpenPinsAsync(G)) return null;
            // the popout's list once it holds steady for 250 ms (its rows arrive from Discord's server; an empty list right after a pin held
            // still for 250 ms before the fetch landed → empty must hold 1.2 s), ≤ 2.5 s
            List<MessageInfo> pins = null; var last = -1; var clock = System.Diagnostics.Stopwatch.StartNew(); long since = 0;
            while (clock.ElapsedMilliseconds < 2500)
            {
                pins = await _r.GetPinnedAsync(); var n = pins?.Count ?? -1;
                if (n != last) { last = n; since = clock.ElapsedMilliseconds; }
                else if (n >= 0 && clock.ElapsedMilliseconds - since >= (n == 0 ? 1200 : 250)) break;
                await Task.Delay(50);
            }
            if (!wasOpen) await _a.ClosePopupAsync();
            return pins;
        }
        public Task<ComposerState> ComposerAsync() => _r.GetComposerStateAsync(true);
        public async Task<PollResult> PollAsync(string lastId, string guild)
        {
            var r = await _r.PollAsync(lastId, guild);
            if (r?.Voice?.Connected == true) { r.Voice.Videos = await VideosAsync(); r.Voice.Shown = !_host.IsParkedOffscreen; }   // shown = in a window the user sees
            return r;
        }

        public async Task<VoiceState> VoiceAsync()
        {
            var v = await _r.GetVoiceAsync(true);
            if (v.Connected) { v.Videos = await VideosAsync(); v.Shown = !_host.IsParkedOffscreen; }
            return v;
        }

        private sealed class TileDto { public string Label { get; set; } public string User { get; set; } public bool Stream { get; set; } public bool Watching { get; set; } public bool Pip { get; set; } public bool Focused { get; set; } public int X { get; set; } public int Y { get; set; } public int W { get; set; } public int H { get; set; } }
        private string _lastStream;   // the one stream watched before picture-in-picture, for one that shows no name, as on desktop
        /// <summary>The call's videos as the web session draws them: page pixels + the view's offset in its top-level window (captured off-screen too:
        /// WGC reads the window parked at -32000, 27 fps measured). Empty when Discord draws none; null when they could not be read.</summary>
        public async Task<List<VideoFeed>> VideosAsync()
        {
            var feeds = new List<VideoFeed>();
            try
            {
                var tiles = JsonConvert.DeserializeObject<List<TileDto>>(await _host.EvalAsync(Scripts.VideoTiles()) ?? "[]") ?? new List<TileDto>();
                if (tiles.Count == 0) return feeds;
                if (!LiveCapture.ChildOffset(_host.ViewHwnd, out var root, out var off)) return null;
                var seen = new Dictionary<string, int>();
                foreach (var t in tiles)
                {
                    if (t.Pip && t.User == null && string.IsNullOrEmpty(t.Label) && t.Stream) t.User = _lastStream;
                    var key = (t.User ?? "?") + "#" + (t.Stream ? "stream" : "camera"); seen.TryGetValue(key, out var k); seen[key] = k + 1;   // the kind in the id (DesktopDiscord.VideoTiles)
                    feeds.Add(new VideoFeed
                    {
                        Id = key + "#" + k, Username = t.User, Name = t.Pip && !string.IsNullOrEmpty(t.Label) ? t.Label : t.User ?? "", Watching = t.Watching, Kind = t.Stream ? "stream" : "camera", Pip = t.Pip, DiscordFocused = t.Focused,
                        Live = t.Watching ? new LiveTarget { Handle = root, X = off.X + t.X, Y = off.Y + t.Y, Width = t.W, Height = t.H, Fps = t.Stream ? 60 : 30 } : null,
                    });
                }
            }
            catch (Exception ex) { _host.Note("web video tiles: " + ex.Message); return null; }
            var watched = feeds.Where(f => f.Watching && f.IsStream && !f.Pip).ToList();
            if (watched.Count > 0) _lastStream = watched.Count == 1 ? watched[0].Username : null;
            return feeds;
        }
        public async Task<string> JoinVoiceAsync(ChannelInfo ch)
        {
            if (!await _a.JoinVoiceChannelAsync(G, ch)) return "not-found";
            // the press alone answered ok (a user in a room nobody heard: no evidence in the log) → the voice panel, as the app's join
            if (await Wait.UntilAsync(async () => await _host.EvalAsync(Scripts.VoiceConnected()) == "true", 4000)) return "ok";
            _host.Note("web join '" + BridgeLog.Text(ch.Name) + "': pressed, no voice panel");
            return "not-joined";
        }
        public Task<bool> LeaveVoiceAsync() => _a.LeaveVoiceAsync(G);
        public Task<bool> ToggleMuteAsync() => _a.ToggleMuteAsync(G);
        public Task<bool> ToggleDeafenAsync() => _a.ToggleDeafenAsync(G);
        public Task<bool?> SetMuteAsync(bool on) => _a.SetMuteAsync(G, on);
        public Task<bool?> SetDeafenAsync(bool on) => _a.SetDeafenAsync(G, on);
        public Task<bool> CallAsync() => _a.StartDmCallAsync(G);
        public Task<bool> AnswerAsync() => _a.AnswerCallAsync(G);
        public Task<bool> DismissAsync() => _a.DismissCallAsync(G);
        // Discord's share button calls getDisplayMedia → Chromium's picker opens in the hidden view; SharePicker reads and drives it focus-free
        public async Task<List<ShareSource>> ShareSourcesAsync() => await OpenPickerAsync() ? await Task.Run(() => _picker.Read()) : null;
        public async Task<bool> ShareAsync(string id, bool audio)
        {
            if (!await OpenPickerAsync()) return false;
            var front = GetForegroundWindow(); var pid = _host.BrowserPid;
            var before = pid == 0 ? new HashSet<IntPtr>() : TopWindowsOf(pid);
            if (!await Task.Run(() => _picker.Choose(id, audio))) return false;
            await Task.Run(() => HideSharingBar(pid, before, front));
            return true;
        }
        /// <summary>
        /// Chromium shows a "… is sharing your screen" bar once the stream starts: a new top-level window of the WebView2 browser process, which
        /// took the foreground (seen twice: the bar became the foreground window). It is hidden (the share goes on; its Stop still works hidden) and
        /// the window in front before the pick gets the foreground back. Found by process and novelty, never by its (localized) text; ≤ 2 s.
        /// </summary>
        private void HideSharingBar(uint pid, HashSet<IntPtr> before, IntPtr front)
        {
            if (pid == 0) return;
            IntPtr bar = IntPtr.Zero;
            Wait.Until(() => (bar = TopWindowsOf(pid).FirstOrDefault(w => !before.Contains(w) && IsWindowVisible(w))) != IntPtr.Zero, 2000);
            if (bar == IntPtr.Zero) { _host.Note("share: no sharing bar seen"); return; }
            var tookFront = GetForegroundWindow() == bar;
            // SW_HIDE alone gave the foreground to another window of this process (SetForegroundWindow from here is refused): minimizing it
            // first lets Windows activate the next window in z-order, the one that was in front before it
            if (tookFront) ShowWindow(bar, 6 /*SW_MINIMIZE*/);
            ShowWindow(bar, 0);   // SW_HIDE
            // only while the foreground is still ours to give (nothing, or a window of the browser): up to 2 s passed, the user may have clicked elsewhere
            var now = GetForegroundWindow();
            if (tookFront && front != IntPtr.Zero && now != front && (now == IntPtr.Zero || TopWindowsOf(pid).Contains(now))) SetForegroundWindow(front);
            _host.Note($"share: sharing bar hidden{(tookFront ? ", foreground given back: " + (GetForegroundWindow() == front) : "")}");
        }
        private static HashSet<IntPtr> TopWindowsOf(uint pid)
        {
            var set = new HashSet<IntPtr>();
            EnumWindows((h, l) => { GetWindowThreadProcessId(h, out var p); if (p == pid) set.Add(h); return true; }, IntPtr.Zero);
            return set;
        }
        private delegate bool EnumProc(IntPtr h, IntPtr l);
        [System.Runtime.InteropServices.DllImport("user32.dll")] private static extern bool EnumWindows(EnumProc f, IntPtr l);
        [System.Runtime.InteropServices.DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(IntPtr h, out uint pid);
        [System.Runtime.InteropServices.DllImport("user32.dll")] private static extern bool IsWindowVisible(IntPtr h);
        [System.Runtime.InteropServices.DllImport("user32.dll")] private static extern bool ShowWindow(IntPtr h, int cmd);
        [System.Runtime.InteropServices.DllImport("user32.dll")] private static extern IntPtr GetForegroundWindow();
        [System.Runtime.InteropServices.DllImport("user32.dll")] private static extern bool SetForegroundWindow(IntPtr h);
        // a click right after a stop can land while Discord's call panel is still changing (no capture request) → one more click
        private async Task<bool> OpenPickerAsync()
        {
            if (await Task.Run(() => _picker.IsOpen)) return true;
            for (var i = 0; i < 2; i++) if (await _a.ShareScreenAsync(G) && await Task.Run(() => _picker.WaitOpen(2500))) return true;
            return false;
        }
        public Task<bool> StopShareAsync() => _a.StopSharingAsync(G);
        public Task<bool> CancelShareAsync() => Task.Run(() => _picker.Cancel());
        public void LargeVideo(bool on) => _host.SetLarge(on);
        /// <summary>The call view's chat hidden / shown in the web session (as DesktopDiscord.CallChat).</summary>
        public Task<bool> CallChatAsync(bool hide) => Guard.Act(G, async () =>
        {
            async Task<Newtonsoft.Json.Linq.JObject> Find() => Newtonsoft.Json.Linq.JObject.Parse(await _host.EvalAsync(Scripts.CallChatToggle()) ?? "{}");
            var c = await Find(); if (c.Value<bool?>("ok") != true) return false;
            if (c.Value<bool>("hidden") == hide) return true;
            await _host.ClickAtAsync(c.Value<double>("x"), c.Value<double>("y"));
            LiveCapture.HoldAll(true);   // Discord re-lays out the call from here
            return await Wait.UntilAsync(async () => (await Find()).Value<bool?>("hidden") == hide, 2000, 100);
        });
        /// <summary>video.focus on the web session: CDP clicks on the tile (a focused view hiding it is pressed off first), as on desktop.</summary>
        public Task<bool> FocusVideoAsync(string username, bool stream, bool on) => Guard.Act(G, async () =>
        {
            async Task<Newtonsoft.Json.Linq.JObject> Find() => Newtonsoft.Json.Linq.JObject.Parse(await _host.EvalAsync(Scripts.FocusTarget(on ? username : null, stream)) ?? "{}");
            for (var i = 0; i < 3; i++)
            {
                var c = await Find();
                if (c.Value<bool?>("ok") != true) return !on;   // nothing focused: the grid already (off); no such tile (on)
                var focused = c.Value<bool>("focused"); var hidden = c.Value<bool>("hidden");
                if (on && focused) return true;
                if (!on && !focused) return true;
                await _host.ClickAtAsync(c.Value<double>("x"), c.Value<double>("y"));
                LiveCapture.HoldAll(true);   // Discord re-lays out the call from here
                var before = c.ToString();
                await Wait.UntilAsync(async () => (await Find()).ToString() != before, 2000, 100);   // Discord re-laid out the call
                if (!on) return (await Find()).Value<bool?>("ok") != true;
                if (!hidden) return (await Find()).Value<bool>("focused");
            }
            return false;
        });

        /// <summary>voice.watch on the web session: CDP click on Watch Stream; a call view focused on one person is pressed off first (the grid
        /// returns, as on desktop). Done once that person's stream draws video. A name no tile carries (a room's occupant, the call view not
        /// open): their LIVE row in the sidebar → profile card → its stream preview, as Discord offers it (outside the room it joins first; live).</summary>
        public Task<bool> WatchStreamAsync(string username) => Guard.Act(G, async () =>
        {
            if (username != null && await _host.EvalAsync(Scripts.HasTileOf(username)) != "true"
                && Newtonsoft.Json.Linq.JObject.Parse(await _host.EvalAsync(Scripts.LiveOccupant(username)) ?? "{}").Value<bool?>("ok") == true)
                return await WatchOccupantAsync(username);
            async Task<bool> Watching() => (await VideosAsync())?.Any(f => f.Watching && f.IsStream && (username == null || f.Username == username)) == true;
            async Task<bool> Target() => Newtonsoft.Json.Linq.JObject.Parse(await _host.EvalAsync(Scripts.WatchStreamTarget(username)) ?? "{}").Value<bool?>("ok") == true;
            // a stream that just started has no tile for a moment (seen: the answer came before it, then Discord watched it itself)
            await Wait.UntilAsync(async () => await Watching() || await Target(), 3000, 150);
            if (await Watching()) return true;
            for (var i = 0; i < 2; i++)
            {
                var c = Newtonsoft.Json.Linq.JObject.Parse(await _host.EvalAsync(Scripts.WatchStreamTarget(username)) ?? "{}");
                if (c.Value<bool?>("ok") != true) return false;
                await _host.ClickAtAsync(c.Value<double>("x"), c.Value<double>("y"));
                if (c.Value<bool>("focus")) { await Wait.UntilAsync(async () => Newtonsoft.Json.Linq.JObject.Parse(await _host.EvalAsync(Scripts.WatchStreamTarget(username)) ?? "{}").Value<bool?>("focus") == false, 2000, 100); continue; }
                return await Wait.UntilAsync(Watching, 5000, 150);
            }
            return false;
        });

        /// <summary>The sidebar's LIVE occupant → their profile card → Watch Stream (`Scripts.LiveOccupant`, `Scripts.ProfileWatch`); done once a watched
        /// stream of the card's username draws. The card is closed (Escape) when nothing played.</summary>
        private async Task<bool> WatchOccupantAsync(string name)
        {
            Newtonsoft.Json.Linq.JObject Parse(string j) => Newtonsoft.Json.Linq.JObject.Parse(j ?? "{}");
            var o = Parse(await _host.EvalAsync(Scripts.LiveOccupant(name))); if (o.Value<bool?>("ok") != true) return false;
            await _host.ClickAtAsync(o.Value<double>("x"), o.Value<double>("y"));
            Newtonsoft.Json.Linq.JObject card = null;
            await Wait.UntilAsync(async () => (card = Parse(await _host.EvalAsync(Scripts.ProfileWatch()))).Value<bool?>("ok") == true, 2500, 100);
            if (card?.Value<bool?>("ok") != true) { await CloseCardAsync(); return false; }
            var user = card.Value<string>("user");
            await _host.ClickAtAsync(card.Value<double>("x"), card.Value<double>("y"));
            var watching = await Wait.UntilAsync(async () => (await VideosAsync())?.Any(f => f.Watching && f.IsStream && (user == null || f.Username == user)) == true, 8000, 200);
            await Wait.UntilAsync(async () => await _host.EvalAsync(Scripts.PersonCard()) == "true", 1000, 80);   // a stream already watched: the popout draws after the answer
            await CloseCardAsync();
            return watching;
        }
        /// <summary>The person's card closed (Escape, only while one is open: `Scripts.PersonCard`). After Watch Stream the card stays as "Streaming
        /// Now" under the resting pointer, over the video the feed crops (a user saw it in the stream); Escape closes it, the stream plays on.</summary>
        private async Task CloseCardAsync()
        {
            for (var i = 0; i < 3 && await _host.EvalAsync(Scripts.PersonCard()) == "true"; i++)
            {
                await _host.PressEscapeAsync();
                await Wait.UntilAsync(async () => await _host.EvalAsync(Scripts.PersonCard()) != "true", 800, 80);
            }
        }
        public Task<string> CameraAsync(bool on) => _a.CameraAsync(G, on);
        public Task<List<DeviceInfo>> DevicesAsync(DeviceKind kind, string pick) => _a.DevicesAsync(G, kind, pick);
        /// <summary>One menu for both; what it lacked comes the way DevicesAsync / VolumeAsync get it (settings page, mixer).</summary>
        public async Task<AudioMenu[]> AudioAsync() => new[] { await AudioAsync(false), await AudioAsync(true) };
        private async Task<AudioMenu> AudioAsync(bool output)
        {
            var m = await _a.AudioMenuAsync(G, output);
            if (m.Devices.Count == 0) m.Devices = await DevicesAsync(output ? DeviceKind.Output : DeviceKind.Input, null);
            if (m.Level == null) m.Level = await VolumeAsync(output, null);
            return m;
        }
        public Task<UserVoiceState> UserVoiceAsync(string name, string userId, bool? mute, int? volume, ChannelInfo room = null) => _a.UserVoiceAsync(G, name, userId, mute, volume, room);
        public Task<List<SoundInfo>> SoundsAsync() => _a.SoundsAsync(G);
        public Task<string> PlaySoundAsync(SoundInfo sound) => _a.PlaySoundAsync(G, sound);
        public Task<int?> SoundboardVolumeAsync(int? set) => _a.SoundboardVolumeAsync(G, set);
        public Task<NotifyState> NotifyAsync(string target, string mute, string level, string flag = null, bool on = false) => _a.NotifyAsync(G, target, mute, level, flag, on);
        public async Task<int?> VolumeAsync(bool output, int? set)
        {
            var v = await _a.VolumeAsync(G, output, set);
            if (v != null || !output) return v;
            // slider not reachable (icon not learned?) → the WebView2 audio session in the Windows mixer
            if (set != null) AppVolume.Set("msedgewebview2", set.Value / 100f);
            var m = AppVolume.Get("msedgewebview2"); return m == null ? (int?)null : (int)Math.Round(m.Value * 100);
        }

        public void Expect(string channel) => _a.ExpectedChannel = channel;
        public Task<string> SendAsync(string text) => _a.SendMessageAsync(G, text);
        public Task<string> SendFilesAsync(string text, IList<string> paths) => _a.SendFilesAsync(G, text, paths);
        public Task<string> ReplyAsync(string id, string text, bool ping = true) => _a.ReplyAsync(G, id, text, ping);
        public Task<string> ReactAsync(string id, string emoji) => _a.ReactAsync(G, id, emoji);
        public Task<string> EditAsync(string id, string text) => _a.EditMessageAsync(G, id, text);
        public Task<string> EditLastAsync(string text) => _a.EditLastMessageAsync(G, text);
        public Task<string> DeleteAsync(string id) => _a.DeleteMessageAsync(G, id);
        public Task<string> RemoveAttachmentAsync(string id, AttachmentInfo a) => _a.RemoveAttachmentAsync(G, id, a);
        public Task<string> PinAsync(string id, bool pin) => _a.PinMessageAsync(G, id, pin);
        public Task<bool> MarkReadAsync(bool server) => _a.MarkReadAsync(G, server);
        public Task<string> MarkUnreadAsync(string id) => _a.MarkUnreadAsync(G, id);
        public Task<string> QuickReactAsync(string id, int slot) => _a.QuickReactAsync(G, id, slot);
        public QuickReactRead TakeQuickReactions() => _a.TakeQuickReactions();
        public Task<string> ForwardAsync(string id, ForwardTarget to, string text) => _a.ForwardAsync(G, id, to, text);
        public Task<string> VotePollAsync(string id, IList<int> answers) => _a.VotePollAsync(G, id, answers);
        public Task<string> UnvotePollAsync(string id) => _a.UnvotePollAsync(G, id);
        public Task<string> PollViewAsync(string id, bool results) => _a.PollViewAsync(G, id, results);
        public Task<List<ReactorInfo>> PollVotersAsync(string id, int answer, IList<ReactorInfo> have) => _a.PollVotersAsync(G, id, answer, have);
        public Task<bool> OpenMentionAsync(string id, int index) => _a.OpenMentionAsync(G, id, index);
        public Task<string> OpenThreadAsync(string id) => _a.OpenThreadAsync(G, id);
        public async Task<List<ChannelInfo>> ThreadsAsync(int pages) => (await _a.ThreadsAsync(G, pages))?.ConvertAll(r => ChannelInfo.Listed(r.name, r.section));
        public Task<string> OpenListedThreadAsync(string name, int pages) => _a.OpenListedThreadAsync(G, name, pages);
        public Task<bool> RevealSpoilerAsync(string id, int hidden) => Task.FromResult(true);   // the page holds every spoiler's text
        /// <summary>Already at the newest rows: no action (a reopen asks every time; the scroll check alone waited 1.5 s for a move that never came).</summary>
        public Task<string> ReplyTargetAsync(string id) => _a.ReplyTargetAsync(G, id);
        public async Task<bool> JumpToPresentAsync() => await _host.EvalAsync(Scripts.ChatAtPresent()) == "true" || await _a.JumpToPresentAsync(G);
        /// <summary>The page as it is now, anonymized (Scripts.DumpPage: text, labels, URLs replaced; ids and structure kept): a JSON string, or an error object.</summary>
        public Task<string> DumpPageAsync() => _host.EvalAsync(Scripts.DumpPage(true));
        public Task<string> StartDmAsync(string name) => _a.StartDmAsync(G, name);
        public Task<string> CreateGroupDmAsync(IList<string> names) => _a.CreateGroupDmAsync(G, names);
        public Task<string> CloseDmAsync(string id) => _a.CloseDmAsync(G, id);
        public bool TakeGoneDm(string id) => _a.TakeGoneDm(id);
        public Task<string> LeaveGroupAsync(string id) => _a.LeaveGroupAsync(G, id);
        public Task<string> AddToDmAsync(string id, IList<string> names) => _a.AddToDmAsync(G, id, names);
        public Task<string> RemoveFromGroupAsync(string id, string name) => _a.RemoveFromGroupAsync(G, id, (name ?? "").Trim().TrimStart('@'));
        public Task<string> SetStatusAsync(string status) => _a.SetStatusAsync(G, status);
        public Task<string> SetCustomStatusAsync(string text) => _a.SetCustomStatusAsync(G, text);
    }
}

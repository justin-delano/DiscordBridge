using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Windows.Input;

namespace DiscordBridge
{
    /// <summary>Bindable surface of the view-model: lists, flags, text boxes, running selection, tier flags. Logic lives in BridgeViewModel.cs.</summary>
    public sealed partial class BridgeViewModel
    {
        // ---------- lists ----------
        public ObservableCollection<ServerInfo> Servers { get; } = new ObservableCollection<ServerInfo>();
        public ObservableCollection<ChannelInfo> Channels { get; } = new ObservableCollection<ChannelInfo>();
        public ObservableCollection<PostInfo> Posts { get; } = new ObservableCollection<PostInfo>();
        public ObservableCollection<DmInfo> Dms { get; } = new ObservableCollection<DmInfo>();
        public ObservableCollection<FriendInfo> Friends { get; } = new ObservableCollection<FriendInfo>();
        public ObservableCollection<MessageInfo> Messages { get; } = new ObservableCollection<MessageInfo>();
        public ObservableCollection<MessageInfo> Pinned { get; } = new ObservableCollection<MessageInfo>();
        /// <summary>Who reacted to `_reactorsOf` with `ReactorsEmoji` (msg.reactors, paged by reactors.more).</summary>
        public ObservableCollection<ReactorInfo> Reactors { get; } = new ObservableCollection<ReactorInfo>();
        private string _reactorsOf, _reactorsEmoji, _reactorsRead, _reactorsFailed;   // _reactorsRead: the shown counts at the last first-page read (BridgeViewModel.Reactors.cs); _reactorsFailed: message|asked tab of the last failure
        public string ReactorsEmoji { get { return _reactorsEmoji; } private set { _reactorsEmoji = value; N(); } }
        public ObservableCollection<MemberInfo> Members { get; } = new ObservableCollection<MemberInfo>();
        public ObservableCollection<VoiceUser> VoiceUsers { get; } = new ObservableCollection<VoiceUser>();
        public ObservableCollection<DeviceInfo> InputDevices { get; } = new ObservableCollection<DeviceInfo>();
        public ObservableCollection<DeviceInfo> OutputDevices { get; } = new ObservableCollection<DeviceInfo>();
        public ObservableCollection<DeviceInfo> CameraDevices { get; } = new ObservableCollection<DeviceInfo>();
        private ObservableCollection<DeviceInfo> DevicesOf(DeviceKind k) => k == DeviceKind.Input ? InputDevices : k == DeviceKind.Output ? OutputDevices : CameraDevices;
        /// <summary>The device lists were read live this session (until then they show what discord_cache.db kept: the dropdowns open at once).</summary>
        public bool DevicesLive { get; private set; }
        public bool CamerasLive { get; private set; }
        /// <summary>What the open share picker offers (voice.share without an id fills it): windows by title, then screens; open = voice.share:&lt;Id&gt;.</summary>
        public ObservableCollection<ShareSource> ShareSources { get; } = new ObservableCollection<ShareSource>();
        public ObservableCollection<CacheStore.Hit> SearchResults { get; } = new ObservableCollection<CacheStore.Hit>();
        public ObservableCollection<CacheStore.Conversation> HistoryConversations { get; } = new ObservableCollection<CacheStore.Conversation>();

        // ---------- state ----------
        private VoiceState _voice = new VoiceState();
        public VoiceState Voice { get { return _voice; } private set { _voice = value ?? new VoiceState(); _cameraOn = _voice.Connected && (_voice.Camera ?? _cameraOn); N(); foreach (var n in new[] { nameof(InVoice), nameof(Muted), nameof(Deafened), nameof(Sharing), nameof(MuteLabel), nameof(DeafenLabel), nameof(ShareLabel), nameof(HasIncomingCall), nameof(HasIncomingVideoCall), nameof(IncomingCallId), nameof(IncomingCallName), nameof(IncomingCallAvatar), nameof(Ringing), nameof(CameraOn), nameof(CameraLabel) }) N(n); UpdateVoiceUsers(); UpdateVideoFeeds(); UpdateCallRows(); CallStage(); } }
        /// <summary>Our camera is on; the last known state while the call bar is not in view (Voice.Camera null), off out of a call.</summary>
        public bool CameraOn => _cameraOn;
        private bool _cameraOn;
        public string CameraLabel => L(CameraOn ? "LOCDiscordBridge_CameraOff" : "LOCDiscordBridge_CameraOn");
        public bool InVoice => Voice.Connected; public bool Muted => Voice.Muted; public bool Deafened => Voice.Deafened; public bool Sharing => Voice.Sharing;
        /// <summary>A call waits for us (VoiceState.IncomingCall). Name: the ring popup's, else the DM list's for the open DM. Id: the open DM's, else
        /// the one DM row with the popup's name (none on ambiguity).</summary>
        public bool HasIncomingCall => Voice.IncomingCall;
        /// <summary>The waiting call is a video call (its ring popup offers Join Video Call; unknown → false inside the open DM's call panel).</summary>
        public bool HasIncomingVideoCall => Voice.IncomingCall && Voice.IncomingVideo;
        /// <summary>The caller's picture: the avatar of the DM row IncomingCallId names (empty when that DM is not listed).</summary>
        public string IncomingCallAvatar => IncomingCallId is string id ? Dms.FirstOrDefault(d => d.Id == id)?.AvatarUrl ?? "" : "";
        /// <summary>The waiting call still rings (Dismiss applies); false once declined, while the open DM's call panel still offers "Join Call".</summary>
        public bool Ringing => Voice.IncomingCall && Voice.Ringing;
        public string IncomingCallId => !Voice.IncomingCall ? null : Voice.Incoming ?? OnlyOne(Dms.Where(d => d.Name == Voice.IncomingName))?.Id;
        public string IncomingCallName => !Voice.IncomingCall ? "" : Voice.IncomingName ?? Dms.FirstOrDefault(d => d.Id == Voice.Incoming)?.Name ?? "";
        private static T OnlyOne<T>(IEnumerable<T> xs) where T : class { var l = xs.Take(2).ToList(); return l.Count == 1 ? l[0] : null; }
        /// <summary>The action a press performs next, localized ("Mute" / "Unmute"): a theme's own button binds Content here and CommandParameter to the toggle verb.</summary>
        public string MuteLabel => L(Muted ? "LOCDiscordBridge_MuteOff" : "LOCDiscordBridge_MuteOn");
        public string DeafenLabel => L(Deafened ? "LOCDiscordBridge_DeafenOff" : "LOCDiscordBridge_DeafenOn");
        public string ShareLabel => L(Sharing ? "LOCDiscordBridge_ShareOff" : "LOCDiscordBridge_ShareOn");
        /// <summary>Web screen share carries system (game) audio: the web picker's per-share switch is set to this before sharing.</summary>
        private bool _shareAudio = true; public bool ShareAudio { get { return _shareAudio; } private set { _shareAudio = value; N(); N(nameof(ShareAudioLabel)); } }
        public string ShareAudioLabel => L(ShareAudio ? "LOCDiscordBridge_ShareAudioOff" : "LOCDiscordBridge_ShareAudioOn");
        /// <summary>The plugin's initial value (settings).</summary>
        public void InitShareAudio(bool on) { _shareAudio = on; N(nameof(ShareAudio)); N(nameof(ShareAudioLabel)); }

        private bool _loggedIn; public bool LoggedIn { get { return _loggedIn; } private set { if (_loggedIn != value) { _loggedIn = value; N(); Tiers(); } } }
        private int _unread; public int UnreadDms { get { return _unread; } private set { _unread = value; N(); N(nameof(HasUnread)); } }
        private int _homeMentions; public int TotalMentions { get { return _homeMentions; } private set { _homeMentions = value; N(); N(nameof(HasUnread)); } }
        public int UnreadServers => Servers.Count(s => s.Unread);
        /// <summary>Anything unread: a DM, a mention, a server. One flag for a badge on a theme's Discord button.</summary>
        public bool HasUnread => _unread > 0 || _homeMentions > 0 || Servers.Any(s => s.Unread || s.Mentions > 0);
        private int _newMsgs; public int NewMessageCount { get { return _newMsgs; } private set { _newMsgs = value; N(); } }
        /// <summary>The newest message someone else sent into the open conversation while it was open (a poll's new rows; never stored or paged ones); kept across conversations, for toasts.</summary>
        private MessageInfo _latest; public MessageInfo LatestMessage { get { return _latest; } private set { _latest = value; N(); } }
        private bool _canSend = true; public bool CanSend { get { return _canSend; } private set { _canSend = value; N(); } }
        private string _composerHint = ""; public string ComposerHint { get { return _composerHint; } private set { _composerHint = value ?? ""; N(); N(nameof(ComposePlaceholder)); } }
        /// <summary>The message box's placeholder, Discord's: "Message #channel" / "Message @name" / "Message <group name>"; why you cannot send when you cannot.</summary>
        public string ComposePlaceholder => _composerHint != "" ? _composerHint : ComposeTitle == "" ? "" : F("LOCDiscordBridge_ComposePlaceholder", (OpenDm?.IsGroup == true ? "" : OpenDm != null ? "@" : "#") + ComposeTitle);
        /// <summary>What the message box sends into: OpenTitle, or the post beside its forum (the header names the forum).</summary>
        private string ComposeTitle => PostBeside ? OpenPostCard?.Title ?? StoredName(_openConversation) ?? "" : OpenTitle;
        private string _status = L("LOCDiscordBridge_Msg_Starting"); public string Status { get { return _status; } private set { _status = value; N(); } }
        private string _me = ""; public string MyName { get { return _me; } private set { _me = value; N(); } }
        /// <summary>Avatar URL of the data tier's account: the web session's user panel, else by username from the caches (`AccountAvatar`).</summary>
        private string _meAvatar = ""; public string MyAvatar { get { return _meAvatar; } private set { _meAvatar = value ?? ""; N(); } }
        private bool _healthy = true; public bool Healthy { get { return _healthy; } private set { _healthy = value; N(); } }
        private string _health = ""; public string HealthMessage { get { return _health; } private set { _health = value; N(); } }
        private bool _busy; public bool Busy { get { return _busy; } private set { _busy = value; N(); } }
        /// <summary>The command running now ("" when idle), the last one that finished and how it ended: ok | failed | unsupported | refused
        /// (refused = it needs something first: a login, a selection, a call). Status is the same in words.</summary>
        private string _pending = ""; public string Pending { get { return _pending; } private set { _pending = value ?? ""; N(); } }
        private string _lastCommand = ""; public string LastCommand { get { return _lastCommand; } private set { _lastCommand = value ?? ""; N(); } }
        private string _lastResult = ""; public string LastResult { get { return _lastResult; } private set { _lastResult = value ?? ""; N(); N(nameof(LastFailed)); } }
        public bool LastFailed => _lastResult != "" && _lastResult != "ok";
        private string _openGuild; public string OpenGuildId { get { return _openGuild; } private set { _openGuild = value; N(); Where(); } }
        private string _openConversation; public string OpenConversation { get { return _openConversation; } private set { if (value != null && value != _openConversation) { ShowPanel("friends", false); Home(value.StartsWith("@me/")); ShowTyping(null); } if (value != _openConversation) DraftFollows(_openConversation, value); _openConversation = value; if (value != null) _guessKey = null; ComposeFollows(value); RecordingFollows(value); N(); N(nameof(CanRecordVoice)); N(nameof(OpenChannel)); N(nameof(PostBeside)); Where(); OpenPostCard = CardOf(value); Mirror(); CallStage(); } }
        /// <summary>
        /// The open thread's forum card (author, tags, count, first message…): the forum's shown cards, else any stored forum list of the server,
        /// so a post opened from the channel list, a search or a follow shows its original post too. Null for anything else.
        /// </summary>
        private PostInfo _openPostCard; public PostInfo OpenPostCard { get { return _openPostCard; } private set { if (value == _openPostCard) return; _openPostCard = value; N(); N(nameof(OpenTitle)); N(nameof(OpenChannelRow)); N(nameof(OpenParent)); N(nameof(ComposePlaceholder)); } }
        private PostInfo CardOf(string key)
        {
            var i = key?.IndexOf('/') ?? -1; if (i < 0 || key.StartsWith("@me/")) return null;
            var g = key.Substring(0, i); var id = key.Substring(i + 1);
            // a desktop sidebar thread has no href: `label:<title>` → the card with that title
            bool Is(PostInfo x) => x.Id == id || id.StartsWith("label:") && x.Title == id.Substring(6);
            return Posts.FirstOrDefault(x => x.GuildId == g && Is(x))
                ?? (_cache == null || Data == null ? null : _cache.ListsStartingWith<PostInfo>(AccountOf(Data), "posts/" + g + "/").FirstOrDefault(Is));
        }
        /// <summary>The row of the channel shown now (after a server switch: the stored guess until Discord's rows confirm it); the Channels list selects it.</summary>
        public ChannelInfo OpenChannel { get { var c = SnowflakeChannel(_openConversation ?? _guessKey) ?? (_openConversation == null ? null : _openChannel); return c == null ? null : Channels.FirstOrDefault(x => x.Id == c); } }
        private string _openForum; public string OpenForum { get { return _openForum; } private set { _openForum = value; N(); N(nameof(PostBeside)); Where(); } }
        /// <summary>A post is open beside its forum (Discord's card press): OpenForum's cards and OpenConversation's rows both show.</summary>
        public bool PostBeside => _openForum != null && _openConversation != null;
        /// <summary>The server being shown; null at Home (OpenGuildId keeps the last server, whose channels stay listed).</summary>
        // a server opened by name (`name:<name>`, desktop before its id is learned) is the row of that name, whose id the store may already know
        public ServerInfo OpenServer => _openGuild == null || _openConversation != null && _openConversation.StartsWith("@me/") ? null
            : KnownServer(_openGuild) ?? (_openGuild.StartsWith("name:") ? AllServers.FirstOrDefault(s => !s.IsFolder && s.Name == _openGuild.Substring(5)) : null);
        /// <summary>Discord's Home is shown (the DM list in place of a server's channels): Home pressed or a DM opened, until a server is.</summary>
        public bool AtHome => _atHome;
        private bool _atHome = true;
        private void Home(bool on) { if (on == _atHome) return; _atHome = on; N(nameof(AtHome)); }
        public DmInfo OpenDm =>_openConversation != null && _openConversation.StartsWith("@me/") ? Dms.FirstOrDefault(d => "@me/" + d.Id == _openConversation) : null;
        /// <summary>Name of what Messages (or Posts) show: the DM, the channel or thread, the forum.</summary>
        public string OpenTitle => OpenDm?.Name ?? OpenChannelRow?.Name ?? StoredName(_openForum ?? _openConversation) ?? "";
        /// <summary>
        /// The channel, thread or forum shown (its Kind draws the header's icon): the listed row; a forum post outside the list = its card as a
        /// thread row under the forum. Null for a DM and while nothing is open.
        /// </summary>
        public ChannelInfo OpenChannelRow
        {
            get
            {
                if (_openForum != null) return _allChannels.FirstOrDefault(c => c.Id == _openForum.Split('/').Last());
                if (OpenChannel is ChannelInfo row) return row;
                var p = OpenPostCard; var at = SnowflakeChannel(_openConversation);
                if (p == null && at != null && StoredThread(at) is ChannelInfo thread) return thread;   // a text channel's thread: opened from its box, the Threads popout or the store
                return p == null || at == null || _openConversation.StartsWith("@me/") ? null : new ChannelInfo { Id = at, GuildId = p.GuildId, Name = p.Title, Kind = "thread", ParentId = p.ChannelId };
            }
        }
        /// <summary>A server text or announcement channel is open: Discord's header offers its Threads button there.</summary>
        public bool ThreadsHere { get { var c = OpenChannelRow; return c != null && _openForum == null && (c.Kind == "text" || c.Kind == "announcement") && !c.IsVoice; } }
        /// <summary>A DM or group DM is open: Discord's header offers Start Voice Call / Start Video Call only there.</summary>
        public bool CallsHere => OpenDm != null;
        /// <summary>A thread's parent channel or forum (Discord's header: "parent › thread"); null for anything else.</summary>
        public ChannelInfo OpenParent { get { var t = OpenChannelRow; return t?.IsThread == true && t.ParentId != null ? _allChannels.FirstOrDefault(c => c.Id == t.ParentId && !c.IsCategory) : null; } }
        /// <summary>What the live lists do not hold (a DM before the DM list loaded, a thread outside the sidebar's rows): its name from
        /// discord_cache.db (the account's stored DM list, the channels table), read once per key.</summary>
        private string StoredName(string key)
        {
            var ch = key?.Split(new[] { '/' }, 2).Last(); if (ch == null || ch.StartsWith("?")) return null;
            if (ch != _storedNameKey)
            {
                _storedNameKey = ch;
                try { _storedName = key.StartsWith("@me/") ? Cached<DmInfo>(Data, "dms").FirstOrDefault(d => d.Id == ch)?.Name : _cache?.ChannelName(ch); } catch { _storedName = null; }
            }
            return _storedName;
        }
        private string _storedNameKey, _storedName;
        /// <summary>The Open* objects follow the keys and the lists they are looked up in.</summary>
        /// <summary>
        /// `e` = called from a list's CollectionChanged: swapping rows there would throw (a bound ListBox is a second subscriber), so the rows that
        /// just came in get IsOpen set in place — this handler was subscribed first (constructor), before any ListBox builds their containers.
        /// </summary>
        private void Where(System.Collections.Specialized.NotifyCollectionChangedEventArgs e = null)
        {
            N(nameof(OpenServer)); N(nameof(OpenDm)); N(nameof(OpenTitle)); N(nameof(OpenChannelRow)); N(nameof(OpenParent)); N(nameof(ThreadsHere)); N(nameof(CallsHere)); N(nameof(MemberListAvailable)); N(nameof(MembersShown)); N(nameof(ComposePlaceholder));
            EmojiUsability(); StickerUsability();
            if (e == null) { MarkOpen(); return; }
            if (e.NewItems != null) foreach (var row in e.NewItems) Stamp(row);
        }
        /// <summary>Messages show what Discord renders now; false while they are the stored rows (an open or a server switch, before Discord's rows arrive).</summary>
        private bool _messagesLive; public bool MessagesLive { get { return _messagesLive; } private set { if (_messagesLive != value) { _messagesLive = value; N(); } } }
        private string _historyStats = ""; public string HistoryStats { get { return _historyStats; } private set { if (_historyStats == value) return; _historyStats = value; N(); } }
        /// <summary>Input and output 0–100 on both tiers (a percent of Discord's slider: the app's output runs 0–200). null until read (audio.devices /
        /// audio.*volume); then kept current by what Discord stores (ApplyVoiceSettings).</summary>
        private int? _inVol; public int? InputVolume { get { return _inVol; } private set { _inVol = value; N(); N(nameof(InputVolumeText)); } }
        private int? _outVol; public int? OutputVolume { get { return _outVol; } private set { _outVol = value; N(); N(nameof(OutputVolumeText)); } }
        public string InputVolumeText => _inVol == null ? "" : _inVol + "%";
        public string OutputVolumeText => _outVol == null ? "" : _outVol + "%";
        public const int VolumeStep = 10;
        /// <summary>A level or device changed in Discord itself (VoiceStore, UI thread): the sliders move, the lists mark Discord's device by id.
        /// A device id the list lacks waits for the next dropdown open, which reads the list live.</summary>
        internal void ApplyVoiceSettings(VoiceSettings s)
        {
            if (s.InputVolume != null) InputVolume = s.InputVolume;
            if (s.OutputVolume != null) OutputVolume = s.OutputVolume;
            void Mark(ObservableCollection<DeviceInfo> list, string id)
            {
                if (id == null || !list.Any(d => d.Id == id) || list.Any(d => d.Selected && d.Id == id)) return;
                Replace(list, list.Select(d => new DeviceInfo { Kind = d.Kind, Name = d.Name, Id = d.Id, Selected = d.Id == id }).ToList());
            }
            Mark(InputDevices, s.InputDeviceId); Mark(OutputDevices, s.OutputDeviceId); Mark(CameraDevices, s.VideoDeviceId);
            _storedVoice = s; foreach (var u in VoiceUsers) StampUserVoice(u, s);
        }
        /// <summary>The level / devices of whichever session carries voice: the app's own menus (posted input) or the logged-in web session's.</summary>
        public bool InputVolumeAvailable => VoiceBackend != null && VoiceBackend.Has(Caps.Volume) && (VoiceBackend != _web || WebUsable);
        public bool DevicesAvailable => VoiceBackend != null && VoiceBackend.Has(Caps.Devices) && (VoiceBackend != _web || WebUsable);
        public bool OutputVolumeAvailable => VoiceBackend != null && VoiceBackend.Has(Caps.Volume);
        public int OnlineFriends => Friends.Count(f => f.IsOnline);

        // ---------- element state (text boxes + running selection) ----------
        private string _compose = ""; public string ComposeText { get { return _compose; } set { _compose = value ?? ""; N(); NCount(); ComposeTyped(); } }
        /// <summary>Discord's message limit as the plugin knows it (`Consts.MessageLimit`, 2,000 characters; Nitro's 4,000 is not read).</summary>
        public int ComposeLimit => DiscordBridgePlugin.Consts.MessageLimit;   // TODO learn the account's limit from Discord's counter ("N characters remaining", both tiers: limit = length + remaining)
        /// <summary>Characters (code points, as Discord counts) left before the limit in the box in use (EditText while editing in its row); negative past it.</summary>
        public int ComposeRemaining => ComposeLimit - CodePoints(EditingInRow ? EditText : ComposeText);
        public bool ComposeOverLimit => ComposeRemaining < 0;
        /// <summary>Discord's counter: the remaining count as text once within `Consts.CountShowWithin` of the limit, empty before.</summary>
        public string ComposeCountText => ComposeRemaining <= DiscordBridgePlugin.Consts.CountShowWithin ? ComposeRemaining.ToString() : "";
        private static int CodePoints(string s) { var n = 0; foreach (var c in s) if (!char.IsLowSurrogate(c)) n++; return n; }
        private void NCount() { N(nameof(ComposeRemaining)); N(nameof(ComposeOverLimit)); N(nameof(ComposeCountText)); }
        private int _caret = -1;
        /// <summary>Where an emoji pick goes into ComposeText: the ComposeBox element keeps it at its caret and moves its caret after a pick; -1 (a
        /// theme's own box) or past the text = the end.</summary>
        public int ComposeCaret { get { return _caret; } set { if (_caret == value) return; _caret = value; N(); ComposeTyped(); } }
        /// <summary>The message being edited, as Discord's inline editor holds it (EditBox, in the row); ComposeText keeps the draft meanwhile.</summary>
        private string _editText = ""; public string EditText { get { return _editText; } set { _editText = value ?? ""; N(); NCount(); ComposeTyped(); } }
        private int _editCaret = -1; public int EditCaret { get { return _editCaret; } set { if (_editCaret == value) return; _editCaret = value; N(); ComposeTyped(); } }
        /// <summary>The StartDm box's text = the startdm search scope's query (typing suggests people; a pick fills the name being typed).</summary>
        public string StartDmName { get { return FindStartDm.Query; } set { FindStartDm.Query = value; } }
        private string _search = ""; public string SearchText { get { return _search; } set { _search = value ?? ""; N(); } }
        private MessageInfo _selected; public MessageInfo SelectedMessage { get { return _selected; } set { _selected = value; N(); N(nameof(HasSelection)); Pins(); } }
        public bool HasSelection => _selected != null;
        /// <summary>The selected message is in Pinned (read for the open conversation when the Pinned list shows, or after a pin/unpin).</summary>
        public bool SelectedPinned => _selected != null && Pinned.Any(m => m.Id == _selected.Id);
        public string PinLabel => L(SelectedPinned ? "LOCDiscordBridge_PinOff" : "LOCDiscordBridge_PinOn");
        private void Pins() { N(nameof(SelectedPinned)); N(nameof(PinLabel)); }
        private bool _webWindow; public bool WebWindowShown { get { return _webWindow; } set { _webWindow = value; N(); N(nameof(DiscordWindowLabel)); } }
        public string DiscordWindowLabel => L(WebWindowShown ? "LOCDiscordBridge_DiscordWindowOff" : "LOCDiscordBridge_DiscordWindowOn");
        /// <summary>A dialog of Discord's lies over the web session's page and takes its presses (nobody sees it: the page is off-screen);
        /// `discord.open` shows the page to close it (`WebCoverAsync`).</summary>
        private bool _webBlocked; public bool WebBlocked { get { return _webBlocked; } private set { if (_webBlocked != value) { _webBlocked = value; N(); } } }
        /// <summary>Discord Desktop's window is on screen: shown, not minimized, not in the tray, not parked. Read every poll.</summary>
        private bool _desktopShown; public bool DesktopShown { get { return _desktopShown; } private set { if (_desktopShown != value) { _desktopShown = value; N(); N(nameof(DesktopWindowLabel)); } } }
        public string DesktopWindowLabel => L(DesktopShown ? "LOCDiscordBridge_DesktopWindowOff" : "LOCDiscordBridge_DesktopWindowOn");
        private void ReadDesktopShown() => DesktopShown = (_desktop as DesktopBackend)?.Desktop.OnScreen == true;
        /// <summary>Discord's member list panel is open (read every poll): Members then follows it live; closed, Members is the stored list.</summary>
        private bool _memberListShown; public bool MemberListShown { get { return _memberListShown; } private set { if (_memberListShown != value) { _memberListShown = value; N(); N(nameof(MemberListLabel)); } } }
        public string MemberListLabel => L(MemberListShown ? "LOCDiscordBridge_MemberListOff" : "LOCDiscordBridge_MemberListOn");
        /// <summary>The open conversation has a member list: anything but a DM known to be 1:1 (they have none; a DM not in Dms yet may be a group).</summary>
        public bool MemberListAvailable => _openConversation != null && OpenDm?.IsGroup != false;
        private ServerInfo _selServer; public ServerInfo SelectedServer { get { return _selServer; } set { _selServer = value; N(); } }
        private ChannelInfo _selChannel; public ChannelInfo SelectedChannel { get { return _selChannel; } set { _selChannel = value; N(); } }
        private ChannelInfo _selVoice; public ChannelInfo SelectedVoiceChannel { get { return _selVoice; } set { _selVoice = value; N(); } }
        private DmInfo _selDm; public DmInfo SelectedDm { get { return _selDm; } set { _selDm = value; N(); } }
        private FriendInfo _selFriend; public FriendInfo SelectedFriend { get { return _selFriend; } set { _selFriend = value; N(); } }
        private PostInfo _selPost; public PostInfo SelectedPost { get { return _selPost; } set { _selPost = value; N(); } }
        private MemberInfo _selMember; public MemberInfo SelectedMember { get { return _selMember; } set { _selMember = value; N(); } }
        private CacheStore.Hit _selHit; public CacheStore.Hit SelectedHit { get { return _selHit; } set { _selHit = value; N(); } }
        private CacheStore.Conversation _selConv; public CacheStore.Conversation SelectedConversation { get { return _selConv; } set { _selConv = value; N(); if (value != null) HistoryKey = value.Id; } }
        private DeviceInfo _selIn; public DeviceInfo SelectedInputDevice { get { return _selIn; } set { _selIn = value; N(); } }
        private DeviceInfo _selOut; public DeviceInfo SelectedOutputDevice { get { return _selOut; } set { _selOut = value; N(); } }
        private DeviceInfo _selCam; public DeviceInfo SelectedCameraDevice { get { return _selCam; } set { _selCam = value; N(); } }

        /// <summary>select.&lt;kind&gt;:&lt;id|name&gt; — server|channel|voice|dm|friend|post|member|message|hit|conversation.</summary>
        public bool Select(string kind, string id)
        {
            switch (kind)
            {
                case "server": return Got(SelectedServer = KnownServer(id) ?? AllServers.FirstOrDefault(x => !x.IsFolder && x.Name == id));
                case "channel": return Got(SelectedChannel = Channels.FirstOrDefault(x => x.Id == id || x.Name == id));
                case "voice": return Got(SelectedVoiceChannel = VoiceRooms.FirstOrDefault(x => x.Id == id || x.Name == id));
                case "dm": return Got(SelectedDm = Dms.FirstOrDefault(x => x.Id == id || x.Name == id));
                case "friend": return Got(SelectedFriend = Friends.FirstOrDefault(x => x.Id == id || x.Name == id));
                case "post": return Got(SelectedPost = Posts.FirstOrDefault(x => x.Id == id));
                case "member": return Got(SelectedMember = Members.FirstOrDefault(x => !x.IsCategory && (x.Id == id || x.Name == id)));
                case "message": return Got(SelectedMessage = Messages.FirstOrDefault(x => x.Id == id) ?? Pinned.FirstOrDefault(x => x.Id == id));
                case "hit": return Got(SelectedHit = SearchResults.FirstOrDefault(x => x.Row.Id == id));
                case "conversation": return Got(SelectedConversation = HistoryConversations.FirstOrDefault(x => x.Id == id));
                case "input": SelectedInputDevice = InputDevices.FirstOrDefault(x => x.Name == id); return SelectedInputDevice != null;
                case "output": SelectedOutputDevice = OutputDevices.FirstOrDefault(x => x.Name == id); return SelectedOutputDevice != null;
                case "camera": SelectedCameraDevice = CameraDevices.FirstOrDefault(x => x.Name == id); return SelectedCameraDevice != null;
            }
            return false;
        }
        private bool Got(object item) { if (item != null) Picked(item); return item != null; }   // SelectedActions follow select.* too

        // ---------- tiers ----------
        public enum BackendMode { Auto, Web, Desktop }
        private BackendMode _mode = BackendMode.Auto; public BackendMode Mode { get { return _mode; } set { _mode = value; if (_desktop is DesktopBackend db) db.Desktop.Managed = value != BackendMode.Web; N(); Tiers(); } }   // Web: the app is left as the user runs it

        // ---------- back ----------
        /// <summary>Opens that succeeded (guild.open, ch.open, dm.open, post.open as commands with their argument), newest last; nav.back replays the one before.</summary>
        private readonly List<string> _nav = new List<string>();
        /// <summary>Back has somewhere to go: an open share picker (closed first), else the previous conversation.</summary>
        public bool CanGoBack => _nav.Count > 1 || ShareShown;
        private static readonly HashSet<string> NavVerbs = new HashSet<string> { "guild.open", "ch.open", "dm.open", "post.open", "post.side" };
        private void Visited(string verb, string arg)
        {
            if (!NavVerbs.Contains(verb) || arg == "" || arg.EndsWith("?")) return;
            var cmd = verb + ":" + arg;
            if (_nav.Count > 0 && _nav[_nav.Count - 1] == cmd) return;
            _nav.Remove(cmd); _nav.Add(cmd); if (_nav.Count > 20) _nav.RemoveAt(0);
            N(nameof(CanGoBack));
        }
        private bool _desktopAvailable; public bool DesktopAvailable { get { return _desktopAvailable; } private set { if (_desktopAvailable != value) { _desktopAvailable = value; N(); Tiers(); } } }
        private bool WebUsable => _web != null && _web.Available && LoggedIn;
        /// <summary>Desktop first (owner's rule): the app is the data source whenever it is available; the web session serves only when it is not (or Mode=Web).</summary>
        public bool UsingWeb => Mode == BackendMode.Web || !DesktopAvailable;
        public bool UsingDesktop => !UsingWeb && DesktopAvailable;
        public bool VoiceOnDesktop => DesktopAvailable && Mode != BackendMode.Web;
        /// <summary>
        /// Handles (unique usernames) of the two sessions; null while unknown. When they differ, Auto behaves exactly like Desktop mode: the
        /// app is the only source for lists, messages, voice and actions, web-only actions are refused, the logged-in web session is ignored
        /// (its servers, DMs and friends are a different person's). Only an explicit Web mode uses it, as that account.
        /// </summary>
        private string _webAccount, _desktopAccount;
        public string WebAccount { get { return _webAccount; } private set { if (_webAccount != value) { _webAccount = value; N(); N(nameof(AccountMismatch)); Tiers(); } } }
        public string DesktopAccount { get { return _desktopAccount; } private set { if (_desktopAccount != value) { _desktopAccount = value; N(); N(nameof(AccountMismatch)); Tiers(); } } }
        private bool AccountsDiffer => WebAccount != null && DesktopAccount != null && !string.Equals(WebAccount, DesktopAccount, StringComparison.OrdinalIgnoreCase);
        /// <summary>Both handles read and equal: only then may Auto hand the app's account work to the web session.</summary>
        private bool AccountsMatch => WebAccount != null && DesktopAccount != null && string.Equals(WebAccount, DesktopAccount, StringComparison.OrdinalIgnoreCase);
        /// <summary>What Auto runs in the web session when the accounts match (`can` in DispatchAsync): faster there than posted input in the ghost.</summary>
        private const Caps WebFirst = Caps.Send | Caps.Reply | Caps.Edit | Caps.Delete | Caps.RemoveAttachment | Caps.Pin | Caps.NewReaction | Caps.ToggleReaction | Caps.MarkRead | Caps.Reactors | Caps.ServerEmojis | Caps.Polls | Caps.Presence | Caps.Attach | Caps.Stickers | Caps.MarkUnread | Caps.Forward | Caps.Favorites;
        public bool AccountMismatch => Mode == BackendMode.Auto && DesktopAvailable && AccountsDiffer;
        /// <summary>Typing (send, reply, edit): the app types itself (posted input, DesktopDiscord.Actions) whenever it is the data source; otherwise
        /// the logged-in web session — unless Auto would mix two accounts.</summary>
        public bool CanType => UsingDesktop && _desktop?.Has(Caps.Send) == true || Mode != BackendMode.Desktop && WebUsable && !AccountMismatch;
        /// <summary>Files can be sent (attach.pick): the app when it can (Caps.Attach), else the logged-in web session, like CanType.</summary>
        public bool CanAttach => UsingDesktop && _desktop?.Has(Caps.Attach) == true || Mode != BackendMode.Desktop && WebUsable && !AccountMismatch;
        public bool CanSetStatus => UsingDesktop && _desktop?.Has(Caps.Presence) == true || Mode != BackendMode.Desktop && WebUsable && !AccountMismatch;
        public bool HasImages => Data?.Has(Caps.Images) == true && (Data != _web || WebUsable);   // desktop: from Discord's HTTP cache (ChromiumCache)
        public bool HasHistory => _cache != null;
        public string TierHint => CanType ? "" : AccountMismatch ? F("LOCDiscordBridge_Msg_TierHintMismatch", WebAccount, DesktopAccount) : L(DesktopAvailable ? "LOCDiscordBridge_Msg_TierHintDesktop" : "LOCDiscordBridge_Msg_TierHintNone");
        public string DataSource => Data == null ? "none" : Data.Name;
        private void Tiers() { CommandManager.InvalidateRequerySuggested(); foreach (var n in new[] { nameof(UsingWeb), nameof(UsingDesktop), nameof(VoiceOnDesktop), nameof(ShareAudioApplies), nameof(CanType), nameof(CanForwardSend), nameof(CanAttach), nameof(CanRecordVoice), nameof(CanSetStatus), nameof(HasImages), nameof(TierHint), nameof(DataSource), nameof(InputVolumeAvailable), nameof(OutputVolumeAvailable), nameof(DevicesAvailable) }) N(n); }

        private IDiscordBackend Data => UsingWeb ? (IDiscordBackend)_web : _desktop;
        private IDiscordBackend VoiceBackend => VoiceOnDesktop && _desktop != null && _desktop.Running ? (IDiscordBackend)_desktop : Data;
        /// <summary>Screen shares go through the web session, the one tier where `ShareAudio` counts (Discord Desktop handles its own sound).</summary>
        public bool ShareAudioApplies => _web != null && VoiceBackend == _web;
        private void RefreshDesktopAvailable() { DesktopRunning = _desktop?.Running == true; DesktopAvailable = _desktop != null && (DesktopRunning || (Mode != BackendMode.Web && _desktop.Available)); }
        private bool _desktopRunning; public bool DesktopRunning { get { return _desktopRunning; } private set { if (_desktopRunning == value) return; _desktopRunning = value; N(); N(nameof(ShareAudioApplies)); if (!value) RestartNeeded = false; } }
        /// <summary>Discord Desktop runs without the occlusion switch: covered, it freezes until the next action restarts it (DesktopDiscord.EnsureAttached); clears with that restart or when it stops.</summary>
        private bool _restartNeeded; public bool RestartNeeded { get { return _restartNeeded; } private set { _restartNeeded = value; N(); } }

        private bool _dmsDone, _channelsDone, _membersDone, _historyDone, _postsDone, _friendsDone, _reactorsDone = true;
        public bool ReactorsDone { get { return _reactorsDone; } private set { _reactorsDone = value; N(); } }
        public bool DmsDone { get { return _dmsDone; } private set { _dmsDone = value; N(); } }
        public bool ChannelsDone { get { return _channelsDone; } private set { _channelsDone = value; N(); } }
        public bool MembersDone { get { return _membersDone; } private set { _membersDone = value; N(); } }
        public bool HistoryDone { get { return _historyDone; } private set { _historyDone = value; N(); } }
        public bool PostsDone { get { return _postsDone; } private set { _postsDone = value; N(); } }
        public bool FriendsDone { get { return _friendsDone; } private set { _friendsDone = value; N(); } }
        /// <summary>The list's top is shown: the last `*.above` answered "top" while the same row was first (a read since may start lower).</summary>
        public bool ChannelsTopDone => TopDone("channels", Channels.FirstOrDefault()?.Id);
        public bool DmsTopDone => TopDone("dms", Dms.FirstOrDefault()?.Id);
        public bool MembersTopDone => TopDone("members", Members.FirstOrDefault()?.Id ?? Members.FirstOrDefault()?.Name);
        public bool FriendsTopDone => TopDone("friends", Friends.FirstOrDefault()?.Id);
        private readonly Dictionary<string, string> _topAt = new Dictionary<string, string>();
        private bool TopDone(string list, string first) => first == null || _topAt.TryGetValue(list, out var at) && at == first;
        private void AtTop(string list, string first, string property) { _topAt[list] = first; N(property); }

        public ICommand Run { get; }
        /// <summary>discord.open / discord.close → the plugin shows or hides the web session window.</summary>
        public event Action<bool> OpenDiscordRequested;
        /// <summary>discord.settings → the plugin shows the web session window on User Settings (audio devices, notifications…).</summary>
        public event Action OpenSettingsRequested;
        /// <summary>plugin.settings → the plugin opens its own settings page in Playnite.</summary>
        public event Action OpenPluginSettingsRequested;
        /// <summary>voice.shareaudio → the plugin saves the preference (no restart: the web picker applies it per share).</summary>
        public event Action<bool> ShareAudioChanged;
        public bool PollingEnabled { get { return _poll.IsEnabled; } set { if (value && !_stopping) _poll.Start(); else { _poll.Stop(); _settle.Stop(); } N(); } }
        /// <summary>The poll's base interval (1 s, 5 s in a game or with Playnite in the background). While Discord Desktop pushes changes the clock
        /// is only a heartbeat (`Heartbeat`) and the base is the floor between polls (`DiscordChanged`).</summary>
        public TimeSpan PollInterval { get { return _baseInterval; } set { _baseInterval = value; ApplyPollClock(); } }
        private TimeSpan _baseInterval = TimeSpan.FromMilliseconds(DiscordBridgePlugin.Consts.PollMs);
        private static readonly TimeSpan Heartbeat = TimeSpan.FromSeconds(30), Settle = TimeSpan.FromMilliseconds(150);
        private bool EventDriven => UsingDesktop && (_desktop as DesktopBackend)?.Desktop.ChangeEvents == true;
        private void ApplyPollClock() { var want = EventDriven ? Heartbeat : _baseInterval; if (_poll.Interval != want) _poll.Interval = want; }

        /// <summary>
        /// Discord pushed a change (DesktopDiscord.Changed): poll once it went quiet for 150 ms — never sooner than `ChangeFloor` after the last
        /// poll ended, never later than that (or the base interval, if shorter) after the first change of a burst.
        /// </summary>
        private void DiscordChanged()
        {
            if (!PollingEnabled || !UsingDesktop) return;
            if (_polling) { _changedDuringPoll = true; return; }   // the running poll may have read before the change: one more when it ends
            var now = DateTime.UtcNow;
            if (!_settle.IsEnabled) _changeFirst = now;
            var gap = ChangeFloor < _baseInterval ? ChangeFloor : _baseInterval;   // a burst that never goes quiet (typing dots, a row fading in) waits no longer than the floor
            var settled = now + Settle; var cap = _changeFirst + gap; var floor = _lastPollAt + ChangeFloor;
            var due = settled < cap ? settled : cap; if (due < floor) due = floor;
            _settle.Stop(); _settle.Interval = due > now ? due - now : TimeSpan.FromMilliseconds(1); _settle.Start();
        }
        /// <summary>Playnite in front: soon (a call's speaking ring changes all the time: no busier than the old 2 s clock); else the base interval.</summary>
        private TimeSpan ChangeFloor => !PlayniteInFront ? _baseInterval : TimeSpan.FromMilliseconds(InVoice ? DiscordBridgePlugin.Consts.ChangeFloorInCallMs : DiscordBridgePlugin.Consts.ChangeFloorMs);
        private readonly System.Windows.Threading.DispatcherTimer _settle = new System.Windows.Threading.DispatcherTimer(System.Windows.Threading.DispatcherPriority.Normal);
        /// <summary>A poll as soon as the command ends, both tiers: an open reads rows and composer only; members, badges and voice come with it.</summary>
        private void PollSoon(string after) { _pollAfter = after; _pollAfterAt = System.Diagnostics.Stopwatch.StartNew(); if (!PollingEnabled) return; _settle.Stop(); _settle.Interval = Settle; _settle.Start(); }
        /// <summary>The open the next poll completes (logged: when it ran after the command, what it filled).</summary>
        private string _pollAfter; private System.Diagnostics.Stopwatch _pollAfterAt;

        /// <summary>
        /// Work a typed value starts runs once typing paused `Consts.TypingSettleMs`: every change restarts the wait, so a binding that updates per
        /// keystroke (the catalog's text boxes and any theme's) costs one run. `now` runs it at once and drops what was waiting (a cleared box).
        /// `ms` = another pause for work that leaves the plugin (the GIF search).
        /// </summary>
        private void AfterTyping(string key, Action run, bool now = false, int ms = DiscordBridgePlugin.Consts.TypingSettleMs)
        {
            if (_stopping) return;
            if (!_typing.TryGetValue(key, out var t))
            {
                _typing[key] = t = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromMilliseconds(ms) };
                t.Tick += (s, e) => { t.Stop(); ((Action)t.Tag)(); };
            }
            t.Stop(); t.Tag = run;
            if (now) run(); else t.Start();
        }
        private readonly Dictionary<string, System.Windows.Threading.DispatcherTimer> _typing = new Dictionary<string, System.Windows.Threading.DispatcherTimer>();
        /// <summary>Runs what waits for typing to pause, now (tests: no dispatcher loop runs the timers).</summary>
        internal void Typed() { foreach (var t in _typing.Values.Where(t => t.IsEnabled).ToList()) { t.Stop(); ((Action)t.Tag)(); } }
        private DateTime _changeFirst, _lastPollAt; private bool _changedDuringPoll;
        public bool NotifyOnUnread { get; set; } = true;
        public bool NotifyOnProblems { get; set; } = true;
        public event PropertyChangedEventHandler PropertyChanged;
        private void N([CallerMemberName] string n = null) => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(n));
    }
}

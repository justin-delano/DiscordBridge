using System;
using System.Collections.Generic;
using Newtonsoft.Json;

namespace DiscordBridge
{
    public enum DeviceKind { Input, Output, Camera }

    /// <summary>One of the user panel's audio menus read once: its device list and its level (null = unreadable).</summary>
    public sealed class AudioMenu { public List<DeviceInfo> Devices { get; set; } = new List<DeviceInfo>(); public int? Level { get; set; } }
    /// <summary>Your own settings for one person in a call, as their menu shows them: Mute (only you stop hearing them), volume 0–100.</summary>
    public sealed class UserVoiceState { public bool Muted { get; set; } public int? Volume { get; set; } public override string ToString() => (Muted ? "muted " : "") + Volume; }

    /// <summary>
    /// A channel's / server's / DM's notification settings as its right-click menu shows them (`NotifyIds`): muted, the checked level of
    /// Notification Settings (null = not read / no such submenu, e.g. a DM), a server's check items by `NotifyIds.Flags` key.
    /// </summary>
    public sealed class NotifyState
    {
        public bool Muted { get; set; }
        public string Level { get; set; }
        public Dictionary<string, bool> Flags { get; set; } = new Dictionary<string, bool>();
        /// <summary>The Mute submenu's items in Discord's order.</summary>
        public static readonly string[] MuteTimes = { "15m", "1h", "3h", "8h", "24h", "forever" };
        /// <summary>A channel's Notification Settings radios in Discord's order; a server's lack "default".</summary>
        public static readonly string[] Levels = { "default", "all", "mentions", "nothing" };
        public override string ToString() => (Muted ? "muted" : "unmuted") + (Level == null ? "" : " " + Level);
    }

    /// <summary>An item of a choice element (a dropdown): its face, whether it is Discord's current one, and the argument a pick passes.</summary>
    public interface IChoice { string DisplayName { get; } bool Selected { get; } string ChoiceValue { get; } }

    /// <summary>One of your statuses for a choice element: Code online|idle|dnd|invisible, DisplayName localized, Selected = the current one.</summary>
    public sealed class StatusChoice : IChoice
    {
        public StatusChoice(string code, string name, bool selected) { Code = code; DisplayName = name; Selected = selected; }
        public string Code { get; }
        public string DisplayName { get; }
        public bool Selected { get; }
        public string ChoiceValue => Code;
        public string OpenCommand => "status.set:" + Code;
        public override string ToString() => (Selected ? "● " : "○ ") + DisplayName;
    }

    /// <summary>An audio/video device as Discord lists it. Set with audio.input|output|camera:&lt;Name&gt;.</summary>
    public sealed class DeviceInfo : IChoice
    {
        string IChoice.ChoiceValue => Name;
        public DeviceKind Kind { get; set; }
        /// <summary>Discord's full name ("Fractal Scape (Fractal Scape Dongle) (36bc:0001)"); commands use this one.</summary>
        public string Name { get; set; }
        /// <summary>Name without the trailing USB vendor:product id ("(36bc:0001)"), which makes every entry of one headset look alike.</summary>
        public string DisplayName => System.Text.RegularExpressions.Regex.Replace(Name ?? "", @"\s*\([0-9a-fA-F]{4}:[0-9a-fA-F]{4}\)\s*$", "");
        public bool Selected { get; set; }
        /// <summary>Discord's device id: the menu radio's id after `-devices--` ("default", a Windows endpoint id); matches `MediaEngineStore`'s
        /// `inputDeviceId`/`outputDeviceId`. Null from the settings pickers (no id there).</summary>
        public string Id { get; set; }
        public string OpenCommand => (Kind == DeviceKind.Input ? "audio.input:" : Kind == DeviceKind.Output ? "audio.output:" : "audio.camera:") + Name;
        public string SelectCommand => (Kind == DeviceKind.Input ? "select.input:" : Kind == DeviceKind.Output ? "select.output:" : "select.camera:") + Name;
        [JsonIgnore] public ItemVerbs Do => new ItemVerbs(this);
        public override string ToString() => (Selected ? "● " : "○ ") + Name;
    }

    /// <summary>
    /// A window or screen the open share picker offers. Id = "window:&lt;title&gt;" or "screen:&lt;n&gt;" (1-based, the picker's order); titles are the
    /// windows' own, screen names are the picker's (localized by Chromium/Discord, shown only, never matched).
    /// </summary>
    public sealed class ShareSource : Notifying, ILive
    {
        public string Id { get; set; }
        public string Name { get; set; }
        /// <summary>window | screen</summary>
        public string Kind { get; set; }
        public bool IsScreen => Kind == "screen";
        public string OpenCommand => "voice.share:" + Id;
        /// <summary>The one top-level window with this title (none when two share it: no thumbnail, never a guess); screens: the monitor.</summary>
        [JsonIgnore] public IntPtr Hwnd { get; set; }
        [JsonIgnore] public IntPtr Monitor { get; set; }
        /// <summary>The window's process image, for its icon (`DiscordBridge_ShareIconConverter`); null for screens.</summary>
        public string ExePath { get; set; }
        /// <summary>The window is minimized: capture delivers nothing → the icon shows instead of a thumbnail.</summary>
        public bool Minimized { get; set; }
        /// <summary>Picked: Discord is starting this stream (the tile shows it at once).</summary>
        private bool _starting; public bool Starting { get => _starting; set => Set(ref _starting, value); }
        /// <summary>A live thumbnail is possible (a window of its own, not minimized, or a monitor).</summary>
        public bool HasPreview => Monitor != IntPtr.Zero || Hwnd != IntPtr.Zero && !Minimized;
        [JsonIgnore] public LiveTarget Live => !HasPreview ? null : Monitor != IntPtr.Zero ? new LiveTarget { Handle = Monitor, IsMonitor = true, Fps = 5 } : new LiveTarget { Handle = Hwnd, Fps = 5 };
        [JsonIgnore] public ItemVerbs Do => new ItemVerbs(this);
        public override string ToString() => (IsScreen ? "▭ " : "▢ ") + Name;
    }

    /// <summary>
    /// A row of the Forward popout (Discord's "Forward To"): a DM, group DM, text channel or thread. Key = `@me/&lt;dm&gt;` or `&lt;guild&gt;/&lt;channel&gt;`;
    /// Where = what Discord's row shows under the name (a 1:1 DM's username, a channel's server, a thread's parent channel).
    /// </summary>
    public sealed class ForwardDestination : Notifying
    {
        public string Key { get; set; }
        public string Name { get; set; }
        public string Where { get; set; }
        /// <summary>dm | group | text | announcement | thread | … (ChannelInfo.Kind for channels).</summary>
        public string Kind { get; set; }
        public bool IsDm => Kind == "dm" || Kind == "group";
        /// <summary>A DM's avatar, a group's icon, a channel's server icon; null = the initial.</summary>
        public string AvatarUrl { get; set; }
        /// <summary>The destination chosen (ForwardTo); Send forwards there.</summary>
        private bool _picked; public bool Picked { get => _picked; set => Set(ref _picked, value); }
        public string PickCommand => "forward.pick:" + Key;
        public override string ToString() => (IsDm ? "@ " : "# ") + Name + (string.IsNullOrEmpty(Where) ? "" : " · " + Where);
    }

    /// <summary>What a live image shows (`BridgeElements.LiveSource`): a window or monitor, optionally one rectangle of it relative to its top-left
    /// (empty = the client area / whole monitor), read back at most `Fps` times a second.</summary>
    public sealed class LiveTarget
    {
        public IntPtr Handle { get; set; }
        public bool IsMonitor { get; set; }
        public int X { get; set; }
        public int Y { get; set; }
        public int Width { get; set; }
        public int Height { get; set; }
        public int Fps { get; set; } = 30;
    }
    /// <summary>An item with live pixels.</summary>
    public interface ILive { LiveTarget Live { get; } }

    /// <summary>
    /// A video Discord shows in the call (someone's stream or camera, yours included): where it is drawn inside Discord's window, captured from
    /// there (`Live`; a theme binds `DiscordBridge_LiveImageStyle` with Tag = Live). Id = "&lt;username&gt;#&lt;stream|camera&gt;#&lt;n&gt;" (n = that
    /// person's n-th tile of that kind). The rectangle follows Discord's layout every poll; the capture moves with it.
    /// </summary>
    public sealed class VideoFeed : Notifying, ILive
    {
        public string Id { get; set; }
        /// <summary>The person's username (one of the call's participants), else null.</summary>
        public string Username { get; set; }
        public string Name { get; set; }
        /// <summary>Discord draws it (Live set); false = a stream nobody here watches yet: Discord's own tile offers Watch Stream (`WatchCommand`).</summary>
        private bool _watching; public bool Watching { get => _watching; set => Set(ref _watching, value); }
        public string WatchCommand => "voice.watch:" + (Username ?? "");
        /// <summary>Shown large (`video.focus`); pressing it again goes back to the grid.</summary>
        private bool _focused; public bool Focused { get => _focused; set => Set(ref _focused, value); }
        public string FocusCommand => "video.focus:" + Id;
        /// <summary>Discord's own call view has it focused (`focusedVideo_`): Discord then draws no other tile.</summary>
        public bool DiscordFocused { get; set; }
        /// <summary>Discord shows it picture-in-picture (its call view is not open: another conversation is): small; focusing it opens the call view again.</summary>
        public bool Pip { get; set; }
        /// <summary>stream | camera (by structure: a stream sits in Discord's zoomable container).</summary>
        public string Kind { get; set; }
        public bool IsStream => Kind == "stream";
        private LiveTarget _live;
        [JsonIgnore] public LiveTarget Live { get => _live; set { if (!Same(_live, value)) { _live = value; Raise(nameof(Live)); } } }
        /// <summary>Where the video sits in Discord's window (window-relative px): diagnostics and the harness snapshot.</summary>
        public string Rect => _live == null ? "" : $"{_live.X},{_live.Y} {_live.Width}x{_live.Height}";
        private static bool Same(LiveTarget a, LiveTarget b) =>
            a == null ? b == null : b != null && a.Handle == b.Handle && a.X == b.X && a.Y == b.Y && a.Width == b.Width && a.Height == b.Height;
        public override string ToString() => $"▶ {Name} {Rect}";
    }

    public sealed class VoiceState
    {
        [JsonProperty("connected")] public bool Connected { get; set; }
        [JsonProperty("muted")] public bool Muted { get; set; }
        [JsonProperty("deafened")] public bool Deafened { get; set; }
        [JsonProperty("sharing")] public bool Sharing { get; set; }
        [JsonProperty("channel")] public string ChannelText { get; set; }
        /// <summary>The voice panel's link to the channel we are in (`/channels/&lt;server&gt;/&lt;channel&gt;`; web). Null = only ChannelText (desktop).</summary>
        [JsonProperty("path")] public string ChannelPath { get; set; }
        [JsonProperty("speaking")] public List<string> Speaking { get; set; } = new List<string>();
        /// <summary>People in the DM call we are in (call tiles); empty for voice channels, whose occupants come from the channel rows.</summary>
        [JsonProperty("participants")] public List<VoiceUser> Participants { get; set; } = new List<VoiceUser>();
        /// <summary>Voice effects Discord draws now (`VoiceUser.Effect`): the call view tile's username → its emoji (null when not shown).</summary>
        [JsonProperty("effects")] public Dictionary<string, string> Effects { get; set; } = new Dictionary<string, string>();
        [JsonProperty("muteAttr")] public string MuteAttrs { get; set; }
        [JsonProperty("deafenAttr")] public string DeafenAttrs { get; set; }
        /// <summary>
        /// A call waits for us (not connected): Discord shows a `centerButton_` Button with the `join_` token — inside `callContainer_` (the open DM's
        /// call panel → `Incoming` = that DM's id) or in its ring popup (any view; the caller's name in the popup's `title_` sibling, no id). Same rule
        /// on both tiers.
        /// </summary>
        [JsonProperty("incomingCall")] public bool IncomingCall { get; set; }
        [JsonProperty("incoming")] public string Incoming { get; set; }
        [JsonProperty("incomingName")] public string IncomingName { get; set; }
        /// <summary>The waiting call still rings: its decline (`disconnect_` center) button is there. A declined call in the open DM keeps IncomingCall
        /// (its panel still offers "Join Call") but stops ringing.</summary>
        [JsonProperty("ringing")] public bool Ringing { get; set; }
        /// <summary>Our camera is on: the call bar's camera button (the second `attachedButton_` center button, after the mic) carries `active_`.
        /// null when no call bar is in view (another conversation open): the state is unknown then, not off.</summary>
        [JsonProperty("camera")] public bool? Camera { get; set; }
        /// <summary>The waiting call is a video call: its ring popup offers Join Video Call beside Join Call (two `join_` center buttons; a voice ring has one).
        /// The open DM's own call panel always shows both → false there.</summary>
        [JsonProperty("incomingVideo")] public bool IncomingVideo { get; set; }
        /// <summary>The videos Discord draws in the call view (streams, cameras; desktop: only while the call's view is what Discord shows).</summary>
        [JsonProperty("videos")] public List<VideoFeed> Videos { get; set; } = new List<VideoFeed>();
        /// <summary>The user can see (and click) this Discord: the app's window open on screen (not minimized, tray or parked), the web session's
        /// window shown (DiscordWindow). Then Discord's call view leads the plugin's focus; hidden, the plugin's leads.</summary>
        [JsonProperty("shown")] public bool Shown { get; set; }
        public override string ToString() => (Connected ? $"in voice ({ChannelText})" : "not in voice") + $"  mute={Muted} deaf={Deafened} share={Sharing}" + (IncomingCall ? $"  call from {IncomingName ?? Incoming ?? "?"}" : "");
        /// <summary>A copy with the switches changed (the view model shows a toggle at once; the next poll brings the read state).</summary>
        public VoiceState With(bool? muted = null, bool? deafened = null) => new VoiceState
        {
            Connected = Connected, Muted = muted ?? Muted, Deafened = deafened ?? Deafened, Sharing = Sharing, ChannelText = ChannelText, ChannelPath = ChannelPath,
            Speaking = Speaking, Participants = Participants, Effects = Effects, MuteAttrs = MuteAttrs, DeafenAttrs = DeafenAttrs, IncomingCall = IncomingCall, Incoming = Incoming, IncomingName = IncomingName, Ringing = Ringing, Camera = Camera, IncomingVideo = IncomingVideo, Videos = Videos, Shown = Shown,
        };
    }

    public sealed class ComposerState
    {
        [JsonProperty("present")] public bool Present { get; set; }
        [JsonProperty("editable")] public bool Editable { get; set; }
        [JsonProperty("reason")] public string Reason { get; set; }
        [JsonProperty("placeholder")] public string Placeholder { get; set; }
        [JsonProperty("lang")] public string PageLanguage { get; set; }
        /// <summary>Who is typing in the open conversation, in Discord's order (its `strong` names); empty for "several people" (no names shown).</summary>
        [JsonProperty("typing")] public List<string> Typing { get; set; } = new List<string>();
        /// <summary>Discord shows its typing indicator (with or without names).</summary>
        [JsonProperty("typingAny")] public bool SomeoneTyping { get; set; }
        public override string ToString() => Editable ? "can send" : $"cannot send ({Reason}): {Placeholder}";
    }

    public sealed class UnreadRow
    {
        [JsonProperty("id")] public string Id { get; set; }
        [JsonProperty("unread")] public bool Unread { get; set; }
        [JsonProperty("mentions")] public int Mentions { get; set; }
        [JsonProperty("status")] public string Status { get; set; }
        /// <summary>Voice channels only: who is connected right now (null for text rows).</summary>
        [JsonProperty("users")] public List<VoiceUser> Users { get; set; }
        /// <summary>Desktop voice rooms and threads: the name, which ties a `label:&lt;name&gt;` row to the id it learned on a join or an open; null elsewhere.</summary>
        [JsonProperty("name")] public string Name { get; set; }
        /// <summary>Category and server folder rows only: collapsed in Discord now (null for other rows). A category changed in Discord re-reads the rendered sidebar.</summary>
        [JsonProperty("collapsed")] public bool? Collapsed { get; set; }
    }

    /// <summary>Everything the light poll needs, from one ExecuteScript.</summary>
    public sealed class PollResult
    {
        [JsonProperty("url")] public string Path { get; set; }
        /// <summary>Channel of the rendered message rows (null when none): the poll's cheap check that Discord still shows the open conversation.</summary>
        [JsonProperty("channel")] public string ChannelId { get; set; }
        [JsonProperty("loggedIn")] public bool LoggedIn { get; set; }
        [JsonProperty("voice")] public VoiceState Voice { get; set; } = new VoiceState();
        [JsonProperty("composer")] public ComposerState Composer { get; set; } = new ComposerState();
        /// <summary>Total DM mention badge on the Home button.</summary>
        [JsonProperty("homeMentions")] public int HomeMentions { get; set; }
        [JsonProperty("dms")] public List<UnreadRow> Dms { get; set; } = new List<UnreadRow>();
        /// <summary>Desktop: `Dms` (the unread pills) was read from a rendered column, so a DM without its pill is read; false = not readable (booting,
        /// restarting, an exception): absent pills say nothing.</summary>
        [JsonIgnore] public bool DmPillsRead { get; set; } = true;
        /// <summary>Home's rendered DM list and Friends tab, no scrolling (`DmWindow`, `FriendsWindow`); null = not rendered.</summary>
        [JsonIgnore] public ListWindow<DmInfo> DmWindow
        {
            get => DmList == null ? null : new ListWindow<DmInfo>(DmList, DmListTop, DmListEnd);
            set { DmList = value; DmListTop = value?.AtTop == true; DmListEnd = value?.AtEnd == true; }
        }
        [JsonIgnore] public ListWindow<FriendInfo> FriendsWindow
        {
            get => Friends == null ? null : new ListWindow<FriendInfo>(Friends, FriendsTop, FriendsEnd);
            set { Friends = value; FriendsTop = value?.AtTop == true; FriendsEnd = value?.AtEnd == true; }
        }
        [JsonProperty("dmList")] public List<DmInfo> DmList { get; set; }
        [JsonProperty("dmListTop")] public bool DmListTop { get; set; }
        [JsonProperty("dmListEnd")] public bool DmListEnd { get; set; }
        [JsonProperty("friends")] public List<FriendInfo> Friends { get; set; }
        [JsonProperty("friendsTab")] public string FriendsTab { get; set; }
        [JsonProperty("friendsTop")] public bool FriendsTop { get; set; }
        [JsonProperty("friendsEnd")] public bool FriendsEnd { get; set; }
        [JsonProperty("channels")] public List<UnreadRow> Channels { get; set; } = new List<UnreadRow>();
        /// <summary>The server column's rendered servers (web: unread + mentions; desktop 1.0.9266: mentions only, Unread = Mentions &gt; 0).</summary>
        [JsonProperty("servers")] public List<UnreadRow> Servers { get; set; } = new List<UnreadRow>();
        /// <summary>Discord shows its Jump To Present bar: the rendered rows are an older window, new messages are not among them.</summary>
        [JsonProperty("away")] public bool AwayFromPresent { get; set; }
        [JsonProperty("rendered")] public int RenderedMessages { get; set; }
        [JsonProperty("firstId")] public string FirstId { get; set; }
        [JsonProperty("lastId")] public string LastId { get; set; }
        /// <summary>Rendered messages newer than the id the caller passed (or the newest 30 on first call).</summary>
        [JsonProperty("tail")] public List<MessageInfo> Tail { get; set; } = new List<MessageInfo>();
        /// <summary>Ids of every rendered row (newest last): rows the pager holds in that range but that are gone from the DOM were temporary (pre-ack) or deleted.</summary>
        [JsonProperty("ids")] public List<string> Ids { get; set; } = new List<string>();
        /// <summary>The last few rendered messages in full, whatever their id: reactions and edits on messages already shown.</summary>
        [JsonProperty("recent")] public List<MessageInfo> Recent { get; set; } = new List<MessageInfo>();
        [JsonProperty("me")] public string Me { get; set; }
        /// <summary>Discord's member list panel is open (its toggle's state; null = this tier cannot tell).</summary>
        [JsonProperty("memberList")] public bool? MemberList { get; set; }
        /// <summary>The member panel's rendered rows and group headers in order while it is open (virtualized: a window of the list), else null.</summary>
        [JsonProperty("members")] public List<MemberInfo> Members { get; set; }
        /// <summary>The user panel's avatar URL (PNG; empty when the panel has none).</summary>
        [JsonProperty("meAvatar")] public string MeAvatar { get; set; }
        /// <summary>Backend-side cost per step ("msgs 412 voice 380 …"), logged by the VM with slow polls.</summary>
        [JsonIgnore] public string Timings { get; set; }
        /// <summary>Stopwatch timestamp when the backend finished: the VM logs how long its await took to resume on the UI thread.</summary>
        [JsonIgnore] public long Finished { get; set; }
    }

    /// <summary>A dialog of Discord's over the web page (`Scripts.Cover`): presses under it do not reach the page.</summary>
    public sealed class WebCover
    {
        /// <summary>"modal" (a backdrop takes every press) | "popout" | null = nothing over the page.</summary>
        [JsonProperty("kind")] public string Kind { get; set; }
        /// <summary>The layer's class names, for the log (structure only).</summary>
        [JsonProperty("what")] public string What { get; set; }
        [JsonIgnore] public bool Any => !string.IsNullOrEmpty(Kind);
        public override string ToString() => Any ? Kind + " " + What : "none";
    }

    public sealed class HealthInfo
    {
        [JsonProperty("path")] public string Path { get; set; }
        [JsonProperty("loggedIn")] public bool LoggedIn { get; set; }
        [JsonProperty("inApp")] public bool InApp { get; set; }
        [JsonProperty("guilds")] public int Guilds { get; set; }
        [JsonProperty("dmLinks")] public int DmLinks { get; set; }
        [JsonProperty("channelRows")] public int ChannelRows { get; set; }
        [JsonProperty("messages")] public int Messages { get; set; }
        [JsonProperty("composer")] public int Composer { get; set; }
        [JsonProperty("userPanel")] public int UserPanel { get; set; }
        [JsonProperty("muteIcon")] public bool MuteIcon { get; set; }
        [JsonProperty("deafenIcon")] public bool DeafenIcon { get; set; }
        /// <summary>Problems a human should hear about (empty = healthy). Filled by DiscordReader.HealthAsync.</summary>
        public List<string> Problems { get; } = new List<string>();
        public bool Healthy => Problems.Count == 0;
        public override string ToString() => Healthy ? "healthy" : string.Join("; ", Problems);
    }

    public sealed class SelectorProbe
    {
        [JsonProperty("name")] public string Name { get; set; }
        [JsonProperty("selector")] public string Selector { get; set; }
        [JsonProperty("count")] public int Count { get; set; }
        [JsonProperty("error")] public string Error { get; set; }
        public override string ToString() => $"{Name}: {(Error != null ? "ERR " + Error : Count.ToString())}";
    }

    public sealed class LearnResult
    {
        [JsonProperty("action")] public string Action { get; set; }
        [JsonProperty("label")] public string Label { get; set; }
        [JsonProperty("sig")] public string Signature { get; set; }
        [JsonProperty("color")] public string Color { get; set; }
        [JsonProperty("state")] public string State { get; set; }
        [JsonProperty("found")] public bool Found { get; set; }
        public override string ToString() => $"{(Found ? "LEARNED" : "   -   ")} {Action,-15} {(Found ? Signature + (State != "" ? " [" + State + "]" : "") + "  " + Color : "(not on screen: '" + Label + "')")}";
    }

    public sealed class ChannelKindLearn
    {
        [JsonProperty("kind")] public string Kind { get; set; }
        [JsonProperty("sig")] public string Signature { get; set; }
        [JsonProperty("label")] public string Label { get; set; }
        public override string ToString() => $"LEARNED channel kind {Kind,-13} {Signature}  ({Label})";
    }

    public sealed class ControlDump
    {
        [JsonProperty("where")] public string Where { get; set; }
        [JsonProperty("i")] public int Index { get; set; }
        [JsonProperty("sig")] public string Signature { get; set; }
        [JsonProperty("color")] public string Color { get; set; }
        [JsonProperty("label")] public string Label { get; set; }
        [JsonProperty("role")] public string Role { get; set; }
        [JsonProperty("checked")] public string Checked { get; set; }
        public override string ToString() => $"{Where}[{Index}] {Label}  role={Role} attrs={Checked}  sig={Signature}  color={Color}";
    }

    public sealed class LabelDump
    {
        [JsonProperty("tag")] public string Tag { get; set; }
        [JsonProperty("role")] public string Role { get; set; }
        [JsonProperty("label")] public string Label { get; set; }
        public override string ToString() => $"{Tag}{(Role != "" ? "[role=" + Role + "]" : "")}  {Label}";
    }
}

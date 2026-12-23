using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Runtime.CompilerServices;
using Newtonsoft.Json;

namespace DiscordBridge
{
    // Image fields are CDN URLs (https://cdn.discordapp.com/...). Themes bind them to <Image Source="…"/>; nothing is downloaded here.

    /// <summary>
    /// Change notification for what the view-model fills on a row already shown (avatar, author id, image URLs, grouping): a binding re-reads
    /// only what is raised, and re-setting the same instance in an ObservableCollection keeps the row's container and content (nothing redrew).
    /// Raised on a real change only.
    /// </summary>
    public abstract class Notifying : INotifyPropertyChanged
    {
        public event PropertyChangedEventHandler PropertyChanged;
        protected bool Set<T>(ref T field, T value, [CallerMemberName] string name = null)
        {
            if (EqualityComparer<T>.Default.Equals(field, value)) return false;
            field = value; Raise(name); return true;
        }
        protected void Raise(string name) => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
    }

    public sealed class ServerInfo : Notifying
    {
        [JsonProperty("id")] public string Id { get; set; }
        [JsonProperty("name")] public string Name { get; set; }
        [JsonProperty("label")] public string Label { get; set; }
        [JsonProperty("icon")] public string IconUrl { get; set; }
        [JsonProperty("selected")] public bool Selected { get; set; }
        /// <summary>This row is what the plugin has open (OpenServer / OpenChannel / OpenDm / the open post); a theme's row trigger. Not stored.</summary>
        [JsonIgnore] public bool IsOpen { get => _isOpen; set => Set(ref _isOpen, value); }
        private bool _isOpen;
        [JsonProperty("unread")] public bool Unread { get => _unread; set => Set(ref _unread, value); }
        private bool _unread;
        /// <summary>Mention badge number (0 when none). Notifies: the poll changes it in place.</summary>
        [JsonProperty("mentions")] public int Mentions { get => _mentions; set => Set(ref _mentions, value); }
        private int _mentions;
        /// <summary>A server folder's button in the column (`Id` = `folder:&lt;FolderId&gt;`); its servers follow it while `Expanded`.</summary>
        [JsonProperty("isFolder")] public bool IsFolder { get; set; }
        /// <summary>A folder row: its own id; a server: the folder holding it (null = loose in the column).</summary>
        [JsonProperty("folder")] public string FolderId { get; set; }
        /// <summary>Folder rows: open in Discord (its servers shown). Changes in place.</summary>
        [JsonProperty("expanded")] public bool Expanded { get => _expanded; set => Set(ref _expanded, value); }
        /// <summary>Folder rows: the color the user gave it (`#RRGGBB`), null = Discord's default.</summary>
        [JsonProperty("color")] public string Color { get; set; }
        /// <summary>Folder rows: its servers' ids in Discord's order (shown or not).</summary>
        [JsonProperty("guilds")] public List<string> GuildIds { get; set; } = new List<string>();
        /// <summary>Folder rows: its first four servers (Name, IconUrl), the closed folder's mini grid.</summary>
        [JsonIgnore] public List<ServerInfo> Preview { get => _preview; set => Set(ref _preview, value); }
        /// <summary>A server shown inside an open folder (theme: the folder's backdrop).</summary>
        public bool InFolder => !IsFolder && FolderId != null;
        /// <summary>The last server of an open folder (theme: the backdrop's rounded end). Changes in place.</summary>
        [JsonIgnore] public bool LastInFolder { get => _lastInFolder; set => Set(ref _lastInFolder, value); }
        private bool _expanded, _lastInFolder; private List<ServerInfo> _preview = new List<ServerInfo>();
        /// <summary>Bind to the plugin's Run command from your own item template: CommandParameter="{Binding OpenCommand}". A folder: `ToggleCommand`.</summary>
        public string OpenCommand => IsFolder ? ToggleCommand : "guild.open:" + Id;
        public string ToggleCommand => IsFolder ? "folder.toggle:" + FolderId : null;
        public string SelectCommand => "select.server:" + Id;
        public string MarkReadCommand => IsFolder ? null : "guild.read:" + Id;
        /// <summary>Muted in Discord (the menu's Unmute item). Changes in place.</summary>
        // TODO: from the server reads too (a muted server's rail item: hook not looked for); until then only after a menu read or mute.set
        [JsonProperty("muted")] public bool Muted { get => _muted; set => Set(ref _muted, value); }
        /// <summary>The checked item of Discord's Notification Settings (`NotifyState.Levels`), null until a menu read.</summary>
        [JsonIgnore] public string NotifyLevel { get => _notifyLevel; set => Set(ref _notifyLevel, value); }
        private bool _muted; private string _notifyLevel;
        /// <summary>Discord's server check items (`NotifyIds.Flags`: hide-muted, suppress-everyone…), bindable as `NotifyFlags[suppress-everyone]`; read from its menu.</summary>
        [JsonIgnore] public NotifyFlags NotifyFlags { get; } = new NotifyFlags();
        public string NotifyTarget => Id;
        /// <summary>This item's commands by verb (`ItemVerbs`): CommandParameter="{Binding Do[call]}".</summary>
        [JsonIgnore] public ItemVerbs Do => new ItemVerbs(this);
        /// <summary>What can be done with this item (`ItemAction`), already filtered for it; a theme shows it as a menu, a strip, row buttons…</summary>
        [JsonIgnore] public List<ItemAction> Actions => ItemAction.Of(this);
        public override string ToString() => (IsFolder ? (Expanded ? "▾ " : "▸ ") : InFolder ? "  " : "") + Name + (Mentions > 0 ? $" ({Mentions})" : Unread ? " •" : "");   // the open server: `Selected` (a theme's trigger), never a glyph in the name
    }

    /// <summary>A server's notification check items by `NotifyIds.Flags` key (false until read); a binding to `[key]` follows changes.</summary>
    public sealed class NotifyFlags : Notifying
    {
        private readonly Dictionary<string, bool> _on = new Dictionary<string, bool>();
        public bool this[string key] { get => _on.TryGetValue(key, out var v) && v; set { if (_on.TryGetValue(key, out var v) && v == value) return; _on[key] = value; Raise("Item[]"); } }
    }

    public sealed class ChannelInfo : Notifying
    {
        [JsonProperty("id")] public string Id { get; set; }
        [JsonProperty("guild")] public string GuildId { get; set; }
        [JsonProperty("name")] public string Name { get; set; }
        [JsonProperty("label")] public string Label { get; set; }
        [JsonProperty("voice")] public bool IsVoice { get; set; }
        /// <summary>This row is what the plugin has open (OpenServer / OpenChannel / OpenDm / the open post); a theme's row trigger. Not stored.</summary>
        [JsonIgnore] public bool IsOpen { get => _isOpen; set => Set(ref _isOpen, value); }
        private bool _isOpen;
        /// <summary>text | voice | forum | announcement | stage | thread | media (learned from row icons; structural fallback) | category (a channel group header).</summary>
        [JsonProperty("kind")] public string Kind { get; set; } = "text";
        [JsonProperty("parent")] public string ParentId { get; set; }
        /// <summary>The group (category) this channel sits under, null above the first one. Themes group on CategoryName (CollectionViewSource) or show the header rows.</summary>
        [JsonProperty("category")] public string CategoryId { get; set; }
        [JsonProperty("categoryName")] public string CategoryName { get; set; }
        /// <summary>Category rows: collapsed in Discord (opening the header toggles it there). The list shows what Discord renders under it: while
        /// collapsed only its unread channels, the open one and voice rooms with people in them.</summary>
        [JsonProperty("collapsed")] public bool Collapsed { get; set; }
        [JsonProperty("unread")] public bool Unread { get; set; }
        [JsonProperty("mentions")] public int Mentions { get; set; }
        /// <summary>Who is in this voice channel right now (sidebar rows; web session: with speaking flags).</summary>
        [JsonProperty("users")] public List<VoiceUser> Users { get; set; } = new List<VoiceUser>();
        /// <summary>Threads: the last one under its parent (the rail's spine ends at its curve). Set by the list on rows it keeps, so it notifies.</summary>
        [JsonProperty("lastThread")] public bool LastThread { get => _lastThread; set => Set(ref _lastThread, value); }
        private bool _lastThread;
        public bool IsForum => Kind == "forum" || Kind == "media";
        public bool IsThread => Kind == "thread";
        public bool IsCategory => Kind == "category";
        /// <summary>A row of Discord's Threads popout (no id there: `label:&lt;name&gt;`): opened by pressing that row (`thread.pick`). Not stored.</summary>
        [JsonIgnore] public bool IsListed { get; set; }
        /// <summary>A popout row that starts its section (CategoryName): the row template draws Discord's section caption above it.</summary>
        [JsonIgnore] public bool SectionStart { get; set; }
        internal static ChannelInfo Listed(string name, string section) => new ChannelInfo { Id = "label:" + name, Name = name, Kind = "thread", CategoryName = section, IsListed = true };
        public string OpenCommand => IsListed ? "thread.pick:" + Name : IsCategory ? ToggleCommand : IsVoice ? JoinCommand : (IsThread ? "post.open:" : "ch.open:") + GuildId + "/" + Id;
        internal string JoinCommand => IsVoice ? "voice.join:" + GuildId + "/" + Id : null;
        internal string ToggleCommand => IsCategory ? "category.toggle:" + GuildId + "/" + Id : null;
        public string SelectCommand => (IsVoice ? "select.voice:" : "select.channel:") + Id;
        public string MarkReadCommand => "ch.read:" + GuildId + "/" + Id;
        /// <summary>Muted in Discord: the row's `modeMuted_` wrapper (both tiers' list reads), or the menu's Unmute item. Changes in place.</summary>
        [JsonProperty("muted")] public bool Muted { get => _muted; set => Set(ref _muted, value); }
        /// <summary>The checked item of Discord's Notification Settings (`NotifyState.Levels`), null until a menu read.</summary>
        [JsonIgnore] public string NotifyLevel { get => _notifyLevel; set => Set(ref _notifyLevel, value); }
        private bool _muted; private string _notifyLevel;
        public string NotifyTarget => GuildId + "/" + Id;
        /// <summary>This item's commands by verb (`ItemVerbs`): CommandParameter="{Binding Do[call]}".</summary>
        [JsonIgnore] public ItemVerbs Do => new ItemVerbs(this);
        /// <summary>What can be done with this item (`ItemAction`), already filtered for it; a theme shows it as a menu, a strip, row buttons…</summary>
        [JsonIgnore] public List<ItemAction> Actions => ItemAction.Of(this);
        public override string ToString() => IsCategory ? (Collapsed ? "▸ " : "▾ ") + Name : (IsVoice ? "🔊 " : Kind == "forum" ? "▤ " : Kind == "announcement" ? "📣 " : Kind == "thread" ? "  ↳ " : "# ") + Name + (Mentions > 0 ? $" ({Mentions})" : Unread ? " •" : "");
    }

    public sealed class VoiceUser : Notifying
    {
        [JsonProperty("name")] public string Name { get; set; }
        /// <summary>State that changes while the row stays (`VoiceUsers` updates its rows in place): it notifies.</summary>
        [JsonProperty("speaking")] public bool Speaking { get => _speaking; set => Set(ref _speaking, value); }
        [JsonProperty("muted")] public bool Muted { get => _muted; set => Set(ref _muted, value); }
        [JsonProperty("deafened")] public bool Deafened { get => _deafened; set => Set(ref _deafened, value); }
        [JsonProperty("avatar")] public string AvatarUrl { get => _avatar; set => Set(ref _avatar, value); }
        /// <summary>Discord's own tile label ("ann_42, Deafened"): the state word in the user's language, for themes that show text.</summary>
        [JsonProperty("label")] public string Label { get => _label; set => Set(ref _label, value); }
        /// <summary>Sharing their screen: Discord's LIVE badge beside the name (a `badge_ notification_` box inside the person's `voiceUser_`, both tiers).</summary>
        [JsonProperty("streaming")] public bool Streaming { get => _streaming; set => Set(ref _streaming, value); }
        /// <summary>Discord draws a voice effect on their call view tile now (a soundboard sound they played, or a voice reaction; ~6 s): the
        /// tile's `border_` takes `voiceChannelEffect_` (both tiers). Read only while Discord shows the call view.</summary>
        [JsonProperty("effect", DefaultValueHandling = DefaultValueHandling.Ignore)] public bool Effect { get => _effect; set => Set(ref _effect, value); }
        /// <summary>That effect's emoji as message text (a character or `&lt;:name:id&gt;`); null when the tier does not show it (Discord Desktop: aria-hidden).</summary>
        [JsonProperty("effectEmoji", NullValueHandling = NullValueHandling.Ignore)] public string EffectEmoji { get => _effectEmoji; set { if (Set(ref _effectEmoji, value)) Raise(nameof(HasEffectEmoji)); } }
        [JsonIgnore] public bool HasEffectEmoji => !string.IsNullOrEmpty(_effectEmoji);
        private bool _speaking, _muted, _deafened, _streaming, _effect; private string _avatar, _label, _effectEmoji;
        /// <summary>Desktop sidebar occupants: the state groups Discord renders after the name (one per icon: the mic slot — muted, muted by you,
        /// or deafened — then the deafen slot); -1 = not read by structure. One slot is "muted" unless you muted this person (`DesktopBackend.Link`).</summary>
        [JsonIgnore] internal int StateSlots { get; set; } = -1;
        /// <summary>The role color this user's messages show in the channel's server ("#rrggbb", `NameColors`), null when not learned.</summary>
        [JsonIgnore] public string NameColor { get => _nameColor; set => Set(ref _nameColor, value); }
        private string _nameColor;
        /// <summary>The person's user id: from the avatar address, else the one cached user with this username (DM tiles carry handles); null = unknown.</summary>
        [JsonIgnore] public string UserId { get => _userId ?? ChromiumCache.UserOfAvatar(AvatarUrl); set => Set(ref _userId, value); }
        private string _userId;
        /// <summary>You muted this person for yourself (Discord's per-user Mute; nobody else hears a difference). Null = not known yet.</summary>
        [JsonIgnore] public bool? LocalMuted { get => _localMuted; set => Set(ref _localMuted, value); }
        /// <summary>This person's volume for you, 0–100 (Discord's 0–200 user slider halved: 50 = Discord's default). Null = not known yet.</summary>
        [JsonIgnore] public int? Volume { get => _volume; set => Set(ref _volume, value); }
        private bool? _localMuted; private int? _volume;
        /// <summary>Not you: Discord offers Mute and User Volume only on others (set by the view-model).</summary>
        [JsonIgnore] public bool Other { get => _other; set => Set(ref _other, value); }
        private bool _other;
        public string MuteCommand => "voice.usermute:" + Name;
        public string VolumeCommand => "voice.uservolume:" + Name;
        /// <summary>Discord's Watch Stream for this person: their stream tile when the call view shows it, else their row's profile card (joins the room as Discord does).</summary>
        public string WatchCommand => "voice.watch:" + Name;
        [JsonIgnore] public ItemVerbs Do => new ItemVerbs(this);
        [JsonIgnore] public List<ItemAction> Actions => ItemAction.Of(this);
        public override string ToString() => (Speaking ? "🔊 " : "") + Name + (Deafened ? " 🔇🎧" : Muted ? " 🔇" : "") + (LocalMuted == true ? " (muted by you)" : "") + (Streaming ? " LIVE" : "");
    }

    public sealed class PostInfo : Notifying
    {
        [JsonProperty("id")] public string Id { get; set; }
        [JsonProperty("guild")] public string GuildId { get; set; }
        [JsonProperty("channel")] public string ChannelId { get; set; }
        [JsonProperty("title")] public string Title { get; set; }
        /// <summary>This row is what the plugin has open (OpenServer / OpenChannel / OpenDm / the open post); a theme's row trigger. Not stored.</summary>
        [JsonIgnore] public bool IsOpen { get => _isOpen; set => Set(ref _isOpen, value); }
        private bool _isOpen;
        [JsonProperty("label")] public string Label { get; set; }
        [JsonProperty("unread")] public bool Unread { get; set; }
        // Discord's card (both tiers, same classes): what a forum shows of each post
        [JsonProperty("author")] public string Author { get; set; }
        /// <summary>The first message's text as the card shows it (Discord truncates it).</summary>
        [JsonProperty("preview")] public string Preview { get; set; }
        [JsonProperty("count")] public int MessageCount { get; set; }
        /// <summary>Discord's own words for the last activity ("2h ago"): shown as is, never read.</summary>
        [JsonProperty("age")] public string Age { get; set; }
        [JsonProperty("tags")] public List<string> Tags { get; set; } = new List<string>();
        [JsonProperty("thumb")] public string ThumbnailUrl { get => _thumbnailUrl; set => Set(ref _thumbnailUrl, value); }
        private string _thumbnailUrl;
        /// <summary>The card's one reaction (the post's top one, or the forum's default reaction at Count 0); null without one.</summary>
        [JsonProperty("reaction")] public ReactionInfo Reaction { get; set; }
        /// <summary>Desktop read: the card's first message id = the post's id (a `label:` row's real id); not stored.</summary>
        [JsonIgnore] internal string StarterId { get; set; }
        /// <summary>A card opens its post beside the forum (Discord's card press).</summary>
        public string OpenCommand => "post.side:" + GuildId + "/" + Id;
        public string SelectCommand => "select.post:" + Id;
        /// <summary>This item's commands by verb (`ItemVerbs`): CommandParameter="{Binding Do[call]}".</summary>
        [JsonIgnore] public ItemVerbs Do => new ItemVerbs(this);
        /// <summary>What can be done with this item (`ItemAction`), already filtered for it; a theme shows it as a menu, a strip, row buttons…</summary>
        [JsonIgnore] public List<ItemAction> Actions => ItemAction.Of(this);
        public override string ToString() => "▤ " + Title + (Unread ? " •" : "");
    }

    /// <summary>A list row with a person's or group's picture: a fresh read never blanks the one the shown row has (`BridgeViewModel.KeepAvatars`).</summary>
    public interface IAvatarRow { string AvatarUrl { get; set; } }

    public sealed class DmInfo : Notifying, IAvatarRow
    {
        [JsonProperty("id")] public string Id { get; set; }
        [JsonProperty("name")] public string Name { get; set; }
        [JsonProperty("label")] public string Label { get; set; }
        [JsonProperty("avatar")] public string AvatarUrl { get => _avatarUrl; set => Set(ref _avatarUrl, value); }
        private string _avatarUrl;
        /// <summary>A 1:1 row's username from its avatar label (desktop read), for the backend's avatar rule; not stored.</summary>
        [JsonIgnore] internal string Username { get; set; }
        /// <summary>Group DM without its own icon: the two member avatars Discord stacks (back, front). One /channel-icons/ URL when it has an icon; empty for 1:1 DMs and on the desktop tier.</summary>
        [JsonProperty("avatars")] public List<string> AvatarUrls { get => _avatarUrls; set { if (Set(ref _avatarUrls, value)) Raise(nameof(HasStackedAvatars)); } }
        private List<string> _avatarUrls = new List<string>();
        public bool HasStackedAvatars => AvatarUrls != null && AvatarUrls.Count > 1;
        [JsonProperty("unread")] public bool Unread { get => _unread; set => Set(ref _unread, value); }
        private bool _unread;
        /// <summary>Unread message count shown on the DM row (0 when none). Notifies, as `Status`: the poll changes them in place.</summary>
        [JsonProperty("mentions")] public int Mentions { get => _mentions; set => Set(ref _mentions, value); }
        private int _mentions;
        /// <summary>online | idle | dnd | offline | streaming | unknown — from the avatar's SVG mask id.</summary>
        [JsonProperty("status")] public string Status { get => _status; set => Set(ref _status, value); }
        private string _status;
        [JsonProperty("subtext")] public string Subtext { get; set; }
        /// <summary>Group DM (no presence dot; several avatars / member count).</summary>
        [JsonProperty("group")] public bool IsGroup { get; set; }
        [JsonProperty("members")] public int MemberCount { get; set; }
        /// <summary>This row is what the plugin has open (OpenServer / OpenChannel / OpenDm / the open post); a theme's row trigger. Not stored.</summary>
        [JsonIgnore] public bool IsOpen { get => _isOpen; set => Set(ref _isOpen, value); }
        private bool _isOpen;
        public string OpenCommand => "dm.open:" + Id;
        public string SelectCommand => "select.dm:" + Id;
        /// <summary>Open the DM, then start / join its call.</summary>
        public string CallCommand => "dm.call:" + Id;
        public string MarkReadCommand => "dm.read:" + Id;
        /// <summary>Muted in Discord (the menu's Unmute item). Changes in place.</summary>
        // TODO: from the DM reads too (a muted DM row's class: not looked for); until then only after a menu read or mute.set
        [JsonProperty("muted")] public bool Muted { get => _muted; set => Set(ref _muted, value); }
        private bool _muted;
        public string NotifyTarget => "@me/" + Id;
        /// <summary>Discord's Close DM (1:1) / Leave Group (group).</summary>
        public string CloseCommand => IsGroup ? null : "dm.close:" + Id;
        public string LeaveCommand => IsGroup ? "dm.leave:" + Id : null;
        /// <summary>Add people: the Select Friends popout aimed at this DM.</summary>
        public string AddCommand => "dm.add:" + Id;
        /// <summary>This item's commands by verb (`ItemVerbs`): CommandParameter="{Binding Do[call]}".</summary>
        [JsonIgnore] public ItemVerbs Do => new ItemVerbs(this);
        /// <summary>What can be done with this item (`ItemAction`), already filtered for it; a theme shows it as a menu, a strip, row buttons…</summary>
        [JsonIgnore] public List<ItemAction> Actions => ItemAction.Of(this);
        public override string ToString() => (IsGroup ? "👥 " : "") + Name + (Mentions > 0 ? $" ({Mentions})" : Unread ? " •" : "");
    }

    public sealed class FriendInfo : Notifying, IAvatarRow
    {
        [JsonProperty("id")] public string Id { get; set; }
        [JsonProperty("name")] public string Name { get; set; }
        [JsonProperty("status")] public string Status { get; set; }
        [JsonProperty("subtext")] public string Subtext { get; set; }
        [JsonProperty("avatar")] public string AvatarUrl { get => _avatarUrl; set => Set(ref _avatarUrl, value); }
        private string _avatarUrl;
        [JsonProperty("label")] public string Label { get; set; }
        /// <summary>friend | pending | blocked: the tab the row was read on (`FriendsTabs.Relation`).</summary>
        // TODO: incoming vs outgoing pending (no sample on either test account yet) and their Accept / Ignore / Cancel, Unblock — owner: later
        [JsonProperty("relation")] public string Relation { get; set; } = "friend";
        public bool IsFriend => Relation == "friend";
        public bool IsPending => Relation == "pending";
        public bool IsBlocked => Relation == "blocked";
        /// <summary>The avatar's "&lt;username&gt;, &lt;Status&gt;" label, both tiers: what dm.start matches first.</summary>
        [JsonProperty("username")] public string Username { get; set; }
        /// <summary>Ticked in the New DM popout (`newdm.tick`); our state only.</summary>
        [JsonIgnore] public bool Picked { get => _picked; set => Set(ref _picked, value); }
        private bool _picked;
        public string PickCommand => "newdm.tick:" + Id;
        public bool IsOnline => Status == "online" || Status == "idle" || Status == "dnd" || Status == "streaming";
        public string OpenCommand => "friend.open:" + Id;
        public string SelectCommand => "select.friend:" + Id;
        public string CallCommand => "friend.call:" + Id;
        /// <summary>This item's commands by verb (`ItemVerbs`): CommandParameter="{Binding Do[call]}".</summary>
        [JsonIgnore] public ItemVerbs Do => new ItemVerbs(this);
        /// <summary>What can be done with this item (`ItemAction`), already filtered for it; a theme shows it as a menu, a strip, row buttons…</summary>
        [JsonIgnore] public List<ItemAction> Actions => ItemAction.Of(this);
        public override string ToString() => (Status == "online" ? "● " : Status == "idle" ? "◐ " : Status == "dnd" ? "⛔ " : Status == "streaming" ? "▶ " : "○ ") + Name + (string.IsNullOrEmpty(Subtext) ? "" : "  — " + Subtext);
    }

    public sealed class MemberInfo : Notifying, IAvatarRow
    {
        [JsonProperty("id")] public string Id { get; set; }
        [JsonProperty("name")] public string Name { get; set; }
        [JsonProperty("label")] public string Label { get; set; }
        [JsonProperty("avatar")] public string AvatarUrl { get => _avatarUrl; set => Set(ref _avatarUrl, value); }
        private string _avatarUrl;
        [JsonProperty("status")] public string Status { get; set; }
        /// <summary>The activity the member list shows (a game's, app's or stream's name), null when none. A row can carry it and a custom status.</summary>
        [JsonProperty("activity")] public string Activity { get; set; }
        /// <summary>The activity's whole phrase in Discord's words ("Playing X", localized; shown as is, never parsed).</summary>
        [JsonProperty("activityLabel")] public string ActivityLabel { get; set; }
        /// <summary>The custom status as shown: text, a server emoji as `&lt;:name:id&gt;` (desktop: ":name:", its id is IA2-only), a standard one as its character.</summary>
        [JsonProperty("customStatus")] public string CustomStatus { get; set; }
        public bool HasActivity => !string.IsNullOrEmpty(Activity);
        public bool HasCustomStatus => !string.IsNullOrEmpty(CustomStatus);
        /// <summary>The line under the name: the activity, else the custom status (as DmInfo/FriendInfo.Subtext).</summary>
        public string Subtext => HasActivity ? Activity : HasCustomStatus ? CustomStatus : null;
        /// <summary>"category" for a group header (a hoisted role, online, offline): Name is Discord's own text (localized, shown as-is), Count its member count.</summary>
        [JsonProperty("kind")] public string Kind { get; set; }
        [JsonProperty("count")] public int Count { get; set; }
        /// <summary>The group this member is listed under (its header's Name), null above the first header.</summary>
        [JsonProperty("categoryName")] public string CategoryName { get; set; }
        /// <summary>The role color this member's messages show in the open server ("#rrggbb", `NameColors`), null when not learned.</summary>
        [JsonIgnore] public string NameColor { get => _nameColor; set => Set(ref _nameColor, value); }
        private string _nameColor;
        public bool IsCategory => Kind == "category";
        /// <summary>The username when the row carries one, else the display name.</summary>
        public string Username => ExactUsername ?? Name;
        /// <summary>The username alone: the row's own (web: the avatar's "&lt;username&gt;, &lt;Status&gt;"), else a `user:` id's; null for a `name:` row.</summary>
        [JsonProperty("username")] public string ExactUsername { get => _username ?? (Id != null && Id.StartsWith("user:") ? Id.Substring(5) : null); set => _username = value; }
        private string _username;
        /// <summary>Start a DM with this member, by username first.</summary>
        public string OpenCommand => IsCategory ? null : "dm.start:" + Username;
        public string SelectCommand => IsCategory ? null : "select.member:" + (Id ?? Name);
        public string CallCommand => IsCategory ? null : "user.call:" + Username;
        /// <summary>This item's commands by verb (`ItemVerbs`): CommandParameter="{Binding Do[call]}".</summary>
        [JsonIgnore] public ItemVerbs Do => new ItemVerbs(this);
        /// <summary>What can be done with this item (`ItemAction`), already filtered for it; a theme shows it as a menu, a strip, row buttons…</summary>
        [JsonIgnore] public List<ItemAction> Actions => ItemAction.Of(this);
        public override string ToString() => IsCategory ? Name + " — " + Count : Name;
    }

    /// <summary>
    /// One thing a theme can offer on an item: `Label` (localized), `Command` (a Run parameter), `Key` (language-free: call, read, reply, edit,
    /// react, pin, unpin, copy, delete, open, join, toggle, message — for icons and triggers), `Confirm` (Run asks first when given the action itself).
    /// </summary>
    public sealed class ItemAction
    {
        public string Key { get; set; }
        public string Label { get; set; }
        public string Command { get; set; }
        public bool Confirm { get; set; }
        /// <summary>A checkable action's state (e.g. usermute: you muted them), null = not a check item.</summary>
        public bool? Checked { get; set; }
        /// <summary>A level action (uservolume): the current value 0–100 (null = unknown yet) and `Command` + "|n" sets it; menus draw a slider.</summary>
        public bool IsLevel { get; set; }
        public int? Level { get; set; }
        /// <summary>The item property that holds the live check / level (`LocalMuted`, `Volume` on a voice user): a menu binds to it, so a read that
        /// arrives while it is open moves the check and the slider.</summary>
        public object Item { get; set; }
        public string StatePath { get; set; }
        /// <summary>A submenu (Mute's durations, Notification Settings' levels): the parent only opens it.</summary>
        public List<ItemAction> Options { get; set; }
        /// <summary>One of several radio items: checked while the item's `StatePath` property equals it.</summary>
        public string Value { get; set; }
        /// <summary>Set by the view-model: what applies to an item right now (its own facts, the open conversation's pins, whose message it is).</summary>
        internal static Func<object, List<ItemAction>> Provider;
        internal static List<ItemAction> Of(object item) => Provider?.Invoke(item) ?? new List<ItemAction>();
        public override string ToString() => Label;
    }
}

using System;
using System.Collections.Generic;
using System.Threading.Tasks;

namespace DiscordBridge
{
    [Flags]
    public enum Caps : long
    {
        None = 0,
        Read = 1, Images = 2, Friends = 8, Posts = 16, Pins = 32, Members = 64,
        Voice = 128, Camera = 256,
        Send = 512, Reply = 1024, NewReaction = 2048, ToggleReaction = 4096, Edit = 8192, Delete = 16384, MarkRead = 32768,
        StartDm = 65536, GroupDm = 131072, Poll = 262144,
        Devices = 524288, Volume = 1048576, Pin = 2097152, Reactors = 4194304, ServerEmojis = 8388608, Polls = 33554432, MentionLinks = 16777216,
        RemoveAttachment = 67108864, Presence = 134217728, Attach = 268435456, Stickers = 536870912, MarkUnread = 1073741824, Forward = 2147483648,
        AddFriend = 4294967296, Threads = 8589934592, UserVoice = 17179869184, Notify = 34359738368, DmManage = 68719476736, Folders = 137438953472,
        Soundboard = 274877906944, Favorites = 549755813888,
    }

    /// <summary>The Friends page's lists. Discord names each tab's panel `&lt;key&gt;-tab` (`Key`); Pending and Blocked render only when non-empty.</summary>
    public enum FriendsTab { Online, All, Pending, Blocked }

    public static class FriendsTabs
    {
        public static string Key(this FriendsTab t) => t.ToString().ToLowerInvariant();
        /// <summary>The tab panel's id (both tiers: DOM id / UIA AutomationId) — what a press is verified by.</summary>
        public static string PanelId(this FriendsTab t) => t.Key() + "-tab";
        public static FriendsTab Parse(string s) => s == "online" ? FriendsTab.Online : s == "pending" ? FriendsTab.Pending : s == "blocked" ? FriendsTab.Blocked : FriendsTab.All;
        /// <summary>The relation a row of this tab stands for (incoming vs outgoing pending: **spike**, no sample yet).</summary>
        public static string Relation(this FriendsTab t) => t == FriendsTab.Pending ? "pending" : t == FriendsTab.Blocked ? "blocked" : "friend";
        public const string AddFriendPanel = "add_friend-tab";
    }

    /// <summary>
    /// One Discord source. WebBackend = hidden web session (login); DesktopBackend = installed client via UIA.
    /// Lists are paged: `more=false` restarts, `more=true` continues; `*Done` says the list is complete.
    /// Unsupported operations return false / "unsupported" and are advertised through Caps.
    /// </summary>
    /// <summary>The web session's own sound (the app's is Discord's): what the view-model decides and reports about it.</summary>
    public interface IWebAudio
    {
        /// <summary>All of the page's sound off: notification sounds and call audio.</summary>
        bool Muted { get; set; }
        /// <summary>The page itself is connected to voice (its voice panel shows), whichever tier the plugin takes voice from.</summary>
        Task<bool> InVoiceAsync();
        /// <summary>What decides whether a call in the page is heard, as one line of flags and counts (no names): the log's and report.txt's.</summary>
        Task<string> AudioFactsAsync();
    }

    /// <summary>The web session's memory: WebView2's low target for a page nobody looks at, and what its processes hold.</summary>
    public interface IWebMemory
    {
        bool LowMemory { get; set; }
        Task<WebMemory> MemoryAsync();
    }

    /// <summary>The web session's page under a dialog nobody sees (the page is off-screen): the view-model warns and offers its window.</summary>
    public interface IWebCover
    {
        Task<WebCover> CoverAsync();
    }

    public interface IDiscordBackend
    {
        string Name { get; }
        Caps Caps { get; }
        /// <summary>Usable now or on demand (desktop: installed; web: session initialized).</summary>
        bool Available { get; }
        /// <summary>Alive right now, cheap and synchronous (desktop: process running; web: session initialized).</summary>
        bool Running { get; }
        bool Has(Caps c);
        /// <summary>Restore / minimize the backend's own window (desktop app). The web session's window is the plugin's, handled there.</summary>
        void ShowWindow(bool show);

        // session / navigation
        Task<bool> IsLoggedInAsync();
        /// <summary>The logged-in account's handle (unique username, "ann_42"), null when unknown. Auto mode compares web and app accounts with it.</summary>
        Task<string> AccountAsync();
        Task<HealthInfo> HealthAsync();
        Task<bool> GoHomeAsync();
        /// <summary>Current Discord path ("/channels/@me/123"), null when unknown.</summary>
        Task<string> PathAsync();
        Task<List<ServerInfo>> ServersAsync();
        Task<bool> OpenGuildAsync(string id);
        /// <summary>Paged lists (channels, DMs, friends, members, posts) answer the rendered window with its edges (`ListWindow`); `*Done` is the
        /// pager running out, never evidence that a row is gone.</summary>
        Task<ListWindow<ChannelInfo>> ChannelsAsync(string guild, bool more); bool ChannelsDone { get; }
        Task<bool> OpenChannelAsync(string guild, string channel);
        /// <summary>Expand / collapse a channel group in Discord (its channels render only while expanded); the caller re-reads the channels.</summary>
        Task<bool> ToggleCategoryAsync(string guild, string id);
        /// <summary>Open / close a server folder in Discord (its servers render only while open); true once its button shows the other state.</summary>
        Task<bool> ToggleFolderAsync(string folderId);
        /// <summary>The channel rows Discord renders now, in order: no scrolling, no pager (the poll's own read). A group toggle reads it back.</summary>
        Task<List<ChannelInfo>> RenderedChannelsAsync(string guild);
        Task<ListWindow<DmInfo>> DmsAsync(bool more); bool DmsDone { get; }
        Task<bool> OpenDmAsync(string id);
        /// <summary>A tab Discord does not render (Pending/Blocked while empty) reads as an empty, done list — never another tab's rows.</summary>
        Task<ListWindow<FriendInfo>> FriendsAsync(FriendsTab tab, bool more); bool FriendsDone { get; }
        Task<bool> OpenFriendAsync(string id);
        /// <summary>
        /// One step up in Discord's list (scrolled down by the owner or by "more" pages): the rows rendered after it (at the top: the top rows, the
        /// caller sees nothing new above). Null = nothing above to read: the web pagers read from the top.
        /// </summary>
        Task<ListWindow<ChannelInfo>> ChannelsAboveAsync(string guild);
        Task<ListWindow<DmInfo>> DmsAboveAsync();
        Task<ListWindow<FriendInfo>> FriendsAboveAsync(FriendsTab tab);
        Task<ListWindow<MemberInfo>> MembersAboveAsync();
        Task<ListWindow<PostInfo>> PostsAsync(string guild, string channel, bool more); bool PostsDone { get; }
        /// <summary>A post in full view (`/channels/&lt;g&gt;/&lt;post&gt;`): a sidebar link, the switcher, else its card and then the side panel's title.</summary>
        Task<bool> OpenPostAsync(string guild, string id);
        /// <summary>A post beside its forum, as Discord's card press opens it (`/channels/&lt;g&gt;/&lt;forum&gt;/threads/&lt;post&gt;`).</summary>
        Task<bool> OpenPostBesideAsync(string guild, string forum, string id);
        /// <summary>Discord's side panel left: its title (`full`: the post's full view) or its Close (the forum alone). False without a panel.</summary>
        Task<bool> LeavePanelAsync(bool full);

        // conversation
        Task<List<MessageInfo>> MessagesAsync();          // rendered now
        Task<List<MessageInfo>> OlderAsync();             // one page back; null when exhausted
        Task<ListWindow<MemberInfo>> MembersAsync(bool more); bool MembersDone { get; }   // the panel's rows; never opens Discord's member list
        /// <summary>Discord's own member list toggle; true once the panel shows the asked state.</summary>
        Task<bool> ShowMembersAsync(bool show);
        Task<List<MessageInfo>> PinnedAsync();
        /// <summary>
        /// Who reacted to `messageId` with `emoji` (null = the first reaction), one page (the message menu's "View Reactions", that emoji's tab):
        /// its people not in `have` (null = from the top), the list scrolled past `have`. Null when it cannot be read (no "View Reactions" included), empty with nothing more.
        /// </summary>
        Task<List<ReactorInfo>> ReactorsAsync(string messageId, string emoji, IList<ReactorInfo> have);
        /// <summary>Every server emoji the account sees (Discord's picker), `Usable` in the open conversation; null when it cannot be read.
        /// `found` gets what the read has so far after each pass (partial sections included: shown, never stored).</summary>
        Task<List<EmojiInfo>> ServerEmojisAsync(IProgress<List<EmojiInfo>> found = null);
        /// <summary>Every sticker the account's picker lists (server packs, then Discord's), `Usable` in the open conversation; null when it cannot be read.</summary>
        Task<List<StickerInfo>> StickersAsync();
        /// <summary>Sends `sticker` alone into the open conversation through Discord's sticker picker (a press there sends at once). "ok(sticker)",
        /// "composer-has-draft" (the press would send the draft along), "sticker-not-found", "sticker-not-sendable", "picker-not-open", "picker-not-ready", "sent-unconfirmed",
        /// conversation-*, "unsupported".</summary>
        Task<string> SendStickerAsync(StickerInfo sticker);
        /// <summary>Adds (`on`) or removes a favorite emoji, sticker or GIF through Discord's own control (FavoriteTarget). "ok(favorite)",
        /// "ok(unfavorite)", "ok(already)", "not-found", "picker-not-open", "no-composer", "unconfirmed", "unsupported".</summary>
        Task<string> FavoriteAsync(FavoriteTarget target, bool on);
        Task<ComposerState> ComposerAsync();
        Task<PollResult> PollAsync(string lastMessageId, string openGuild);

        // voice
        Task<VoiceState> VoiceAsync();
        /// <summary>"ok", "not-found" (no row to press) or "not-joined" (pressed, Discord did not connect).</summary>
        Task<string> JoinVoiceAsync(ChannelInfo ch);
        Task<bool> LeaveVoiceAsync();
        Task<bool> ToggleMuteAsync(); Task<bool> ToggleDeafenAsync();
        Task<bool?> SetMuteAsync(bool on); Task<bool?> SetDeafenAsync(bool on);
        Task<bool> CallAsync();
        /// <summary>Join the call that waits (VoiceState.IncomingCall): the `join_` center Button of the ring popup or the open DM's call panel.</summary>
        Task<bool> AnswerAsync();
        /// <summary>Decline the call that waits: the `disconnect_` center Button beside that `join_` one (same popup or call panel); done when that button is gone (the open DM's panel keeps its join button: the call goes on).</summary>
        Task<bool> DismissAsync();
        /// <summary>Open the share picker (web: Chromium's, hidden; desktop: Discord's dialog) and list its windows and screens; null = unsupported.</summary>
        Task<List<ShareSource>> ShareSourcesAsync();
        /// <summary>Share one source of <see cref="ShareSourcesAsync"/> (the picker is reopened when needed). audio: web picker's system-audio switch.</summary>
        Task<bool> ShareAsync(string sourceId, bool audio);
        Task<bool> StopShareAsync();
        /// <summary>Close the share picker <see cref="ShareSourcesAsync"/> left open without sharing; true when none is open any more.</summary>
        Task<bool> CancelShareAsync();
        /// <summary>Watch someone's stream in the call (Discord's Watch Stream; null = the first not watched); true once Discord draws it.
        /// False where unsupported (the web tier: its videos are not captured yet).</summary>
        Task<bool> WatchStreamAsync(string username);
        /// <summary>Discord's call view focused on that person's stream / camera (`on`; Discord then draws it large), or back to the grid; true once
        /// Discord shows it so (or already did).</summary>
        Task<bool> FocusVideoAsync(string username, bool stream, bool on);
        /// <summary>Call video shown in the plugin: the hidden Discord window (parked desktop / the web session's off-screen one) as large as a monitor,
        /// so every tile is drawn with more pixels; off: its own size. Never a window the user sees.</summary>
        void LargeVideo(bool on);
        /// <summary>The call view's chat (under the videos) hidden in the hidden Discord, so the call view takes the window's height; shown again
        /// before the user sees that Discord. True once so; false without a call view.</summary>
        Task<bool> CallChatAsync(bool hide);
        /// <summary>The call's videos alone (VoiceState.Videos without the rest of a voice read): followed every 0.4 s while shown, so a crop
        /// moves with its tile when Discord re-lays out the call. Empty where unsupported or when Discord draws none; null when the read failed.</summary>
        Task<List<VideoFeed>> VideosAsync();
        /// <summary>Camera on or off through the call bar's camera button; done when it reads back. "ok", "not-in-call", "not-in-view" (the call
        /// bar shows only with the call's conversation open), "unconfirmed", "unsupported".</summary>
        Task<string> CameraAsync(bool on);
        /// <summary>Devices of a kind as Discord lists them (web); `pick` selects one. Empty when unsupported.</summary>
        Task<List<DeviceInfo>> DevicesAsync(DeviceKind kind, string pick);
        /// <summary>Input 0–100 / output 0–200 (web: Discord's own sliders; desktop: Windows mixer 0–100 for output). null = unavailable.</summary>
        Task<int?> VolumeAsync(bool output, int? set);
        /// <summary>[input (mute switch menu), output (deafen switch menu)]: devices and level of each together; desktop reads both in one showing.</summary>
        Task<AudioMenu[]> AudioAsync();
        /// <summary>One person in the call or voice channel you are in (by Discord's tile / occupant name, the avatar's user id when known),
        /// through their right-click menu: read your mute of them and their volume (0–100: the app's 0–200 slider halved, the web's 0–100 as is), apply `mute` / `volume`
        /// when given, read back. Null when Discord shows no such person (or two), or the menu lacks the items (yourself). Unsupported: null.
        /// `room`: the voice channel whose sidebar row lists them (scrolled in first: the sidebar is virtualized), null for call tiles.</summary>
        Task<UserVoiceState> UserVoiceAsync(string name, string userId, bool? mute, int? volume, ChannelInfo room = null);
        /// <summary>Every cell of Discord's soundboard picker (the call bar's soundboard button; only in voice), section by section in Discord's
        /// order (Favorites and Frequently Used repeat sounds). Null when it cannot be read (not in voice, no button, the picker does not open).</summary>
        Task<List<SoundInfo>> SoundsAsync();
        /// <summary>Plays `sound` in the call through Discord's picker. "ok(sound)" (Discord marks the cell playing), "not-in-voice",
        /// "sound-not-found", "sound-locked" (Nitro), "picker-not-open", "unconfirmed", "unsupported".</summary>
        Task<string> PlaySoundAsync(SoundInfo sound);
        /// <summary>Discord's Soundboard Volume (the picker's volume button: a one-item menu with a 0–100 slider); `set` applies it, read back. Null = unavailable.</summary>
        Task<int?> SoundboardVolumeAsync(int? set);
        /// <summary>A channel's, category's, server's or DM's notification items in its right-click menu (`target` = `g/c`, `g`, `@me/&lt;dm&gt;`):
        /// `mute` = a `NotifyState.MuteTimes` key (mute for that long) or "off" (unmute), `level` = a `NotifyState.Levels` key, `flag` = a server's
        /// `NotifyIds.Flags` check item set to `on`; null = leave as is. Applies what is asked, reads back. Null when the row or its menu items
        /// are not found. Unsupported: null.</summary>
        Task<NotifyState> NotifyAsync(string target, string mute, string level, string flag = null, bool on = false);

        // messaging
        /// <summary>The channel the caller has open, checked by what acts on whatever Discord shows (send, files, sticker, edit-last, mark read)
        /// before it starts and again right before Enter: "conversation-changed" (Discord shows another), "conversation-unverified" (it shows none),
        /// "conversation-unknown" ("": the caller has no id for its conversation). null = no check (dev tools).</summary>
        void Expect(string channel);
        Task<string> SendAsync(string text);
        /// <summary>Files (local paths, ≤ 10) and optional text as one message into the open conversation, the way Discord's upload button does:
        /// the files in its upload tray, the text in the box, Enter. "ok(files)" once the message renders with them; "too-many-files", "file-missing",
        /// "upload-refused" (Discord's dialog: too large, too many), "upload-not-staged", "sent-unconfirmed", "unsupported".</summary>
        Task<string> SendFilesAsync(string text, IList<string> paths);
        /// <summary>`ping` = the reply bar's mention switch (server channels only; a DM's bar has none and always pings).</summary>
        Task<string> ReplyAsync(string messageId, string text, bool ping = true);
        Task<string> ReactAsync(string messageId, string emoji);
        Task<string> EditAsync(string messageId, string text);
        Task<string> EditLastAsync(string text);
        Task<string> DeleteAsync(string messageId);
        /// <summary>Discord's "Remove Message Attachment" on one attachment of your own message (found by its file path / name), then the confirm;
        /// "ok(remove-attachment)" once it is gone from the row and the message stays. Only while the message keeps other content.</summary>
        Task<string> RemoveAttachmentAsync(string messageId, AttachmentInfo attachment);
        /// <summary>Pin (`pin`) or unpin a message of the open conversation: the message menu, then Discord's confirm.</summary>
        Task<string> PinAsync(string messageId, bool pin);
        Task<bool> MarkReadAsync(bool wholeServer);
        /// <summary>Discord's "Mark Unread" on a shown message (the message menu's `message-mark-unread`): Discord's "new" divider moves right before
        /// it. "ok(unread)" once the row reads `IsFirstUnread`, "unread-not-available (… or not rendered)", "unread-unconfirmed", "unsupported".</summary>
        Task<string> MarkUnreadAsync(string messageId);
        /// <summary>The message menu's `slot`-th quick reaction (0–3, menu order). "ok(quickreact)" once the row's reactions changed,
        /// "quickreact-not-available (… or not rendered)", "reaction-unconfirmed", "unsupported".</summary>
        Task<string> QuickReactAsync(string messageId, int slot);
        /// <summary>What the last message menu an action opened showed (its quick reactions, the add-reaction submenu when it was open); null when
        /// none opened since the last take. Read in passing: no menu is opened for it.</summary>
        QuickReactRead TakeQuickReactions();
        /// <summary>Discord's Forward on a shown message (`message-forward`, then its "Forward To" modal): the one destination row for `to`, the optional
        /// `text`, Send. "ok(forward)" once the modal is gone; "forward-not-available (… or not rendered)", "forward-target-not-found",
        /// "forward-target-ambiguous", "forward-not-selected", "typing-unconfirmed", "forward-unconfirmed" (the modal stayed: closed again), "unsupported".</summary>
        Task<string> ForwardAsync(string messageId, ForwardTarget to, string text);
        /// <summary>A shown message's poll: vote for `answers` (1-based; Discord refuses a second vote: unvote first), remove the vote, or switch Discord's
        /// view between the results (`results`) and the choices. Replies like the other actions ("ok(vote)", "already-voted", "no-poll"…).</summary>
        Task<string> VotePollAsync(string messageId, IList<int> answers);
        Task<string> UnvotePollAsync(string messageId);
        Task<string> PollViewAsync(string messageId, bool results);
        /// <summary>Who voted for answer `answer` (1-based), one page past `have`, from Discord's voters dialog (the footer's total); null when it could not be read.
        /// Rows: Emoji = the answer's text, EmojiUrl its emoji, EmojiCount its votes, Name / Username / AvatarUrl.</summary>
        Task<List<ReactorInfo>> PollVotersAsync(string messageId, int answer, IList<ReactorInfo> have);
        /// <summary>Presses the n-th channel-mention chip (a discord.com/channels link, `LinkInfo.Mention`) of a shown message: Discord opens it.</summary>
        Task<bool> OpenMentionAsync(string messageId, int index);
        /// <summary>Presses the thread box under a shown message, then shows the thread in Discord's full view; its path, null when it did not open.</summary>
        Task<string> OpenThreadAsync(string messageId);
        /// <summary>The open channel's Threads popout read (`pages` = how often its end is scrolled first; Discord loads older threads there), closed
        /// again: rows Kind=thread, Id `label:&lt;name&gt;` (no ids in the popout), CategoryName = the section above. Null without a Threads button.</summary>
        Task<List<ChannelInfo>> ThreadsAsync(int pages);
        /// <summary>The popout's row named exactly `name` pressed: the thread's path in full view, null when absent, ambiguous or not opened.</summary>
        Task<string> OpenListedThreadAsync(string name, int pages);
        /// <summary>The n-th spoiler this tier read without text (Discord Desktop exposes none while hidden) revealed in Discord; true once revealed. A tier that reads every spoiler's text has nothing to press.</summary>
        Task<bool> RevealSpoilerAsync(string messageId, int hidden);
        /// <summary>The message a shown reply quotes, asked of Discord when the row's preview holds no id (an attachment-only original): its preview
        /// pressed, the row Discord jumps to read. Null when it named none. Discord stays at that row: `JumpToPresentAsync` after.</summary>
        Task<string> ReplyTargetAsync(string messageId);
        /// <summary>Discord back at the newest messages (its Jump To Present bar after a jump, else the chat scrolled down); true once there.</summary>
        Task<bool> JumpToPresentAsync();
        Task<string> StartDmAsync(string username);
        Task<string> CreateGroupDmAsync(IList<string> usernames);
        /// <summary>A friend request through the Friends page's Add Friend form: "ok", "error:&lt;Discord's message as shown&gt;", "captcha" (closed, never solved), "unsupported".</summary>
        Task<string> AddFriendAsync(string username);
        /// <summary>A 1:1 DM closed (its row's menu `user-context-close-dm`): "ok" once its link is gone; "item-not-available" for a group (Discord offers Leave Group there).</summary>
        Task<string> CloseDmAsync(string dmId);
        /// <summary>True once (then forgotten) when the last open of this DM walked Discord's whole DM list and its quick switcher without finding
        /// it: closed or left in Discord, so the plugin drops its row (a left group stayed, badge and all, and its open landed in another DM).</summary>
        bool TakeGoneDm(string dmId);
        /// <summary>A group DM left (its row's menu, then Discord's confirm): "ok" once its link is gone; "not-a-group" for a 1:1 DM.</summary>
        Task<string> LeaveGroupAsync(string dmId);
        /// <summary>People added by username through the conversation's add button: a group → "ok:&lt;its id&gt;"; a 1:1 DM → Discord makes a new
        /// group (the DM stays) → "ok:&lt;new id&gt;".</summary>
        Task<string> AddToDmAsync(string dmId, IList<string> usernames);
        /// <summary>A member removed from a group DM (their member row's menu; only the group's owner has the item): "ok", "remove-not-available".</summary>
        Task<string> RemoveFromGroupAsync(string dmId, string username);

        // presence (read from Discord's stored settings: PresenceStore)
        /// <summary>Your status through the account popout's status submenu (online | idle | dnd | invisible, no end): "ok" once the
        /// popout shows it, "unknown-status", "no-popout", "no-status-item", "no-submenu", "unconfirmed", "unsupported".</summary>
        Task<string> SetStatusAsync(string status);
        /// <summary>Your custom status text through Discord's "Set your status" dialog ("Don't clear"); empty clears it (the popout's Clear). Its
        /// emoji stays as it is. "ok", "no-popout", "no-editor", "typing-unconfirmed", "not-saved", "unsupported".</summary>
        Task<string> SetCustomStatusAsync(string text);
    }
}

using System.Collections.Generic;
using System.Linq;
using Playnite.SDK;

namespace DiscordBridge
{
    /// <summary>
    /// Every theme element: &lt;ContentControl x:Name="DiscordBridge_&lt;Name&gt;"/&gt;. Optional theme resources: DiscordBridge_ButtonStyle/ToggleStyle/
    /// ListStyle/TextStyle/TextBoxStyle/ImageStyle/SliderStyle/ComboBoxStyle, IconButtonStyle (the &lt;Name&gt;Icon faces), RowButtonStyle (&lt;Name&gt;Row),
    /// SwitchStyle, ContextMenuStyle/MenuItemStyle, DiscordBridge_Template_&lt;List&gt; (rows) and DiscordBridge_ItemStyle_&lt;List&gt; (row containers);
    /// the keyed pieces a theme's own rows use: Themes\Pieces.xaml, Cards.xaml, Messages.xaml. One line per element; the bindable state: ElementCatalog.Flags.cs.
    /// Text comes from Playnite's resources: LOCDiscordBridge_&lt;Name&gt; (short, Localization\en_US.xaml is the source of every English string)
    /// and LOCDiscordBridge_&lt;Name&gt;_Long (Discord's own phrase for it, generated from the language packs). Playnite merges en_US first.
    /// A Toggle's face is the action a press performs: LOCDiscordBridge_&lt;Name&gt;On while the state is off, _&lt;Name&gt;Off while it is on.
    /// </summary>
    public static partial class ElementCatalog
    {
        public enum Kind { Button, Toggle, List, Text, TextBox, Image, Slider, Choice, Search, Composite }

        public sealed class Element
        {
            public string Name; public Kind Kind; public string Command; public string Path; public string Doc;
            /// <summary>Toggle only: Command runs while the state (Path, bool) is off, OffCommand while it is on; LabelPath = the VM string naming the next action.</summary>
            public string OffCommand; public string LabelPath;
            /// <summary>Slider only: Path = the int? value, Command + ":&lt;n&gt;" sets it (bare Command reads it), MaxPath = the VM int maximum (or a number); &lt;Path&gt;Available gates it.</summary>
            public string MaxPath;
            /// <summary>Choice only: the VM bool that enables it.</summary>
            public string GatePath;
            /// <summary>List: the command that fills it, run whenever the list becomes visible (showing it is the gesture), and again when
            /// the VM property ReloadOn changes while it is visible; skipped while ReloadOn is null. Choice: run when its dropdown opens.</summary>
            public string Load; public string ReloadOn;
            /// <summary>List only: items flow in rows that wrap (an emoji grid) instead of one per line.</summary>
            public bool Wrap;
            /// <summary>Items fill an even grid that resizes with the list (Discord's call grid): no scrolling, cells share the room.</summary>
            public bool Fill;
            /// <summary>Discord's icon for it (Segoe MDL2 Assets code point, DiscordBridge_IconFont); Toggle: GlyphOn while its state is on. 0 = none.</summary>
            public int Glyph, GlyphOn;
            public Element Icon(int glyph, int on = 0) { Glyph = glyph; GlyphOn = on == 0 ? glyph : on; return this; }
            public Element(string name, Kind kind, string command, string path, string doc) { Name = name; Kind = kind; Command = command; Path = path; Doc = doc; }
            public string Key => "LOCDiscordBridge_" + Name;
            public string Text => ResourceProvider.GetString(Key);
            public string LongText => ResourceProvider.GetString(Key + "_Long");
        }

        private static Element B(string n, string cmd, string doc) => new Element(n, Kind.Button, cmd, null, doc);
        private static Element G(string n, string on, string off, string state, string label, string doc) => new Element(n, Kind.Toggle, on, state, doc) { OffCommand = off, LabelPath = label };
        private static Element L(string n, string path, string openCmdFormat, string doc, string load = null, string reloadOn = null, bool wrap = false, bool fill = false) => new Element(n, Kind.List, openCmdFormat, path, doc) { Load = load, ReloadOn = reloadOn, Wrap = wrap, Fill = fill };
        private static Element T(string n, string path, string doc) => new Element(n, Kind.Text, null, path, doc);
        private static Element X(string n, string path, string doc) => new Element(n, Kind.TextBox, null, path, doc);
        private static Element I(string n, string path, string doc) => new Element(n, Kind.Image, null, path, doc);
        private static Element V(string n, string path, string cmd, string max, string doc) => new Element(n, Kind.Slider, cmd, path, doc) { MaxPath = max };
        private static Element C(string n, string listPath, string cmd, string gate, string doc, string load = null) => new Element(n, Kind.Choice, cmd, listPath, doc) { GatePath = gate, Load = load };
        /// <summary>Search: Path = the VM's SearchScope (Query two-way, Suggestions under the box; arrows move, Enter / Tab / click picks, Esc clears).</summary>
        private static Element S(string n, string scope, string doc) => new Element(n, Kind.Search, null, scope, doc);
        private static Element P(string n, string panel, string doc) { var t = char.ToUpperInvariant(panel[0]) + panel.Substring(1); return G(n, "panel." + panel + ":on", "panel." + panel + ":off", t + "Shown", panel == "friends" ? "FriendsPageLabel" : t + "PanelLabel", doc); }
        private static Element K(string n, string doc) => new Element(n, Kind.Composite, null, null, doc);

        public static readonly Element[] All =
        {
            // ---------- Session and windows ----------
            G("DiscordWindow",    "discord.open",   "discord.close", "WebWindowShown", "DiscordWindowLabel", "Web session window (log in, Discord settings); closing it parks the view off-screen").Icon(0xE8A7),
            B("DiscordSettings",  "discord.settings","Web session window on User Settings (voice & video devices, notifications…)").Icon(0xE713),
            G("DesktopWindow",    "desktop.show",   "desktop.hide",  "DesktopShown",   "DesktopWindowLabel", "Show / minimize the Discord Desktop window").Icon(0xE7F4),
            B("PluginSettings",   "plugin.settings","This plugin's settings page in Playnite (mode, login, notifications, history)").Icon(0xE115),
            B("Refresh",          "refresh",        "Reload servers + first page of DMs").Icon(0xE72C),
            B("PostFull",         "post.full",      "The post open beside its forum in full view, as Discord's side panel title (collapsed unless PostBeside)").Icon(0xE740),
            B("PostClose",        "post.close",     "Close the post open beside its forum: the forum alone, as Discord's side panel Close (collapsed unless PostBeside)").Icon(0xE711),
            B("Back",             "nav.back",       "Close the share picker while ShareSources is shown, else re-open the server, channel, DM or post opened before this one (disabled while CanGoBack is false)").Icon(0xE72B),
            B("Home",             "dms.list:home",  "Discord's Home: the DM list (Discord Desktop opens Home); AtHome becomes true until a server opens").Icon(0xE80F),
            B("NotificationsSeen",  "notify.seen",  "Mark notifications seen (UnseenNotifications = 0, HasNewNotification false)").Icon(0xE73E),
            B("NotificationsClear", "notify.clear", "Empty the Notifications list (and this plugin's entries in Playnite's notifications)").Icon(0xE74D),
            B("Health",           "health",         "Run a health check (notifies if Discord's UI changed)").Icon(0xE9D9),
            B("SaveDiagnostics",  "diagnostics.save", "Save a support zip next to the log (logs, a state report, the web page and Discord Desktop's tree as structure only; nothing you wrote): DiagnosticsPath").Icon(0xE9F9),

            // ---------- Lists ----------
            // A / Enter / click runs the open command with {0}=GuildId {1}=Id; moving the selection only selects
            L("Servers",       "Servers",       "guild.open:{1}",      "All servers in Discord's order with its folders (IsFolder rows: Name, Color, Expanded, Preview; open → folder.toggle, in Discord too; a closed folder's servers are not listed until it opens); open → guild.open (fills Channels). Right-click: Mute (times) / Unmute, Notification Settings (levels + Discord's check items), Hide Muted Channels, Copy Link / ID (Muted, NotifyLevel, NotifyFlags[key])"),
            L("ServerRail",    "Servers",       "guild.open:{1}",      "Servers as Discord's rail: icons only (name as tooltip), unread pill, mention badge, the open one marked (IsOpen); folders closed as a tinted square of four icons, open as a folder glyph over a backdrop through their servers (InFolder, LastInFolder)"),
            L("Channels",      "Channels",      "ch.open:{0}/{1}",     "The open server's channels as Discord orders them: group headers (open = expand/collapse in Discord), text, voice (+ who is in it), followed threads under their parent. Open → messages / join voice / the thread / posts of a forum. Items carry IsCategory, CategoryName, Kind, IsVoice, Users, Muted (drawn faint), NotifyLevel. Right-click: Discord's Mute (times) / Unmute and Notification Settings, Copy Link / ID"),
            L("Dms",           "Dms",           "dm.open:{1}",         "Direct messages, stored ones at once, then live (on Discord Desktop only while Discord shows Home: showing the list never moves the app); open → messages (AvatarUrl, Unread, Mentions, Status, Muted). Right-click: Mute (times) / Unmute, Copy ID", load: "dms.list"),
            L("Friends",       "Friends",       "friend.open:{1}",     "The Friends page's list for the tab shown (FriendsTab: FriendsOnline / FriendsAll / FriendsPending / FriendsBlocked); showing it again keeps the tab; on Discord Desktop read live only while Discord shows its Friends page (the Friends button and tabs open it). Open → DM (friends only: pending/blocked rows are view-only, Relation / IsPending / IsBlocked). Status: online/idle/dnd/offline", load: "friends.list"),
            L("NewDmFriends",  "NewDmFriends",  "newdm.tick:{1}",      "The New DM popout's live All list (read when the popout opens), cached for first paint/offline and paged by friends.more; filtered by NewDmSearch; a pick ticks or unticks one (Picked)", load: "newdm.load"),
            L("Messages",      "Messages",      null,                  "Messages of the open conversation; selecting sets SelectedMessage for Reply/Edit/Delete/React"),
            L("SelectedActions", "SelectedActions", "action",        "What can be done with the item last selected in any list (its Actions), as a strip: A/Enter/click runs one (Delete asks first). For controllers, where there is no right-click; Label, Key, Command", wrap: true),
            L("Notifications", "Notifications", "notify.open:{1}",   "What Discord signalled, newest first (DiscordNotification: Kind message|mention|unread|call|videocall, Who + Where (the row's two names), Author, ImageUrl, Title, Text/Parts when a source had the text, Count, At, Source badge|web|poll|call); open → that conversation (a ringing call: answer). Trigger on NotificationSeq"),
            L("Pinned",        "Pinned",        null,                  "Pinned messages of the open conversation: as stored on every move (nothing asks Discord), read live from Discord when the list is shown (on desktop its pins popout opens, like Discord's pins button) or on pins.show. Give it its own tab / expander: showing it is the request", load: "pins.show"),
            L("Threads",       "Threads",       null,                  "Threads of the open text channel as Discord's Threads popout lists them (ChannelInfo: Name, CategoryName = Discord's section, IsListed; no id there): read when shown, again on another conversation; scrolled to its end it pages (threads.more); A/Enter/click opens one (thread.pick: Discord's row with that exact name). A message's own thread box: MessageInfo.Thread (ThreadInfo: Name, Label, Preview, OpenCommand = thread.open)", load: "threads.list", reloadOn: "OpenConversation"),
            L("Reactors",      "Reactors",      null,                  "Who reacted to the selected message with one emoji (its first reaction; a reaction's ReactorsCommand picks another), or who voted for a poll answer (a poll's VotersCommand, ReactorsVoters): Emoji, EmojiUrl, EmojiCount, Name, Username, AvatarUrl; A/Enter/double-click → DM by username; scrolled to its end it pages (reactors.more)", load: "msg.reactors", reloadOn: "SelectedMessage"),
            L("ReactorsTabs",  "ReactorsTabs",  "tab",                 "The tabs of Discord's Reactions modal / voters dialog for the message Reactors lists: its reactions (Emoji, ImageUrl, Count), or its poll's answers while ReactorsVoters (IsAnswer; Emoji = the answer's text, ImageUrl its emoji, Count its votes). IsOpen = the tab Reactors lists; A/Enter/click lists another (its OpenCommand)", wrap: true),
            L("EmojiCategories", "EmojiCategories", "emoji.category:{1}", "Sections of the emoji browser: Favorites (Key favorites) and Frequently Used (Key recent) while Discord stored any for the data tier's account (read from its settings, no UI), Discord's standard categories, then one per server (Key, Name, IsServer)"),
            L("EmojiBrowser",  "EmojiBrowser",  "emoji.pick:{1}",      "Emojis of the chosen section or the search, as a grid (Name, Names, Char, ImageUrl, Server, Usable: a server's own outside it without Nitro is dimmed and refused, IsFavorite + FavoriteCommand = Discord's Favorite / Unfavorite Emoji; right-click offers it); A/Enter/click reacts to the message of React (Reacting), else goes into ComposeText at the ComposeBox caret (the end for a theme's own box)", load: "emojis.list", wrap: true),
            L("Stickers",      "Stickers",      "sticker.pick:{1}",    "Stickers as Discord's picker lists them (Favorites and Frequently Used first as stored for the data tier's account, their Pack = the section's name; then server packs, then Discord's), or those matching StickerSearch, as a grid (Id, Name, Pack, Description, Url = the image (APNG/GIF move; a Lottie sticker is its .json, which the plugin draws), Format, IsServer, Usable: a server's own outside it without Nitro is dimmed and refused, IsFavorite + FavoriteCommand = Discord's Favorite / Unfavorite Sticker; right-click offers it); A/Enter/click sends it alone into the open conversation", load: "stickers.list", wrap: true),
            L("Sounds",        "Sounds",        "voice.sound:{1}",     "The soundboard as Discord's picker lists it: its sections in order (Favorites, Frequently Used, servers, Discord's own; a search lists each sound once), a cell per sound (Id, Name, Emoji = message text, Section, Locked = Nitro-locked here: dimmed and refused, Text); A/Enter/click: Discord plays it in the call (never Preview). Read live while in voice", load: "voice.sounds", wrap: true),
            L("Gifs",          "Gifs",          "gif.pick:{1}",        "GIFs for GifSearch from Klipy's website, Discord's own GIF provider (the plugin's own search, off-screen, no Discord; empty = Klipy's trending GIFs; Tenor's website when Klipy shows none), or with GifTabFavorites your favorite GIFs as Discord stored them for the data tier's account (Page = the stored link; Url empty for an old Tenor video link), as a grid (Id, Page = the klipy.com (or tenor.com) link a pick sends, Url = the moving preview, Width, Height; a Favorites GIF: IsFavorite + FavoriteCommand removes it, as Discord's star; a message's one GIF: its right-click adds / removes it); scrolled to its end it pages (gifs.more); A/Enter/click sends the link alone into the open conversation, as Discord's GIF picker does (Discord shows the GIF; a reply in progress takes it)", load: "gifs.list", wrap: true),
            L("Members",       "Members",       null,                  "Members of the open channel, first page loaded with it, under Discord's group headers (hoisted roles, online, offline: IsCategory rows with Name + Count, Discord's own text; members carry CategoryName). AvatarUrl, Status; A/Enter/double-click → member.dm (headers do nothing)"),
            G("MemberList",    "members.show",  "members.hide",        "MemberListShown", "MemberListLabel", "Discord's own member list toggle: shown, Members follows it live (status, who is online, group counts); hidden, Members is the list as last seen and nothing is polled. Hidden where there is no member list (1:1 DMs: MemberListAvailable)").Icon(0xE716),
            L("Posts",         "Posts",         "post.side:{0}/{1}",   "Forum posts of the open forum channel; open → the post beside the forum (Discord's card press)"),
            L("ShareSources",  "ShareSources",  "voice.share:{1}",     "What the share picker offers on the open tab (ShareTabWindows / ShareTabScreens): Windows' list at once, then the picker's own (web: Chromium's; desktop: Discord's dialog). Name, Kind, IsScreen, ExePath (DiscordBridge_ExeIconStyle), HasPreview (DiscordBridge_LiveImageStyle with Tag = the item: live thumbnail), Minimized, Starting (picked, Discord starting it); open → share it", wrap: true),
            L("VideoFeeds",    "VideoFeeds",    "video.focus:{1}",     "The videos Discord shows in the call you are in (streams and cameras, yours included; Discord Desktop, while its call view is open): Name, Username, Live (Tag of DiscordBridge_LiveImageStyle: the picture, captured from Discord's window on the GPU at the size it is drawn, 30 fps), Rect; changes in place (HasVideo). Click = focus it large (video.focus; Focused), again = the grid; Watching false = a stream offering Watch Stream (WatchCommand)", fill: true),
            L("CallUsers",     "VoiceUsers",    null,                  "The people in the call as Discord's call view draws them without video: large avatars, a green ring while speaking, muted / deafened marks, a person you muted (LocalMuted); right-click: Mute, User Volume (VoiceUsers)", wrap: true),
            L("CallAvatars",   "CallAvatars",   null,                  "Beside the videos, the people in the call without a camera of their own (yours included; a streamer too, beside the stream) as Discord's call view keeps them: avatars, a green ring while speaking, muted / deafened marks; right-click: Mute, User Volume (VoiceUsers rows). Filled while the call view draws videos (HasCallAvatars)", wrap: true),
            L("VideoStrip",    "VideoStrip",    "video.focus:{1}",     "The call's other videos while one is focused (FocusedVideo; all of them otherwise), the strip under it; click = focus that one", wrap: true),
            L("VoiceUsers",    "VoiceUsers",    null,                  "People in the voice channel or call you are in (Name, Speaking, Muted, Streaming, AvatarUrl; UserId, LocalMuted, Volume, Other; Effect + EffectEmoji while Discord's call view draws their soundboard sound or voice reaction). Streaming = Discord's LIVE badge; WatchCommand / Do[watch] = Watch Stream (voice.watch: their tile, else their profile card, joining the room as Discord does). Right-click: Watch Stream on a LIVE person, Discord's Mute and User Volume for that person (voice.usermute / voice.uservolume, not on you)"),
            L("SearchResults", "SearchResults", "history.open:{1}",    "History search hits (Message.*, ConversationName); open → that conversation live"),
            L("HistoryConversations", "HistoryConversations", "history.open:{1}", "Conversations seen so far, most recent first; open → live", load: "history.list"),
            L("HistoryMessages", "HistoryMessages", null,            "Stored messages of HistoryKey (any conversation, the open one too), read-only: the rows discord_cache.db kept, as Messages draws them; only Copy text acts on a row. Re-read from the store when shown; scrolled to its top it pages older (history.more)", load: "history.show"),

            // ---------- Loading and paging ----------
            // the lists page by themselves when scrolled to their end (Messages: to its top); these buttons are for layouts without a scroll and hide once *Done
            B("DmsMore",        "dms.more",            "Next page of DMs (hidden when DmsDone)"),
            B("DmsAbove",       "dms.above",           "DMs above Discord's scrolled list (hidden when DmsTopDone)"),
            B("ChannelsMore",   "channels.more",       "Next page of channels (hidden when ChannelsDone)"),
            B("ChannelsAbove",  "channels.above",      "Channels above Discord's scrolled sidebar (hidden when ChannelsTopDone)"),
            B("MembersMore",    "members.more",        "Next page of members (hidden when MembersDone)"),
            B("MembersAbove",   "members.above",       "Members above Discord's scrolled list (hidden when MembersTopDone)"),
            B("ReactorsMore",   "reactors.more",       "Next page of who reacted with ReactorsEmoji, or of the answer's voters (hidden when ReactorsDone)"),
            B("PostsMore",      "posts.more",          "Next page of forum posts (hidden when PostsDone)"),
            G("FriendsOnline",  "friends.list:online", "friends.list:online", "FriendsTabOnline",  null, "Friends page, Online tab: checked while it is the tab shown"),
            G("FriendsAll",     "friends.list:all",    "friends.list:all",    "FriendsTabAll",     null, "Friends page, All tab: checked while it is the tab shown"),
            G("FriendsPending", "friends.list:pending","friends.list:pending","FriendsTabPending", null, "Friends page, Pending tab (incoming and outgoing requests; Discord shows the tab only while there are any: empty here then)"),
            G("FriendsBlocked", "friends.list:blocked","friends.list:blocked","FriendsTabBlocked", null, "Friends page, Blocked tab (Discord shows the tab only while there are any: empty here then)"),
            G("FriendsAddFriend", "friends.list:add",  "friends.list:add",    "FriendsTabAdd",     null, "Friends page, Add Friend tab: shows AddFriendBox + AddFriendSend in place of the list"),
            B("FriendsMore",    "friends.more",        "Next page of friends (hidden when FriendsDone)"),
            B("FriendsAbove",   "friends.above",       "Friends above Discord's scrolled list (hidden when FriendsTopDone)"),
            B("HistoryMore",    "history.more",        "One older page of HistoryMessages from the store (hidden when HistoryMessagesDone)"),
            B("Older",          "msgs.older",          "One older page (~50) of the open conversation (hidden when HistoryDone)").Icon(0xE74A),
            B("JumpToReply",    "msgs.jump",           "To the message SelectedMessage replies to (a message's JumpCommand: that one), paging older history as needed; the Messages list scrolls to it"),
            B("JumpToPresent",  "msgs.present",        "Back to the newest message (shown while ViewingOlder, Discord's bar above the message box)"),

            // ---------- Composer and message actions ----------
            // enabled while CanType; Reply/Edit/React start on SelectedMessage like Discord's menu (a message's ReplyCommand/EditCommand/ReactCommand: on that one), Send or a pick finishes
            L("ComposeSuggestions", "FindCompose.Suggestions", null, "What the word at the ComposeBox caret asks for: @ the people of the open conversation with a known user id (its member list, the server's stored members, authors in view; @everyone / @here on servers), # the open server's channels, : and two letters emojis. Collapsed while empty; ComposeBox's Up / Down / Enter / Tab / Esc drive it, a click picks. A pick puts <@id> / <#id> / the emoji in place of the word"),
            X("ComposeBox",   "ComposeText",  "Message text (Discord markdown; <@userId> mentions); emoji drawn as images like Discord's (standard and <:name:id>), the text unchanged. Enter sends (finishing a reply), Shift+Enter is a new line, Esc cancels a reply / edit / reaction; an emoji pick lands at its caret"),
            X("EditBox",      "EditText",     "Discord's inline editor: the message being edited, inside its row (a row template shows it while the row's BeingEdited; DiscordBridge_EditBoxStyle places it). Drawn like ComposeBox; Enter saves the edit, Shift+Enter is a new line, Esc cancels; formatting, emoji picks and suggestions go into it while it is open. ComposeBox keeps its draft meanwhile"),
            // Discord's formatting toolbar over the ComposeBox selection (ComposeCaret + ComposeSelection): wraps it in Markdown markers, a second press unwraps
            B("FormatBold",      "compose.format:bold",      "`**bold**` around the ComposeBox selection (again: off); Ctrl+B in ComposeBox").Icon(0xE8DD),
            B("FormatItalic",    "compose.format:italic",    "`*italic*` around the selection (again: off); Ctrl+I in ComposeBox").Icon(0xE8DB),
            B("FormatUnderline", "compose.format:underline", "`__underline__` around the selection (again: off); Ctrl+U in ComposeBox").Icon(0xE8DC),
            B("FormatStrike",    "compose.format:strike",    "`~~strikethrough~~` around the selection (again: off)").Icon(0xEDE0),
            B("FormatCode",      "compose.format:code",      "a backtick pair around the selection (code), a ``` block when it spans lines (again: off)").Icon(0xE943),
            B("FormatSpoiler",   "compose.format:spoiler",   "`||spoiler||` around the selection (again: off)").Icon(0xE7B3),
            B("FormatQuote",     "compose.format:quote",     "`> ` before every line the selection touches (again: off)").Icon(0xE9B2),
            B("Send",         "msg.send",     "Send ComposeBox text to the open conversation, then clear it; while ComposeMode is Reply / Edit it sends the reply / the edit; with ComposeAttachments staged it sends them with the text (text optional)").Icon(0xE724),
            B("Attach",       "attach.pick",  "Discord's + (Upload a File): the file dialog, the picked files join ComposeAttachments (≤ 10); files pasted or dropped on ComposeBox join too, a pasted image (screenshot) as image.png. Enabled while CanAttach").Icon(0xE710),
            L("ComposeAttachments", "ComposeAttachments", null, "Files staged for the next Send, as Discord's upload tray (Name, Size, Bytes, Path, IsImage, ImageUrl = the local file, Extension, RemoveCommand); collapsed while empty (HasComposeAttachments). Sent ones leave it, a failed send keeps them; they stay with their conversation, like the draft", wrap: true),
            B("VoiceRecord",  "voicemsg.record", "Record a voice message: the default microphone, recorded by the plugin (Discord records voice messages only in clients the plugin cannot drive); enabled while CanRecordVoice. The clip goes out as an audio file Discord plays in its audio player (voice-message.m4a), not a voice message bubble").Icon(0xE720),
            B("VoiceRecordSend", "msg.sendvoice", "End the recording and send it to the open conversation (Enter in ComposeBox does too); shown while RecordingVoice").Icon(0xE724),
            B("VoiceRecordCancel", "voicemsg.cancel", "Discard the recording; another conversation discards it too").Icon(0xE74D),
            B("VoiceRecordDone", "voicemsg.done", "End the recording and keep it as a staged file (ComposeAttachments): type a message and send both together; shown while RecordingVoice").Icon(0xE73E),
            T("RecordingTime", "RecordingTime", "Length recorded so far (\"0:05\"); RecordingSeconds for a number, RecordingBars = the last 4 s of microphone level (WaveformBars or a theme's own bars)"),
            B("AttachClear",  "attach.clear", "Remove every staged file (ComposeAttachments); one file: its RemoveCommand (attach.remove:<n>)").Icon(0xE711),
            B("Reply",        "compose.reply","Start a reply to SelectedMessage: ComposeBanner names it, Send sends the reply").Icon(0xE97A),
            B("Edit",         "compose.edit", "Start editing SelectedMessage (yours; nothing selected: your last message): ComposeBox gets its text, Send saves the edit").Icon(0xE70F),
            T("ComposeBanner","ComposeBanner","\"Replying to …\" / \"Editing message\" / \"Reacting to …\", empty otherwise (ComposeMode, Composing, Reacting for triggers)"),
            G("ReplyPing",    "compose.ping:on", "compose.ping:off", "ReplyPing", "ReplyPingLabel", "Mention the author with the reply or not (Discord's reply bar switch, on for each new reply); shown while CanReplyPing: a reply in a server channel (a DM's reply always mentions)"),
            B("ComposeCancel","compose.cancel","End the reply / edit / reaction in progress (an edit's text goes too); hidden unless Composing").Icon(0xE711),
            B("Delete",       "msg.delete",   "Delete SelectedMessage (yours) — no confirm; the theme should confirm").Icon(0xE74D),
            G("Pin",          "msg.pin",      "msg.unpin",    "SelectedPinned", "PinLabel", "Pin / unpin SelectedMessage (Discord's confirm is answered); checked = it is pinned").Icon(0xE718, 0xE77A),
            X("EmojiSearchBox", "EmojiSearch", "Search for the emoji browser (any shortcode holding the text; empty = the chosen section)"),
            X("SoundSearchBox", "SoundSearch", "Search for the soundboard (a name or section holding the text; empty = the whole picker)"),
            X("StickerSearchBox", "StickerSearch", "Search for the sticker list (a name or pack holding the text; empty = every sticker)"),
            G("GifSearchTab",    "gifs.tab:search",    "gifs.tab:search",    "GifTabSearch",    null, "GIF popout, search tab: checked while Gifs shows the search"),
            G("GifFavoritesTab", "gifs.tab:favorites", "gifs.tab:favorites", "GifTabFavorites", null, "GIF popout, Favorites tab: checked while Gifs shows your favorite GIFs (Discord's, as stored; a search goes back to the search)"),
            X("GifSearchBox", "GifSearch", "Search for the GIF list (words as typed into Klipy's search, asked once typing pauses or on Enter; empty = its featured GIFs)"),
            T("GifsNote",     "GifsNote",     "What an empty Gifs says: \"Loading GIFs…\", \"No GIFs found\" or why the search failed; empty while GIFs show (GifsLoading for a spinner)"),
            B("React",        "compose.react","Start a reaction to SelectedMessage: the next EmojiBrowser pick reacts (show the browser while Reacting)").Icon(0xE76E),
            L("QuickReactions", "QuickReactions", "msg.quickreact:{1}", "Discord's quick reactions (its message menu's first row) whose emoji is known exactly (Slot, Text, Char, EmojiId, Name, ImageUrl, ReactCommand); a pick reacts to SelectedMessage. Learned whenever an action opens a message menu, stored per account; a slot stays out until its emoji is known (a standard emoji: once Discord's Add Reaction submenu showed it); empty until then (HasQuickReactions)", wrap: true),
            S("StartDmBox",   "FindStartDm",  "Username for StartDm (= StartDmName); several, comma-separated, for a group DM. Suggests friends, DMs and the open conversation's members by the name being typed; a pick puts their name there"),
            B("StartDm",      "dm.start",     "Open/create a DM with StartDmBox (anyone Discord's New Message dialog lists); several names create a group DM. Usernames first; a DM's display name when no username matches").Icon(0xE710),
            X("NewDmSearch",  "NewDmQuery",   "The New DM popout's search: filters NewDmFriends by display name or username (ticked people stay)"),
            B("NewDmCreate",  "newdm.create", "Create DM with the one ticked person, Create Group DM with several (NewDmCreateLabel); the popout closes once it opened"),
            X("AddFriendBox", "AddFriendName", "Username for a friend request (Add Friend tab)"),
            B("AddFriendSend", "friend.add",  "Send a friend request to AddFriendBox's username through Discord's Add Friend form; AddFriendResult says how it went"),
            B("DmMember",     "member.dm",    "Start a DM with SelectedMember"),
            B("CloseDm",      "dm.close",     "Close SelectedDm (a 1:1 DM; Discord's Close DM): it leaves the list until someone writes there or it is opened again").Icon(0xE711),
            B("LeaveGroup",   "dm.leave",     "Leave SelectedDm (a group DM; Discord's Leave Group, its confirm answered) — no confirm; the theme should confirm").Icon(0xE89B),
            B("AddToDm",      "dm.add",       "Add people to SelectedDm, else the open DM: the names in StartDmBox, else the NewDm popout picks them (NewDmAdding; NewDmCreate adds). A 1:1 DM makes a new group (the DM stays), which opens").Icon(0xE8FA),
            B("RemoveFromGroup", "dm.remove", "Remove SelectedMember from SelectedDm, else the open group DM (only its owner can; Discord's Remove From Group) — no confirm; the theme should confirm").Icon(0xE8E0),
            B("ReadChannel",  "read.channel", "Mark the open channel read").Icon(0xE8FB),
            B("ReadServer",   "read.server",  "Mark the whole server read").Icon(0xE8FB),
            B("Forward",      "compose.forward", "Start forwarding SelectedMessage (a message's ForwardCommand / Do[forward]: that one), like Discord's Forward: the ForwardPopout opens (ForwardShown) with ForwardMessage; ForwardDestinations picks where to, ForwardSend sends with ForwardTextBox's text; compose.cancel or closing the popout ends it. Discord's own modal does the sending").Icon(0xE72A),
            X("ForwardSearchBox", "ForwardQuery", "The Forward popout's search: filters ForwardDestinations by name, username, server or parent channel (the chosen one stays)"),
            L("ForwardDestinations", "ForwardDestinations", "forward.pick:{1}", "While Forwarding: DMs, group DMs, text channels and threads (Name, Where = username / server / parent channel, Kind, AvatarUrl, Picked) from this account's lists and the store, DMs first; a pick chooses one (ForwardTo), again = none"),
            X("ForwardTextBox", "ForwardText", "The optional message sent with the forward (Discord's message field in its Forward modal); Enter sends; cleared once sent"),
            B("ForwardSend",  "msg.forward",  "Send the forward: ForwardMessage to ForwardTo with ForwardTextBox's text; the popout closes once Discord took it (disabled until HasForwardTo)"),
            B("MarkUnread",   "msg.unread",   "Discord's Mark Unread on SelectedMessage (a message's Do[unread]: that one): Discord's NEW divider moves before it (IsFirstUnread) and the conversation turns unread"),

            // ---------- Find ----------
            // type to filter what is known locally (shown lists, this account's stored lists, facts); nothing is sent to Discord while typing. Suggestions are the
            // items themselves (their rows); a pick runs the item's own verb. TODO(search): Discord-side message search (its search bar,
            // gesture-gated, paged). GIFs: Gifs + GifSearchBox. ComposeBox's @ / # / : suggestions: ComposeSuggestions.
            S("FindAnything", "FindAnything", "Conversations of every kind: DMs, servers, channels and threads (all servers seen), forum posts, friends, history; pick → open it"),
            S("FindDm",       "FindDm",       "DMs and group DMs (display name, username); pick → dm.open"),
            S("FindFriend",   "FindFriend",   "Friends; pick → friend.open (their DM)"),
            S("FindServer",   "FindServer",   "Servers; pick → guild.open"),
            S("FindChannel",  "FindChannel",  "Channels and threads: the open server's first, then every server seen; pick → ch.open / voice.join / post.open"),
            S("FindMember",   "FindMember",   "Members of the open conversation (display name, username); pick → a DM with them"),
            S("FindPost",     "FindPost",     "Posts of the open forum; pick → post.side"),
            S("FindEmoji",    "FindEmoji",    "Emojis by shortcode (standard + known server emojis); pick → emoji.pick (reacts while Reacting, else into ComposeText)"),
            S("FindHistory",  "FindHistory",  "Conversations in the local history; pick → history.open"),
            S("FindShare",    "FindShare",    "Windows and screens the open share picker offers (after Share); pick → shares it"),

            // ---------- History and search ----------
            // the local cache of everything seen; search works offline
            X("SearchBox",    "SearchText",   "Search text (FTS5 syntax when available: \"phrase\", prefix*, AND/OR)"),
            B("Search",       "search",       "Search everything seen → SearchResults").Icon(0xE721),
            B("HistoryClear", "history.clear","Delete the local cache — no confirm; the theme should confirm"),

            // ---------- Voice ----------
            // toggles mirror the state and name the next action; Discord Desktop when it runs
            G("Mute",         "voice.mute:on",   "voice.mute:off",   "Muted",    "MuteLabel",   "Mute / unmute; face = MuteLabel, IsChecked = Muted").Icon(0xE720, 0xEC54),
            G("Deafen",       "voice.deafen:on", "voice.deafen:off", "Deafened", "DeafenLabel", "Deafen / undeafen; face = DeafenLabel, IsChecked = Deafened").Icon(0xE7F6, 0xE74F),
            G("Share",        "panel.share:on",  "voice.stopshare",  "Sharing",  "ShareLabel",  "Share: opens the share picker popout (SharePopout; Discord's picker driven hidden, focus-free); picking a tile starts the stream / stop sharing; IsChecked = Sharing").Icon(0xE7F4, 0xE7F4),
            G("ShareWindowsTab", "share.tab:windows", "share.tab:windows", "ShareTabWindows", null, "Share picker, Applications tab: checked while ShareSources shows windows"),
            G("ShareScreensTab", "share.tab:screens", "share.tab:screens", "ShareTabScreens", null, "Share picker, Screens tab: checked while ShareSources shows screens"),
            G("ShareAudio",   "voice.shareaudio:on", "voice.shareaudio:off", "ShareAudio", "ShareAudioLabel", "Web screen share includes game/system audio; IsChecked = ShareAudio. Shown in the share picker while ShareAudioApplies. Restarts the web session (after the current web call)").Icon(0xE767, 0xE74F),
            B("Leave",        "voice.leave",     "Disconnect from voice").Icon(0xE778),
            G("CallExpand",   "video.expand:on", "video.expand:off", "CallExpanded", "CallExpandLabel", "The call view fills the chat column (messages hidden) / back above the chat; IsChecked = CallExpanded").Icon(0xE740, 0xE73F),
            B("MediaToggle",  "media.toggle",    "Pause / play the video playing inline (PlayingMedia: a message's video attachment or YouTube embed, the plugin's own player); nothing while none plays").Icon(0xE768),
            B("MediaMute",    "media.mute",      "Mute / unmute inline videos (PlayingMedia.Muted; kept for the next one)").Icon(0xE767),
            B("MediaFullscreen", "media.fullscreen", "The video playing inline fullscreen on Playnite's monitor / back (PlayingMedia.Fullscreen); Esc or a double-click leaves, a game starting leaves too").Icon(0xE740),
            B("MediaStop",    "media.stop",      "Stop the video playing inline: its message shows the poster again").Icon(0xE71A),
            B("MediaRate",    "media.rate",      "Next playback speed of the audio playing inline (Discord's voice-message speeds 0.75 / 1 / 1.5 / 2; PlayingMedia.RateText; kept for the next one)"),
            B("Call",         "voice.call",      "Start/join the call of the open DM / group DM (collapsed elsewhere: CallsHere)").Icon(0xE717),
            B("VideoCall",    "voice.videocall", "Start a video call in the open DM / group DM: the call, then your camera on (collapsed elsewhere: CallsHere)").Icon(0xE714),
            B("Answer",       "voice.answer",    "Open the DM that is calling (IncomingCallId) and join its call; hidden while nobody calls").Icon(0xE717),
            B("AnswerVideo",  "voice.answer:video", "Join the waiting call with your camera on (Discord's Join Video Call); hidden while nobody calls").Icon(0xE714),
            B("Dismiss",      "voice.dismiss",   "Decline the call that is ringing; hidden unless Ringing").Icon(0xE778),
            B("JoinHere",     "voice.joinhere",  "Join the room you are in on another device (VoiceElsewhere) from this session: Discord moves the call here, the other device leaves it; hidden unless InVoiceElsewhere").Icon(0xE717),
            G("Camera",       "voice.camera:on", "voice.camera:off", "CameraOn", "CameraLabel", "Camera on / off; IsChecked = CameraOn. Works while the call's conversation is open (its call bar holds the camera button)").Icon(0xE714, 0xE714),

            // ---------- Audio ----------
            // devices + volume of the session carrying voice (the app's own menus, or the web session's)
            C("OutputDevice",   "OutputDevices", "audio.output", "DevicesAvailable", "Output device: caption + dropdown, Discord's current one shown; loads when opened, picking applies. The voice session's own (app or web; DevicesAvailable)", "audio.devices"),
            C("InputDevice",    "InputDevices",  "audio.input",  "DevicesAvailable", "Input device (microphone), same as OutputDevice", "audio.devices"),
            C("CameraDevice",   "CameraDevices", "audio.camera", "DevicesAvailable", "Camera, same as OutputDevice (through User Settings → Voice & Video; read on its own dropdown, slower than the audio lists)", "audio.devices:camera"),
            V("OutputVolume",   "OutputVolume", "audio.outvolume", "100", "Volume of what you hear: caption, slider, percent. Applies on release; arrows / D-pad step 5. 0–100 on both tiers (the app's own 0–200 slider halved)"),
            V("InputVolume",    "InputVolume",  "audio.involume",  "100",             "Microphone volume, 0–100: Discord's own slider in the voice session (InputVolumeAvailable)"),
            V("SoundboardVolume", "SoundboardVolume", "audio.soundboardvolume", "100", "Discord's Soundboard Volume, 0–100 (the soundboard picker's volume menu; in voice only)"),

            // ---------- Presence ----------
            // read from Discord's stored settings (a change made in Discord shows within seconds); set through its account popout
            C("MyStatus",       "StatusChoices", "status.set",   "CanSetStatus", "Your status: caption + dropdown of Online / Idle / Do Not Disturb / Invisible, the current one shown (MyStatus); picking sets it in Discord (status.set:<code>, no end)"),

            // ---------- Text ----------
            // the Selected* objects themselves bind through PluginSettings: SelectedDm.Name, SelectedMessage.Text…
            T("Status",           "Status",           "Last action / state line"),
            T("TierHint",         "TierHint",         "What logging in would add (empty when fully available)"),
            T("VoiceChannel",     "Voice.ChannelText","Voice channel text when connected"),
            T("IncomingCall",     "IncomingCallName", "Who is calling (a DM call you are not in), empty otherwise; HasIncomingCall / IncomingCallId for triggers"),
            T("VoiceElsewhere",   "VoiceElsewhereText", "The room you are in on another device (\"<channel> / <server>\"), empty otherwise; InVoiceElsewhere / VoiceElsewhereMe for triggers"),
            T("UnreadDms",        "UnreadDms",        "Count of DMs with unread"),
            T("TotalMentions",    "TotalMentions",    "Home badge: total mentions"),
            T("NewMessages",      "NewMessageCount",  "New messages since the conversation was opened"),
            T("LastNotification", "LastNotification", "The newest notification (DiscordNotification: Who, Where, Summary, Parts, At, IsCall…) as one line; NotificationSeq changes with every event, HasNewNotification until NotificationsSeen"),
            T("LatestMessage",    "LatestMessage",    "Text of the newest message someone else sent into the open conversation (LatestMessage: Author, AvatarUrl, Text… for a toast)"),
            T("ComposerHint",     "ComposerHint",     "Why you can't send (localized Discord text) or empty"),
            T("ComposeCount",     "ComposeCountText", "Discord's character counter: the characters left before its limit (ComposeLimit, 2,000) once within 200 of it, negative past it (ComposeOverLimit: draw it red), empty before; ComposeRemaining for your own"),
            T("Typing",           "TypingText",       "Who is typing in the open conversation: \"Ann is typing…\", \"Several people are typing…\" (the plugin's words), empty otherwise (TypingUsers, SomeoneTyping)"),
            T("MyName",           "MyName",           "Display name of the account"),
            T("CustomStatus",     "MyCustomStatusLine", "Your custom status: its emoji and text (MyCustomStatus, MyCustomStatusEmoji, MyCustomStatusEmojiUrl on their own), empty when none"),
            T("OpenTitle",        "OpenTitle",        "Name of the open DM, channel, thread or forum"),
            T("OpenServerName",   "OpenServer.Name",  "Name of the open server, empty at Home"),
            T("HealthText",       "HealthMessage",    "Health problems or empty"),
            T("OnlineFriends",    "OnlineFriends",    "Number of online friends (after a friends list load)"),
            T("FriendsCaption",   "FriendsCaption",   "Discord's heading over the Friends list: the tab and how many rows (\"Online — 3\"); empty on Add Friend"),
            T("AddFriendResult",  "AddFriendResult",  "The last friend request: sent, or Discord's own refusal as it showed it (AddFriendFailed)"),
            T("HistoryStats",     "HistoryStats",     "Cached message / conversation counts"),
            T("DataSource",       "DataSource",       "web | desktop — which source the lists come from right now"),

            // ---------- Panels ----------
            // our state only (nothing reaches Discord): popouts show one at a time; a list inside one loads when it shows
            P("PinsPanel",     "pins",     "Pins popout (Pinned): checked = PinsShown").Icon(0xE718),
            P("ThreadsPanel",  "threads",  "Threads popout (Threads): checked = ThreadsShown (collapsed unless ThreadsHere)").Icon(0xE8F2),
            P("SearchPanel",   "search",   "Search popout (FindAnything, history search): checked = SearchShown").Icon(0xE721),
            P("EmojiPanel",    "emoji",    "Emoji popout (EmojiBrowser): checked = EmojiShown; React opens it, a reaction closes it").Icon(0xE76E),
            P("GifPanel",      "gifs",     "GIF popout (Gifs): checked = GifsShown; opens on Klipy's trending GIFs, a sent GIF closes it").Icon(0xF4A9),
            P("StickerPanel",  "stickers", "Sticker popout (Stickers): checked = StickersShown; a sent sticker closes it").Icon(0xE91B),
            P("SoundboardPanel", "soundboard", "Soundboard popout (Sounds): checked = SoundboardShown; Discord offers it in voice only").Icon(0xE8D6),
            P("ReactorsPanel", "reactors", "Who-reacted popout (Reactors): checked = ReactorsShown; a message's View Reactions opens it").Icon(0xE8E1),
            P("NotificationsPanel", "notifications", "Notifications popout (Notifications): checked = NotificationsShown; opening it marks them seen").Icon(0xEA8F),
            P("SettingsPanel", "settings", "Settings popout (windows, health, audio): checked = SettingsShown").Icon(0xE713),
            P("FriendsPage",   "friends",  "Discord's Friends page in place of the chat: checked = FriendsShown; opening a conversation closes it").Icon(0xE77B),
            P("NewDm",         "newdm",    "Discord's \"Select Friends\" popout (Home's Direct Messages + and the Friends page's New Group DM): checked = NewdmShown").Icon(0xE710),

            // ---------- Images ----------
            // round, 32 px, collapsed while the URL is empty
            I("MyAvatar",              "MyAvatar",                  "Avatar of the account"),
            I("IncomingCallAvatar",    "IncomingCallAvatar",        "Avatar of whoever is calling (their DM row's)"),
            I("OpenServerIcon",        "OpenServer.IconUrl",        "Icon of the open server"),
            I("OpenAvatar",            "OpenDm.AvatarUrl",          "Avatar of the open DM"),

            // ---------- Composites ----------
            new Element("Panel",   Kind.Composite, null, null, "The live Discord web view (login / screen share); park it Collapsed normally"),
            new Element("Sidebar", Kind.Composite, null, null, "The complete built-in view, laid out like Discord (the composites below) — quick full placement"),
            // Discord's pieces, each built from the elements above only: place one whole, or its elements one by one
            K("ServerColumn",   "Home (TotalMentions badge, a pill while a DM is unread) + ServerRail, as Discord's left rail"),
            K("ChannelColumn",  "Home: DM search, Friends, Dms; on a server: its name and Channels (switches on OpenGuildId); WebBlockedBanner, CallBanner, ElsewhereBanner, VoicePanel and UserPanel below"),
            K("CallBanner",     "Who calls, voice or video (HasIncomingVideoCall), Answer / Dismiss; collapsed unless HasIncomingCall"),
            K("VoicePanel",     "Connected voice: channel, Camera, Share, SoundboardPanel, Leave, VoiceUsers; collapsed unless InVoice"),
            K("ElsewhereBanner", "In voice on another device: VoiceElsewhere (the room), your mute / deafen marks there, JoinHere; collapsed unless InVoiceElsewhere"),
            K("WebBlockedBanner", "A Discord popup lies over the web session's page and takes its presses: says so, DiscordWindow opens the page to close it; collapsed unless WebBlocked"),
            K("SharePopout",    "Discord's Screen Share dialog: ShareWindowsTab / ShareScreensTab, ShareAudio (while ShareAudioApplies), FindShare (windows), ShareSources as a grid of live tiles; visible while ShareShown"),
            K("CallView",       "Discord's call view: VideoFeeds as a grid, or FocusedVideo large with VideoStrip under it; without video CallUsers (large avatars), with video CallAvatars under the videos; a call waiting in the open DM = the caller with Answer / AnswerVideo / Dismiss; the call bar (Camera, Share, Mute, Deafen, Leave, CallExpand) while CallHere; visible while CallShown"),
            K("UserPanel",      "MyAvatar with your status dot (MyStatus), MyName, CustomStatus (else DataSource), Mute, Deafen, SettingsPanel"),
            K("ChatTitle",      "What is open, as Discord's header names it: the DM's avatar with presence (a group's icon), or the channel kind's icon; a thread's parent (press = open it) › the thread; OpenTitle"),
            K("ChatHeader",     "Back, ChatTitle, new-message count, Call, PinsPanel, MemberList, SearchPanel, NotificationsPanel with its unseen count"),
            K("Chat",           "ChatHeader, the open thread's forum card (OpenPostCard), Messages and Composer (FindPost and Posts while a forum is open); CallView above the messages while CallShown, else a call's picture-in-picture video (PipVideo) small in the chat's corner; the pins / search / notifications / reactors / emoji / GIF / sticker popouts over it"),
            K("Composer",       "ComposeSuggestions while there are any, JumpToPresent while ViewingOlder, ComposeBanner + ReplyPing + ComposeCancel while Composing, FormatBar while HasComposeSelection, ComposeAttachments while there are any, Attach (left), ComposeBox, GifPanel + StickerPanel + EmojiPanel (right), Typing and ComposeCount under the box"),
            K("FormatBar",      "Discord's formatting toolbar: FormatBold, FormatItalic, FormatStrike | FormatQuote, FormatCode, FormatSpoiler (FormatUnderline: Ctrl+U); the built-in Composer shows it while HasComposeSelection"),
            K("MembersColumn",  "FindMember + Members; collapsed unless MemberListShown"),
            K("FriendsView",    "Discord's Friends page: FriendsOnline / All / Pending / Blocked / AddFriend tabs and NewDm in the header, then FindFriend, FriendsCaption, Friends — or the Add Friend form (AddFriendBox, AddFriendSend, AddFriendResult)"),
            K("NewDmPopout",    "Select Friends: NewDmSearch, NewDmFriends with a tick each, NewDmCreate; visible while NewdmShown"),
            K("ForwardPopout",  "Discord's Forward To: ForwardSearchBox, ForwardDestinations with a tick each, ForwardMessage's preview, ForwardTextBox, ForwardSend; visible while ForwardShown"),
            K("PinsPopout",     "Pinned in a popout panel; visible while PinsShown (place it where it should float)"),
            K("ThreadsPopout",  "Threads in a popout panel; visible while ThreadsShown"),
            K("SearchPopout",   "FindAnything, history search and conversations, HistoryMessages of the selected one; visible while SearchShown"),
            K("EmojiPopout",    "EmojiSearchBox, EmojiCategories, EmojiBrowser; visible while EmojiShown"),
            K("GifPopout",      "GifSearchTab + GifFavoritesTab, GifSearchBox, Gifs (dimmed while GifsLoading), GifsNote over an empty Gifs; visible while GifsShown"),
            K("StickerPopout",  "StickerSearchBox, Stickers; visible while StickersShown"),
            K("SoundboardPopout", "SoundSearchBox, SoundboardVolume, Sounds; visible while SoundboardShown"),
            K("NotificationsPopout", "Notifications in a popout panel with Clear; visible while NotificationsShown"),
            K("ReactorsPopout", "ReactorsHeading with the tab listed (ReactorsOpenTab), ReactorsTabs over Reactors; visible while ReactorsShown"),
            K("SettingsPopout", "Windows, Refresh, Health, MyStatus, status lines, audio devices and levels; visible while SettingsShown"),
        };

        public static IEnumerable<string> Names => All.Select(e => e.Name);
        public static Element Find(string name) => All.FirstOrDefault(e => e.Name == name);
        /// <summary>How a Button / Toggle with a glyph is drawn: its text (the catalog name), Icon (glyph only, &lt;Name&gt;Icon), Row (glyph + text as a flat menu row, &lt;Name&gt;Row).</summary>
        public enum Face { Text, Icon, Row }
        private static readonly string[] FaceSuffixes = { "Icon", "Row" };
        public static IEnumerable<string> FaceNames => All.Where(e => e.Glyph != 0 && (e.Kind == Kind.Button || e.Kind == Kind.Toggle)).SelectMany(e => FaceSuffixes.Select(s => e.Name + s));
        /// <summary>An element name as a theme writes it: a catalog name, or &lt;Name&gt;Icon / &lt;Name&gt;Row for its other faces.</summary>
        public static Element Resolve(string name, out Face face)
        {
            face = Face.Text; var e = Find(name); if (e != null) return e;
            foreach (var s in FaceSuffixes)
            {
                if (!name.EndsWith(s)) continue;
                e = Find(name.Substring(0, name.Length - s.Length));
                if (e != null && e.Glyph != 0) { face = s == "Icon" ? Face.Icon : Face.Row; return e; }
            }
            return null;
        }
    }
}

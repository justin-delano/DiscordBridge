using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using Newtonsoft.Json;

namespace DiscordBridge
{
    /// <summary>A link in a message's text. A discord.com/channels link renders as Discord's channel-mention chip, which carries no href on either
    /// tier: `Url` null, `Mention` = its position among the message's chips (pressing it there opens it).</summary>
    public sealed class LinkInfo
    {
        [JsonProperty("text")] public string Text { get; set; }
        [JsonProperty("url")] public string Url { get; set; }
        [JsonProperty("mention")] public int? Mention { get; set; }
        public override string ToString() => Mention != null ? $"[{Text}](mention {Mention})" : Text == Url ? Url : $"[{Text}]({Url})";
    }

    /// <summary>
    /// A bot's link button under its message (component type 2, style 5): cache `components` give label + url; a live web row gives the label only
    /// (`button[role=link]` holding a `launchIcon_` svg: no href), the url arrives with Discord's next fetch of the channel. Other buttons and
    /// select menus are not read: pressing them runs the bot's interaction.
    /// </summary>
    // TODO: interaction buttons (styles 1-4) and select menus: shown greyed, or pressed in Discord (`msg.button:<mid>|<n>`) once a hook is verified.
    public sealed class ButtonInfo : Notifying
    {
        [JsonProperty("label")] public string Label { get; set; }
        /// <summary>A Unicode emoji before the label (a custom one's image: `EmojiUrl`).</summary>
        [JsonProperty("emoji", NullValueHandling = NullValueHandling.Ignore)] public string Emoji { get; set; }
        [JsonProperty("emojiUrl", NullValueHandling = NullValueHandling.Ignore)] public string EmojiUrl { get; set; }
        [JsonProperty("url", NullValueHandling = NullValueHandling.Ignore)] public string Url { get => _url; set { if (Set(ref _url, value)) Raise(nameof(Do)); } }
        private string _url;
        /// <summary>The emoji and the label, as Discord shows them (RichText's Tag).</summary>
        [JsonIgnore] public string Text => string.IsNullOrEmpty(Emoji) ? Label : Emoji + " " + Label;
        /// <summary>`Do[open]` = the url in the browser (`link.open`); null while the url is unknown.</summary>
        [JsonIgnore] public ItemVerbs Do => new ItemVerbs(this);
        public override string ToString() => $"[{Text}]({Url})";
    }

    /// <summary>Discord's formatting kinds; a part may carry several (bold inside a quote inside a list item).</summary>
    [Flags]
    public enum TextStyle
    {
        None = 0, Bold = 1, Italic = 2, Underline = 4, Strike = 8, Code = 16, CodeBlock = 32, Quote = 64, Heading = 128, Subtext = 256, ListItem = 512,
        Spoiler = 1024, Timestamp = 2048,
        /// <summary>A Markdown marker in raw text (`**`, `> `, `- `…): dimmed in ComposeBox, not drawn in a message (Discord shows none).</summary>
        Marker = 4096,
    }

    /// <summary>
    /// One formatted stretch of a message's `Text` (UTF-16 offsets): from a reader (web: the content's tags and classes; desktop: its UIA structure) or
    /// from raw Markdown (`Markdown.Parse`: ComposeBox, a message as Discord's HTTP cache holds it). `Markdown.Stylize` puts them on `Parts`.
    /// Kinds: b, i, u, s, code, pre (N/A, `Lang`), quote, h (`N` = level), sub, li (`N` = number, 0 = bullet; `Depth`), spoiler, time (`Epoch`,
    /// `Format`), mark (a raw marker).
    /// </summary>
    public sealed class FormatSpan
    {
        [JsonProperty("at")] public int At { get; set; }
        [JsonProperty("len")] public int Length { get; set; }
        [JsonProperty("kind")] public string Kind { get; set; }
        [JsonProperty("n", DefaultValueHandling = DefaultValueHandling.Ignore)] public int N { get; set; }
        [JsonProperty("depth", DefaultValueHandling = DefaultValueHandling.Ignore)] public int Depth { get; set; }
        [JsonProperty("lang", NullValueHandling = NullValueHandling.Ignore)] public string Lang { get; set; }
        [JsonProperty("epoch", NullValueHandling = NullValueHandling.Ignore)] public long? Epoch { get; set; }
        [JsonProperty("fmt", NullValueHandling = NullValueHandling.Ignore)] public string Format { get; set; }
        [JsonIgnore] public int End => At + Length;
        public override string ToString() => Kind + (N != 0 ? N.ToString() : "") + (Depth > 1 ? "/" + Depth : "") + (Lang != null ? ":" + Lang : "") + (Epoch != null ? "@" + Epoch : "") + " " + At + "+" + Length;
    }

    /// <summary>A mention chip in a message's text, both tiers: a role's (`roleMention_`; @everyone and @here too) with the role's color ("#rrggbb", web
    /// inline color; empty when Discord draws the default chip), or a user's (`mention` without `roleMention_`, `User`). No role or user id: neither
    /// tier's chip carries one.</summary>
    public sealed class RoleMentionInfo
    {
        [JsonProperty("text")] public string Text { get; set; }
        [JsonProperty("color")] public string Color { get; set; }
        [JsonProperty("user", DefaultValueHandling = DefaultValueHandling.Ignore)] public bool User { get; set; }
        public override string ToString() => (User ? "user " : "") + Text + (string.IsNullOrEmpty(Color) ? "" : " " + Color);
    }

    public sealed class ReactionInfo : Notifying
    {
        [JsonProperty("emoji")] public string Emoji { get; set; }
        [JsonProperty("count")] public int Count { get; set; }
        [JsonProperty("me")] public bool Me { get; set; }
        /// <summary>The emoji as an image (Twemoji / custom emoji, `Emoji.ImageOf`); the web session reads a custom one's URL from the page.</summary>
        [JsonProperty("url")] public string ImageUrl { get => _imageUrl; set => Set(ref _imageUrl, value); }
        private string _imageUrl;
        /// <summary>Set by the view-model on every live row (readers and stored rows leave it empty: no command then). Raised: a pill drawn before
        /// its row got the id takes its commands then.</summary>
        [JsonIgnore] public string MessageId { get => _messageId; set { if (Set(ref _messageId, value)) { Raise(nameof(ToggleCommand)); Raise(nameof(ReactorsCommand)); Raise(nameof(Do)); } } }
        private string _messageId;
        public string ToggleCommand => string.IsNullOrEmpty(MessageId) ? null : MessageInfo.ReactWith(MessageId, Emoji);
        /// <summary>Who reacted with this emoji (first page; `reactors.more` continues).</summary>
        public string ReactorsCommand => string.IsNullOrEmpty(MessageId) ? null : MessageInfo.ReactorsOf(MessageId, Identity);
        [JsonIgnore] public ItemVerbs Do => new ItemVerbs(this);
        /// <summary>Set by the view-model when ImageUrl was looked up by the emoji's name (not the pill's own image): no identity from it.</summary>
        [JsonIgnore] public bool ImageByName { get; set; }
        /// <summary>The emoji's identity (Emoji.Identity): a custom one by its pill's own image id, a standard one its characters.</summary>
        [JsonIgnore] public string Identity => DiscordBridge.Emoji.Identity(Emoji, ImageByName ? null : ImageUrl);
        public override string ToString() => $"{Emoji}{Count}{(Me ? "*" : "")}";
    }

    /// <summary>Who reacted with what: one row per person and emoji, from Discord's "View Reactions" modal (`msg.reactors`).</summary>
    public sealed class ReactorInfo
    {
        [JsonProperty("emoji")] public string Emoji { get; set; }
        /// <summary>The emoji as an image: a custom emoji's URL from the page (web), else Twemoji (`Emoji.ImageOf`, set by the view-model).</summary>
        [JsonProperty("emojiUrl")] public string EmojiUrl { get; set; }
        /// <summary>How many reacted with this emoji (the tab's count): fewer rows = more to page.</summary>
        [JsonProperty("emojiCount")] public int EmojiCount { get; set; }
        [JsonProperty("name")] public string Name { get; set; }
        [JsonProperty("username")] public string Username { get; set; }
        [JsonProperty("avatar")] public string AvatarUrl { get; set; }
        public string DmCommand => "dm.start:" + Username;
        public string CallCommand => "user.call:" + Username;
        /// <summary>This item's commands by verb (`ItemVerbs`): CommandParameter="{Binding Do[call]}".</summary>
        [JsonIgnore] public ItemVerbs Do => new ItemVerbs(this);
        /// <summary>What can be done with this item (`ItemAction`), already filtered for it; a theme shows it as a menu, a strip, row buttons…</summary>
        [JsonIgnore] public List<ItemAction> Actions => ItemAction.Of(this);
        public override string ToString() => $"{Emoji} {Name} ({Username})";
    }

    /// <summary>
    /// The thread box under a message (`#message-accessories-<mid>` > `container_` role=button, both tiers): a thread started from that message, or
    /// the "started a thread" system row's. A thread started from a message has that message's id; a system row's thread id comes from the HTTP
    /// cache (`message_reference.channel_id`) or from the path once opened. `Label` = Discord's count line as shown ("16 Messages ›", never parsed).
    /// </summary>
    public sealed class ThreadInfo : Notifying
    {
        [JsonProperty("id")] public string Id { get => _id; set => Set(ref _id, value); }
        private string _id;
        [JsonProperty("name")] public string Name { get => _name; set => Set(ref _name, value); }
        private string _name;
        [JsonProperty("label")] public string Label { get => _label; set => Set(ref _label, value); }
        private string _label;
        /// <summary>The last message's line under the name (web only; Discord Desktop's UIA tree leaves it out).</summary>
        [JsonProperty("preview")] public string Preview { get => _preview; set => Set(ref _preview, value); }
        private string _preview;
        /// <summary>The message the box sits under: `thread.open` presses it there.</summary>
        [JsonIgnore] public string MessageId { get; set; }
        public string OpenCommand => MessageId == null ? null : "thread.open:" + MessageId;
        public override string ToString() => Name + (string.IsNullOrEmpty(Label) ? "" : " · " + Label);
    }

    /// <summary>
    /// What a system row reports (`MessageInfo.IsSystem`). Kind, people, target and the call's times come from Discord's message JSON in its HTTP cache
    /// (`type` 3 call, 6 pin, 18 thread created, 46 poll result), never from the row's sentence (localized). Live rows carry no user id, message link or call time on
    /// either tier (the name and target anchors have no href); a poll result's winner is the one live structural fact (`victorAnswerText_`).
    /// </summary>
    public enum SystemKind { None, Other, Call, MissedCall, Pin, PollResult, Thread }

    public sealed class SystemInfo : Notifying
    {
        [JsonProperty("kind"), JsonConverter(typeof(Newtonsoft.Json.Converters.StringEnumConverter))] public SystemKind Kind { get; set; } = SystemKind.Other;
        /// <summary>The actor first (caller, pinner, poll author), then a call's other participants; names and avatars from Discord's HTTP cache.</summary>
        [JsonProperty("people")] public List<PersonInfo> People { get; set; } = new List<PersonInfo>();
        /// <summary>A call's participants by user id (the caller among them once joined): who took part, so who missed it.</summary>
        [JsonProperty("participants")] public List<string> Participants { get; set; } = new List<string>();
        /// <summary>The pinned message (pin) or the poll (poll result); null when unknown.</summary>
        [JsonProperty("target")] public string TargetId { get; set; }
        /// <summary>A call's length in seconds (`ended_timestamp` − the row's own time); null while it goes on or unknown.</summary>
        [JsonProperty("seconds")] public double? Seconds { get; set; }
        /// <summary>Discord's cached copy had no `ended_timestamp`: the call went on when that page was fetched (it never refetches by itself, so this
        /// stays true after the call ended). What to show: <see cref="OngoingNow"/>.</summary>
        [JsonProperty("ongoing")] public bool Ongoing { get; set; }
        /// <summary>The call goes on now: the conversation's newest call row while Discord shows that call live (you are in it, or its panel offers
        /// Join). Set by the view-model; false anywhere else (history, pins).</summary>
        private bool _ongoingNow; [JsonIgnore] public bool OngoingNow { get => _ongoingNow; set => Set(ref _ongoingNow, value); }
        [JsonProperty("question")] public string Question { get; set; }
        /// <summary>The winning answer's text; null when there was no winner (no votes, or a tie).</summary>
        [JsonProperty("winner")] public string Winner { get; set; }
        /// <summary>The winning answer's emoji: a character, or a custom emoji's image.</summary>
        [JsonProperty("winnerEmoji")] public string WinnerEmoji { get; set; }
        [JsonProperty("winnerEmojiUrl")] public string WinnerEmojiUrl { get; set; }
        [JsonProperty("winnerVotes")] public int? WinnerVotes { get; set; }
        [JsonProperty("totalVotes")] public int? TotalVotes { get; set; }
        [JsonIgnore] public bool IsCall => Kind == SystemKind.Call || Kind == SystemKind.MissedCall;
        [JsonIgnore] public bool HasWinner => Winner != null;
        /// <summary>The winner with its emoji as Discord draws it (a custom one as `&lt;:name:id&gt;` markup, which RichText draws); null without a winner.</summary>
        [JsonIgnore] public string WinnerText
        {
            get
            {
                if (Winner == null) return null; var id = WinnerEmojiUrl == null ? null : Emoji.CustomId(WinnerEmojiUrl, out var animated) is string i ? (animated ? "a" : "") + ":" + (WinnerEmoji ?? "_") + ":" + i : null;
                var e = id != null ? "<" + id + ">" : WinnerEmoji;
                return string.IsNullOrEmpty(e) ? Winner : (e + " " + Winner).Trim();
            }
        }
        [JsonIgnore] public int? WinnerPercent => WinnerVotes == null || TotalVotes == null || TotalVotes == 0 ? (int?)null : (int)Math.Round(100.0 * WinnerVotes.Value / TotalVotes.Value);
        [JsonIgnore] public string WinnerPercentText => WinnerPercent == null ? null : WinnerPercent + "%";
        [JsonIgnore] public string VotesText => TotalVotes == null ? null : (WinnerVotes != null ? WinnerVotes + "/" : "") + TotalVotes;
        /// <summary>The call's length as "m:ss" / "h:mm:ss"; null while unknown.</summary>
        [JsonIgnore] public string DurationText
        {
            get
            {
                if (Seconds == null) return null; var t = TimeSpan.FromSeconds(Math.Round(Seconds.Value));
                return t.TotalHours >= 1 ? ((int)t.TotalHours) + t.ToString(@"\:mm\:ss", CultureInfo.InvariantCulture) : ((int)t.TotalMinutes) + t.ToString(@"\:ss", CultureInfo.InvariantCulture);
            }
        }
        /// <summary>To the pinned message / the poll (Discord's "a message" link, "View Poll"); null while the target is unknown.</summary>
        public string JumpCommand => string.IsNullOrEmpty(TargetId) ? null : "msgs.jump:" + TargetId;
        [JsonIgnore] public ItemVerbs Do => new ItemVerbs(this);
        /// <summary>What a pager compares: a row completed later (the cache learned it) swaps in.</summary>
        [JsonIgnore] public string Key => Kind + "|" + TargetId + "|" + Seconds + "|" + Ongoing + "|" + Winner + "|" + TotalVotes + "|" + string.Join(",", People.Select(p => p.Id + p.Name + p.AvatarUrl));
        public SystemInfo Copy() => JsonConvert.DeserializeObject<SystemInfo>(JsonConvert.SerializeObject(this));
        /// <summary>`into`'s blanks from `from` (a kind other than Other wins); returns `into`, or `from` when `into` is null.</summary>
        public static SystemInfo Fill(SystemInfo into, SystemInfo from)
        {
            if (from == null) return into; if (into == null) return from;
            if (into.Kind == SystemKind.Other) into.Kind = from.Kind;
            if (into.People.Count == 0) into.People = from.People;
            if (into.Participants.Count == 0) into.Participants = from.Participants;
            into.TargetId = into.TargetId ?? from.TargetId; into.Seconds = into.Seconds ?? from.Seconds; into.Ongoing |= from.Ongoing && into.Seconds == null;
            into.Question = into.Question ?? from.Question; into.Winner = into.Winner ?? from.Winner; into.WinnerEmoji = into.WinnerEmoji ?? from.WinnerEmoji;
            into.WinnerEmojiUrl = into.WinnerEmojiUrl ?? from.WinnerEmojiUrl; into.WinnerVotes = into.WinnerVotes ?? from.WinnerVotes; into.TotalVotes = into.TotalVotes ?? from.TotalVotes;
            return into;
        }
        public override string ToString() => Kind + (TargetId != null ? " →" + TargetId : "") + (People.Count > 0 ? " [" + string.Join(", ", People.Select(p => p.Username ?? p.Id)) + "]" : "")
            + (DurationText != null ? " " + DurationText : Ongoing ? " ongoing" : "") + (Kind == SystemKind.PollResult ? " " + (Winner ?? "-") + " " + VotesText : "");
    }

    /// <summary>A person a system row names (by user id; username and name from Discord's HTTP cache).</summary>
    public sealed class PersonInfo
    {
        [JsonProperty("id")] public string Id { get; set; }
        [JsonProperty("username")] public string Username { get; set; }
        [JsonProperty("name")] public string Name { get; set; }
        [JsonProperty("avatar")] public string AvatarUrl { get; set; }
        /// <summary>A DM with this person, by username (null while unknown).</summary>
        public string OpenCommand => string.IsNullOrEmpty(Username) ? null : "dm.start:" + Username;
        [JsonIgnore] public ItemVerbs Do => new ItemVerbs(this);
        public override string ToString() => Name ?? Username ?? Id;
    }

    /// <summary>
    /// A shown row is filled in place (the cache's rules, the web fill, `Own`, `Group`, `Emojify`): those properties raise PropertyChanged, so
    /// the row redraws without a rebuild. What only a reader sets arrives as a new instance (`MessagePager.Merge` swaps changed rows).
    /// </summary>
    public sealed class MessageInfo : Notifying
    {
        [JsonProperty("id")] public string Id { get; set; }
        /// <summary>From the row id `chat-messages-&lt;channel&gt;-&lt;id&gt;` (both tiers): which conversation the row belongs to.</summary>
        [JsonProperty("channel")] public string ChannelId { get; set; }
        [JsonProperty("author")] public string Author { get; set; }
        /// <summary>The server-tag copy text Discord puts after a name ("Ann\u00a0[FICS],\u00a0" + chiplet) cut off: structural, no words.</summary>
        public static string CleanAuthor(string name) => string.IsNullOrEmpty(name) ? name : System.Text.RegularExpressions.Regex.Replace(name, "\u00a0\\[.*$", "").Trim();
        [JsonProperty("authorId")] public string AuthorId { get => _authorId; set { if (Set(ref _authorId, value)) Raise(nameof(Actions)); } }
        [JsonProperty("avatar")] public string AvatarUrl { get => _avatarUrl; set => Set(ref _avatarUrl, value); }
        /// <summary>Yours: the author id is the logged-in account's (set by the view-model, both tiers); false while the author is unresolved.</summary>
        [JsonProperty("mine")] public bool Mine { get => _mine; set { if (Set(ref _mine, value)) Raise(nameof(Actions)); } }
        private string _authorId, _avatarUrl, _replyId, _replyAvatarUrl, _timeText;
        private bool _mine, _showHeader = true;
        /// <summary>Text with custom emoji rendered as their :name: and line breaks preserved.</summary>
        [JsonProperty("text")] public string Text { get; set; }
        /// <summary>`Text` as runs and emoji images (`Emoji.Split`), set by the view-model on every shown row; the default template draws these.</summary>
        [JsonIgnore] public List<TextPart> Parts { get => _parts; set => Set(ref _parts, value); }
        private List<TextPart> _parts;
        /// <summary>Discord's formatting over `Text` (bold, code, quotes, lists, spoilers, timestamps…; `FormatSpan`), from the reader; `Parts` carry it.
        /// Null = none known (plain text, or a tier that could not read it).</summary>
        [JsonProperty("formats")] public List<FormatSpan> Formats { get; set; }
        /// <summary>Discord Desktop's UIA read left part of the content undecided (a container neither its class nor its role names): the row's IA2
        /// read decides the formatting (`RowText`). Never stored.</summary>
        [JsonIgnore] internal bool FormatsUnsure { get; set; }
        [JsonProperty("time")] public string Time { get; set; }
        [JsonProperty("edited")] public bool Edited { get; set; }
        [JsonProperty("system")] public bool IsSystem { get; set; }
        /// <summary>A system row's kind, people, target, call length, poll result (`SystemInfo`); null on every other row.</summary>
        [JsonProperty("systemInfo")] public SystemInfo SystemInfo { get => _systemInfo; set { if (Set(ref _systemInfo, value)) Raise(nameof(SystemKind)); } }
        private SystemInfo _systemInfo;
        /// <summary>`SystemInfo.Kind`, `None` on an ordinary message: what a template's triggers switch on.</summary>
        [JsonIgnore] public SystemKind SystemKind => !IsSystem ? SystemKind.None : SystemInfo?.Kind ?? SystemKind.Other;
        /// <summary>Discord drew a header (author + time) on this row: a run of one author starts here (both readers; the cache maps whole runs).</summary>
        [JsonProperty("header")] public bool Header { get; set; }
        /// <summary>Discord's "OP" tag in this row's header: the author started the forum post (header rows only, as Discord draws it).</summary>
        [JsonProperty("op")] public bool IsOp { get; set; }
        /// <summary>The text's links in reading order (both tiers): what the link shows (a masked link's own text) and its href; `Parts` mark them.</summary>
        [JsonProperty("links")] public List<LinkInfo> Links { get; set; } = new List<LinkInfo>();
        [JsonProperty("attachments")] public List<AttachmentInfo> Attachments { get => _attachments; set => Set(ref _attachments, value); }
        [JsonProperty("embeds")] public List<EmbedInfo> Embeds { get => _embeds; set => Set(ref _embeds, value); }
        private List<AttachmentInfo> _attachments = new List<AttachmentInfo>();
        private List<EmbedInfo> _embeds = new List<EmbedInfo>();
        [JsonProperty("stickers")] public List<StickerInfo> Stickers { get => _stickers; set => Set(ref _stickers, value); }
        private List<StickerInfo> _stickers = new List<StickerInfo>();
        /// <summary>A bot's link buttons (`ButtonInfo`), in Discord's order.</summary>
        [JsonProperty("buttons")] public List<ButtonInfo> Buttons { get => _buttons; set => Set(ref _buttons, value); }
        private List<ButtonInfo> _buttons = new List<ButtonInfo>();
        [JsonProperty("reactions")] public List<ReactionInfo> Reactions { get; set; } = new List<ReactionInfo>();
        [JsonProperty("poll")] public PollInfo Poll { get => _poll; set => Set(ref _poll, value); }
        private PollInfo _poll;
        /// <summary>The thread started from this row (its box under the message), null when none.</summary>
        [JsonProperty("thread")] public ThreadInfo Thread { get => _thread; set { if (value != null) value.MessageId = Id; Set(ref _thread, value); } }
        private ThreadInfo _thread;
        /// <summary>Custom emoji the message's own text draws: name (no colons) → image (the row's `img src`, both tiers); `Parts` take these first.</summary>
        [JsonProperty("emojis")] public Dictionary<string, string> EmojiUrls { get => _emojiUrls; set => Set(ref _emojiUrls, value); }
        private Dictionary<string, string> _emojiUrls;
        [JsonProperty("replyTo")] public string ReplyTo { get; set; }
        /// <summary>`ReplyTo` as runs and emoji images (set by the view-model with `Parts`: a `:name:` resolves through the quoted row's own emoji
        /// while it is shown); before that its standard emoji only.</summary>
        [JsonIgnore] public List<TextPart> ReplyParts { get => _replyParts ?? (string.IsNullOrEmpty(ReplyTo) ? null : Emoji.SplitMarkup(ReplyTo)); set => Set(ref _replyParts, value); }
        private List<TextPart> _replyParts;
        /// <summary>The replied-to message's id (the reply preview's own `message-content-&lt;id&gt;`, both tiers); null when not a reply or the original is gone.</summary>
        [JsonProperty("replyId")] public string ReplyId { get => _replyId; set { if (Set(ref _replyId, value)) Raise(nameof(JumpCommand)); } }
        /// <summary>The replied-to author's avatar as the reply preview draws it (its `img src`, both tiers; desktop through IA2).</summary>
        [JsonProperty("replyAvatar")] public string ReplyAvatarUrl { get => _replyAvatarUrl; set => Set(ref _replyAvatarUrl, value); }
        /// <summary>A forwarded message (both tiers: a message content inside the row's own `message-accessories-&lt;id&gt;` = Discord's forward
        /// snapshot); `Text`, `Links` and `EmojiUrls` are the forwarded message's (a forward carries no text of its own).</summary>
        [JsonProperty("forwarded")] public bool IsForwarded { get; set; }
        /// <summary>Discord's own inline editor is open on this row (both tiers): its content is not rendered meanwhile, so the read says nothing about
        /// it — the shown row stays (`MessagePager.Merge`), nothing is stored.</summary>
        [JsonProperty("inDiscordEdit")] public bool InDiscordEdit { get; set; }
        /// <summary>Discord drew this row with `mentioned_` (both tiers, the row's message element): it pings you (@you, @everyone, a role of yours, a reply that pings).</summary>
        [JsonProperty("mentionsMe")] public bool MentionsMe { get; set; }
        /// <summary>Sent from the plugin, not shown by Discord yet (Discord's own "sending" look): drawn after the read rows until Discord's row
        /// arrives (`MessagePager.SettlePending`). `SendFailed` = Discord refused it; it stays until its retry (the same words sent again), a row
        /// with its words, or another conversation. Never stored.</summary>
        [JsonIgnore] public bool Pending { get => _pending; set => Set(ref _pending, value); }
        [JsonIgnore] public bool SendFailed { get => _sendFailed; set => Set(ref _sendFailed, value); }
        private bool _pending, _sendFailed, _beingEdited;
        /// <summary>This row is being edited in the plugin (compose.edit): its template shows EditBox in place of the text, as Discord's inline editor. Never stored.</summary>
        [JsonIgnore] public bool BeingEdited { get => _beingEdited; set => Set(ref _beingEdited, value); }
        /// <summary>The newest read row when it was sent (Discord's row comes after it) and when Discord took it.</summary>
        [JsonIgnore] internal string PendingAfter { get; set; }
        [JsonIgnore] internal System.DateTime? PendingSent { get; set; }
        /// <summary>Discord's "new" divider (`#---new-messages-bar`, both tiers) sits right before this row: the first unread message. Never stored
        /// (the divider moves once Discord marks the conversation read).</summary>
        [JsonProperty("firstUnread")] public bool IsFirstUnread { get; set; }
        public bool ShouldSerializeIsFirstUnread() => false;
        /// <summary>The author's role color as "#rrggbb" (web: the name's inline color; Discord Desktop shows no style → the mirrored web session); empty when none.</summary>
        [JsonProperty("color")] public string AuthorColor { get => _authorColor; set => Set(ref _authorColor, value); }
        /// <summary>Discord's APP tag in the header (`botTag_` without `botTagOP_`, both tiers): a bot or webhook. Header rows only, as Discord draws it.</summary>
        [JsonProperty("bot")] public bool IsBot { get; set; }
        /// <summary>The role icon after the author's name (`roleIcon_`: web `img src`, desktop through IA2), `cdn.discordapp.com/role-icons/&lt;roleId&gt;/…`.</summary>
        [JsonProperty("roleIcon")] public string RoleIconUrl { get => _roleIconUrl; set { if (Set(ref _roleIconUrl, value)) Raise(nameof(RoleId)); } }
        /// <summary>The role id from `RoleIconUrl` (`role-icons/&lt;id&gt;/`); null without an icon.</summary>
        [JsonIgnore] public string RoleId { get { var m = string.IsNullOrEmpty(RoleIconUrl) ? null : System.Text.RegularExpressions.Regex.Match(RoleIconUrl, @"/role-icons/(\d+)/"); return m != null && m.Success ? m.Groups[1].Value : null; } }
        /// <summary>Discord Desktop drew a role icon (UIA Image `roleIcon_`, no address): IA2 or the web session fills `RoleIconUrl`.</summary>
        [JsonIgnore] internal bool RoleIconShown { get; set; }
        /// <summary>Embeds the live row renders (`embedFull_` cards, `inlineMediaEmbed_` bare media, outermost, never the reply preview's; both tiers);
        /// null for stored rows (never stored). Desktop: a stored copy or a kept IA2 read holding fewer is read again (`RowMedia.From`,
        /// `DesktopDiscord.Media`). 0 = the row renders none: no other read's embeds fill it (`FitsEmbeds`; an embed removed in Discord).</summary>
        [JsonProperty("embedsShown")] internal int? EmbedsShown { get; set; }
        public bool ShouldSerializeEmbedsShown() => false;
        /// <summary>Attachment slots the live row renders (`mosaicItem_` in its accessories: images, videos, file cards; both tiers); null for stored
        /// rows (never stored). Another read's longer list never fills it (`FitsAttachments`: an attachment removed in Discord).</summary>
        [JsonProperty("slots")] internal int? AttachmentsShown { get; set; }
        public bool ShouldSerializeAttachmentsShown() => false;
        /// <summary>Another read's attachment list may fill this row: no more items than the live row renders slots.</summary>
        internal bool FitsAttachments(int count) => AttachmentsShown == null || count <= AttachmentsShown;
        /// <summary>The live row renders more slots than this read lists (an image still loading when it was read): another read listing them all is taken whole.</summary>
        internal bool ShortOfAttachments => AttachmentsShown is int n && Attachments.Count < n;
        /// <summary>Another read's embeds may fill this row: it was not read live rendering none.</summary>
        internal bool FitsEmbeds(int count) => count == 0 || EmbedsShown != 0;
        /// <summary>Discord Desktop drew the name in a role color (`usernameColorOnName_`): `DesktopDiscord.AuthorColors` reads it into `AuthorColor`.</summary>
        [JsonIgnore] internal bool AuthorColorShown { get; set; }
        /// <summary>The role mention chips in the text, in reading order (both tiers); `Parts` mark them (`TextPart.IsRoleMention`).</summary>
        [JsonProperty("roles")] public List<RoleMentionInfo> RoleMentions { get; set; } = new List<RoleMentionInfo>();
        /// <summary>The first row of a local day (the view-model, over the shown list): Discord's date divider goes before it.</summary>
        [JsonIgnore] public bool IsFirstOfDay { get => _firstOfDay; set => Set(ref _firstOfDay, value); }
        /// <summary>The divider's date, `LOCDiscordBridge_DayDividerFormat` over the local date; set with IsFirstOfDay.</summary>
        [JsonIgnore] public string DayText { get => _dayText; set => Set(ref _dayText, value); }
        private string _authorColor, _roleIconUrl, _dayText;
        private bool _firstOfDay;
        /// <summary>Discord-style grouping, set by the view-model over the shown list: avatar, author and time only on the first row of a run.</summary>
        [JsonIgnore] public bool ShowHeader { get => _showHeader; set => Set(ref _showHeader, value); }
        /// <summary>Send time from the snowflake, current culture: time only today, date and time before.</summary>
        [JsonIgnore] public string TimeText { get => _timeText; set => Set(ref _timeText, value); }
        /// <summary>
        /// A row of HistoryMessages (set by the view-model): as the local cache kept it, maybe of a conversation Discord does not show, so every
        /// command by message id is null (its reactions, poll and channel chips carry no message id either); Copy and web links stay.
        /// </summary>
        [JsonIgnore] public bool Stored { get; set; }
        private string Cmd(string verb) => Stored ? null : verb + Id;
        public string SelectCommand => Cmd("select.message:");
        /// <summary>Discord's message menu as Run parameters: Reply / Edit / React start the composer's mode for this message (Send or an emoji pick finishes).</summary>
        public string ReplyCommand => Cmd("compose.reply:");
        public string EditCommand => Cmd("compose.edit:");
        public string ReactCommand => Cmd("compose.react:");
        public string PinCommand => Cmd("msg.pin:");
        public string UnpinCommand => Cmd("msg.unpin:");
        /// <summary>Discord's "Mark Unread": its "new" divider moves before this message.</summary>
        public string MarkUnreadCommand => Cmd("msg.unread:");
        /// <summary>Starts a forward of this message: the Forward popout picks where to (ForwardDestinations), ForwardText the optional message.</summary>
        public string ForwardCommand => Cmd("compose.forward:");
        /// <summary>Deletes at once (Discord's confirm is answered): a theme asks first.</summary>
        public string DeleteCommand => Cmd("msg.delete:");
        public string CopyCommand => "clip.copy:" + Text;
        /// <summary>Discord's "View Reactions": who reacted (its first reaction; a pill's own ReactorsCommand names one).</summary>
        public string ReactorsCommand => Cmd("msg.reactors:");
        /// <summary>To the replied-to message (its reply preview's click, like Discord). A quote without that message's id (an attachment-only
        /// original) asks Discord by this row (`msgs.jump:reply:<id>`); null without a reply.</summary>
        public string JumpCommand => Stored ? null : !string.IsNullOrEmpty(ReplyId) ? "msgs.jump:" + ReplyId : string.IsNullOrEmpty(ReplyTo) || string.IsNullOrEmpty(Id) ? null : "msgs.jump:reply:" + Id;
        internal static string ReactWith(string id, string emoji) => "msg.react:" + id + "|" + emoji;
        internal static string ReactorsOf(string id, string emoji) => "msg.reactors:" + id + "|" + emoji;
        /// <summary>This item's commands by verb (`ItemVerbs`): CommandParameter="{Binding Do[call]}".</summary>
        [JsonIgnore] public ItemVerbs Do => new ItemVerbs(this);
        /// <summary>What can be done with this item (`ItemAction`), already filtered for it; a theme shows it as a menu, a strip, row buttons…</summary>
        [JsonIgnore] public List<ItemAction> Actions => ItemAction.Of(this);
        /// <summary>
        /// This row's blanks from another read of the same message, never overriding: an earlier copy of the shown row into a fresh read (the
        /// pager, `stale`), the web session's row into the app's (the mirror), an IA2 read (`RowMedia`). A list the row lacks is taken whole, else
        /// its items fill by position. `stale`: an edited row keeps an empty attachment or embed list (an edit may drop them) and a header without
        /// a role icon has none. A live read's rendered counts bound what fills it (`FitsAttachments`, `FitsEmbeds`). True when something changed.
        /// </summary>
        /// <summary>Link buttons from another read (the cache, the web): the whole list when this read has none, else the urls a live web read
        /// lacks, by position with the same label.</summary>
        internal bool FillButtons(List<ButtonInfo> from)
        {
            if (from == null || from.Count == 0) return false;
            if (Buttons.Count == 0) { Buttons = from; return true; }
            if (Buttons.Count != from.Count) return false; var any = false;
            for (var k = 0; k < Buttons.Count; k++)
                if (string.IsNullOrEmpty(Buttons[k].Url) && !string.IsNullOrEmpty(from[k].Url) && Buttons[k].Label == from[k].Label) { Buttons[k].Url = from[k].Url; any = true; }
            return any;
        }
        internal bool FillBlanks(MessageInfo from, bool stale = false)
        {
            if (from == null) return false;
            var any = false;
            bool Blank(string v) => string.IsNullOrEmpty(v);
            if (Blank(AuthorId) && !Blank(from.AuthorId)) { AuthorId = from.AuthorId; any = true; }
            if (Blank(AvatarUrl) && !Blank(from.AvatarUrl)) { AvatarUrl = from.AvatarUrl; any = true; }
            if (EmojiUrls == null && from.EmojiUrls != null) { EmojiUrls = from.EmojiUrls; any = true; }
            // another read's formatting: a row with none, or (from the shown copy of the same tier) a desktop read whose IA2 read is still to come
            if ((Formats == null || stale && FormatsUnsure) && from.Formats != null && Text == from.Text && !ReferenceEquals(Formats, from.Formats)) { Formats = from.Formats; any = true; }
            if (Markdown.SpoilersFrom(this, from)) any = true;   // a spoiler Discord Desktop hid again on a re-render keeps the text a reveal read
            if (Poll == null && from.Poll != null) { Poll = from.Poll; any = true; }
            if (Thread != null && Blank(Thread.Id) && !Blank(from.Thread?.Id)) { Thread.Id = from.Thread.Id; any = true; }   // a system row's thread id: the cache's or another read's
            if (IsSystem && from.SystemInfo != null)
            {
                var into = SystemInfo; var before = into?.Key;
                SystemInfo = DiscordBridge.SystemInfo.Fill(into, from.SystemInfo);
                if (SystemInfo.Key != before) { any = true; if (ReferenceEquals(into, SystemInfo)) { Raise(nameof(SystemInfo)); Raise(nameof(SystemKind)); } }
            }
            if (Blank(AuthorColor) && !Blank(from.AuthorColor)) { AuthorColor = from.AuthorColor; any = true; }   // read once per row: desktop text attributes or the web session
            if (Blank(RoleIconUrl) && !Blank(from.RoleIconUrl) && (!stale || RoleIconShown || !Header)) { RoleIconUrl = from.RoleIconUrl; any = true; }
            if (Blank(ReplyId) && !Blank(from.ReplyId)) { ReplyId = from.ReplyId; any = true; }
            if (Blank(ReplyAvatarUrl) && !Blank(from.ReplyAvatarUrl)) { ReplyAvatarUrl = from.ReplyAvatarUrl; any = true; }
            if (MessagePager.FillRoleColors(RoleMentions, from.RoleMentions)) any = true;
            if (Stickers.Count == 0 && from.Stickers.Count > 0) { Stickers = from.Stickers; any = true; }
            if (FillButtons(from.Buttons)) any = true;
            // the app saw none (a GIF or sticker slot UIA does not list): the other read's, whole; else a file by its name, the rest in order
            if ((Attachments.Count == 0 || ShortOfAttachments && from.Attachments.Count == AttachmentsShown) && from.Attachments.Count > 0 && !(stale && Edited) && FitsAttachments(from.Attachments.Count)) { Attachments = from.Attachments; any = true; }
            else if (AttachmentInfo.FillFrom(Attachments, from.Attachments)) any = true;
            if (Embeds.Count == 0 && from.Embeds.Count > 0 && !(stale && Edited) && FitsEmbeds(from.Embeds.Count)) { Embeds = from.Embeds; any = true; }
            else if (Embeds.Count == from.Embeds.Count)
                for (var k = 0; k < Embeds.Count; k++) if (Embeds[k].FillFrom(from.Embeds[k])) any = true;   // in place: a placeholder turns into its image
            return any;
        }

        public override string ToString() => (string.IsNullOrEmpty(Author) ? "" : Author + ": ") + Text + (Edited ? " (edited)" : "") + (Attachments.Count > 0 ? $" [{Attachments.Count} att]" : "") + (Reactions.Count > 0 ? "  [" + string.Join(" ", Reactions.ConvertAll(r => r.ToString())) + "]" : "");
    }
}

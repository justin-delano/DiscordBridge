using System.Linq;

namespace DiscordBridge
{
    /// <summary>
    /// Reply / edit / react the way Discord does them: pick the message (its menu, a button), then type and send, or pick an emoji.
    /// The mode is ours alone: nothing reaches Discord until Send or a pick, which run msg.reply / msg.edit / msg.react.
    /// An edit is written in the row itself (EditText in EditBox, the row's `BeingEdited`), Discord's inline editor: the draft in ComposeText stays.
    /// </summary>
    public sealed partial class BridgeViewModel
    {
        public enum ComposeKind { None, Reply, Edit, React, Forward }
        private ComposeKind _composeMode; private MessageInfo _composeTarget;
        public ComposeKind ComposeMode => _composeMode;
        /// <summary>The message the reply / edit / reaction is for; null in Edit mode = your last message (Discord's own pick, msg.editlast).</summary>
        public MessageInfo ComposeTarget => _composeTarget;
        public bool Composing => _composeMode != ComposeKind.None;
        private bool Replying => _composeMode == ComposeKind.Reply;
        private bool Editing => _composeMode == ComposeKind.Edit;
        public bool Reacting => _composeMode == ComposeKind.React;
        /// <summary>"Replying to Ann", "Editing message", "Reacting to Ann"; empty while not composing.</summary>
        public string ComposeBanner
        {
            get
            {
                var who = MessageInfo.CleanAuthor(_composeTarget?.Author) ?? "";
                switch (_composeMode)
                {
                    case ComposeKind.Reply: return F("LOCDiscordBridge_Msg_ReplyingTo", who);
                    case ComposeKind.Edit: return L(_composeTarget == null ? "LOCDiscordBridge_Msg_EditingLast" : "LOCDiscordBridge_Msg_Editing");
                    case ComposeKind.React: return F("LOCDiscordBridge_Msg_ReactingTo", who);
                    case ComposeKind.Forward: return F("LOCDiscordBridge_Msg_ForwardingFrom", who);
                    default: return "";
                }
            }
        }

        private void SetCompose(ComposeKind mode, MessageInfo target)
        {
            _composeMode = mode; _composeTarget = mode == ComposeKind.None ? null : target;
            foreach (var n in new[] { nameof(ComposeMode), nameof(ComposeTarget), nameof(Composing), nameof(Reacting), nameof(ComposeBanner), nameof(CanReplyPing), nameof(Forwarding), nameof(ForwardMessage), nameof(EditingInRow), nameof(HasComposeSelection) }) N(n);
            MarkEditing();
        }

        /// <summary>The edit is written in its row (EditBox): a message to edit is known. Without one (msg.editlast, Discord's own pick) ComposeBox holds it.</summary>
        public bool EditingInRow => Editing && _composeTarget != null;
        /// <summary>The text, caret and selection of the box in use: EditBox's while editing in the row, else ComposeBox's (formatting, emoji, suggestions).</summary>
        private string BoxText { get => EditingInRow ? EditText : ComposeText; set { if (EditingInRow) EditText = value; else ComposeText = value; } }
        private int BoxCaret { get => EditingInRow ? EditCaret : ComposeCaret; set { if (EditingInRow) EditCaret = value; else ComposeCaret = value; } }
        private int BoxSelection { get => EditingInRow ? EditSelection : ComposeSelection; set { if (EditingInRow) EditSelection = value; else ComposeSelection = value; } }
        /// <summary>The row being edited carries `BeingEdited` (its template shows EditBox in place of the text); a poll's new instance of it too.</summary>
        private void MarkEditing()
        {
            var id = EditingInRow ? _composeTarget.Id : null;
            foreach (var m in Messages) m.BeingEdited = id != null && m.Id == id;
        }

        private bool _replyPing = true;
        /// <summary>The reply mentions (pings) its author: Discord's reply bar switch, on for every new reply like Discord's; compose.ping:on|off.</summary>
        public bool ReplyPing { get { return _replyPing; } private set { _replyPing = value; N(); N(nameof(ReplyPingLabel)); N(nameof(ReplyPingText)); } }
        public string ReplyPingLabel => L(ReplyPing ? "LOCDiscordBridge_ReplyPingOff" : "LOCDiscordBridge_ReplyPingOn");
        /// <summary>The switch's state as Discord's reply bar writes it ("@ ON" / "@ OFF"); ReplyPingLabel is the action a press performs.</summary>
        public string ReplyPingText => L(ReplyPing ? "LOCDiscordBridge_ReplyPingStateOn" : "LOCDiscordBridge_ReplyPingStateOff");
        /// <summary>A reply is being written in a server channel: the only place Discord offers the switch (a DM's reply always pings).</summary>
        public bool CanReplyPing => Replying && OpenConversation != null && !OpenConversation.StartsWith("@me/");
        /// <summary>Back to plain sending; an edit's text goes with it (it held the message, not a draft of the user's).</summary>
        private void EndCompose()
        {
            if (_composeMode == ComposeKind.None) return;
            var edit = EditingInRow; var forward = Forwarding;
            SetCompose(ComposeKind.None, null);
            if (edit) { EditText = ""; EditCaret = -1; EditSelection = 0; }
            if (forward) { ForwardText = ""; ShowPanel("forward", false); }
        }

        /// <summary>compose.reply|edit|react|forward[:id] (no id: SelectedMessage; edit without either = your newest message shown, else Discord's pick), compose.cancel, compose.ping, compose.format.</summary>
        private void Compose(string verb, string id)
        {
            if (verb == "compose.cancel") { EndCompose(); return; }
            if (verb == "compose.ping") { ReplyPing = id == "on" || id != "off" && !ReplyPing; return; }
            if (verb == "compose.format") { FormatSelection(id); return; }
            var target = id == "" ? SelectedMessage : _shown.All.FirstOrDefault(m => m.Id == id) ?? Pinned.FirstOrDefault(m => m.Id == id);
            var mode = verb == "compose.reply" ? ComposeKind.Reply : verb == "compose.edit" ? ComposeKind.Edit : verb == "compose.forward" ? ComposeKind.Forward : ComposeKind.React;
            if (mode == ComposeKind.Edit && target == null) target = _shown.All.LastOrDefault(m => m.Mine && !m.IsSystem);   // Discord's Up arrow: your newest message
            if (target == null && mode != ComposeKind.Edit) { if (id == "") Need("Message"); else Status = NotFound("Message", id); return; }
            if (mode == ComposeKind.Edit && target != null && NotMine(target)) { Status = Refused(L("LOCDiscordBridge_Msg_NotYours")); return; }
            EndCompose();
            if (mode == ComposeKind.Reply) ReplyPing = true;
            SetCompose(mode, target);
            if (mode == ComposeKind.Edit && target != null) { EditSelection = 0; EditText = MarkdownOf(target); EditCaret = EditText.Length; }
            Status = ComposeBanner;
        }

        /// <summary>
        /// A message as Discord's edit box holds it: raw Markdown — the row's own text when it is raw (a pin from Discord's HTTP cache), else
        /// Discord's cached `content` while it shows the same as the row (`Markdown.Same`; an edit since makes it stale), else the row's text and
        /// formatting written back (`Markdown.Serialize`).
        /// </summary>
        private static string MarkdownOf(MessageInfo m)
        {
            if (m.Formats != null && m.Formats.Any(s => s.Kind == "mark")) return m.Text ?? "";
            var raw = ChromiumCache.Shared?.ContentOf(m.Id);
            return raw != null && Markdown.Same(raw, m) ? raw : Markdown.Serialize(m.Text, m.Formats);
        }

        /// <summary>A parameterless Send finishes the reply / edit in progress; otherwise it sends the text with the staged files (msg.sendfiles) when there are any.</summary>
        private void SendAs(ref string verb, ref string arg)
        {
            if (RecordingVoice) { verb = "msg.sendvoice"; arg = ""; }
            else if (Replying) { verb = "msg.reply"; arg = _composeTarget.Id + "|" + ComposeText; }
            else if (Editing) { verb = _composeTarget == null ? "msg.editlast" : "msg.edit"; arg = _composeTarget == null ? ComposeText : _composeTarget.Id + "|" + EditText; }
            else { arg = ComposeText; if (HasComposeAttachments) verb = "msg.sendfiles"; }
        }

        /// <summary>
        /// emoji.pick outside a reaction: the emoji goes into ComposeText at ComposeCaret (else at the end) the way Discord's message text holds it
        /// — the character, `&lt;:name:id&gt;` / `&lt;a:name:id&gt;` for a server emoji (`:name:` while its id is unknown) — and the caret after it.
        /// </summary>
        private void InsertEmoji(EmojiInfo e)
        {
            var text = EmojiText(e); var box = BoxText;
            var at = BoxCaret < 0 || BoxCaret > box.Length ? box.Length : BoxCaret;
            BoxText = box.Insert(at, text); BoxCaret = at + text.Length;
        }

        private static string EmojiText(EmojiInfo e) => e.Char ?? (e.Id != null ? $"<{(e.Animated ? "a" : "")}:{e.Name}:{e.Id}>" : e.Shortcode);

        // ---------- the draft and its conversation ----------
        // A message went to the wrong channel (users): one draft served every conversation, so text typed in A was still in the box after a
        // switch to B (a click, the poll following Discord, a failed open going back), and a send read its target when it ran, not when Enter
        // was pressed. Now each conversation keeps its own draft and staged files, as Discord (memory only, never stored or logged), and a
        // send is for the conversation shown at the press (`Aimed`).
        private sealed class OpenRef { public string Key; }
        /// <summary>The conversation shown: replaced by every switch; a key that is only learned (`?` / `label:` → the page's) changes it in place.</summary>
        private OpenRef _open = new OpenRef();
        private bool _resolving;
        private readonly System.Collections.Generic.Dictionary<string, (string text, System.Collections.Generic.List<UploadInfo> files)> _drafts = new System.Collections.Generic.Dictionary<string, (string, System.Collections.Generic.List<UploadInfo>)>();
        /// <summary>A conversation by its channel id, whatever its key says about the server (`g/c?` = `g/c`); else the key.</summary>
        private static string DraftKey(string key) => key == null ? null : SnowflakeChannel(key.TrimEnd('?')) ?? key;
        /// <summary>The open conversation's key learned: the same conversation, its draft and a send waiting for it stay.</summary>
        private void ResolveOpen(string key) { _resolving = true; try { OpenConversation = key; } finally { _resolving = false; } }
        /// <summary>OpenConversation changes: the box's text and staged files stay with the conversation left, the one shown gets its own back.</summary>
        private void DraftFollows(string was, string now)
        {
            var from = DraftKey(was); var to = DraftKey(now);
            if (_resolving || from == to) { _open.Key = to; return; }
            _open = new OpenRef { Key = to };
            if (from != null) { if (_compose.Length > 0 || ComposeAttachments.Count > 0) _drafts[from] = (_compose, ComposeAttachments.ToList()); else _drafts.Remove(from); }
            var text = ""; System.Collections.Generic.List<UploadInfo> files = null;
            if (to != null && _drafts.TryGetValue(to, out var d)) { text = d.text; files = d.files; _drafts.Remove(to); }
            ComposeText = text;
            ComposeAttachments.Clear(); if (files != null) foreach (var f in files) ComposeAttachments.Add(f);
            Reindex();
        }
        /// <summary>What goes into the open conversation as the user sees it at the press: refused when another one is open once its turn comes
        /// (Enter under A's header while an open of B waited in the queue sent A's text to B).</summary>
        private static bool Aimed(string verb) => verb == "msg.send" || verb == "msg.sendfiles" || verb == "msg.sendvoice" || verb == "msg.reply" || verb == "msg.edit" || verb == "msg.editlast"
            || verb == "sticker.pick" || verb == "gif.pick" || verb == "read.channel";
        /// <summary>Not the conversation this was meant for (ours changed while it waited, or Discord shows another): nothing was sent, the text
        /// stays; the next poll shows what Discord shows (no follow grace).</summary>
        private string WrongConversation() { _outcome = "refused"; _openedAt = System.DateTime.MinValue; return L("LOCDiscordBridge_Msg_ConversationChanged"); }

        /// <summary>A conversation switch ends a reply / edit / reaction meant for a message of the old one.</summary>
        private void ComposeFollows(string key)
        {
            if (_composeTarget == null) return;
            var c = SnowflakeChannel(key);
            if (key == null || c != null && _composeTarget.ChannelId != null && c != _composeTarget.ChannelId) EndCompose();
        }

        /// <summary>Who is typing in the open conversation (display names, Discord's order); empty while nobody is or Discord names nobody.</summary>
        public System.Collections.Generic.IReadOnlyList<string> TypingUsers { get; private set; } = new string[0];
        /// <summary>Discord shows its typing indicator for the open conversation.</summary>
        public bool SomeoneTyping { get; private set; }
        /// <summary>The plugin's own line for it: "Ann is typing…", "Ann and Ben are typing…", "Several people are typing…"; empty otherwise.</summary>
        public string TypingText => !SomeoneTyping ? "" : TypingUsers.Count == 1 ? F("LOCDiscordBridge_Typing_One", TypingUsers[0])
            : TypingUsers.Count == 2 ? F("LOCDiscordBridge_Typing_Two", TypingUsers[0], TypingUsers[1])
            : TypingUsers.Count == 3 ? F("LOCDiscordBridge_Typing_Three", TypingUsers[0], TypingUsers[1], TypingUsers[2]) : L("LOCDiscordBridge_Typing_Several");

        private void ShowTyping(ComposerState cs)
        {
            var names = cs?.Typing ?? new System.Collections.Generic.List<string>(); var any = cs != null && (cs.SomeoneTyping || names.Count > 0);
            if (any == SomeoneTyping && names.SequenceEqual(TypingUsers)) return;
            TypingUsers = names.ToArray(); SomeoneTyping = any;
            N(nameof(TypingUsers)); N(nameof(SomeoneTyping)); N(nameof(TypingText));
        }
        /// <summary>The composer's read: whether Send works (else why not, Discord's words) and who is typing.</summary>
        private void ShowComposer(IDiscordBackend b, ComposerState cs)
        {
            CanSend = cs.Editable && b.Has(Caps.Send); ComposerHint = cs.Editable ? (b.Has(Caps.Send) ? "" : L("LOCDiscordBridge_Msg_LoginToSend")) : (cs.Placeholder ?? cs.Reason ?? "");
            ShowTyping(cs);
        }
    }
}

using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;
using FlaUI.Core.AutomationElements;
using FlaUI.Core.Definitions;

namespace DiscordBridge
{
    /// <summary>
    /// Messaging on Discord Desktop through posted input, one ghost showing per action. Hooks are HTML
    /// ids and CSS module tokens only: the message menu `#message` (`message-reply|edit|delete|add-reaction`), the reply bar's
    /// `#channel-reply-bar-a11y-description`, the delete modal's `critical-primary_` button, the picker's `#emoji-picker-grid` cells named by
    /// shortcode. Each action is done when Discord shows the result (a row, its text, its absence); reply codes match the web tier's.
    /// </summary>
    public sealed partial class DesktopDiscord
    {
        private const int VK_BACK = 0x08, VK_RETURN = 0x0D, VK_ESCAPE = 0x1B, VK_LEFT = 0x25, VK_UP = 0x26, VK_RIGHT = 0x27, VK_DOWN = 0x28;

        /// <summary>
        /// The channel the caller believes is open, for actions that act on whatever Discord shows (send, edit-last, mark read): the user can
        /// switch Discord between the plugin's open and the action (a test message meant for a DM went into a server thread).
        /// null = no check (dev probes); "" = the caller does not know its channel → refused.
        /// </summary>
        public string ExpectedChannel;
        private string Elsewhere()
        {
            var want = ExpectedChannel; if (want == null) return null;
            if (want == "") return "conversation-unknown";
            var shown = RowsChannel();
            return shown == want ? null : shown == null ? "conversation-unverified" : "conversation-changed";
        }
        /// <summary>
        /// Right before Enter: Discord went to another conversation while the text was typed (the user's click in it) → nothing pressed. Discord
        /// keeps a draft per channel: the text is taken out of the box shown when it is there, else it stayed behind in the box left (`_stray`).
        /// </summary>
        private string Left(IntPtr h, string text)
        {
            var away = Elsewhere(); if (away == null) return null;
            Log?.Invoke("desktop: " + away + " while typing, Enter not pressed");
            if (string.IsNullOrWhiteSpace(text)) return away;
            if (ComposerEdit() is AutomationElement box && Holds(Value(box), text)) ClearBox(h, ComposerEdit); else _stray = (ExpectedChannel, text);
            return away;
        }
        private (string channel, string text) _stray;
        /// <summary>The box holds exactly the text of ours a switch mid-typing left as this channel's draft: taken out (a draft of the user's never is).</summary>
        private bool Stray(IntPtr h, AutomationElement box)
        {
            var s = _stray; if (s.text == null || s.channel != ExpectedChannel || !Holds(Value(box), s.text)) return false;
            _stray = default;
            if (!TypeInto(h, box, "") || !ClearBox(h, ComposerEdit)) return false;
            Log?.Invoke("desktop: text of ours left in this box by a switch mid-typing taken out"); return true;
        }

        /// <summary>
        /// The reply bar's mention switch (server channels only: a DM's bar has none, true) set to `want`: a Button with a Toggle pattern (aria role
        /// switch) holding the `mentionIcon_` Image, next to the reply bar's hidden description; posted click, done when the state reads back.
        /// </summary>
        internal bool SetReplyPing(IntPtr h, bool want)
        {
            AutomationElement Switch()
            {
                AutomationElement img;   // the reply bar's description element is raw-view only: its parent scoped nothing
                using (ClassRequest().Activate()) img = _win.FindAllDescendants(_cf.ByControlType(ControlType.Image)).FirstOrDefault(x => HasClass(x, "mentionIcon_"));
                return img?.Parent;
            }
            bool? On() { try { var s = Switch(); return s == null ? (bool?)null : s.Patterns.Toggle.Pattern.ToggleState.Value == ToggleState.On; } catch { return null; } }
            var now = On(); if (now == null || now == want) return true;
            return PostClick(h, Switch(), "desktop reply ping") && WaitFor(() => On() == want, 800);
        }

        public string Send(string text) => Typed(text = Lines(text)) ?? WithShown("desktop send", "not-shown", (h, ghost) =>
        {
            var why = Elsewhere() ?? TypeMessage(h, text) ?? Left(h, text); if (why != null) return why;
            PostKey(h, VK_RETURN);
            if (!Taken(h, text)) return NotSent(text);
            // a chat left on older rows (a link jump) renders the sent message only at the present: back there, as the web send
            return SentRow(text) != null || JumpToPresent() && SentRow(text) != null ? "ok" : "sent-unconfirmed";
        });

        /// <summary>Dev only (harness `probe clearcomposer|clearbox`, inside its showing): removes the draft `expect` from the message box when it holds exactly that (or starts with it).</summary>
        internal string ClearDraft(IntPtr h, string expect, bool prefix = false)
        {
            var box = ComposerEdit(); if (box == null) return "no-composer";
            var had = Bare(Value(box)); if (prefix ? !had.StartsWith(Bare(expect)) : !Holds(Value(box), expect)) return "draft-differs:" + had;
            if (!TypeInto(h, box, "")) return "composer-not-focused";
            return ClearBox(h, ComposerEdit) ? "ok" : "not-cleared:" + Bare(Value(ComposerEdit()));
        }

        public string Reply(string mid, string text, bool ping = true) => Typed(text = Lines(text)) ?? WithShown("desktop reply", "not-shown", (h, ghost) =>
        {
            if (!MenuItem(h, mid, "message-reply")) return "message-not-rendered";
            if (!WaitFor(() => RawFind("channel-reply-bar-a11y-description") != null, 1500)) return "reply-not-armed";
            if (!SetReplyPing(h, ping)) { PostKey(h, VK_ESCAPE); return "ping-not-set"; }
            var why = TypeMessage(h, text); if (why != null) { PostKey(h, VK_ESCAPE); return why; }
            PostKey(h, VK_RETURN);
            if (!Taken(h, text)) { PostKey(h, VK_ESCAPE); return NotSent(text); }
            var row = SentRow(text);
            return row == null ? "sent-unconfirmed" : row.ReplyTo != null || _win.FindFirstDescendant(_cf.ByAutomationId("message-reply-context-" + row.Id)) != null ? "ok(reply)" : "sent-without-reply";
        });

        /// <summary>Own messages only (the menu has no edit item otherwise). The inline editor opens with the caret at the end.</summary>
        public string Edit(string mid, string text) => Typed(text = Lines(text)) ?? WithShown("desktop edit", "not-shown", (h, ghost) =>
        {
            if (!MenuItem(h, mid, "message-edit")) return "edit-not-available (not your message, or not rendered)";
            AutomationElement ed = null;
            if (!WaitFor(() => (ed = Row(mid)?.FindFirstDescendant(_cf.ByControlType(ControlType.Edit))) != null, 1000)) return "inline-editor-not-found";
            return Rewrite(h, ed, mid, text, "ok(edit)");
        });

        /// <summary>Discord's own shortcut: ArrowUp in an empty composer edits your last message.</summary>
        public string EditLast(string text) => Typed(text = Lines(text)) ?? WithShown("desktop edit last", "not-shown", (h, ghost) =>
        {
            var away = Elsewhere(); if (away != null) return away;
            var composer = ComposerEdit(); if (!TypeInto(h, composer, "")) return "composer-not-focused";
            PostKey(h, VK_UP);
            AutomationElement ed = null; string mid = null;
            if (!WaitFor(() => (mid = EditingRow(out ed)) != null, 1000)) return "inline-editor-not-found";
            return Rewrite(h, ed, mid, text, "ok(edit-last)");
        });

        public string Delete(string mid) => WithShown("desktop delete", "not-shown", (h, ghost) =>
        {
            if (!MenuItem(h, mid, "message-delete")) return "delete-not-available (not your message, or not rendered)";
            if (!ConfirmModal(h, "desktop delete confirm")) return "confirm-failed";
            return WaitFor(() => Row(mid) == null, 4000) ? "ok(delete)" : "delete-unconfirmed";
        });

        /// <summary>The message menu's `message-pin` / `message-unpin` (only the one that applies exists), then the modal's confirm.</summary>
        public string Pin(string mid, bool pin) => WithShown(pin ? "desktop pin" : "desktop unpin", "not-shown", (h, ghost) =>
        {
            if (!MenuItem(h, mid, pin ? "message-pin" : "message-unpin")) return pin ? "pin-not-available (already pinned, or not rendered)" : "unpin-not-available (not pinned, or not rendered)";
            if (!ConfirmModal(h, pin ? "desktop pin confirm" : "desktop unpin confirm")) return "confirm-failed";
            // done once Discord shows it: the menu offers the opposite item (the confirm click alone was reported as success). Discord updates
            // its menu after the server's answer and its system row: the first menu right after the confirm can still offer the old item
            return WaitFor(() => MenuOffers(h, mid, "message-pin", "message-unpin") == (pin ? "message-unpin" : "message-pin"), 4000) ? (pin ? "ok(pin)" : "ok(unpin)") : (pin ? "pin-unconfirmed" : "unpin-unconfirmed");
        });

        /// <summary>The message menu's `message-mark-unread` (the web's id); done once Discord's "new" divider is read right before the row.</summary>
        public string MarkUnread(string mid) => WithShown("desktop mark unread", "not-shown", (h, ghost) =>
        {
            if (!MenuItem(h, mid, "message-mark-unread")) return "unread-not-available (no read state here, or not rendered)";
            return WaitFor(() => Messages().Any(m => m.Id == mid && m.IsFirstUnread), 1500) ? "ok(unread)" : "unread-unconfirmed";
        });

        /// <summary>The message menu's `slot`-th quick reaction (menu order; its id holds an emoji id or the index); done once the row's reactions changed.</summary>
        public string QuickReact(string mid, int slot) => WithShown("desktop quick reaction", "not-shown", (h, ghost) =>
        {
            var row = Row(mid); if (row == null) return "message-not-rendered";
            var before = Mine(mid);
            if (MessageMenu(h, row, id => id.StartsWith("message-quickreact-")) == null) return "quickreact-not-available (no quick reactions, or not rendered)";
            var item = OpenMenu()?.FindAllDescendants(_cf.ByControlType(ControlType.MenuItem)).Where(m => Id(m).StartsWith("message-quickreact-")).ElementAtOrDefault(slot);
            if (item == null || !PostClick(h, item, "desktop quick reaction " + slot)) { CloseMenu(h); return "quickreact-not-available (no quick reaction " + slot + ")"; }
            return WaitFor(() => Mine(mid) is string now && now != before, 3000) ? "ok(quickreact)" : "reaction-unconfirmed";   // one you already have adds nothing
        });

        /// <summary>
        /// The pinned-messages popout read live: the header's pins button (posted click, no focus) → `messagesPopoutWrap_` > List `messagesPopout_` >
        /// one `messageGroupCozy_` Group per message (id = its `message-timestamp-<mid>`, author = `username_` Button, text = its plain Texts) →
        /// closed again if we opened it. Null when the button or the popout is absent.
        /// </summary>
        public List<MessageInfo> PinnedLive() => WithShown("desktop pins", (List<MessageInfo>)null, (h, ghost) =>
        {
            var btn = HeaderPins(); if (btn == null) return null;
            var wasOpen = PinsPopout() != null;
            if (!wasOpen && !PostClick(h, btn, "desktop pins open")) return null;
            try
            {
                if (!WaitFor(() => PinsPopout() != null, 1500) && !PinsByWord(h, ref btn)) { Log?.Invoke("desktop pins: popout did not open"); return null; }
                List<MessageInfo> rows = null; var last = -1;
                WaitFor(() => { rows = PinnedRows(); var same = rows.Count == last; last = rows.Count; return same && rows.Count > 0; }, 1500);   // rows arrive after Discord's fetch
                return rows ?? new List<MessageInfo>();
            }
            finally { if (!wasOpen) Abort.Cleanup(() => PostClick(h, btn, "desktop pins close")); }   // a cut read still closes the popout
        });
        /// <summary>The structural pins button opened nothing (another popout at most: Escape): the word path's button once, when it is another element.</summary>
        private bool PinsByWord(IntPtr h, ref AutomationElement btn)
        {
            var alt = Word("pins"); if (alt == null || Equals(alt, btn)) return false;
            PostKey(h, VK_ESCAPE); btn = alt;
            return PostClick(h, alt, "desktop pins open (word)") && WaitFor(() => PinsPopout() != null, 1500);
        }
        private AutomationElement PinsPopout() { try { return _win.FindAllDescendants(_cf.ByControlType(ControlType.Group)).FirstOrDefault(g => HasClass(g, "messagesPopoutWrap_")); } catch { return null; } }
        private List<MessageInfo> PinnedRows() => PinsOf(SnapOf(PinsPopout()), RowsChannel());

        /// <summary>Discord's confirm modal: `actionBar_` holds Cancel (`secondary_`) and the confirm (`primary_`, or `critical-primary_` for a deletion).</summary>
        private bool ConfirmModal(IntPtr h, string what) =>
            Confirm(h, what, w => w.FindAllDescendants(_cf.ByControlType(ControlType.Button)).FirstOrDefault(b => HasClass(b, "critical-primary_") || HasClass(b, "primary_")));

        /// <summary>A confirm modal without `actionBar_` (Remove Attachment): the one Button beside its `cancelButton_` (web: `footer_` > `colorRed_` + cancel).</summary>
        private bool ConfirmFooter(IntPtr h, string what) => Confirm(h, what, w =>
        {
            var bs = w.FindAllDescendants(_cf.ByControlType(ControlType.Button));
            var others = bs.Where(b => !HasClass(b, "cancelButton_")).ToList();
            return bs.Length == others.Count + 1 && others.Count == 1 ? others[0] : null;
        });

        /// <summary>The confirm button `find` names in an open modal, pressed; done once no modal is left. Escape when it could not.</summary>
        private bool Confirm(IntPtr h, string what, Func<AutomationElement, AutomationElement> find)
        {
            // the modal keeps laying out after it appears (a message preview inside it): PostClick refuses a moving target → settle again, ≤ 3 tries
            for (var i = 0; i < 3; i++)
            {
                var confirm = Settled(() => Modals().Select(find).FirstOrDefault(b => b != null), 1500);
                if (confirm == null) { Log?.Invoke(what + ": no confirm button (modals: " + Modals().Length + ")"); break; }
                if (PostClick(h, confirm, what))
                {
                    if (WaitFor(() => Modals().Length == 0, 2000)) return true;
                    Log?.Invoke(what + ": clicked, the modal stayed open"); break;
                }
            }
            PostKey(h, VK_ESCAPE); return false;
        }

        /// <summary>
        /// A new reaction through Discord's picker: search, then the one grid cell whose shortcodes contain exactly `:name:` (a Unicode emoji
        /// argument: the search's single usable result, else nothing). Locked (Nitro) emoji are skipped. An existing pill is ToggleReaction's job.
        /// </summary>
        public string React(string mid, string emoji) => WithShown("desktop react", "not-shown", (h, ghost) =>
        {
            var name = (emoji ?? "").Trim().Trim(':'); if (name.Length == 0) return "empty";
            if (name.Any(c => c > 127) && EmojiCatalog.ByChar(name) is EmojiInfo known) name = known.Name;   // the search matches names, never characters
            var code = name.All(c => c < 128) ? ":" + name + ":" : null;
            var before = Mine(mid);
            if (!MenuItem(h, mid, "message-add-reaction")) return "message-not-rendered";
            AutomationElement search = null;
            if (!WaitFor(() => (search = _win.FindFirstDescendant(_cf.ByAutomationId("emoji-picker-tab-panel"))?.FindFirstDescendant(_cf.ByControlType(ControlType.ComboBox))) != null, 1500)) return "picker-not-open";
            if (!TypeInto(h, search, name)) { PostKey(h, VK_ESCAPE); return "picker-not-focused"; }
            var cell = Settled(() =>
            {
                var cells = _win.FindFirstDescendant(_cf.ByAutomationId("emoji-picker-grid"))?.FindAllDescendants(_cf.ByControlType(ControlType.Button))
                                .Where(b => Id(b.Parent).StartsWith("emoji-picker-grid-") && !HasClass(b.FindFirstChild(), "lockedEmoji_")).ToList();
                if (cells == null) return null;
                return code != null ? cells.FirstOrDefault(b => N(b).Split(new[] { ' ', ',' }, StringSplitOptions.RemoveEmptyEntries).Contains(code)) : cells.Count == 1 ? cells[0] : null;
            }, 2000);
            if (cell == null)
            {
                var seen = _win.FindFirstDescendant(_cf.ByAutomationId("emoji-picker-grid"))?.FindAllDescendants(_cf.ByControlType(ControlType.Button)).Select(N).Take(6);
                Log?.Invoke($"desktop react {name}: no exact cell; search shows {string.Join(" | ", seen ?? new string[0])}");
                PostKey(h, VK_ESCAPE); return "emoji-not-found";
            }
            if (!PostClick(h, cell, "desktop react " + N(cell))) { PostKey(h, VK_ESCAPE); return "emoji-not-clicked"; }
            return WaitFor(() => Mine(mid) is string now && now != before, 3000) ? "ok(picker)" : "reaction-unconfirmed";
        });

        /// <summary>The open conversation's sidebar row → its menu's mark-read item (`…-mark-channel-read`, DM or channel; `…-mark-guild-read` for the server).</summary>
        public bool MarkRead(bool server) => WithShown("desktop mark read", false, (h, ghost) =>
        {
            var ch = RowsChannel(); if (ch == null) return false;
            if (!server && Elsewhere() is string away) { Log?.Invoke("desktop mark read: " + away); return false; }
            AutomationElement target;
            if (server) target = SelectedGuildRow()?.El;
            else
            {   // an open through the quick switcher leaves the row unrendered in a long sidebar
                AutomationElement Link() => Links().FirstOrDefault(l => Href(l).EndsWith("/" + ch));
                target = Link() ?? Reveal(Link, "desktop reveal " + ch);
            }
            if (target == null) { Log?.Invoke("desktop mark read: row not found"); return false; }
            var item = OpenMenuOn(h, target, id => id.EndsWith(server ? "-mark-guild-read" : "-mark-channel-read"));
            if (item == null) return false;
            bool enabled; try { enabled = item.IsEnabled; } catch { enabled = true; }
            if (!enabled) { CloseMenu(h); return true; }                                    // disabled = nothing unread
            var ok = PostClick(h, item, "desktop mark read") && WaitFor(() => OpenMenu() == null, 800);
            CloseMenu(h); return ok;
        });

        /// <summary>
        /// A friend's DM from the Friends page: the row (`peopleListItem_`) whose avatar Image is named "&lt;handle&gt;[, Status]" → its `rowButton_`
        /// ("Open conversation"). Done when the rendered rows belong to a DM. The Friends page must be showing (`Friends()` opens it).
        /// </summary>
        public bool OpenFriend(string id) => WithShown("desktop friend open", false, (h, ghost) =>
        {
            var handle = id != null && id.StartsWith("user:") ? id.Substring(5) : id; if (string.IsNullOrEmpty(handle)) return false;
            AutomationElement Rows(Func<AutomationElement, bool> which) => _win.FindAllDescendants(_cf.ByControlType(ControlType.ListItem)).FirstOrDefault(li => HasClass(li, "peopleListItem_") && which(li));
            AutomationElement Find() => Rows(li => N(li.FindFirstChild(_cf.ByControlType(ControlType.Image))).Split(',')[0].Trim() == handle);
            // the row lives on Discord's Friends page (All lists everyone; Online only who is online), and the list is virtualized
            var row = Find();
            if (row == null && FriendsPage(h) && FriendsTabShown(h, FriendsTab.All)) row = Find();
            row = row ?? Reveal(Find, "desktop reveal friend " + handle, list: () => Rows(_ => true)?.Parent);
            var open = row?.FindAllChildren(_cf.ByControlType(ControlType.Button)).FirstOrDefault(b => HasClass(b, "rowButton_"));
            if (open == null) { Log?.Invoke("desktop friend open: no row for " + handle + " (Friends page not showing, or not a friend)"); return false; }
            var before = RowsChannel();
            return PostClick(h, open, "desktop friend open " + handle) && WaitFor(() => { var p = CurrentPath(); return p != null && p.StartsWith("/channels/@me/") && RowsChannel() != before; }, 3000);
        });

        // ---------- steps ----------

        /// <summary>Nothing to type. Newlines go through the clipboard (`TypeText`): Shift+Enter cannot be posted (Chromium reads the real key state).</summary>
        private static string Typed(string text) => string.IsNullOrWhiteSpace(text) ? "empty" : null;
        /// <summary>`\r\n` → `\n`, a lone `\r` dropped: posted as WM_CHAR 0x0D it is Enter mid-text.</summary>
        private static string Lines(string text) => text?.Replace("\r\n", "\n").Replace("\r", "");

        /// <summary>The message box: the last editable in the window (the inline editor and the search box come before it).</summary>
        private AutomationElement ComposerEdit() { try { return _win.FindAllDescendants(_cf.ByControlType(ControlType.Edit)).LastOrDefault(); } catch { return null; } }

        /// <summary>
        /// The message box is the user's own: a draft they left there is never sent along (`composer-has-draft`, nothing typed). Null once the
        /// box holds exactly `text` (`TypeText`) and has the focus for Enter; otherwise whatever landed is taken out again.
        /// </summary>
        private string TypeMessage(IntPtr h, string text)
        {
            var box = ComposerEdit(); if (box == null) return "no-composer";
            if (Bare(Value(box)).Length > 0 && !Stray(h, box)) return "composer-has-draft";
            var why = TypeText(h, ComposerEdit, text);
            if (why == "not-focused") return "composer-not-focused";
            if (why == null && (!Pastes(text) || TypeInto(h, ComposerEdit(), ""))) return null;   // a paste went through the menu: the box clicked for Enter, as the upload does
            ClearBox(h, ComposerEdit);
            return why ?? "composer-not-focused";
        }

        /// <summary>
        /// `text` into the editor `box` finds (found again per read: Discord replaces the inline editor's element as it changes). Short single-line
        /// text: a posted click for the focus (`focus`) and one WM_CHAR per character. Otherwise (`Pastes`): the text lent to the clipboard and pasted
        /// through the editor's own menu (`PasteFromClipboard`) — Shift+Enter cannot be posted, Discord takes pasted newlines as line breaks. Null once
        /// the editor holds the text (`Holds`); `not-focused` = nothing typed; `too-long` = past Discord's limit (`TooLong`, or a dialog): taken out
        /// again; `typing-unconfirmed` = what landed is the caller's to take out.
        /// </summary>
        private string TypeText(IntPtr h, Func<AutomationElement> box, string text, bool focus = true)
        {
            if (!Pastes(text))
            {
                if (focus) { if (!TypeInto(h, box(), text)) return "not-focused"; }
                else PostChars(h, text);
                if (WaitFor(() => Holds(Value(box()), text), 1500)) return null;
            }
            else
            {
                var dialogs = Dialogs();
                var why = PasteFromClipboard(h, box, ClipboardLoan.Text(text), () => Holds(Value(box()), text), 3000, dialogs); if (why != null) return why;
                if (Dialogs() > dialogs) { Log?.Invoke("desktop typing: a dialog answered the paste"); Escape(h, () => Dialogs() <= dialogs, "paste dialog"); ClearBox(h, box); return "too-long"; }
                if (Holds(Value(box()), text))
                {
                    if (!TooLong()) return null;
                    Log?.Invoke("desktop typing: past Discord's length limit — taken out again"); ClearBox(h, box); return "too-long";
                }
            }
            Log?.Invoke("desktop typing: the box holds " + BridgeLog.Text(Value(box())) + ", typed " + BridgeLog.Text(text));
            return "typing-unconfirmed";
        }
        internal static bool Pastes(string text) => text.IndexOf('\n') >= 0 || text.Length > DiscordBridgePlugin.Consts.PasteOverChars || JoinedEmoji(text);
        /// <summary>
        /// An emoji of several characters that Discord's editor joins only when it arrives whole: typed one WM_CHAR at a time a flag became two
        /// `:regional_indicator_x:` nodes and a skin tone stayed a raw modifier after `:thumbsup:`; pasted they read `:flag_fr:`,
        /// `:thumbsup_tone3:`, `:family_mwg:` → a regional indicator, a skin-tone modifier or a zero-width joiner anywhere pastes. U+FE0F forms type.
        /// </summary>
        private static bool JoinedEmoji(string text)
        {
            for (var i = 0; i < text.Length; i++)
            {
                if (text[i] == (char)0x200D) return true;
                if (!char.IsSurrogatePair(text, i)) continue;
                var c = char.ConvertToUtf32(text, i++);
                if (c >= 0x1F3FB && c <= 0x1F3FF || c >= 0x1F1E6 && c <= 0x1F1FF) return true;
            }
            return false;
        }

        /// <summary>
        /// Discord's counter under the message box (`characterCount_` in `channelTextArea_`, rendered near the limit) reads a negative count: the
        /// text is past the account's limit (2,000; 4,000 with Nitro). Its texts are screen-reader-only (raw view); the number is language-neutral.
        /// </summary>
        private bool TooLong()
        {
            try
            {
                AutomationElement area;
                using (ClassRequest().Activate()) area = _win.FindAllDescendants(_cf.ByControlType(ControlType.Group)).FirstOrDefault(g => HasClass(g, "channelTextArea_"));
                var counter = area == null ? null : RawFirst(area, e => HasClass(e, "characterCount_"));
                return counter != null && RawFirst(counter, e => e.ControlType == ControlType.Text && Regex.IsMatch(N(e), @"^-\d")) != null;
            }
            catch { return false; }
        }

        /// <summary>
        /// Enter went to the box holding `text`: Discord empties it as it sends. Still held ≤ 1.5 s later = not sent (past the length limit the
        /// count turns red and Enter does nothing; a 2,099-character paste landed whole, no dialog) → taken out again, false.
        /// </summary>
        private bool Taken(IntPtr h, string text)
        {
            if (WaitFor(() => !Holds(Value(ComposerEdit()), text), 1500)) return true;
            ClearBox(h, ComposerEdit);
            return false;
        }
        private string NotSent(string text) => TooLong() ? "too-long" : "not-sent";

        /// <summary>
        /// Empties the focused editor `box` finds by Backspace in bursts of 50 (~0.3 s each): a burst of 2,100 was dropped whole, bursts the size of a
        /// message land. A burst that shortened nothing in 2 s gets the focus clicked back into the box and one more try; two in a row end the clear.
        /// True once the box reads empty (Slate's placeholder only).
        /// </summary>
        private bool ClearBox(IntPtr h, Func<AutomationElement> box)
        {
            for (var (burst, stalls) = (0, 0); burst < 200 && stalls < 2; burst++)
            {
                var value = Value(box()) ?? ""; if (Bare(value).Length == 0) return true;
                var n = Math.Min(value.Length, 50) + 1;   // one past the characters: the placeholder line costs nothing, a hidden mark one press
                for (var i = 0; i < n; i++) PostKey(h, VK_BACK);
                if (WaitFor(() => { var v = Value(box()) ?? ""; return v.Length < value.Length || Bare(v).Length == 0; }, 2000)) { stalls = 0; continue; }
                stalls++; PostClick(h, box(), "desktop clear focus");
            }
            var left = Bare(Value(box()) ?? "").Length; if (left > 0) Log?.Invoke("desktop clear: " + left + " characters left in the box");
            return left == 0;
        }
        /// <summary>
        /// The box holds what was typed. Discord renders its own markup as it is typed: `&lt;@id&gt;` → "@name", `&lt;#id&gt;` → its icon + "name" (names unknown
        /// here), a server emoji `&lt;:name:id&gt;` → its image → those parts match any text in their place, the rest must be exact.
        /// A standard emoji becomes a node whose value is its shortcode on a line of its own (👍 posted alone: U+FEFF LF, LF ":thumbsup:" LF,
        /// U+FEFF LF, U+FEFF LF) → the characters or any shortcode `EmojiCatalog` has for that same emoji; with one skin-tone modifier after it
        /// (U+1F3FB–U+1F3FF, not in the catalog) the base's shortcode + `_tone1`–`_tone5` (pasted: `:thumbsup_tone3:`); any other only as its characters. White space and Slate's marks never count (`Bare`): a node's line breaks and a typed newline read alike.
        /// </summary>
        internal static bool Holds(string value, string typed)
        {
            string v = Bare(value), t = Bare(typed);
            if (v == t) return true;
            var rx = new System.Text.StringBuilder("^"); var emojis = new List<(EmojiInfo e, string tone)>(); var marks = 0;
            void Plain(string run)
            {
                foreach (var p in Emoji.Split(run, null))
                {
                    var e = p.IsEmoji ? EmojiCatalog.ByChar(p.Text) : null; var tone = "";
                    if (e == null && p.IsEmoji && p.Text.Length > 2 && char.IsSurrogatePair(p.Text, p.Text.Length - 2) && char.ConvertToUtf32(p.Text, p.Text.Length - 2) is var c && c >= 0x1F3FB && c <= 0x1F3FF)
                    { e = EmojiCatalog.ByChar(p.Text.Substring(0, p.Text.Length - 2)); tone = "_tone" + (c - 0x1F3FA); }
                    if (e == null) { rx.Append(Regex.Escape(Bare(p.Text))); continue; }
                    rx.Append("(?::(?<e" + emojis.Count + ">[^:]+):|" + Regex.Escape(Bare(p.Text)) + ")"); emojis.Add((e, tone));
                }
            }
            var at = 0; typed = typed ?? "";
            foreach (Match m in MarkupRx.Matches(typed))
            {
                Plain(typed.Substring(at, m.Index - at)); at = m.Index + m.Length; marks++;
                rx.Append(m.Value.StartsWith("<@") ? "@.+?" : m.Value.StartsWith("<#") ? "#?.+?" : ".*?");
            }
            Plain(typed.Substring(at));
            if (marks == 0 && emojis.Count == 0) return false;
            var hit = Regex.Match(v, rx + "$", RegexOptions.Singleline); if (!hit.Success) return false;
            for (var i = 0; i < emojis.Count; i++) { var g = hit.Groups["e" + i]; var (e, tone) = emojis[i]; if (g.Success && !(g.Value.EndsWith(tone) && EmojiCatalog.ByName(g.Value.Substring(0, g.Value.Length - tone.Length)) == e)) return false; }
            return true;
        }
        private static readonly Regex MarkupRx = new Regex(@"<a?:\w+:\d+>|<@[!&]?\d+>|<#\d+>");
        /// <summary>The box's value without Slate's placeholder characters (an empty box reads as a zero-width character + newline).</summary>
        private static string Bare(string v) => new string((v ?? "").Where(c => !char.IsControl(c) && !char.IsWhiteSpace(c) && (c < (char)0x200B || c > (char)0x200D) && c != (char)0x2060 && c != (char)0xFEFF).ToArray());

        /// <summary>A posted click gives `el` DOM focus (Discord's window keeps none); characters posted after it are typed there.</summary>
        private bool TypeInto(IntPtr h, AutomationElement el, string text)
        {
            // the characters queue behind the click and reach the renderer after its focus change (one ordered input stream); callers check the value
            if (el == null || !PostClick(h, el, "desktop focus " + el.ControlType)) return false;
            if (text.Length > 0) PostChars(h, text);
            return true;
        }

        /// <summary>Clears the editor by Backspace (Ctrl+A cannot be posted), types, Enter; done when the row shows the new text.</summary>
        private string Rewrite(IntPtr h, AutomationElement ed, string mid, string text, string ok)
        {
            try { NoModifier("desktop edit"); } catch (ModifierHeldException) { PostKey(h, VK_ESCAPE); throw; }   // the inline editor closes unchanged
            // a posted WM_KEYDOWN becomes Backspace via TranslateMessage, whose WM_CHAR joins the END of the queue — behind characters already
            // posted ("parity desktop 09002parity ") → type once the editor is empty
            AutomationElement Editor() { EditingRow(out var cur); return cur ?? ed; }
            if (!ClearBox(h, Editor)) { PostKey(h, VK_ESCAPE); return "editor-not-cleared"; }
            string why;   // the editor has the focus already; Escape closes it with whatever landed, the message untouched
            try { why = TypeText(h, Editor, text, focus: false); } catch (ModifierHeldException) { PostKey(h, VK_ESCAPE); throw; }
            if (why != null) { PostKey(h, VK_ESCAPE); return why; }
            PostKey(h, VK_RETURN);
            // Enter went to an editor holding exactly the new text: Discord took it, a read-back that differs is no refusal (the poll shows what it saved)
            return WaitFor(() => MessageOf(mid) is MessageInfo m && (m.Text == text || Markdown.SameText(text, m.Text)), 4000) ? ok : "ok(edit-sent)";
        }

        /// <summary>The message row holding an inline editor (an Edit inside a `chat-messages-` row), its id.</summary>
        private string EditingRow(out AutomationElement editor)
        {
            editor = null;
            foreach (var ed in _win.FindAllDescendants(_cf.ByControlType(ControlType.Edit)))
            {
                var walker = _uia.TreeWalkerFactory.GetRawViewWalker();
                for (var (a, i) = (walker.GetParent(ed), 0); a != null && i < 12; a = walker.GetParent(a), i++)
                    if (Id(a).StartsWith("chat-messages-")) { editor = ed; var p = Id(a).Split('-'); return p[p.Length - 1]; }
            }
            return null;
        }

        /// <summary>The row of what we just sent: our text under a real id (a just-sent row carries a nonce id, low 22 bits zero).</summary>
        private MessageInfo SentRow(string text)
        {
            MessageInfo row = null;
            WaitFor(() => (row = Messages().LastOrDefault(m => (Holds(m.Text, text) || Markdown.SentAs(text, m)) && ulong.TryParse(m.Id, out var v) && (v & 0x3FFFFF) != 0)) != null, 4000);
            return row;
        }

        /// <summary>By id in the raw view: visually hidden elements (`hiddenVisually_`, a11y descriptions) are not control elements, FindFirst misses them.</summary>
        private AutomationElement RawFind(string id)
        {
            var cr = new FlaUI.Core.CacheRequest { TreeScope = FlaUI.Core.Definitions.TreeScope.Element, TreeFilter = FlaUI.Core.Conditions.TrueCondition.Default };
            cr.Add(_uia.PropertyLibrary.Element.AutomationId);
            try { using (cr.Activate()) return _win.FindFirstDescendant(_cf.ByAutomationId(id)); } catch { return null; }
        }
        /// <summary>Discord's modals (role=dialog) are Windows inside the page.</summary>
        private AutomationElement[] Modals() { try { return _win.FindAllDescendants(_cf.ByControlType(ControlType.Window)); } catch { return new AutomationElement[0]; } }
        private static string Value(AutomationElement e) { try { return e != null && e.Patterns.Value.IsSupported ? e.Patterns.Value.Pattern.Value.Value : null; } catch { return null; } }

        /// <summary>
        /// Reaction pills = the reactions group's direct children (raw view) holding an emoji Image and a numeric count Text. The pill was a
        /// Button in a forum thread and a Group in a group DM (same Discord), the emoji/count one Group deeper than before; the add-reaction control has
        /// neither. Structure only: the pill's label names the emoji in words (localized).
        /// </summary>
        private List<AutomationElement> Pills(AutomationElement rx)
        {
            var out_ = new List<AutomationElement>(); if (rx == null) return out_;
            var walker = _uia.TreeWalkerFactory.GetRawViewWalker();
            for (var c = walker.GetFirstChild(rx); c != null; c = walker.GetNextSibling(c))
                if (c.FindFirstDescendant(_cf.ByControlType(ControlType.Image)) != null && Num(N(c.FindFirstDescendant(_cf.ByControlType(ControlType.Text)))) > 0) out_.Add(c);
            return out_;
        }
        /// <summary>The n-th channel-mention chip in a message (a discord.com/channels link; no href), the reply preview's chips skipped: Discord opens
        /// it, the poll follows. Done = the document path changed.</summary>
        public bool OpenMention(string messageId, int index)
        {
            if (!Ready()) return false;
            var li = Row(messageId); if (li == null) return false;
            bool IsChip(AutomationElement h) => HasToken(ClassOf(h), "channelMention");
            AutomationElement Chip()
            {
                try
                {
                    var reply = li.FindFirstDescendant(_cf.ByAutomationId("message-reply-context-" + messageId));
                    var skip = reply == null ? 0 : reply.FindAllDescendants(_cf.ByControlType(ControlType.Hyperlink)).Count(IsChip);   // the quote comes first
                    return li.FindAllDescendants(_cf.ByControlType(ControlType.Hyperlink)).Where(IsChip).Skip(skip).ElementAtOrDefault(index);
                }
                catch { return null; }
            }
            var before = DocumentPath();
            // a press right after the chip was scrolled into view is lost (the path stays, as on the web): pressed once more
            return Press(Chip(), "desktop mention " + index, () => DocumentPath() != before, 1200)
                || Press(Chip(), "desktop mention " + index + " again", () => DocumentPath() != before, 2000);
        }

        /// <summary>
        /// The message a reply quotes, when its preview holds no `message-content-<id>` (an attachment-only original: Discord's placeholder alone):
        /// the preview Button (`repliedTextPreview_`) pressed, Discord jumps there and wraps that row in `flash_ backgroundFlash_` (`FlashedRow`).
        /// The wrapper stays after the flash and UIA has no `data-flash`: only a wrapper on another row than before counts (a second reply to the
        /// row jumped to last names none). Null when none.
        /// </summary>
        public string ReplyTarget(string messageId)
        {
            if (!Ready()) return null;
            var li = Row(messageId); if (li == null) return null;
            AutomationElement Quote() { try { return li.FindAllDescendants(_cf.ByControlType(ControlType.Button)).FirstOrDefault(b => HasClass(b, "repliedTextPreview_")); } catch { return null; } }
            var before = FlashedRow(); string now = null;
            bool Jumped() => (now = FlashedRow()) != null && now != before;
            // a press right after the row scrolled into view is lost (as a mention chip's): pressed once more
            return Press(Quote(), "desktop reply preview", Jumped, 1500) || Press(Quote(), "desktop reply preview again", Jumped, 2000) ? now : null;
        }
        /// <summary>The row Discord jumped to last: a raw Group `flash_ backgroundFlash_` between the rows' List and that ListItem (the web DOM's
        /// wrapper; in UIA **spike**: never read live). Its message id, null without one.</summary>
        private string FlashedRow()
        {
            try
            {
                var id = ListItemIds().LastOrDefault(x => x.StartsWith("chat-messages-")); var row = id == null ? null : _win.FindFirstDescendant(_cf.ByAutomationId(id)); if (row == null) return null;
                var w = _uia.TreeWalkerFactory.GetRawViewWalker(); var list = w.GetParent(row); if (HasClass(list, "backgroundFlash_")) list = w.GetParent(list);
                for (var k = w.GetFirstChild(list); k != null; k = w.GetNextSibling(k))
                {
                    if (!HasClass(k, "backgroundFlash_")) continue;
                    var inner = w.GetFirstChild(k); var rid = inner == null ? "" : Id(inner);
                    return rid.StartsWith("chat-messages-") ? rid.Substring(rid.LastIndexOf('-') + 1) : null;
                }
            }
            catch { }
            return null;
        }

        /// <summary>
        /// The row's n-th hidden spoiler pressed (`spoilerContent_` + `hidden_`, a Button; the reply preview's skipped): Discord exposes a spoiler's
        /// text only once revealed. Done = one hidden spoiler fewer (a revealed one keeps `obscured`, drops `hidden_` and is no Button).
        /// </summary>
        public bool RevealSpoiler(string messageId, int index)
        {
            if (!Ready()) return false;
            var li = Row(messageId); if (li == null) return false;
            bool IsHidden(AutomationElement b) { var c = ClassOf(b); return HasClass(c, "spoilerContent_") && HasClass(c, "hidden_"); }
            List<AutomationElement> Hidden()
            {
                try
                {
                    var reply = li.FindFirstDescendant(_cf.ByAutomationId("message-reply-context-" + messageId));
                    var skip = reply == null ? 0 : reply.FindAllDescendants(_cf.ByControlType(ControlType.Button)).Count(IsHidden);
                    return li.FindAllDescendants(_cf.ByControlType(ControlType.Button)).Where(IsHidden).Skip(skip).ToList();
                }
                catch { return new List<AutomationElement>(); }
            }
            var all = Hidden();
            return Press(all.ElementAtOrDefault(index), "desktop spoiler " + index, () => Hidden().Count < all.Count, 2000);
        }

        /// <summary>
        /// The pill of `emoji` pressed: null when the row has none (a new reaction: React), "ok(toggle)" once your reactions on the row changed (that
        /// pill's you-flag flipped, or it went with your last one), else "toggle-unconfirmed". A second press right after reads this one's result first.
        /// </summary>
        public string ToggleReaction(string messageId, string emoji)
        {
            if (!Ready()) return null;
            var li = Row(messageId); if (li == null) return null;
            // the pill = a Button in message-reactions-<mid> whose Image is the emoji (its label names it in words: "heart, 1 reaction, …")
            var rx = li.FindFirstDescendant(_cf.ByAutomationId("message-reactions-" + messageId)); if (rx == null) { Log?.Invoke("desktop reaction " + emoji + ": no reactions"); return null; }
            AutomationElement Pill() { try { return Pills(li.FindFirstDescendant(_cf.ByAutomationId("message-reactions-" + messageId)) ?? rx).FirstOrDefault(x => N(x.FindFirstDescendant(_cf.ByControlType(ControlType.Image))) == emoji); } catch { return null; } }
            var b = Pill(); if (b == null) return null;
            var before = Mine(messageId);
            return Press(b, "desktop reaction " + emoji, () => Mine(messageId) is string now && now != before, 2000) ? "ok(toggle)" : "toggle-unconfirmed";
        }
        /// <summary>Your reactions on the row (the pills' you-flag: UIA Toggle), sorted and joined; null while the row is not rendered.</summary>
        private string Mine(string mid)
        {
            var m = MessageOf(mid);
            return m == null ? null : string.Join("|", m.Reactions.Where(r => r.Me).Select(r => r.Emoji).OrderBy(x => x, StringComparer.Ordinal));
        }
    }
}

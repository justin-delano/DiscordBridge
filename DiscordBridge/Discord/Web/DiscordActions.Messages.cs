using System.Linq;
using System.Threading.Tasks;
using Newtonsoft.Json;

namespace DiscordBridge
{
    /// <summary>Typing, sending and the message menu's actions (reply, react, edit, delete, pin), pins, new DMs.</summary>
    public sealed partial class DiscordActions
    {
        // ----- messaging -----
        /// <summary>
        /// Markdown is plain text. Newlines = Shift+Enter (CDP input is dispatched in order: no pacing). Done once the composer holds the text;
        /// autocomplete (:emoji / @name) steals Enter → closed first. False when the box never held the text (≤ 3 s).
        /// </summary>
        private async Task<bool> TypeAsync(string text, string target = null)
        {
            var lines = text.Replace("\r\n", "\n").Split('\n');
            for (var i = 0; i < lines.Length; i++)
            {
                if (i > 0) await _host.PressShiftEnterAsync();
                if (lines[i].Length > 0) await _host.InsertTextAsync(lines[i]);
            }
            var t = text.Replace("\r\n", "\n");
            var landed = await UntilJsAsync(target == null ? Scripts.ComposerTextIs(t) : Scripts.TextIs(target, t), 3000);
            await EscapeAsync(async () => await _host.EvalAsync(Scripts.AutocompleteOpen()) != "true", "autocomplete", 1, 500);
            return landed;
        }

        /// <summary>
        /// The channel the caller believes is open (`IDiscordBackend.Expect`), for actions on whatever the page shows: the plugin's view and the
        /// page disagree after an open that did not land, was cut, or went back to a conversation that itself never landed.
        /// </summary>
        public string ExpectedChannel;
        private sealed class BoxAt { public string rows { get; set; } public string path { get; set; } }
        /// <summary>Null while the page shows the expected channel: its path, and the rows of the message box's own chat when it has any (the old
        /// rows linger while the page switches); else the quoted refusal, the app's codes.</summary>
        private async Task<string> ElsewhereAsync()
        {
            var want = ExpectedChannel; if (want == null) return null;
            if (want == "") return "\"conversation-unknown\"";
            var at = await JsonAsync<BoxAt>(Scripts.ComposerChannel()) ?? new BoxAt();
            var shown = PagePath.BoxOf(at.path);
            if (shown == want && (at.rows == null || at.rows == want)) return null;
            Log?.Invoke("refused: the page shows " + (shown ?? "no conversation") + (at.rows != null && at.rows != shown ? " (rows of " + at.rows + ")" : "") + ", not " + want);
            return shown == null ? "\"conversation-unverified\"" : "\"conversation-changed\"";
        }
        /// <summary>
        /// Right before Enter: the page went to another conversation while the text was typed → nothing pressed. Discord keeps a draft per
        /// channel: the text is taken out of the box shown when it is there, else it stayed behind in the box left (`_stray`).
        /// </summary>
        private async Task<string> LeftAsync(string text)
        {
            var away = await ElsewhereAsync(); if (away == null) return null;
            if (string.IsNullOrWhiteSpace(text)) return away;
            var t = text.Replace("\r\n", "\n");
            if (await _host.EvalAsync(Scripts.ComposerTextIs(t)) == "true" && await _host.EvalAsync(Scripts.FocusComposer()) == "\"ok\"") { await _host.PressCtrlAAsync(); await _host.PressKeyAsync("Backspace", "Backspace", 8); }
            else _stray = (ExpectedChannel, t);
            return away;
        }
        private (string channel, string text) _stray;
        /// <summary>The box is empty — or held exactly the text of ours a switch mid-typing left as this channel's draft, taken out (a draft of the user's never is).</summary>
        private async Task<bool> BoxFreeAsync()
        {
            if (await _host.EvalAsync(Scripts.ComposerTextIs("")) == "true") return true;
            var s = _stray; if (s.text == null || s.channel != ExpectedChannel || await _host.EvalAsync(Scripts.ComposerTextIs(s.text)) != "true") return false;
            _stray = default;
            if (await _host.EvalAsync(Scripts.FocusComposer()) != "\"ok\"") return false;
            await _host.PressCtrlAAsync(); await _host.PressKeyAsync("Backspace", "Backspace", 8);
            Log?.Invoke("text of ours left in this box by a switch mid-typing taken out");
            return await UntilJsAsync(Scripts.ComposerTextIs(""), 1000);
        }

        public Task<string> SendMessageAsync(UserGesture g, string text) => Guard.Act(g, async () =>
        {
            if (string.IsNullOrWhiteSpace(text)) return "empty";
            var away = await ElsewhereAsync(); if (away != null) return away;
            var state = JsonConvert.DeserializeObject<ComposerState>(await _host.EvalAsync(Scripts.ComposerState())) ?? new ComposerState();
            if (!state.Editable) { Log?.Invoke("send refused: " + state); return "\"cannot-send:" + state.Reason + "\""; }
            // the box is the user's: a draft there (Discord keeps one per channel) would go along — never sent with it, nothing typed (as desktop)
            if (!await BoxFreeAsync()) { Log?.Invoke("send refused: the box holds a draft"); return "\"composer-has-draft\""; }
            var f = await _host.EvalAsync(Scripts.FocusComposer()); if (f != "\"ok\"") return f;
            // Enter only once the box holds exactly the text (as desktop): an Enter before slow typing landed sent nothing, the "box empty" check
            // passed before the text arrived, and the text stayed behind as a draft (regression run)
            if (!await TypeAsync(text))
            {
                Log?.Invoke("send: the box never held the text — not sent, taken out again");
                await _host.PressCtrlAAsync(); await _host.PressKeyAsync("Backspace", "Backspace", 8);
                return "\"typing-unconfirmed\"";
            }
            away = await LeftAsync(text); if (away != null) return away;
            await _host.PressEnterAsync();
            // sent = the composer emptied; an autocomplete that opened after the text landed took the Enter → close it, Enter again
            if (!await UntilJsAsync(Scripts.ComposerTextIs(""), 1500) && await _host.EvalAsync(Scripts.AutocompleteOpen()) == "true")
            {
                await EscapeAsync(async () => await _host.EvalAsync(Scripts.AutocompleteOpen()) != "true", "autocomplete", 1, 500);
                await _host.PressEnterAsync();
                if (!await UntilJsAsync(Scripts.ComposerTextIs(""), 1500)) { Log?.Invoke("send: the composer kept the text"); return "\"send-unconfirmed\""; }
            }
            Log?.Invoke("sent");
            // Discord renders a sent message only at the present: a chat left on older rows (a link jump, older pages) showed the send nowhere
            // (regression run: sent, never read) → back at the newest rows, as Discord's own client does on a send
            if (_scrolledUp || await _host.EvalAsync(Scripts.JumpToPresentShown()) == "true" || await _host.EvalAsync(Scripts.ChatViewingOlder()) == "true")
            { _scrolledUp = false; await PresentAsync(); }
            return "\"ok\"";
        });

        private bool _scrolledUp;
        /// <summary>
        /// A message that left the rendered range (older pages are read, then the chat scrolls back to the newest) is brought back by paging up
        /// at most 4 times; the action's end scrolls to the present again (`ScrollBackAsync`) so polling keeps seeing new messages.
        /// </summary>
        private async Task<bool> EnsureRenderedAsync(string messageId)
        {
            if ((await CenterAsync(Scripts.CenterOfMessage(messageId))).ok) return true;
            {   // a jump (a message link) leaves the chat away from the present (Discord's Jump To Present bar): newer messages render only
                // back there, paging up never reaches them
                var key = await _host.EvalAsync(Scripts.MessagesKey());
                if ((await _host.EvalAsync(Scripts.ScrollChatToBottom())).Contains("\"jumped\":true"))
                    await Wait.UntilAsync(async () => await _host.EvalAsync(Scripts.MessagesKey()) != key, 1500);
            }
            for (var i = 0; i < 4; i++)
            {
                if ((await CenterAsync(Scripts.CenterOfMessage(messageId))).ok) return true;
                var before = await _host.EvalAsync(Scripts.MessagesKey());
                if (!_scrolledUp) _newestBefore = JsonConvert.DeserializeObject<string>(await _host.EvalAsync(Scripts.NewestRendered()));
                await _host.EvalAsync(Scripts.ScrollChatToTop()); _scrolledUp = true;
                await Wait.UntilAsync(async () => await _host.EvalAsync(Scripts.MessagesKey()) != before, 2500);   // the older page rendered
            }
            var ok = (await CenterAsync(Scripts.CenterOfMessage(messageId))).ok;
            if (!ok) { Log?.Invoke("message not rendered (not within 4 pages up)"); await ScrollBackAsync(); }   // never left on the older pages (later reads saw them)
            return ok;
        }
        private string _newestBefore;
        private async Task ScrollBackAsync()
        {
            if (!_scrolledUp) return; _scrolledUp = false;
            await PresentAsync(_newestBefore);
        }
        /// <summary>
        /// Back at the newest rows. Paging up unloads them and Discord shows its Jump To Present bar a moment later (a check right away saw none and
        /// left the chat on old pages): each round reads the state, acts on it — the bar shown: a trusted press; else the scroller to its bottom —
        /// and waits for a readable change (the bar appears or goes, the newest rendered row changes). Done once no bar shows and the newest rendered
        /// row is `newest` (the one before paging) or newer; without `newest`, once no bar shows and the bottom brings nothing new. Capped at 6 s.
        /// </summary>
        // TODO: without `newest` and without the bar the 1.5 s below always runs out (nothing changes at the bottom of the loaded rows): callers
        // that know the newest row before they scroll pass it (`ReplyTargetAsync`); the rest (JumpToPresentAsync after an open) still pay it
        private async Task<bool> PresentAsync(string newest = null)
        {
            async Task<string> Newest() => JsonConvert.DeserializeObject<string>(await _host.EvalAsync(Scripts.NewestRendered())) ?? "";
            async Task<bool> Bar() => await _host.EvalAsync(Scripts.JumpToPresentShown()) == "true";
            var clock = System.Diagnostics.Stopwatch.StartNew();
            while (clock.ElapsedMilliseconds < 6000)
            {
                var now = await Newest(); var bar = await Bar();
                if (!bar && newest != null && Snowflake(now) >= Snowflake(newest)) return true;
                if (bar) await ClickStillAsync(Scripts.CenterOfJumpToPresent());
                else await _host.EvalAsync(Scripts.ScrollChatToBottom());
                var moved = await Wait.UntilAsync(async () => await Newest() != now || await Bar() != bar, 1500);
                if (!moved && !bar && newest == null) return true;   // at the bottom, nothing more loads (with `newest`: Discord shows its bar a moment later)
            }
            Log?.Invoke("present: not back at the newest rows within 6 s (bar " + await Bar() + ", newest " + await Newest() + " / " + newest + ")");
            return false;
        }
        private static ulong Snowflake(string id) => ulong.TryParse(id, out var v) ? v : 0;

        /// <summary>
        /// Back to the newest messages: Discord's Jump To Present bar when it shows (a link jump left the chat on an older window), then the
        /// scroller to its bottom. Done = the bar gone.
        /// </summary>
        public Task<bool> JumpToPresentAsync(UserGesture g) => Guard.Act(g, async () =>
        {
            _scrolledUp = false;
            if (!await PresentAsync()) return false;
            Log?.Invoke("present");
            return true;
        });

        /// <summary>The n-th channel-mention chip in a message's own content (a discord.com/channels link; no href): Discord opens it, the poll follows.
        /// Done = the page path changed.</summary>
        public Task<bool> OpenMentionAsync(UserGesture g, string messageId, int index) => Guard.Act(g, async () =>
        {
            if (!await EnsureRenderedAsync(messageId)) return false;
            var before = await _host.EvalAsync("location.pathname");
            if (!await ClickStillAsync(Scripts.CenterOfNth("#message-content-" + messageId + " .channelMention", index))) { Log?.Invoke("mention " + index + " of " + messageId + ": not found"); await ScrollBackAsync(); return false; }
            // TODO: that lost press is Discord's `pointerCover_` over the rows while the chat scrolls (seen for a reply's quote, `CenterOfReplyQuote`):
            // press the chip only where the hit test finds it and the 1.2 s wait for the second press goes
            // centering the chip scrolls the chat, and a press right after a scroll is lost (the chip stays, the path too): pressed once more
            var moved = await Wait.UntilAsync(async () => await _host.EvalAsync("location.pathname") != before, 1200)
                     || await ClickStillAsync(Scripts.CenterOfNth("#message-content-" + messageId + " .channelMention", index)) && await Wait.UntilAsync(async () => await _host.EvalAsync("location.pathname") != before, 2000);
            Log?.Invoke("mention " + index + " of " + messageId + (moved ? " opened" : ": the page did not move"));
            return moved;
        });

        /// <summary>
        /// The message a reply quotes, when its preview carries no id: an attachment-only original shows Discord's placeholder ("Click to see
        /// attachment") and nothing in the row names it. The preview pressed (`repliedTextPreview_`): Discord jumps there and flashes that row
        /// (`Scripts.FlashedRow`); the path stays. Null when no row flashed.
        /// </summary>
        public Task<string> ReplyTargetAsync(UserGesture g, string messageId) => Guard.Act(g, async () =>
        {
            var sw = System.Diagnostics.Stopwatch.StartNew(); var steps = "";
            void Mark(string what) { steps += " " + what + " " + sw.ElapsedMilliseconds; sw.Restart(); }
            if (!await EnsureRenderedAsync(messageId)) return null;
            Mark("rendered");
            var quote = Scripts.CenterOfReplyQuote(messageId);
            var newest = JsonConvert.DeserializeObject<string>(await _host.EvalAsync(Scripts.NewestRendered()));
            async Task<string> Flashed() => JsonConvert.DeserializeObject<string>(await _host.EvalAsync(Scripts.FlashedRow())) ?? "";
            var id = "";
            async Task<bool> Jumped() => (id = await Flashed()).Length > 0;
            await Wait.UntilAsync(async () => (await Flashed()).Length == 0, 5000);   // an earlier jump's flash would read as this one's
            Mark("unflashed");
            var ok = await ClickStillAsync(quote); Mark("pressed");
            ok = ok && await Wait.UntilAsync(Jumped, 1500); Mark("flash");
            if (!ok) { ok = await ClickStillAsync(quote) && await Wait.UntilAsync(Jumped, 2000); Mark("again"); }   // a far original is fetched first; a lost press is pressed once more
            // back at the newest rows inside this action: a jump within the loaded rows is one scroll (the newest row never left: no wait);
            // a far one leaves Discord's bar. `JumpToPresentAsync` after it cost 1.8 s: the 700 ms spacing + `PresentAsync`'s 1.5 s for a change
            await _host.EvalAsync(Scripts.ScrollChatToBottom()); await PresentAsync(newest); Mark("back");
            Log?.Invoke("reply preview of " + messageId + (ok ? " → " + id : ": no row flashed") + " [perf]" + steps);
            return ok ? id : null;
        });

        public Task<string> ReplyAsync(UserGesture g, string messageId, string text, bool ping = true) => Guard.Act(g, async () =>
        {
            if (string.IsNullOrWhiteSpace(text)) return "empty";
            // three replies from Playnite went out as plain messages while the log said "ok(reply)" — nothing checked that the
            // click armed the reply. Now: the reply bar must show before anything is typed, and the posted row must carry a reply preview.
            var h0 = await NumAsync(Scripts.ComposerFormHeight());
            var armed = false;
            for (var pass = 0; pass < 2 && !armed; pass++)
            {
                if (!await MessageMenuAsync(messageId, "message-reply")) { await ScrollBackAsync(); return "\"message-not-rendered\""; }
                armed = await UntilJsAsync(Scripts.ReplyArmed(h0), 800);
            }
            if (!armed) { Log?.Invoke("reply: the click did not arm a reply on " + messageId + "; nothing sent"); await ScrollBackAsync(); return "\"reply-not-armed\""; }
            if (!await PingAsync(ping)) { Log?.Invoke("reply: the mention switch did not take " + (ping ? "on" : "off") + "; nothing sent"); await CancelReplyAsync(); await ScrollBackAsync(); return "\"ping-not-set\""; }
            var f = await _host.EvalAsync(Scripts.FocusComposer()); if (f != "\"ok\"") { await ScrollBackAsync(); return f; }
            if (!await TypeAsync(text))
            {   // as a send: never Enter before the text is in the box
                Log?.Invoke("reply: the box never held the text — not sent, taken out again");
                await _host.PressCtrlAAsync(); await _host.PressKeyAsync("Backspace", "Backspace", 8); await CancelReplyAsync(); await ScrollBackAsync();
                return "\"typing-unconfirmed\"";
            }
            await _host.PressEnterAsync();
            var proof = false;
            proof = await Wait.UntilAsync(async () => JsonConvert.DeserializeObject<Newest>(await _host.EvalAsync(Scripts.NewestAfter(messageId))) is Newest n && n.found && n.reply, 1500);
            Log?.Invoke((proof ? "replied to " : "sent, but the newest row shows no reply preview: ") + messageId);
            await ScrollBackAsync();
            return proof ? "\"ok(reply)\"" : "\"sent-without-reply\"";
        });

        private sealed class PingSwitch { public bool found { get; set; } public bool on { get; set; } public bool ok { get; set; } public double x { get; set; } public double y { get; set; } }
        /// <summary>The reply bar's mention switch set to `want` (trusted click, then read back); true when there is none (a DM).</summary>
        /// <summary>
        /// The armed reply (server channel: its mention switch shows) canceled: after a click on the switch the first Escape only leaves the switch,
        /// so Escape until the switch is gone (≤ 3).
        /// </summary>
        internal async Task CancelReplyAsync()
        {
            async Task<bool> Gone() => !(JsonConvert.DeserializeObject<PingSwitch>(await _host.EvalAsync(Scripts.ReplyPing())) ?? new PingSwitch()).found;
            await EscapeAsync(Gone, "reply cancel", 3, 400);
        }
        internal async Task<bool> PingAsync(bool want)
        {
            async Task<PingSwitch> Read() => JsonConvert.DeserializeObject<PingSwitch>(await _host.EvalAsync(Scripts.ReplyPing())) ?? new PingSwitch();
            var s = await Read(); if (!s.found || s.on == want) return true;
            if (!s.ok) return false;
            await _host.ClickAtAsync(s.x, s.y);
            return await Wait.UntilAsync(async () => (await Read()).on == want, 800);
        }

        /// <summary>Your reactions on the row (emoji names), sorted and joined; null while it is not rendered.</summary>
        private async Task<string> MineAsync(string messageId)
        {
            try { var l = JsonConvert.DeserializeObject<System.Collections.Generic.List<string>>(await _host.EvalAsync(Scripts.MyReactions(messageId))); return l == null ? null : string.Join("|", l.OrderBy(x => x, System.StringComparer.Ordinal)); }
            catch (JsonException) { return null; }
        }
        /// <summary>Done for a reaction press: yours on the row differ from `before` (read before the press). Discord's pills update optimistically, so a
        /// second command right after this one starts from this one's result.</summary>
        private Task<bool> MineChangedAsync(string messageId, string before, int capMs = 2000) =>
            Wait.UntilAsync(async () => await MineAsync(messageId) is string now && now != before, capMs);

        public Task<string> ReactAsync(UserGesture g, string messageId, string emoji) => Guard.Act(g, async () =>
        {
            if (!await EnsureRenderedAsync(messageId)) return "\"message-not-rendered\"";
            var mine = await MineAsync(messageId);
            // at rest: a pill that just appeared (the reaction before this one) animates in, and a click on it then was lost
            var c = await CenterAsync(Scripts.CenterOfReaction(messageId, emoji)); if (c.ok && await StillAsync(Scripts.CenterOfReaction(messageId, emoji)) is Center at && at.ok) c = at;
            if (c.ok)
            {
                await _host.ClickAtAsync(c.x, c.y);
                var flipped = await MineChangedAsync(messageId, mine);
                Log?.Invoke("toggled existing reaction " + emoji + (flipped ? "" : " (unconfirmed)")); await ScrollBackAsync();
                return flipped ? "\"ok(toggle)\"" : "\"toggle-unconfirmed\"";
            }
            // new: the message menu's picker (same ids as Discord Desktop), search, then the one cell whose shortcodes hold exactly `:name:`
            // (a Unicode argument: the search's single usable cell) — never "the first result"
            var name = (emoji ?? "").Trim().Trim(':'); if (name.Length == 0) return "empty";
            // the "Add Reaction" submenu lists recent emoji by character (`message-add-reaction--<emoji>`): exact and word-free when it is there
            if (name.Any(ch => ch > 127) && await MessageMenuAsync(messageId, "message-add-reaction--" + name, "message-add-reaction"))
            {
                var added = await MineChangedAsync(messageId, mine);
                Log?.Invoke("reacted " + name + " on " + messageId + " (submenu" + (added ? ")" : ", unconfirmed)")); await CloseMenusAsync(); await ScrollBackAsync();
                return added ? "\"ok(submenu)\"" : "\"reaction-unconfirmed\"";
            }
            // the picker: a click on "Add Reaction" itself, once the menu is fully shown (CenterOfLayer); one more pass if it was swallowed
            var open = false;
            for (var pass = 0; pass < 2 && !open; pass++)
            {
                if (!await MessageMenuAsync(messageId, "message-add-reaction")) { await ScrollBackAsync(); return "\"message-not-rendered\""; }
                open = await UntilJsAsync(Scripts.PopoutOpen(PickerSearch), 1500);
                if (!open) await CloseMenusAsync();
            }
            if (!open) { await CloseMenusAsync(); await ScrollBackAsync(); return "\"picker-not-open\""; }
            // the picker gives focus to its first cell or its search box: click the search box, type once it holds the focus
            await ClickStillAsync(Scripts.CenterOfLayer(PickerSearch));
            var focused = await UntilJsAsync(Scripts.FocusedIs(PickerSearch), 900);
            if (!focused) { await CloseMenusAsync(); await ScrollBackAsync(); return "\"picker-not-focused\""; }
            var search = name.Any(ch => ch > 127) ? EmojiCatalog.ByChar(name)?.Name ?? name : name;   // the search matches names, never characters (😮 found nothing)
            await _host.InsertTextAsync(search);
            var cell = await StillAsync(Scripts.CenterOfPickerCell(search), 30);
            if (!cell.ok)
            {
                Log?.Invoke("react " + name + ": no exact cell; search=" + await _host.EvalAsync("(document.querySelector('#emoji-picker-tab-panel input')||{}).value") + " cell=" + await _host.EvalAsync(Scripts.CenterOfPickerCell(name)));
                await CloseMenusAsync(); await ScrollBackAsync(); return "\"emoji-not-found\"";
            }
            await _host.ClickAtAsync(cell.x, cell.y);
            await Wait.UntilAsync(async () => await _host.EvalAsync(Scripts.PopoutOpen(PickerSearch)) != "true", 1000);   // the pick closes the picker
            await CloseMenusAsync();
            var picked = await MineChangedAsync(messageId, mine);
            Log?.Invoke("reacted " + name + " on " + messageId + (picked ? "" : " (unconfirmed)"));
            await ScrollBackAsync();
            return picked ? "\"ok(picker)\"" : "\"reaction-unconfirmed\"";
        });

        /// <summary>Own messages only (the menu has no edit item otherwise): menu → inline editor → Ctrl+A → type → Enter.</summary>
        public Task<string> EditMessageAsync(UserGesture g, string messageId, string newText) => Guard.Act(g, async () =>
        {
            if (string.IsNullOrWhiteSpace(newText)) return "empty";
            if (!await MessageMenuAsync(messageId, "message-edit")) { await ScrollBackAsync(); return "\"edit-not-available (not your message, or not rendered)\""; }
            var editor = "li[id$=\"-" + messageId + "\"] [role=\"textbox\"][data-slate-editor=\"true\"]";
            // keys only once the editor holds focus (earlier keys went nowhere and left it open; a click as it opens is lost 1 time in 3 → again,
            // measured still each time), Enter only once it shows the new text
            var focused = false;
            for (var pass = 0; pass < 3 && !focused; pass++)
            {
                if (!await ClickStillAsync(Scripts.CenterOfLayer(editor))) { await _host.PressEscapeAsync(); await ScrollBackAsync(); return "\"inline-editor-not-found\""; }
                focused = await UntilJsAsync(Scripts.FocusedIs(editor), 600);
            }
            if (!focused) { await _host.PressEscapeAsync(); await ScrollBackAsync(); return "\"inline-editor-not-focused\""; }
            await _host.PressCtrlAAsync();   // CDP input is dispatched in order: the selection precedes the text
            await TypeAsync(newText, editor);
            var typed = await _host.EvalAsync(Scripts.TextIs(editor, newText)) == "true";
            if (!typed) { await _host.PressEscapeAsync(); await ScrollBackAsync(); return "\"edit-not-typed\""; }
            await _host.PressEnterAsync();
            var saved = false;
            // the row shows what the Markdown shows (text and formatting): Discord renders it, the raw text is never in the page
            saved = await Wait.UntilAsync(async () =>
            {
                var j = await _host.EvalAsync(Scripts.MessageRead(messageId));
                return j != null && j != "null" && Markdown.Same(newText, Newtonsoft.Json.JsonConvert.DeserializeObject<MessageInfo>(j));
            }, 2000);
            Log?.Invoke((saved ? "edited " : "edit not saved: ") + messageId);
            await ScrollBackAsync();
            return saved ? "\"ok(edit)\"" : "\"ok(edit-sent)\"";   // Enter went to an editor holding the new text: Discord took it
        });

        /// <summary>Discord shortcut: ArrowUp in an empty composer edits your last message.</summary>
        public Task<string> EditLastMessageAsync(UserGesture g, string newText) => Guard.Act(g, async () =>
        {
            var away = await ElsewhereAsync(); if (away != null) return away;
            var f =await _host.EvalAsync(Scripts.FocusComposer()); if (f != "\"ok\"") return f;
            const string anyEditor = "li[id^=\"chat-messages-\"] [role=\"textbox\"][data-slate-editor=\"true\"]";
            await _host.PressArrowUpAsync();
            if (!await UntilJsAsync(Scripts.FocusedIs(anyEditor), 1500)) return "\"edit-last-not-open\"";   // the inline editor opened with focus
            await _host.PressCtrlAAsync();
            await TypeAsync(newText, anyEditor); await _host.PressEnterAsync();
            return "\"ok(edit-last)\"";
        });

        /// <summary>Menu → Discord's confirm modal → its critical button. Irreversible.</summary>
        public Task<string> DeleteMessageAsync(UserGesture g, string messageId) => Guard.Act(g, async () =>
        {
            if (!await MessageMenuAsync(messageId, "message-delete")) { await ScrollBackAsync(); return "\"delete-not-available (not your message, or not rendered)\""; }
            if (!await ConfirmModalAsync("delete confirm")) { await _host.PressEscapeAsync(); await ScrollBackAsync(); return "\"confirm-failed\""; }
            Log?.Invoke("deleted " + messageId);
            await ScrollBackAsync();
            return "\"ok(delete)\"";
        });

        /// <summary>
        /// Pin/unpin through the message's context menu (a trusted right-click on the row's own content — a reply row also holds the quoted
        /// message's content id): `#message-pin` / `#message-unpin`, then the confirm modal's `actionBar_` primary button. Same ids as Discord Desktop.
        /// </summary>
        public Task<string> PinMessageAsync(UserGesture g, string messageId, bool pin) => Guard.Act(g, async () =>
        {
            if (!await MessageMenuAsync(messageId, pin ? "message-pin" : "message-unpin")) { await ScrollBackAsync(); return pin ? "\"pin-not-available (already pinned, or not rendered)\"" : "\"unpin-not-available (not pinned, or not rendered)\""; }
            var ok = await ConfirmModalAsync("pin confirm");
            if (!ok)
            {
                await _host.PressEscapeAsync(); await ScrollBackAsync(); return "\"confirm-failed\"";
            }
            // done once Discord shows it: the menu offers the opposite item (the confirm click alone was reported as success). The menu keeps the old
            // item for a moment and one look costs a right-click: 1.5 s held one look, still "Unpin" (regression runs) → 4 s, as desktop
            var done = await Wait.UntilAsync(() => MessageMenuAsync(messageId, pin ? "message-unpin" : "message-pin", click: false), 4000);
            Log?.Invoke((pin ? "pinned " : "unpinned ") + messageId + (done ? "" : " (unconfirmed)"));
            await ScrollBackAsync();
            return !done ? (pin ? "\"pin-unconfirmed\"" : "\"unpin-unconfirmed\"") : pin ? "\"ok(pin)\"" : "\"ok(unpin)\"";
        });

        /// <summary>
        /// Discord's "Mark Unread" (`#message-mark-unread`, the item only where the channel keeps read states; same id on Discord Desktop). Done
        /// once Discord's "new" divider (`#---new-messages-bar`) sits right before the row.
        /// </summary>
        public Task<string> MarkUnreadAsync(UserGesture g, string messageId) => Guard.Act(g, async () =>
        {
            if (!await MessageMenuAsync(messageId, "message-mark-unread")) { await ScrollBackAsync(); return "\"unread-not-available (no read state here, or not rendered)\""; }
            var done = await UntilJsAsync(Scripts.FirstUnreadIs(messageId), 1500);
            Log?.Invoke("marked unread at " + messageId + (done ? "" : " (unconfirmed)"));
            await ScrollBackAsync();
            return done ? "\"ok(unread)\"" : "\"unread-unconfirmed\"";
        });

        /// <summary>The message menu's `slot`-th quick reaction; done once your reactions on the row changed.</summary>
        public Task<string> QuickReactAsync(UserGesture g, string messageId, int slot) => Guard.Act(g, async () =>
        {
            if (!await EnsureRenderedAsync(messageId)) return "\"message-not-rendered\"";
            var before = await MineAsync(messageId);
            if (!await MessageMenuAsync(messageId, null, quickSlot: slot)) { await ScrollBackAsync(); return "\"quickreact-not-available (no quick reaction " + slot + ", or not rendered)\""; }
            var done = await MineChangedAsync(messageId, before);   // a quick reaction you already have adds nothing: unconfirmed
            Log?.Invoke("quick reaction " + slot + " on " + messageId + (done ? "" : " (unconfirmed)"));
            await ScrollBackAsync();
            return done ? "\"ok(quickreact)\"" : "\"reaction-unconfirmed\"";
        });

        private QuickReactRead _quick;
        private async Task<QuickReactRead> ReadQuickAsync()
        {
            QuickReactRead r = null;
            try { r = JsonConvert.DeserializeObject<QuickReactRead>(await _host.EvalAsync(Scripts.QuickReactRead())); } catch (JsonException ex) { Log?.Invoke("quick reactions: " + ex.Message); }
            if (r != null && (r.Slots.Count > 0 || r.Recent.Count > 0)) _quick = r;
            return r;
        }
        /// <summary>What the last message menu showed (`ReadQuickAsync`), once.</summary>
        internal QuickReactRead TakeQuickReactions() => System.Threading.Interlocked.Exchange(ref _quick, null);

        /// <summary>Harness: a message menu item, clicked, nothing after it (structure spikes: what it opens stays open).</summary>
        internal Task<bool> MenuItemAsync(string messageId, string itemId) => MessageMenuAsync(messageId, itemId);
        /// <summary>
        /// The message's context menu item by id (`message-reply|edit|delete|pin|unpin|add-reaction`), the same ids as on Discord Desktop: a trusted
        /// right-click on the row's own content (a reply row also holds the quoted message's content id), then the item once the menu stopped
        /// animating (measured without scrolling: a scroll under the menu closes it). False with the menu closed when the item is absent.
        /// `click` false: only whether the menu holds the item (the menu is closed again, unless `keep`). `itemId` null: any of its items.
        /// </summary>
        private async Task<bool> MessageMenuAsync(string messageId, string itemId, string viaSubmenu = null, bool click = true, int quickSlot = -1, bool keep = false)
        {
            if (!await EnsureRenderedAsync(messageId)) return false;
            await CloseMenusAsync();
            // the row's own content, else the row (a file-only message's content is empty), at a point no link, chip or attachment covers
            var row = "li[id$=\"-" + messageId + "\"]";
            var c = await StillAsync(Scripts.MenuPoint(row + " [id=\"message-content-" + messageId + "\"]", row));   // a scroll still settling under a fresh menu closes it
            if (!c.ok) return false;
            await _host.RightClickAtAsync(c.x, c.y);
            if (viaSubmenu != null)
            {   // a submenu opens on hover of its parent item (clicking the parent itself raced the submenu: no picker 1 time in 3)
                var parent = await StillAsync(Scripts.CenterOfLayer("#" + viaSubmenu));
                if (!parent.ok) { Log?.Invoke("menu: no " + viaSubmenu + " on " + messageId); await CloseMenusAsync(); return false; }
                await _host.HoverAtAsync(parent.x, parent.y);
            }
            if (quickSlot >= 0)
            {   // the slot's item id holds an emoji id or its index: known only from the menu itself
                if (!(await StillAsync(Scripts.CenterOfLayer("[id^=\"message-quickreact-\"]"))).ok) { Log?.Invoke("menu: no quick reactions on " + messageId); await CloseMenusAsync(); return false; }
                var slots = (await ReadQuickAsync())?.Slots;
                itemId = slots != null && quickSlot < slots.Count ? "message-quickreact-" + slots[quickSlot].Key : null;
                if (itemId == null) { Log?.Invoke("menu: no quick reaction " + quickSlot + " on " + messageId); await CloseMenusAsync(); return false; }
            }
            var item = await StillAsync(Scripts.CenterOfLayer(itemId == null ? "#message [id^=\"message-\"]" : Scripts.IdSel(itemId)));
            if (item.ok && quickSlot < 0) await ReadQuickAsync();   // the menu is open anyway: its quick reactions, in passing
            if (!item.ok)
            {
                Log?.Invoke("menu: no " + itemId + " on " + messageId + " (" + item.why + "; right-click at " + (int)c.x + "," + (int)c.y + "; menus: " + await _host.EvalAsync("[...document.querySelectorAll('[role=menu]')].map(m=>m.id+':'+m.querySelectorAll('[role^=menuitem]').length).join(' ')") + ")");
                await CloseMenusAsync(); return false;
            }
            if (!click) { if (!keep) await CloseMenusAsync(); return true; }
            await _host.ClickAtAsync(item.x, item.y);
            return true;
        }

        /// <summary>Discord's confirm modal (role=alertdialog; dialog kept for older builds): `actionBar_` > the `primary_` / `critical-primary_` button.</summary>
        private async Task<bool> ConfirmModalAsync(string what)
        {
            var button = Scripts.CenterOfLayer("[role=\"alertdialog\"] [class*=\"actionBar_\"] button[class*=\"primary_\"], [role=\"dialog\"] [class*=\"actionBar_\"] button[class*=\"primary_\"]");
            if (!await ClickStillAsync(button)) { Log?.Invoke(what + ": no confirm button"); return false; }
            // a group leave closes only once Discord's server answered (> 1.5 s once): ≤ 3 s, and one more press while the button still shows
            for (var i = 0; i < 2; i++)
            {
                if (await Wait.UntilAsync(async () => await _host.EvalAsync(Scripts.DialogOpen()) != "true", 3000)) return true;
                Log?.Invoke(what + ": still open after the press" + (i == 0 ? " — pressed again" : ""));
                if (i == 0) await ClickStillAsync(button);   // gone meanwhile: the wait above decides
            }
            return false;
        }

        public Task<bool> OpenPinsAsync(UserGesture g) => Guard.Act(g, () => ClickIconAsync("pins"));
        public Task ClosePopupAsync() => _host.PressEscapeAsync();
    }
}

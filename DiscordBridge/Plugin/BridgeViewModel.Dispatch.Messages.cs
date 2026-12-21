using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;

namespace DiscordBridge
{
    public sealed partial class BridgeViewModel
    {
        /// <summary>The open conversation: history, pins, mark read, messages, polls, reactions, presence and emoji. False when the verb is not one of them.</summary>
        private async Task<bool> DispatchMessagesAsync(Cmd cmd)
        {
            var b = cmd.B(); var verb = cmd.Verb; var arg = cmd.Arg; var parts = cmd.Parts; var a1 = cmd.A1; var a2 = cmd.A2; var notOn = cmd.NotOn;
            async Task<bool> can(Caps x) { var ok = await cmd.Can(x); b = cmd.B(); return ok; }
            switch (verb)
            {
                case "msgs.older": { var all = await b.OlderAsync(); _discordAway = true; if (all == null) HistoryDone = true; else { ShowMessages(all, true); _openedRead = true; } break; }   // read: the poll follows instead of holding the next page
                case "msgs.jump":
                {
                    var data = b;   // the jump pages the tier that shows the rows, whoever pressed
                    if (a1.StartsWith("reply:"))
                    {
                        // a quote without its message's id (an attachment-only original): Discord's own preview names it, pressed where message
                        // actions run (`Caps.Reply`: the web session in Auto with one account); the row keeps the id
                        var row = _shown.All.FirstOrDefault(m => m.Id == a1.Substring(6)); if (row == null || !await can(Caps.Reply)) break;
                        var to = row.ReplyId ?? await b.ReplyTargetAsync(row.Id);
                        if (string.IsNullOrEmpty(to)) { await b.JumpToPresentAsync(); Status = Failed(L("LOCDiscordBridge_Msg_JumpNotFound")); break; }
                        row.ReplyId = a1 = to;
                        // a row already shown is jumped to before Discord goes back to its newest messages (that way back took 1.6 s of a 3.5 s
                        // click); one to page for starts from there, as any jump
                        var shown = Messages.Any(m => m.Id == to);
                        if (shown) await JumpAsync(data, to);
                        await b.JumpToPresentAsync();
                        if (shown) break;
                    }
                    await JumpAsync(data, a1); break;
                }
                case "link.mention":
                    {   // Discord opens the chip's target; its path says where: another conversation is shown like an open, a message is jumped to (a forum: the follow)
                        if (!await can(Caps.MentionLinks)) break;
                        if (!int.TryParse(a2, out var chip) || !await b.OpenMentionAsync(a1, chip)) { Status = Failed(F("LOCDiscordBridge_Msg_NotFound", arg)); break; }
                        var at = System.Text.RegularExpressions.Regex.Match(await b.PathAsync() ?? "", @"^/channels/(@me|\d+)/(\d+)(?:/(\d+))?");
                        if (!at.Success) break;
                        var key = at.Groups[1].Value + "/" + at.Groups[2].Value;
                        var target = Channels.FirstOrDefault(c => c.Id == at.Groups[2].Value);
                        if (target != null && target.IsForum) break;
                        if (key != OpenConversation) await Opened(b, key, target, present: !at.Groups[3].Success);
                        if (!at.Groups[3].Success) break;
                        // Discord shows that message's window (and its Jump To Present bar) once it loaded: the path changes first (an open's read saw no rows yet)
                        var mid = at.Groups[3].Value; List<MessageInfo> rows = null; _discordAway = true;
                        if (await Wait.UntilAsync(async () => (rows = await b.MessagesAsync()).Any(m => m.Id == mid), 3000)) ShowMessages(rows, true, rendered: true);
                        await JumpAsync(b, mid);
                        break;
                    }
                case "msgs.present":
                    {   // Discord too: away from the present it renders (and the poll reads) only the older window
                        _discordAway = false;
                        if (await b.JumpToPresentAsync()) { DiscordBar(false); ShowMessages(await b.MessagesAsync(), true, rendered: true); } else Status = Failed(L("LOCDiscordBridge_Msg_PresentFailed"));
                        if (Messages.Count > 0) Jump(Messages[Messages.Count - 1]);
                        break;
                    }
                case "pins.show":
                    {   // a request (owner: like Discord's pins button): the stored pins at once, then the live read (desktop: Discord's popout), which any command cuts
                        var pinCh = SnowflakeChannel(OpenConversation); var c = _cache;
                        var stored = pinCh == null || c == null ? null : await Task.Run(() => c.Pins(pinCh));
                        ShowPins(stored ?? new List<MessageInfo>());   // never the last conversation's pins
                        var pins = b.Has(Caps.Pins) ? null : await b.PinnedAsync(); if (pins == null) { if (!await can(Caps.Pins)) break; pins = await b.PinnedAsync(); }   // desktop: the pins list Discord last sent (no popout)
                        if (pins != null)
                        {
                            ShowPins(pins);
                            if (pinCh != null && c != null) { var rows = pins.ToList(); Write(() => { c.Upsert(null, rows, CacheStore.Http); c.PutPins(pinCh, rows.Select(m => m.Id), DateTimeOffset.UtcNow.ToUnixTimeSeconds()); }); }
                        }
                        Status = (pins ?? stored) == null ? Failed(L("LOCDiscordBridge_Msg_PinsUnavailable")) : F("LOCDiscordBridge_Msg_PinnedCount", (pins ?? stored).Count); break;
                    }
                case "read.channel": if (await can(Caps.MarkRead) && !await b.MarkReadAsync(false)) Status = Failed(L("LOCDiscordBridge_Msg_MarkReadFailed")); break;
                case "read.server": if (await can(Caps.MarkRead) && !await b.MarkReadAsync(true)) Status = Failed(L("LOCDiscordBridge_Msg_MarkReadFailed")); break;
                case "msg.quickreact":
                    {   // <id>|<n>, or <n> on SelectedMessage
                        var bar = arg.IndexOf('|'); var mid = bar < 0 ? SelectedMessage?.Id : arg.Substring(0, bar);
                        if (mid == null) { Need("Message"); break; }
                        if (!int.TryParse(bar < 0 ? arg : arg.Substring(bar + 1), out var slot) || slot < 0 || slot > 3) { Status = Refused(F("LOCDiscordBridge_Msg_NotFound", arg)); break; }
                        if (!await can(Caps.NewReaction)) break;
                        Status = Reply(await b.QuickReactAsync(mid, slot)); await RefreshOpenMessagesAsync(b); break;
                    }
                case "msg.forward":
                    {   // <message>|<conversation key>[|text]
                        var p = arg.Split(new[] { '|' }, 3);
                        if (p.Length < 2 || p[0].Length == 0) { Status = Refused(F("LOCDiscordBridge_Msg_NotFound", arg)); break; }
                        if (!await can(Caps.Forward)) break;
                        var to = ForwardTargetFor(b, p[1]); if (to == null) { Status = Refused(F("LOCDiscordBridge_Msg_ForwardTargetUnknown", p[1])); break; }
                        Status = Reply(await b.ForwardAsync(p[0], to, p.Length > 2 ? p[2] : null));
                        if (Succeeded(Status)) ForwardSent(p[0]);
                        break;   // the tail poll reads a forward into the open conversation
                    }
                case "msg.spoiler":
                    {   // a spoiler read without text (Discord Desktop shows none while hidden): revealed in Discord, then read again
                        var spoilers = Messages.FirstOrDefault(x => x.Id == a1)?.Formats?.Where(s => s.Kind == "spoiler").OrderBy(s => s.At).ThenBy(s => s.Length).ToList();
                        if (spoilers == null || !int.TryParse(a2, out var n) || n < 0 || n >= spoilers.Count) { Status = Failed(F("LOCDiscordBridge_Msg_NotFound", arg)); break; }
                        if (spoilers[n].Length > 0) { Status = "ok(spoiler)"; break; }
                        if (!await b.RevealSpoilerAsync(a1, spoilers.Take(n).Count(s => s.Length == 0))) { Status = Failed(F("LOCDiscordBridge_Msg_NotFound", arg)); break; }
                        Status = "ok(spoiler)"; await RefreshOpenMessagesAsync(b); break;
                    }
                case "msg.unread": if (!await can(Caps.MarkUnread)) break; Status = Reply(await b.MarkUnreadAsync(arg)); await RefreshOpenMessagesAsync(b); break;

                case "msg.send":
                    {   // shown at once (Discord's "sending" look) and the box emptied; a refusal marks the row and gives the text back
                        var p = ShowSending(arg, null); ComposeText = "";
                        if (!await can(Caps.Send)) { Sent(p, null); if (ComposeText == "") ComposeText = arg; break; }
                        Status = Reply(await SendingAsync(() => b.SendAsync(arg), p, () => { if (ComposeText == "") ComposeText = arg; })); var ok = Succeeded(Status); Sent(p, Landed(ok));
                        if (ok) await RefreshOpenMessagesAsync(b); else if (ComposeText == "") ComposeText = arg;
                        break;
                    }
                case "msg.sendfiles": await SendFilesAsync(() => b, arg, can); break;
                case "msg.sendvoice": await SendVoiceAsync(() => b, can); break;
                case "msg.reply":
                    {
                        var p = ShowSending(a2, a1); var quoted = _composeTarget; var replying = Replying; var ping = ReplyPing; EndCompose(); ComposeText = "";
                        void Back() { if (ComposeText == "") ComposeText = a2; if (replying && !Composing && quoted != null) { SetCompose(ComposeKind.Reply, quoted); ReplyPing = ping; } }
                        if (!await can(Caps.Reply)) { Sent(p, null); Back(); break; }
                        Status = Reply(await SendingAsync(() => b.ReplyAsync(a1, a2, ping), p, Back)); var ok = Succeeded(Status); Sent(p, Landed(ok));
                        if (ok) await RefreshOpenMessagesAsync(b); else Back();
                        break;
                    }
                case "poll.vote": case "poll.unvote": case "poll.results": case "poll.back": await PollAsync(b, verb, a1, a2, can); break;
                case "poll.voters": await VotersAsync(b, false, a1, a2, can); break;
                case "reactors.more" when _votersOf > 0: await VotersAsync(b, true, null, "", can); break;
                case "msg.react":   // a pill already on the message toggles (desktop can); a new emoji needs the picker (web only)
                    a2 = PillFor(a1, a2);   // a picked :shortcode: of a reaction the message already has = that pill
                    if (!await can(_shown.All.Any(m => m.Id == a1 && m.Reactions.Any(x => x.Emoji == a2)) ? Caps.ToggleReaction : Caps.NewReaction)) break;
                    { var undo = Optimistic(a1, m => Toggle(m, a2, CustomEmoji)); _reactedId = a1; _reactedUntil = DateTime.UtcNow.AddMilliseconds(ReactedHoldMs); Status = Reply(await WithRollbackAsync(() => b.ReactAsync(a1, a2), () => { _reactedId = null; undo(); })); }
                    if (Succeeded(Status) && Reacting) EndCompose(); await RefreshOpenMessagesAsync(b); break;
                case "msg.edit": case "msg.editlast":
                    {   // the new text shows at once (marked edited), undone when Discord refused
                        if (!await can(Caps.Edit)) break;
                        var last = verb == "msg.editlast"; var text = last ? arg : a2;
                        var id = last ? _shown.All.LastOrDefault(m => m.Mine && !m.IsSystem)?.Id : a1;   // Discord edits your newest message: unknown → nothing shown early
                        var undo = Optimistic(id, m => { m.Text = text; m.Formats = Markdown.Parse(text); m.Edited = true; });
                        Status = Reply(await WithRollbackAsync(() => last ? b.EditLastAsync(text) : b.EditAsync(a1, text), undo));
                        if (Succeeded(Status)) { var inRow = EditingInRow; EndCompose(); if (last && !inRow) ComposeText = ""; }   // an edit in its row leaves the draft alone
                        await RefreshOpenMessagesAsync(b); break;
                    }
                case "status.set": case "status.custom": await PresenceAsync(can, () => b, verb, arg); break;
                case "emojis.list": await ListEmojisAsync(can, () => b); Status = F("LOCDiscordBridge_Msg_EmojisCount", EmojiBrowser.Count); break;
                case "emoji.category": EmojiSearch = ""; EmojiCategory = arg; break;
                case "stickers.list": await ListStickersAsync(can, () => b); Status = F("LOCDiscordBridge_Msg_StickersCount", Stickers.Count); break;
                case "sticker.pick": await SendStickerAsync(cmd, can); break;
                case "gif.pick": await SendGifAsync(cmd, can); break;
                case "emoji.favorite": case "emoji.unfavorite": case "sticker.favorite": case "sticker.unfavorite": case "gif.favorite": case "gif.unfavorite":
                    await FavoriteAsync(verb, a1, a2, can, () => b); break;
                case "msg.reactors": case "reactors.more":
                    {   // one reaction at a time; a message without reactions has no "View Reactions": nothing to ask Discord (the list reloads on every selection)
                        var more = verb == "reactors.more"; var mid = more ? _reactorsOf : a1; var emoji = more ? _reactorsTab : (a2.Length > 0 ? a2 : null);
                        if (string.IsNullOrEmpty(mid) || more && ReactorsDone) { Status = Failed(L("LOCDiscordBridge_Msg_ReactorsUnavailable")); break; }
                        var shown = ShownMessage(mid);
                        if (!more && ReactorsKept(mid, 0, emoji, shown)) { Status = F("LOCDiscordBridge_Msg_ReactorsCount", Reactors.Count); break; }
                        var counts = CountsOf(shown);
                        if (!more) { ReactorsFor(mid, 0, TabKey(mid, 0, emoji, shown)); ReactorsEmoji = emoji; }
                        var ask = _reactorsAsk;
                        if (!more && shown != null && shown.Reactions.Count == 0) { Status = F("LOCDiscordBridge_Msg_ReactorsCount", 0); break; }
                        if (!await can(Caps.Reactors)) break;
                        var page = await b.ReactorsAsync(mid, emoji, more ? Reactors.ToList() : null);
                        if (page == null) { if (!more) _reactorsFailed = mid + "|" + emoji; Status = Failed(L("LOCDiscordBridge_Msg_ReactorsUnavailable")); break; }
                        if (ask != _reactorsAsk) break;   // another message or tab was chosen meanwhile
                        foreach (var r in page) { if (string.IsNullOrEmpty(r.EmojiUrl)) r.EmojiUrl = Emoji.ImageOf(r.Emoji, CustomEmoji); Reactors.Add(r); }
                        if (page.Count > 0) ReactorsEmoji = page[0].Emoji;   // the modal's spelling of the tab (the first one when none was named)
                        if (!more) { _reactorsRead = counts; if (_reactorsTab == null) { _reactorsTab = ReactorsEmoji; MarkTabs(); } }
                        // done: the list holds the reaction's count, or a "more" found nobody new (people who removed theirs since)
                        ReactorsDone = more && page.Count == 0 || Reactors.Count > 0 && Reactors.Count >= Reactors[0].EmojiCount;
                        Status = F("LOCDiscordBridge_Msg_ReactorsCount", Reactors.Count); break;
                    }
                case "msg.pin": case "msg.unpin":
                    {   // Discord's message menu offers exactly one of pin/unpin: a stale Pinned list (SelectedPinned) is corrected by trying the other
                        if (!await can(Caps.Pin)) break;
                        var pin = verb == "msg.pin"; var m = _shown.All.FirstOrDefault(x => x.Id == arg); var before = Pinned.ToList();
                        void ShowPinned(bool on) { var at = Pinned.ToList().FindIndex(x => x.Id == arg); if (on && at < 0 && m != null) Pinned.Insert(0, m); else if (!on && at >= 0) Pinned.RemoveAt(at); }
                        ShowPinned(pin);   // at once; Discord's answer keeps or undoes it
                        Status = Reply(await WithRollbackAsync(async () =>
                        {
                            var code = await b.PinAsync(arg, pin);
                            if (Unquote(code).StartsWith(pin ? "pin-not-available" : "unpin-not-available")) { var other = await b.PinAsync(arg, !pin); if (Succeeded(other)) { code = other; pin = !pin; } }
                            return code;
                        }, () => Sync(Pinned, before, x => x.Id)));
                        if (Succeeded(Status)) { ShowPinned(pin);
                            var pc = SnowflakeChannel(OpenConversation); var c = _cache; var rows = Pinned.ToList();   // stored: a move back shows it without asking Discord
                            if (pc != null && c != null) Write(() => { c.Upsert(null, rows, CacheStore.Http); c.PutPins(pc, rows.Select(x => x.Id), DateTimeOffset.UtcNow.ToUnixTimeSeconds()); }); }
                        await RefreshOpenMessagesAsync(b); break;
                    }
                case "msg.delete":
                    if (!await can(Caps.Delete)) break; Status = Reply(await b.DeleteAsync(arg));
                    if (Status.Contains("ok(delete)") && _shown.Remove(arg)) { SyncMessages(new List<MessageInfo>()); if (_cache != null) Write(() => _cache.Delete(arg)); }
                    await RefreshOpenMessagesAsync(b); break;
                case "attachment.delete":
                    {   // Discord offers Remove only on your message that keeps other content; a lone attachment goes with its message (msg.delete)
                        var m = _shown.All.FirstOrDefault(x => x.Id == a1);
                        var at = m != null && int.TryParse(a2, out var n) && n >= 0 && n < m.Attachments.Count ? m.Attachments[n] : null;
                        if (at == null) { Status = NotFound("Attachment", arg); break; }
                        if (NotMine(m)) { Status = Refused(L("LOCDiscordBridge_Msg_AttachmentNotYours")); break; }
                        if (string.IsNullOrWhiteSpace(m.Text) && m.Attachments.Count < 2) { Status = Refused(L("LOCDiscordBridge_Msg_AttachmentOnlyContent")); break; }
                        if (!await can(Caps.RemoveAttachment)) break;
                        Status = Reply(await b.RemoveAttachmentAsync(a1, at));
                        if (Succeeded(Status))
                        {   // the shown row without it at once (Attachments raises: the row redraws), and the stored copy (an open shows it first)
                            m.Attachments = m.Attachments.Where(x => x != at).ToList();
                            for (var i = 0; i < m.Attachments.Count; i++) m.Attachments[i].Index = i;
                            if (_cache != null && OpenConversation != null && !OpenConversation.EndsWith("?")) Persist(OpenConversation, new List<MessageInfo> { m });
                        }
                        await RefreshOpenMessagesAsync(b);
                        break;
                    }
                default: return false;
            }
            return true;
        }
    }
}

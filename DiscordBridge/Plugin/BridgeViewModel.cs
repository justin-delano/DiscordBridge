using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Threading;
using Playnite.SDK;

namespace DiscordBridge
{
    /// <summary>
    /// Theme-facing state and the Run command. One DSL, two backends:
    ///   Data  = Discord Desktop when available, or the web session in Web mode / without Desktop.
    ///   Voice = Discord Desktop whenever it runs (the user's real audio session), else web.
    /// Commands run one at a time; desktop calls use their worker. Everything seen goes through CacheStore (search, instant reopen).
    /// </summary>
    public sealed partial class BridgeViewModel : INotifyPropertyChanged
    {
        private static readonly BridgeLog Logger = BridgeLog.Instance;      // discordbridge.log once the plugin opened it; silent in the dashboard and tests
        private readonly IDiscordBackend _web, _desktop;
        private readonly CacheStore _cache;
        private readonly IPlayniteAPI _api;
        private readonly DispatcherTimer _poll = new DispatcherTimer(DispatcherPriority.Normal) { Interval = TimeSpan.FromMilliseconds(DiscordBridgePlugin.Consts.PollMs) };   // a tick's awaits resume at its priority: Background waited behind Playnite's work (0.6 s median)
        private readonly SemaphoreSlim _queue = new SemaphoreSlim(1, 1);
        private MessagePager _shown;
        private string _openChannel;   // channel snowflake the shown rows belong to (from the key, else the first live rows)

        public BridgeViewModel(IDiscordBackend web, IDiscordBackend desktop, CacheStore cache, IPlayniteAPI api, int maxMessagesKept = 600)
        {
            _web = web; _desktop = desktop; _cache = cache; _api = api; MaxMessagesKept = maxMessagesKept;
            _shown = new MessagePager(maxMessagesKept);
            Run = new RelayCommand(p => { if (p is ItemAction a) Act(a); else { var _ = RunAsync(p as string); } }, p => CanRun((p as ItemAction)?.Command ?? p as string));
            ItemAction.Provider = ActionsFor;   // one view-model per plugin (the dashboard's harness: the last one made)
            _poll.Tick += async (s, e) => { if (!PollWaits) await RefreshLightAsync(); };   // a command polls when it is done; a timer poll queued behind it waited seconds
            // a command running: its own tail poll reads the result; re-armed so a change during it is not lost
            _settle.Tick += async (s, e) => { _settle.Stop(); if (!PollingEnabled) return; if (PollWaits) { _settle.Interval = Settle; _settle.Start(); return; } await RefreshLightAsync(); };
            Subscribe(desktop);
            Servers.CollectionChanged += (s, e) => { Where(e); N(nameof(UnreadServers)); N(nameof(HasUnread)); }; Dms.CollectionChanged += (s, e) => { Where(e); if (HasIncomingCall) { N(nameof(IncomingCallId)); N(nameof(IncomingCallName)); N(nameof(IncomingCallAvatar)); } }; Channels.CollectionChanged += (s, e) => Where(e);
            Pinned.CollectionChanged += (s, e) => Pins(); Posts.CollectionChanged += (s, e) => Where(e); ShareSources.CollectionChanged += (s, e) => N(nameof(CanGoBack)); Members.CollectionChanged += (s, e) => N(nameof(MembersShown));
            Messages.CollectionChanged += (s, e) => { ReactorsTabsFollow(e); UpdateCallRows(); FollowPlaying(); };
            ComposeAttachments.CollectionChanged += (s, e) => N(nameof(HasComposeAttachments));
            QuickReactions.CollectionChanged += (s, e) => N(nameof(HasQuickReactions));
            Members.CollectionChanged += (s, e) => PaintNew(e); Channels.CollectionChanged += (s, e) => PaintNew(e);   // learned role colors (NameColors)
        }

        public int MaxMessagesKept { get; }

        // ---------- DSL ----------
        //  Lists:     refresh | dms.list | dms.more | channels.more | members.more | members.show | members.hide (Discord's member list toggle; shown = Members polled live) | posts.more | friends.list[:online|all|pending|blocked|add] (bare = the tab shown; add = the Add Friend form, no read) | friends.more (the tab shown) | channels.above | dms.above | members.above | friends.above (one step up Discord's scrolled list, laid over the rows shown; *TopDone at its top)
        //  Emoji:     emojis.list (the browser: shipped catalog + stored server emojis, then the web picker at most every ServerEmojisMinutes) | emoji.category:<key> (favorites / recent = Discord's Favorites / Frequently Used as stored, shown while not empty) | emoji.pick:<character or server emoji id> (reacts to the message of compose.react, else goes into ComposeText at ComposeCaret) | emoji.favorite|emoji.unfavorite:<character or server emoji id> (Discord's picker menu: Favorite / Unfavorite Emoji; shown at once, Discord stores it 10–45 s later)
        //  Stickers:  stickers.list (the sticker list: this account's stored read or Discord's packs from the HTTP caches, then the tier's read at most every StickersMinutes — web: the message box's picker; desktop: the app's picker for server packs when the view has a message box, plus Discord's packs from the caches; a read replaces only the servers it lists) | sticker.favorite|sticker.unfavorite:<sticker id> (the sticker picker's menu) | sticker.pick:<sticker id> (sends it alone into the open conversation through Discord's picker; exact id, a server's sticker outside it needs Nitro; refused while the message box holds a draft)
        //  GIFs:      gifs.list[:<query>] (Gifs: the plugin's own search of Klipy's website — Discord's GIF provider — off-screen, no Discord, never queued, Tenor's website when Klipy shows none; the query becomes GifSearch, empty = Klipy's trending GIFs) | gifs.more (the next results) | gifs.tab:<search|favorites> (our state: the search, or Discord's favorite GIFs as the data tier's account stored them; a search goes back to the search) | gif.favorite|gif.unfavorite:<message id>[|<n>] (Discord's star on the n-th media of a shown message, 0 = first) | gif.unfavorite:<id of a Favorites GIF> (its star in Discord's GIF picker, Favorites view) | gif.pick:<gif id> (its klipy.com or tenor.com link alone into the open conversation, as Discord's GIF picker sends it; the reply in progress takes it; the draft stays)
        //  Reactions: msg.reactors[:id[|emoji]] (who reacted with that emoji, else the first; Discord's "View Reactions"; first page) | reactors.more (next page of the same reaction)
        //  Open:      guild.open[:id] | ch.open[:g/c] | category.toggle:g/id (expand/collapse a channel group in Discord; the list shows what Discord renders) | folder.toggle:<folderId> (open/close a server folder in Discord; Servers shows its servers while open) | post.open[:g/id] (full view, as a sidebar link or a search) | post.side[:g/id] (beside its forum, as Discord's card press: the forum's cards stay, PostBeside) | post.full (the post beside its forum in full view: Discord's panel title) | post.close (the post beside its forum closed: the forum alone) | dm.open[:id] | friend.open[:userId] | dm.start[:username | name1,name2 (group DM)] | dm.creategroup[:name1,name2] | member.dm | friend.add[:username] (Discord's Add Friend form; else AddFriendName) | newdm.load[:live] (bare = the list's own load: on the app the stored list; live = Discord's Friends page, as the popout opening) | newdm.tick[:friendId] (bare = untick all; our state) | newdm.create (ticked: one = dm.start, several = dm.creategroup) | dm.close[:dm] (a 1:1 DM leaves the list; Discord's Close DM) | dm.leave[:dm] (a group DM: Discord's Leave Group + its confirm) | dm.add[:dm][|name1,name2] (adds people by username; a 1:1 DM makes a new group and opens it; bare = SelectedDm, else the open DM, with StartDmName) | dm.remove[:dm]|<username> (the group owner removes a member; bare = SelectedMember from SelectedDm, else the open group)
        //  Rows:      dm.call:<dm> | friend.call:<userId> | user.call:<username> (open the DM, then voice.call) | dm.read:<dm> | ch.read:g/c | guild.read:<id> (open, then mark read) | clip.copy:<text> | link.open:<url> (a discord.com/channels link opens that conversation [and jumps to the message], other http(s) the default browser) | poll.tick:<message>|<n> (our state: ticks/unticks answer n for the next vote) | poll.vote:<message>[|n,n] (the ticked answers, else these; Discord's Vote) | poll.unvote:<message> (Remove Vote) | poll.results:<message> | poll.back:<message> (Discord's Show results / Go back to vote, on the data tier) | poll.voters:<message>[|n] (who voted for answer n, else the first: Discord's voters dialog, in the Reactors popout; reactors.more pages) | link.mention:<message>|<n> (presses the message's n-th channel-mention chip: Discord renders a discord.com/channels link as one, without its URL; the poll follows) | msg.spoiler:<message>|<n> (the message's n-th spoiler: one read without text — Discord Desktop shows none while hidden — is revealed in Discord, then read)
        //  Compose:   compose.reply[:id] | compose.edit[:id] (fills ComposeText; nothing selected: your last message) | compose.react[:id] (the next emoji.pick) | compose.forward[:id] (opens the Forward popout: ForwardDestinations, filtered by ForwardQuery) | forward.pick:<@me/dm | g/c> (chooses where to; again = unchoose; our state only) | compose.cancel — id defaults to SelectedMessage; a parameterless msg.send finishes the reply / edit | compose.format:<bold|italic|underline|strike|code|spoiler|quote> (Discord's formatting toolbar over ComposeText at ComposeCaret + ComposeSelection: wraps it in the Markdown markers, unwraps when they surround it; nothing selected: the markers at the caret)
        //  Files:     attach.pick (the file dialog; Playnite's) | attach.add:<path>[|<path>…] | attach.remove:<n> (0-based) | attach.clear — ComposeAttachments, our state only, ≤ MaxUploads; a parameterless msg.send sends them with ComposeText (msg.sendfiles[:text]: the staged files and that text)
        //  Voice:     voicemsg.record (the default microphone, the plugin's player: RecordingVoice, RecordingTime, RecordingBars) | voicemsg.cancel | voicemsg.done (ends it, the clip staged in ComposeAttachments: text and other files go with it) — our state only; msg.sendvoice (also a parameterless msg.send while recording) sends the clip as voice-message.m4a, an audio file (Caps.Attach); another conversation cancels it
        //  Messages:  msg.send[:text] | msg.reply:id|text | msg.react:id|emoji | msg.edit:id|text | msg.editlast[:text] | msg.delete[:id] | attachment.delete:id|n (Discord's Remove Message Attachment on attachment n, 0-based, of your message that keeps other content) | msg.pin[:id] | msg.unpin[:id] (each falls back to the other when Discord's menu offers only that one) | msgs.older | msgs.jump[:id | :reply:id] (to a message, paging older ≤ Consts.JumpPagesMax pages; no id: the one SelectedMessage replies to; reply:id = the one message id quotes, asked of Discord by its reply preview) | msgs.present (back to the newest) | pins.show | read.channel | read.server | msg.forward[:<id>|<@me/dm | g/c>[|text]] (Discord's Forward: its modal's one row for that conversation, by id on web, by exact label on desktop; bare = the Forward popout's: compose.forward's message, ForwardTo, ForwardText) | msg.quickreact:[id|]<n> (Discord's quick reaction n, 0-3 in menu order; no id: SelectedMessage; QuickReactions lists the known ones) | msg.unread[:id] (Discord's Mark Unread: its "new" divider moves before that message)
        //  Threads:   thread.open:<message> (presses the thread box under that message: Discord's side panel, then its full view; opens the thread like a channel) | threads.list | threads.more (Discord's Threads popout of the open channel → Threads; more = one page further down) | thread.pick:<name> (presses the popout's row with exactly that name)
        //  Voice:     voice.join[:g/c] | voice.joinhere (join VoiceElsewhere, the room you are in on another device: Discord moves the call here) | voice.call | voice.videocall (call, then camera on) | voice.answer (join the call that waits: HasIncomingCall) | voice.dismiss (decline it) | voice.leave | voice.mute[:on|off] | voice.deafen[:on|off] | voice.camera[:on|off] (the call's conversation must be open: the call bar holds the button) | voice.share[:<source id>] (no id: open the picker, list ShareSources) | voice.sharecancel (close the picker unshared) | voice.stopshare | voice.shareaudio[:on|off] | voice.users | voice.watch[:<username>] (Discord's Watch Stream; bare = the first not watched; VideoFeeds; a name no tile carries = that LIVE occupant's profile card, which joins the room) | voice.usermute:<name>[|on|off] (your own Mute of that person in your call / voice channel; bare = flip) | voice.uservolume:<name>[|n|+n|-n] (their volume for you, 0–100 = Discord's 0–200 halved; bare = read) — Discord's right-click menu on them, by the exact name the call shows; not yourself
        //  Soundboard: voice.sounds (Sounds: this account's stored read or Discord's own sounds from the HTTP cache, then the voice tier's picker read while in voice at most every SoundsMinutes) | voice.sound:<sound id> (Discord plays it in the call through its picker, never Preview; a Nitro-locked one is refused) | audio.soundboardvolume[:n|+n|-n] (the picker's Soundboard Volume, 0-100)
        //  Video:     video.focus[:<feed id>] (that video large, in Discord too; the focused one's id or bare = the grid; FocusedVideo, VideoStrip) | video.expand[:on|off] (the call view fills the chat; our state)
        //  Media:     media.play:<message>|a<n> (video, audio file or voice message attachment n) | media.play:<message>|e<n> (YouTube embed n) — inline, the plugin's own hidden player (PlayingMedia, the item's Playback) | media.pause | media.resume | media.toggle | media.seek:<seconds> | media.volume:<0-100> | media.mute[:on|off] | media.fullscreen[:on|off] (Playnite's monitor; MediaFullscreenChanged → MediaWindow) | media.rate[:<x>] (bare: the next of Discord's voice-message speeds) | media.stop
        //  Presence:  status.set:<online|idle|dnd|invisible> (Discord's status submenu, no end; bare = says the current one) | status.custom[:text] (the custom status text, "Don't clear", its emoji kept; bare or empty = clear it)
        //  Audio:     audio.devices[:camera] | audio.input[:name] | audio.output[:name] | audio.camera[:name] | audio.involume[:n|+n|-n] | audio.outvolume[:n|+n|-n]
        //  History:   search[:text] | history.list | history.open[:conversationId] | history.clear | history.show[:conversationId] (HistoryMessages: its stored rows, read-only; bare = HistoryKey again, else SelectedConversation) | history.more (older stored rows)
        //  Find:      find.<dm|friend|server|channel|member|post|history|share|emoji|all|startdm>:<text> (suggestions from local lists, nothing sent) | find.<scope>.pick[:n] (runs suggestion n's verb)
        //  Windows:   discord.open | discord.close | discord.settings | plugin.settings (this plugin's Playnite settings page) | desktop.show | desktop.hide | health | diagnostics.save (a support zip next to the log: DiagnosticsPath)
        //  Panels:    panel.<pins|threads|search|emoji|gifs|stickers|reactors|settings|friends|notifications|newdm>[:on|off] (bare = flip; our state only: PinsShown…; one popout at a time, friends = the Friends page)
        //             panel.share[:on|off] = voice.share (open the picker) / voice.sharecancel (ShareShown) | share.tab:<windows|screens> (ShareSources shows that tab)
        //  Notify:    notify.seen (UnseenNotifications = 0) | notify.clear | notify.open[:n] (opens what Notifications[n] is about; a ringing call: answers) | notify.dismiss[:n] — our state only, n defaults to 0
        //  Mute:      mute.set:<g/c | g/<category> | g | @me/dm>[|15m|1h|3h|8h|24h|forever|off] (Discord's Mute / Unmute on that row's menu; bare = read)
        //             | notifications.level:<g/c | g/<category> | g>[|default|all|mentions|nothing] (Notification Settings; bare = read; a server has no default)
        //             | notifications.flag:<g>|<hide-muted|suppress-everyone|suppress-roles|suppress-highlights|mute-events|mobile-push>[|on|off] (bare = flip)
        //             — rows' Muted / NotifyLevel / a server's NotifyFlags[key] follow; right-click on a channel, category, server or DM offers them
        //  Back:      nav.back (re-opens the server / channel / DM / post opened before the current one; CanGoBack)
        //  Selection: select.<server|channel|voice|dm|friend|post|member|message|hit|conversation|input|output|camera>:<id|name>
        //  Parameterless forms use the running selection and the *Box texts. Text is Discord markdown; <@userId> mentions.
        public Task RunAsync(string cmd) => Work(() => RunCoreAsync(cmd));
        private async Task RunCoreAsync(string cmd)
        {
            if (string.IsNullOrWhiteSpace(cmd)) return;
            var sep = cmd.IndexOf(':'); var verb = sep < 0 ? cmd : cmd.Substring(0, sep); var arg = sep < 0 ? "" : cmd.Substring(sep + 1);
            if (verb == "panel.share")
            {   // the share popout is Discord's picker: opening it opens (reads) the picker, closing it cancels the picker
                var on = arg == "on" || arg != "off" && !ShareShown;
                if (on == ShareShown) return;
                cmd = verb = on ? "voice.share" : "voice.sharecancel"; arg = "";
            }
            if (verb == "clip.copy") { Copy(arg); return; }
            if (verb == "link.open") { await OpenLinkAsync(arg); return; }
            if (Chains.TryGetValue(verb, out var chain))
            {   // two commands, each queued and reported on its own; the second only when the open worked
                var open = chain.open + ":" + arg; await RunAsync(open);
                if (LastCommand == open && LastResult == "ok") await RunAsync(chain.then);
                return;
            }
            if (verb == "notify.open") { await OpenNotificationAsync(arg); return; }   // runs the notification's own command, reported on its own
            if (verb == "newdm.create") { await NewDmCreateAsync(); return; }   // runs dm.start / dm.creategroup, reported on its own
            if (verb.StartsWith("compose.") || verb.StartsWith("panel.") || verb.StartsWith("notify.") || verb.StartsWith("attach.") || verb == "poll.tick" || verb == "newdm.tick" || verb == "forward.pick" || verb == "share.tab" || verb == "gifs.tab" || verb == "video.expand")
            {   // our state only: never queued behind a running command (whose outcome stays its own)
                var keep = _outcome; _outcome = null;
                if (verb == "share.tab") ShareTab(arg); else if (verb == "gifs.tab") GifTab(arg); else if (verb == "video.expand") ExpandCall(arg); else if (verb == "poll.tick") Tick(arg); else if (verb == "newdm.tick") NewDmTick(arg); else if (verb == "forward.pick") ForwardPick(arg); else if (verb.StartsWith("attach.")) Uploads(verb, arg); else if (verb.StartsWith("notify.")) NotifyVerb(verb.Substring(7), arg); else if (verb.StartsWith("panel.")) Panel(verb.Substring(6), arg); else { Compose(verb, arg); PanelsFollow(verb, arg); }
                LastCommand = cmd; LastResult = _outcome ?? "ok"; _outcome = keep; return;
            }
            if (verb == "video.focus")
            {   // ours at the click, Discord through one driver aiming at the newest click (BridgeViewModel.Video.cs): never queued, never dropped
                var r = await FocusClickAsync(arg); LastCommand = cmd; LastResult = r; return;
            }
            if (verb == "voicemsg.record" || verb == "voicemsg.cancel" || verb == "voicemsg.done")
            {   // the plugin's own recorder: no Discord, never queued (the send, msg.sendvoice, is a Discord action)
                var keep = _outcome; _outcome = null; var r = await VoiceMessageAsync(verb); LastCommand = cmd; LastResult = _outcome ?? r; _outcome = keep; return;
            }
            if (verb == "gifs.list" || verb == "gifs.more")
            {   // the plugin's own GIF search: Klipy's website (Tenor's as the fallback), no Discord, never queued (the pick, gif.pick, is a Discord send)
                var keep = _outcome; _outcome = null; var r = await GifsAsync(verb, arg); LastCommand = cmd; LastResult = _outcome ?? r; _outcome = keep; return;
            }
            if (verb.StartsWith("media."))
            {   // the plugin's own player: no Discord, never queued
                var r = await MediaAsync(verb, arg); LastCommand = cmd; LastResult = r; return;
            }
            if (verb == "diagnostics.save")
            {   // reads only, also with no Discord at all (that is often the question): never queued behind a command
                var keep = _outcome; _outcome = null;
                try { DiagnosticsPath = await SaveDiagnosticsAsync(); Status = F("LOCDiscordBridge_Msg_DiagnosticsSaved", DiagnosticsPath); }
                catch (Exception ex) { Status = Failed(F("LOCDiscordBridge_Msg_Failed", verb, ex.Message)); Logger.Error(ex, "[bridge] diagnostics"); }
                LastCommand = cmd; LastResult = _outcome ?? "ok"; _outcome = keep; return;
            }
            if (verb == "history.show" || verb == "history.more")
            {   // the store only: never queued behind a command (whose outcome stays its own)
                var keep = _outcome; _outcome = null;
                await HistoryAsync(verb, arg);
                LastCommand = cmd; LastResult = _outcome ?? "ok"; _outcome = keep; return;
            }
            PanelsFollow(verb, arg);
            if (verb == "msgs.jump" && Messages.FirstOrDefault(m => m.Id == arg) is MessageInfo there)
            {   // a row already shown: the list's own scroll, no Discord, never queued (reply clicks sat up to 3.8 s behind an older page)
                Jump(there); LastCommand = cmd; LastResult = "ok"; return;
            }
            var steps = new BridgeLog.Steps();   // from the click: queue wait included
            var cut = new CancellationTokenSource();
            var aimed = _open;   // the conversation on screen at the press
            using var shutdown = _lifetime.Token.Register(cut.Cancel);
            var queued = !await _queue.WaitAsync(0);
            if (queued && cmd == _running) { Logger.Debug("[bridge] " + BridgeLog.Command(cmd) + " dropped (already running)"); return; }   // a repeated click must not toggle twice
            // a list load already waiting gives the same answer: an open that changes OpenConversation twice (label: → id) queued pins.show twice
            if (queued && Loads.Contains(cmd) && !_waiting.Add(cmd)) { Logger.Debug("[bridge] " + BridgeLog.Command(cmd) + " dropped (already queued)"); return; }
            Cut(cmd, verb, cut);
            var quiet = cmd == MirrorCmd || cmd == ServersFollowCmd;   // background work of our own: never shown as the user's command
            // the poll's own empty-list refresh waits unannounced: its "busy" replaced a running dm.add's failure in Status
            var announce = !quiet && cmd != _unannounced; if (cmd == _unannounced) _unannounced = null;
            if (queued)
            {
                if (announce) Status = F("LOCDiscordBridge_Msg_Busy", cmd);
                var volumeOf = WaitForNewerVolume(verb, arg, cut);
                try { await _queue.WaitAsync(_lifetime.Token); }
                catch (OperationCanceledException) when (_stopping) { Uncut(cut); return; }
                finally { _waiting.Remove(cmd); StopWaitingVolume(volumeOf, cut); }
                if (cut.IsCancellationRequested) { Uncut(cut); _queue.Release(); Logger.Info("[bridge] " + BridgeLog.Command(cmd) + " ⇒ superseded (never started)"); return; }
            }
            Busy = true; _running = cmd; _outcome = null; Pending = cmd; _steps = steps; steps.Mark("queue");
            Abort.Current = cut.Token; Abort.IsPoll = false;   // polls replace this token with their lifetime token
            var running = F("LOCDiscordBridge_Msg_Running", verb); if (quiet) running = Status; else Status = running;   // never leave an older command's error on screen
            var total = Logger.Span(verb + " total"); var superseded = false;
            try
            {
                if (Aimed(verb) && aimed.Key != _open.Key) { Logger.Info("[bridge] " + verb + " refused: pressed in " + (aimed.Key ?? "none") + ", " + (_open.Key ?? "none") + " is open now"); Status = WrongConversation(); return; }
                if (verb.StartsWith("select.")) { Status = Select(verb.Substring(7), arg) ? F("LOCDiscordBridge_Msg_Selected", verb.Substring(7)) : Failed(F("LOCDiscordBridge_Msg_NotFound", arg)); return; }
                if (arg == "" && !FillFromSelection(ref verb, ref arg)) return;
                if (verb == "discord.open" || verb == "discord.close") { OpenDiscordRequested?.Invoke(verb == "discord.open"); return; }
                if (verb == "discord.settings") { OpenSettingsRequested?.Invoke(); return; }
                if (verb == "plugin.settings") { OpenPluginSettingsRequested?.Invoke(); return; }
                if (verb == "desktop.show" || verb == "desktop.hide") { _desktop?.ShowWindow(verb == "desktop.show"); DesktopShown = verb == "desktop.show" && _desktop != null; return; }   // the next poll reads the window
                if (verb == "voice.shareaudio") { ShareAudioToggle(arg); return; }
                // a pick becomes its item's verb (emoji.pick, history.open, dm.open…), handled below like a typed one
                if (verb.StartsWith("find."))
                {
                    var next = FindVerb(verb, arg); if (next == null) return;
                    sep = next.IndexOf(':'); verb = sep < 0 ? next : next.Substring(0, sep); arg = sep < 0 ? "" : next.Substring(sep + 1);
                }
                if (verb == "search") { await SearchAsync(arg); return; }
                if (verb == "emoji.pick")
                {
                    var emoji = PickEmoji(arg); if (emoji == null) return;
                    if (!Reacting) { InsertEmoji(emoji); return; }
                    verb = "msg.react"; arg = _composeTarget.Id + "|" + emoji.Shortcode; ShowPanel("emoji", false);   // Discord's picker closes on a reaction
                }
                if (verb == "history.list") { await ListHistoryAsync(); return; }
                if (verb == "history.clear") { await ClearHistoryAsync(); return; }
                if (verb == "history.open") { var open = CacheStore.OpenCommandFor(arg); if (open == null) { Need("Conversation"); return; } sep = open.IndexOf(':'); verb = open.Substring(0, sep); arg = open.Substring(sep + 1); }
                var back = verb == "nav.back";
                if (back)
                {
                    if (!CanGoBack) { Status = Refused(L("LOCDiscordBridge_Msg_NothingBack")); return; }
                    if (ShareShown) { verb = "voice.sharecancel"; arg = ""; }   // a transient view closes before any conversation is replayed
                    else
                    {
                        _nav.RemoveAt(_nav.Count - 1); N(nameof(CanGoBack));
                        var prev = _nav[_nav.Count - 1]; sep = prev.IndexOf(':'); verb = prev.Substring(0, sep); arg = prev.Substring(sep + 1);
                    }
                }

                RefreshDesktopAvailable();
                if (_web != null && _web.Available && !LoggedIn) LoggedIn = await _web.IsLoggedInAsync();
                using (Logger.Span(verb + " accounts", 50)) await ReadAccountsAsync();
                steps.Mark("accounts");
                var b = verb.StartsWith("voice.") || verb.StartsWith("audio.") || verb.StartsWith("video.") ? VoiceBackend : Data;   // audio = the user's real voice session; video = the call's
                Logger.Info($"[bridge] {BridgeLog.Command(cmd)} → {b?.Name ?? "none"} (mode={Mode} desktop={DesktopAvailable} running={_desktop?.Running} web={_web?.Available} loggedIn={LoggedIn})");
                if (b == null || !b.Available) { Status = Refused(b == null ? L("LOCDiscordBridge_Msg_NoSource") : F(b == _web ? "LOCDiscordBridge_Msg_NotReadyWeb" : "LOCDiscordBridge_Msg_NotReady", b.Name)); return; }
                HoldVideoFor(verb, arg);
                try { using (Logger.Span(verb + " dispatch")) await DispatchAsync(b, verb, arg); }
                finally { _desktop?.Expect(null); _web?.Expect(null); }   // dev tools on the same backends (harness websend, probes) act unchecked
                LearnQuickReactions();
                steps.Mark("dispatch rest");
                if (_outcome == null && !back) Visited(verb, arg);
                if (Status == running && !quiet) Status = F("LOCDiscordBridge_Msg_Done", verb);
                if (b.Has(Caps.Poll) && !_quickVoice && !_openedRead && !quiet) using (Logger.Span(verb + " tail poll")) { while (_polling) await PollEnded; steps.Mark("wait poll"); await RefreshLightAsync(); steps.Mark("tail poll"); }   // never skipped: it follows what the command opened
                if (_openedRead) PollSoon(verb);
                _quickVoice = _openedRead = false;
                using (Logger.Span(verb + " writes", 50)) await _writes;   // the next command reads what this one stored
            }
            catch (Exception ex) when (Abort.Is(ex) && cut.IsCancellationRequested)
            {   // the newer command reads its own result; the poll follows whatever Discord shows
                superseded = true; Abort.Current = default; await _writes;
            }
            catch (ModifierHeldException) { Status = ModifierHeld(); }
            catch (Exception ex) { Status = Failed(F("LOCDiscordBridge_Msg_Failed", verb, ex.Message)); Logger.Error(ex, "[bridge] " + BridgeLog.Command(cmd)); }
            finally
            {
                total.Dispose(); _openedRead = _quickVoice = false;
                if (!quiet) Logger.Info("[perf] " + verb + " steps: " + steps.Line); _steps = null;
                if (!superseded && !quiet) { LastCommand = cmd; LastResult = _outcome ?? "ok"; }   // a cut command's outcome is the newer one's
                Pending = ""; Busy = false; _running = null; Uncut(cut); _queue.Release(); EndVideoHold();
                if (_picked != null) N(nameof(SelectedActions));   // pins, whose message, unread: what applies may have changed
                Logger.Info("[bridge] " + BridgeLog.Command(cmd) + " ⇒ " + (superseded ? "superseded" : LastResult));
            }
        }
        private string _running;
        /// <summary>A command runs: the poll waits for it. Not for the web session's quiet catch-up (`web.mirror`): it walked the web sidebar and
        /// the quick switcher for up to 6.4 s after each switch, and nothing in the open conversation updated meanwhile.</summary>
        private bool PollWaits => Busy && _running != MirrorCmd;
        private BridgeLog.Steps _steps;   // the running command's (UI thread): opens mark their parts and when rows paint

        // A newer command cuts short an open, a list page or a device read still running or waiting (owner: quick channel flipping, a device
        // list not wanted any more). Writes are never cut. What acts on the open conversation waits for an open instead of cutting it: a send
        // after a channel click lands in the new channel.
        private static readonly HashSet<string> Cuttable = new HashSet<string> { "guild.open", "ch.open", "dm.open", "post.open", "post.side", "friend.open", "history.open",
            "dms.list", "dms.more", "channels.more", "posts.more", "members.more", "friends.list", "friends.more", "channels.above", "dms.above", "friends.above", "newdm.load", "voice.users", "audio.devices", "pins.show", "threads.list", "threads.more", MirrorCmd, ServersFollowCmd };
        /// <summary>What a shown list runs to fill itself (the catalog's `load:` commands) and the pages a list's scroll asks for (`PageAtTop` /
        /// `PageAtEnd`): a sidebar scrolled to its top while a server press ran cut the open, and the plugin showed that server's channels over
        /// Discord's unchanged one.</summary>
        private static readonly HashSet<string> Loads = new HashSet<string>(ElementCatalog.All.Where(e => e.Load != null).Select(e => e.Load).Concat(new[] { MirrorCmd, ServersFollowCmd,
            "dms.more", "channels.more", "members.more", "posts.more", "friends.more", "reactors.more", "dms.above", "channels.above", "members.above", "friends.above" }));
        private readonly HashSet<string> _waiting = new HashSet<string>();   // UI thread only
        private static bool Cuts(string verb) => !(verb.StartsWith("msg.") || verb.StartsWith("emoji.") || verb.StartsWith("read.") || verb.StartsWith("select.") || verb.StartsWith("discord.")
            || verb.StartsWith("desktop.") || verb.StartsWith("history.") && verb != "history.open" || verb == "pins.show" || verb == "msgs.older" || verb == "msgs.present" || verb == "members.more" || verb == "members.above" || verb == "reactors.more"
            || verb == "search" || verb == "gif.pick" || verb.StartsWith("find.") && !verb.EndsWith(".pick") || verb == "voice.shareaudio" || verb == "health" || verb == "refresh");
        private readonly List<(CancellationTokenSource cts, string cmd)> _cuttable = new List<(CancellationTokenSource, string)>();
        private void Cut(string cmd, string verb, CancellationTokenSource own)
        {
            List<(CancellationTokenSource cts, string cmd)> victims;
            lock (_cuttable)
            {
                // a list filling itself (a load) never makes the user wait: any command of theirs cuts it, background work does not
                var mine = !Loads.Contains(cmd) && verb != "refresh" && verb != "health";
                // ...and never cuts one: the DM list showing (dms.list) cut the Home press (dms.list:home) that made it show
                victims = _cuttable.Where(c => !c.cts.IsCancellationRequested && (mine ? Cuts(verb) || Loads.Contains(c.cmd) : Cuts(verb) && Loads.Contains(c.cmd))).ToList();
                if (Cuttable.Contains(verb)) _cuttable.Add((own, cmd));
            }
            foreach (var v in victims) { Logger.Info("[bridge] " + BridgeLog.Command(v.cmd) + " cut by " + BridgeLog.Command(cmd)); v.cts.Cancel(); }   // outside the lock: cancellation runs continuations
        }
        private void Uncut(CancellationTokenSource own) { lock (_cuttable) _cuttable.RemoveAll(c => c.cts == own); }   // not disposed: a Cut that already picked it may still cancel it
        private bool _quickVoice;   // a voice toggle already set Voice: skip the post-command poll
        private bool _openedRead;   // Opened() just read rows, composer and members: the post-command poll would repeat it (the timer polls within 2 s)
        // Flicker fix (owner): a poll right after a press can read Discord before it applied the click (or a minimized, frozen tree)
        // and flipped the button back, so the user pressed again. For 3 s a disagreeing poll keeps the pressed state; an agreeing one ends the hold.
        private bool? _holdMuted, _holdDeafened, _holdSharing; private DateTime _holdUntil;
        private void Hold() { _quickVoice = true; _holdMuted = Voice.Muted; _holdDeafened = Voice.Deafened; _holdSharing = Voice.Sharing; _holdUntil = DateTime.UtcNow.AddSeconds(3); }
        private VoiceState Held(VoiceState polled)
        {
            if (polled == null || _holdMuted == null) return polled;
            if (DateTime.UtcNow > _holdUntil || polled.Muted == _holdMuted && polled.Deafened == _holdDeafened && polled.Sharing == _holdSharing) { _holdMuted = _holdDeafened = _holdSharing = null; return polled; }
            var v = polled.With(muted: _holdMuted, deafened: _holdDeafened); v.Sharing = _holdSharing.Value; return v;
        }

        // voice.shareaudio[:on|off]: a preference the web picker applies per share (its "share system audio" switch); Discord Desktop has its own.
        private void ShareAudioToggle(string arg)
        {
            ShareAudio = arg == "on" ? true : arg == "off" ? false : !ShareAudio;
            ShareAudioChanged?.Invoke(ShareAudio);
            Status = L(ShareAudio ? "LOCDiscordBridge_Msg_ShareAudioOn" : "LOCDiscordBridge_Msg_ShareAudioOff");
        }

        // Playnite merged Localization\en_US.xaml (+ the user's language) before the plugin loaded; outside Playnite the tests install a provider.
        private static string L(string key) => ResourceProvider.GetString(key);
        private static string F(string key, params object[] args) => string.Format(ResourceProvider.GetString(key), args);
        private static string Unquote(string s) => s != null && s.Length > 1 && s[0] == '"' && s[s.Length - 1] == '"' ? s.Substring(1, s.Length - 2) : s;
    }
}

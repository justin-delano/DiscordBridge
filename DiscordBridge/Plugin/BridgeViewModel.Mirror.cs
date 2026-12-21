using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Playnite.SDK;

namespace DiscordBridge
{
    /// <summary>
    /// Auto with one account on both tiers: the app reads and watches (change-driven), the web session follows its open conversation in the
    /// background (`web.mirror`, a load any command cuts), so actions there need no sync, and the web's rendered rows fill what the app's rows
    /// lack — avatar, author id, attachment and embed images, custom emojis, role color and icon — matched by message id (the same snowflakes on both tiers), never
    /// overriding a value the app has. A row up to the web's newest rendered one is asked once; the web session reads only while such rows exist. Nothing while gaming.
    /// </summary>
    public sealed partial class BridgeViewModel
    {
        internal const string MirrorCmd = "web.mirror";
        private bool Mirroring => Mode == BackendMode.Auto && Data == _desktop && _desktop != null && WebUsable && AccountsMatch
                                  && FrontSettled;
        private string _mirrored;                                       // the conversation the web session was brought to
        private readonly HashSet<string> _askedWeb = new HashSet<string>();   // rows the web session was read for (`Asked`: a row's id, plus its failed links)
        private int _compared;                                          // tier disagreements logged for the mirrored conversation
        private static ulong Sf(string id) => ulong.TryParse(id, out var v) ? v : 0;

        /// <summary>
        /// One source of Discord's sounds: the web page is muted while Discord Desktop runs (it plays them and carries voice there) unless Web
        /// mode was chosen. Its off-screen window takes Discord Desktop's height, so both render about the same rows.
        /// Never while the page itself is in voice (a room joined in the web window with the app running, in Auto: nobody was heard).
        /// Every poll.
        /// </summary>
        private async Task WebLikeDesktopAsync()
        {
            if (_web == null || !_web.Available) return;
            var running = _desktop != null && _desktop.Running;
            if (_web is IWebAudio a)
            {
                var mute = Mode != BackendMode.Web && running;
                _webInVoice = mute && LoggedIn && await a.InVoiceAsync();
                a.Muted = mute && !_webInVoice;
            }
            if (running && _desktop is DesktopBackend d && _web is WebBackend w) w.MatchHeight(d.Desktop.WindowHeight());
            if (_web is IWebMemory wm)
            {
                wm.LowMemory = WebUnseen;
                await WebMemoryLogAsync(wm);
            }
        }
        private bool _webInVoice;   // the page in voice while the plugin takes voice from the app

        // ---------- the web session's memory ----------
        /// <summary>
        /// Nobody looks at what the web session renders: a game runs or Playnite has been in the background for `WebLowMemoryAfterMs` (not on
        /// every alt-tab: coming back costs page faults), its window is not shown, and the page carries no voice (a call's audio never waits on
        /// a page fault). The page then runs under WebView2's low memory target; scripts, notifications and the 5 s poll go on.
        /// </summary>
        private bool WebUnseen => !_inFront && !WebWindowShown && !_webInVoice && !(VoiceBackend == _web && Voice.Connected)
                                  && (System.DateTime.UtcNow - _backSince).TotalMilliseconds >= UnseenHoldMs;
        internal int UnseenHoldMs = DiscordBridgePlugin.Consts.WebLowMemoryAfterMs;   // tests: 0
        private string _webMemory; private System.DateTime _memLogAt; private bool _memLow;
        /// <summary>`[perf] web memory` every `WebMemoryLogMs`, and once `WebMemorySettleMs` after the target changed (what the change did).</summary>
        private async Task WebMemoryLogAsync(IWebMemory w)
        {
            var now = System.DateTime.UtcNow; var every = System.TimeSpan.FromMilliseconds(DiscordBridgePlugin.Consts.WebMemoryLogMs);
            var soon = now - every + System.TimeSpan.FromMilliseconds(DiscordBridgePlugin.Consts.WebMemorySettleMs);
            if (_memLogAt == default(System.DateTime)) _memLogAt = soon;   // the first line once the page has loaded
            if (w.LowMemory != _memLow) { _memLow = w.LowMemory; if (_memLogAt < soon) _memLogAt = soon; }
            if (now - _memLogAt < every) return;
            _memLogAt = now;
            if (await WebMemoryAsync() != null) Logger.Info("[perf] web memory: " + _webMemory);
        }
        private async Task<string> WebMemoryAsync()
        {
            try { return _webMemory = _web is IWebMemory w && _web.Available ? (await w.MemoryAsync())?.ToString() : null; }
            catch (System.Exception ex) { return _webMemory = "not read (" + ex.GetType().Name + ")"; }
        }

        // ---------- the web page under a dialog of Discord's ----------
        private const string BlockedNote = "discordbridge-blocked";
        private readonly System.Diagnostics.Stopwatch _coverAt = new System.Diagnostics.Stopwatch();
        private int _coverSeen; private string _cover;
        internal int CoverHoldMs = DiscordBridgePlugin.Consts.WebCoverCheckMs;   // tests: 0
        /// <summary>
        /// A dialog of Discord's over the web page nobody sees (its terms update, a promo; a layer a command of ours failed to close): presses
        /// under it are lost. Read while no command runs (the plugin's own dialogs are open only during one), every `WebCoverCheckMs`; there on
        /// two reads in a row = `WebBlocked` (the sidebar's banner) and one Playnite notification whose click opens the web window. Nothing is
        /// raised while that window is shown (the user is in the page); while blocked every poll reads, so the warning ends with the dialog.
        /// Only where the web session is used: not in Desktop mode, not in Auto with another account in the app. Every poll.
        /// </summary>
        private async Task WebCoverAsync()
        {
            if (!(_web is IWebCover c) || !WebUsable || Mode == BackendMode.Desktop || AccountMismatch) { Unblocked(); return; }
            if (Busy || _coverAt.IsRunning && !WebBlocked && _coverAt.ElapsedMilliseconds < CoverHoldMs) return;
            _coverAt.Restart();
            WebCover v;
            try { v = await c.CoverAsync(); }
            catch (System.Exception ex) when (!(ex is System.OperationCanceledException)) { Logger.Debug("[web] cover not read (" + ex.GetType().Name + ")"); return; }
            if (v == null || !v.Any) { Unblocked(); return; }
            if (WebBlocked) return;
            if (WebWindowShown) { _coverSeen = 0; return; }
            if (++_coverSeen < 2) return;
            _cover = v.ToString(); WebBlocked = true;
            Logger.Info("[web] blocked: " + _cover);
            if (NotifyOnProblems) _api?.Notifications.Add(new NotificationMessage(BlockedNote, L("LOCDiscordBridge_Notify_WebBlocked"), NotificationType.Error, OpenBlocked));
        }
        private void Unblocked()
        {
            _coverSeen = 0; if (!WebBlocked) return;
            WebBlocked = false; _cover = null;
            Logger.Info("[web] unblocked");
            _api?.Notifications.Remove(BlockedNote);
        }
        /// <summary>The notification's click: the web session's window, where the user closes Discord's dialog.</summary>
        internal void OpenBlocked() => OpenDiscordRequested?.Invoke(true);

        // ---------- a web call's sound, for the log and report.txt ----------
        private string _webAudio; private bool _webCall, _webAudioAgain; private System.DateTime _webCallAt;
        /// <summary>
        /// Once per call the web page carries: what decides its sound (`IWebAudio.AudioFactsAsync`), and once more 10 s in when it changed (the
        /// connection settles, the microphone starts). A report of "nobody hears me" is then readable without the user's words.
        /// </summary>
        private async Task WebCallAudioAsync()
        {
            if (!(_web != null && _web.Available && (VoiceBackend == _web && Voice.Connected || _webInVoice))) { _webCall = false; return; }
            var first = !_webCall;
            if (first) { _webCall = _webAudioAgain = true; _webCallAt = System.DateTime.UtcNow; }
            else if (!_webAudioAgain || (System.DateTime.UtcNow - _webCallAt).TotalSeconds < 10) return;
            else _webAudioAgain = false;
            var was = _webAudio; var now = await WebAudioAsync();
            if (now != null && (first || now != was)) Logger.Info("[voice] web call audio: " + now);
        }
        private async Task<string> WebAudioAsync()
        {
            try { return _webAudio = _web is IWebAudio a && _web.Available ? await a.AudioFactsAsync() : null; }
            catch (System.Exception ex) { return _webAudio = "not read (" + ex.GetType().Name + ")"; }
        }

        /// <summary>
        /// Opening a voice room on the web joins it (its sidebar row and its quick switcher row alike), and one account in voice on a second
        /// client drops the first: the app showing its call view (the VM follows that page) was mirrored at Playnite's start and the owner's
        /// call in the app ended. The web session never follows into the room the voice tier is in, nor into a channel listed as voice / stage.
        /// TODO: a room neither joined nor in the shown channel list (another server's, list not read) is not known as one here: the web
        /// tier's open should refuse a row without href / a switcher row of a voice channel when asked quietly.
        /// </summary>
        private bool WebWouldJoin(string key)
        {
            if (key == null || key.StartsWith("@me/")) return false;
            if (Voice.ChannelPath != null && KeyOf(Voice.ChannelPath) == key) return true;
            var id = key.Substring(key.IndexOf('/') + 1);
            return Channels.Any(c => c.Id == id && (c.IsVoice || c.Kind == "voice" || c.Kind == "stage"));
        }

        /// <summary>The open conversation changed: the web session follows it (queued behind the running command).</summary>
        private void Mirror()
        {
            var key = OpenConversation;
            if (!Mirroring || key == null || key == _mirrored || key.EndsWith("?") || key.Contains("label:") || WebWouldJoin(key)) return;
            _mirrorAsked.Restart();
            _ = RunAsync(MirrorCmd);
        }
        private readonly System.Diagnostics.Stopwatch _mirrorAsked = new System.Diagnostics.Stopwatch();
        private const int MirrorAgainMs = 10000;

        private async Task MirrorAsync()
        {
            var key = OpenConversation; if (!Mirroring || key == null || key.EndsWith("?") || key.Contains("label:") || WebWouldJoin(key)) return;
            var moved = key != _mirrored;
            if (moved) { _askedWeb.Clear(); _compared = 0; }
            _mirrored = await SyncWebAsync() ? key : null;
            await FillFromWebAsync();
            if (moved && _mirrored != null) await _web.JumpToPresentAsync();   // the web session opens at a first unread or an older window too: later fills need its newest rows (after the fill: it can wait 1.5 s)
        }

        private static bool Lacks(MessageInfo m) => !m.IsSystem && (string.IsNullOrEmpty(m.AvatarUrl) || string.IsNullOrEmpty(m.AuthorId)
            || m.ShortOfAttachments || m.Attachments.Any(a => string.IsNullOrEmpty(a.Url) || a.UrlFailed) || m.Embeds.Any(e => string.IsNullOrEmpty(e.ImageUrl) || e.ImageFailed)
            || m.AuthorColorShown && string.IsNullOrEmpty(m.AuthorColor) || m.RoleIconShown && string.IsNullOrEmpty(m.RoleIconUrl));

        /// <summary>After a poll: rows the app shows without images or author get them from the web session's rendered rows.</summary>
        private async Task FillFromWebAsync()
        {
            if (!Mirroring) return;
            // only an open asked for the mirror: one made before the web session was logged in, the accounts were read or Playnite came to the
            // front (or whose sync failed) never got it, and its rows stayed without the web's pictures until another conversation was opened
            if (_mirrored == null || OpenConversation != _mirrored) { if (!_mirrorAsked.IsRunning || _mirrorAsked.ElapsedMilliseconds > MirrorAgainMs) Mirror(); return; }
            var lacking = _shown.All.Where(m => !_askedWeb.Contains(Asked(m)) && Lacks(m)).ToList(); if (lacking.Count == 0) return;
            if (KeyOf(await _web.PathAsync()) != _mirrored) { _mirrored = null; return; }   // moved since (a command of its own)
            List<MessageInfo> rows; using (Logger.Span("web fill")) rows = await _web.MessagesAsync();
            if (rows.Count == 0) return;                                  // nothing rendered yet (the page just arrived): a later poll asks
            if (OpenConversation != _mirrored) return;                    // another conversation opened during the reads: its rows are not these
            LearnNameColors(rows);
            var web = rows.GroupBy(m => m.Id).ToDictionary(g => g.Key, g => g.First());
            // up to the web's newest row: rendered, or older than what it shows (it never scrolls up) — asked; newer rows wait for the web to show them
            var hi = rows.Max(m => Sf(m.Id));
            foreach (var m in lacking) if (Sf(m.Id) <= hi) _askedWeb.Add(Asked(m));
            // every row read, blanks only: a slot the app missed whole (a GIF) shows no gap to look for
            var filled = new List<MessageInfo>();
            foreach (var m in _shown.All.ToList())
                if (web.TryGetValue(m.Id, out var w) && m.FillBlanks(w)) { Emojify(m); Own(m); Place(m); filled.Add(m); }   // the row redraws in place (MessageInfo raises)
            Compare(web);
            if (filled.Count == 0) return;
            Logger.Info($"[bridge] web filled {filled.Count} rows ({lacking.Count} lacked an image or author)");
            if (_cache != null) Persist(_mirrored, filled);
        }

        /// <summary>A row is asked once; a link that failed since (an expired signature) asks once more: the web page shows the file under a fresh one.</summary>
        private static string Asked(MessageInfo m)
        {
            var bad = m.Attachments.Where(a => a.UrlFailed).Select(a => a.Url).Concat(m.Embeds.Where(e => e.ImageFailed).Select(e => e.ImageUrl)).ToList();
            return bad.Count == 0 ? m.Id : m.Id + "|" + string.Join("|", bad);
        }

        /// <summary>The same message read differently by the two tiers (a Discord update breaking one reader): logged, a few per conversation.</summary>
        private void Compare(Dictionary<string, MessageInfo> web)
        {
            string N(string s) => string.Join(" ", (s ?? "").Split((char[])null, System.StringSplitOptions.RemoveEmptyEntries));
            foreach (var m in _shown.All)
            {
                if (_compared >= 3) return;
                if (m.IsSystem || !web.TryGetValue(m.Id, out var w)) continue;
                var what = N(m.Text) != N(w.Text) ? "text" : m.Attachments.Count != w.Attachments.Count ? "attachments" : m.Reactions.Count != w.Reactions.Count ? "reactions" : null;
                if (what == null) continue;
                _compared++;
                Logger.Info($"[compare] {m.Id} {what}: app '{Short(m)}' web '{Short(w)}'");
            }
        }
        private static string Short(MessageInfo m) => BridgeLog.Text(m.Text) + $" ({m.Attachments.Count} att, {m.Reactions.Count} rx)";
    }
}

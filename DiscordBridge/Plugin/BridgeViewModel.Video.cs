using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using System.Threading.Tasks;

namespace DiscordBridge
{
    /// <summary>
    /// The call's videos (VoiceState.Videos, read by the voice poll) as one list that changes in place: a feed that stays keeps its instance and
    /// only moves its capture rectangle (`VideoFeed.Live`), so its picture never restarts while Discord re-lays out the call.
    /// The call view as Discord's: a grid, or one video focused (`video.focus:<id>`, `FocusedVideo`; the rest in `VideoStrip`) — focused in
    /// Discord too, which then draws it large: the capture gets its full detail instead of a grid tile's; `video.expand` lets it fill the chat.
    /// </summary>
    public sealed partial class BridgeViewModel
    {
        public ObservableCollection<VideoFeed> VideoFeeds { get; } = new ObservableCollection<VideoFeed>();
        /// <summary>The feeds besides the focused one (all of them while none is): the strip under a focused video.</summary>
        public ObservableCollection<VideoFeed> VideoStrip { get; } = new ObservableCollection<VideoFeed>();
        public bool HasVideo => VideoFeeds.Count > 0;
        /// <summary>Discord's call view draws videos (its conversation is open): any feed not picture-in-picture.</summary>
        public bool HasCallVideo => VideoFeeds.Any(f => !f.Pip);
        /// <summary>Discord shows another conversation and keeps one video small (picture-in-picture): that feed, else null. Drawn small in a
        /// corner of the chat (owner: the call view took 3/5 of another channel's chat); focusing it opens the call view again.</summary>
        public VideoFeed PipVideo => VideoFeeds.Count > 0 && !HasCallVideo ? VideoFeeds[0] : null;
        public bool HasPip => PipVideo != null;
        /// <summary>You are in the call Discord shows here (its tiles are read: the call's conversation is open), video or not.</summary>
        public bool CallHere => Voice.Connected && Voice.Participants.Count > 0;
        /// <summary>A call waits in the open DM (ringing, or going on without you): Discord shows it above that DM's chat.</summary>
        public bool IncomingHere => IncomingCallId is string id && OpenConversation == "@me/" + id;
        /// <summary>The call area above the chat shows: the call view's videos, the call you are in, or the call waiting in the open DM (Discord's call view).</summary>
        public bool CallShown => HasCallVideo || CallHere || IncomingHere;
        private void CallStage() { N(nameof(CallHere)); N(nameof(IncomingHere)); N(nameof(CallShown)); }
        private VideoFeed _pipShown; private bool _callVideoShown;
        /// <summary>
        /// Beside the videos, Discord's call view keeps a tile for everyone without a camera of their own (a streamer too, beside the stream):
        /// the VoiceUsers rows without a camera feed, while the call view draws videos (not picture-in-picture). Without them a call with any
        /// video showed nobody else: your own avatar was gone while you watched a friend's stream. Without video `CallUsers` shows everyone.
        /// </summary>
        public ObservableCollection<VoiceUser> CallAvatars { get; } = new ObservableCollection<VoiceUser>();
        public bool HasCallAvatars => CallAvatars.Count > 0;
        private void UpdateCallAvatars()
        {
            var cams = new HashSet<string>(VideoFeeds.Where(f => !f.IsStream && f.Username != null).Select(f => f.Username), StringComparer.OrdinalIgnoreCase);
            var show = HasVideo && VideoFeeds.Any(f => !f.Pip);
            var had = CallAvatars.Count > 0;
            // keyed by instance: VoiceUsers replaces its rows when the people change, and the tiles must be the rows that notify
            Sync(CallAvatars, show ? VoiceUsers.Where(u => !cams.Contains(UsernameOf(u))).ToList() : new List<VoiceUser>(),
                 u => u.Name + "#" + System.Runtime.CompilerServices.RuntimeHelpers.GetHashCode(u));
            if (had != CallAvatars.Count > 0) N(nameof(HasCallAvatars));
        }
        /// <summary>A call row's username: DM tiles carry it as the name; a room's occupant shows a server name → its user id's cached username.</summary>
        private string UsernameOf(VoiceUser u) =>
            (u.UserId == null ? null : ChromiumCache.Shared?.UserById(u.UserId)?.Username ?? _cache?.UserById(u.UserId)?.Username) ?? u.Name;
        public VideoFeed FocusedVideo => _focusedId == null ? null : VideoFeeds.FirstOrDefault(f => f.Id == _focusedId);
        public bool VideoFocused => FocusedVideo != null;
        private string _focusedId;
        /// <summary>The call view fills the chat column (messages hidden) instead of sitting above them.</summary>
        public bool CallExpanded { get; private set; }
        public string CallExpandLabel => L(CallExpanded ? "LOCDiscordBridge_CallExpandOff" : "LOCDiscordBridge_CallExpandOn");

        private void UpdateVideoFeeds() => UpdateVideoFeeds(Voice.Connected ? Voice.Videos ?? new List<VideoFeed>() : new List<VideoFeed>());
        private void UpdateVideoFeeds(List<VideoFeed> read)
        {
            // while presses of ours re-lay out the call, a read sees it half done (a focused view renders no other tile: the one wanted next
            // vanished and the focus fell back to the grid) → the driver's own read at its end decides; a call that ended still empties it
            if (_driving && read.Count > 0) return;
            NamePip(read);
            // Discord also lists a watched stream as a preview in the call's strip (web, seen): only the one that draws stays
            read = read.Where(f => f.Watching || !f.IsStream || !read.Any(o => o.Watching && o.IsStream && o.Username == f.Username)).ToList();
            // a tile without a place (Discord's focused view lists your own stream a second time, 0×0): an empty rectangle means the whole
            // window to the capture — the strip showed Discord's half-drawn call view. Dropped when the same person's video of that kind has a place
            read = read.Where(f => Placed(f) || !read.Any(o => o != f && Placed(o) && o.Username == f.Username && o.Kind == f.Kind)).ToList();
            foreach (var f in read) if (f.Live != null && !Placed(f)) f.Live = null;
            var had = VideoFeeds.Count;
            for (var i = VideoFeeds.Count - 1; i >= 0; i--) if (!read.Any(f => f.Id == VideoFeeds[i].Id)) VideoFeeds.RemoveAt(i);
            for (var i = 0; i < read.Count; i++)
            {
                var at = -1; for (var j = 0; j < VideoFeeds.Count; j++) if (VideoFeeds[j].Id == read[i].Id) { at = j; break; }
                if (at < 0) { VideoFeeds.Insert(i, read[i]); continue; }
                var kept = VideoFeeds[at];
                // the call view ↔ picture-in-picture: Discord fades one out and the other in → the last frame until the next read
                if (kept.Pip != read[i].Pip) { LiveCapture.HoldAll(true); _gapHeld = true; }
                kept.Live = read[i].Live; kept.Watching = read[i].Watching; kept.Kind = read[i].Kind; kept.DiscordFocused = read[i].DiscordFocused; kept.Pip = read[i].Pip; read[i] = kept;   // the next poll's list holds the shown instances
                if (at != i) VideoFeeds.Move(at, i);
            }
            // the focused video left the call; Discord's picture-in-picture shows the video it had focused (or the next one), so it stays large
            if (_focusedId != null && FocusedVideo == null) _focusedId = VideoFeeds.Count == 1 && VideoFeeds[0].Pip ? VideoFeeds[0].Id : null;
            var shape = FeedShape();
            if (shape != _feedsLogged) { _feedsLogged = shape; Logger.Info("[video] feeds: " + (shape.Length > 0 ? shape : "none")); }
            if (_navHold != null && shape != _navHold) { _navHold = null; _gapHeld = true; Logger.Info("[video] new layout read: hold ends with the next read"); }   // the new layout read: released by the follow's next read (the picture-in-picture fades in)
            if (!Voice.Connected && CallExpanded) { CallExpanded = false; N(nameof(CallExpanded)); N(nameof(CallExpandLabel)); }
            ShowFocus();
            if ((had > 0) != (VideoFeeds.Count > 0)) N(nameof(HasVideo));
            // the call view ↔ picture-in-picture flips Pip on the same feeds, the count unchanged
            var callVideo = HasCallVideo; var pip = PipVideo;
            if ((had > 0) != (VideoFeeds.Count > 0) || callVideo != _callVideoShown) { _callVideoShown = callVideo; N(nameof(HasCallVideo)); CallStage(); }
            if (pip != _pipShown) { var flips = (pip == null) != (_pipShown == null); _pipShown = pip; N(nameof(PipVideo)); if (flips) N(nameof(HasPip)); }
            UpdateCallAvatars();
            // the hidden Discord draws the call larger while its videos are shown (not in a game: nothing is captured then)
            // told to the backend carrying voice; a mode switch moves the request (the old one gets its own size back)
            var large = HasVideo && !BridgeElements.AnimationsPaused; var vb = VoiceBackend;
            if (large != _largeVideo || vb != _largeOn)
            {
                if (_largeOn != null && _largeOn != vb) _largeOn.LargeVideo(false);
                _largeVideo = large; _largeOn = vb; vb?.LargeVideo(large);
            }
            if (HasVideo && !_following) { var _ = FollowVideosAsync(); }
            SyncCallChat(large);
            SyncFocus();
        }

        /// <summary>
        /// While the call's videos are shown and Discord is hidden: its call view's chat hidden, so the call view takes the window's height (a
        /// focused stream 1043×587 → 1935×1088). Shown again — only when we hid it — once the videos go or the user can see that Discord.
        /// At most every 5 s, never during a command; no call view (picture-in-picture, the call over) or no chat under it (a server room) =
        /// nothing to press. A press that did nothing is not made again while the call shows the same videos (`_chatFailed`: it was, every
        /// 5 s for a whole stream, a ghost press each).
        /// </summary>
        private void SyncCallChat(bool large)
        {
            if (_running != null || _driving || DateTime.UtcNow < _chatAt) return;
            var b = VoiceBackend; if (b == null) return;
            var old = _chatOn != null && _chatOn != b ? _chatOn : null;   // a mode switch: the Discord we hid it in gets it back
            var want = large && !Voice.Shown;
            if (old == null && want == (_chatOn != null)) return;
            var view = (want ? "hide " : "show ") + b.Name + " " + Voice.ChannelPath + " " + string.Join(",", VideoFeeds.Select(f => f.Id + (f.Pip ? " pip" : "") + (f.DiscordFocused ? " focused" : "")));
            if (old == null && view == _chatFailed) return;
            _chatAt = DateTime.UtcNow.AddSeconds(5);
            async Task Run()
            {
                if (old != null) { await old.CallChatAsync(false); _chatOn = null; Logger.Info("[video] Discord's call chat shown again (voice moved to the other session)"); }
                if (want == (_chatOn != null)) return;
                if (!await RelayoutAsync(b, () => b.CallChatAsync(want))) { _chatFailed = view; Logger.Info("[video] Discord's call chat not " + (want ? "hidden" : "shown") + ": left as is until the call's videos change"); return; }
                _chatFailed = null; _chatOn = want ? b : null; Logger.Info("[video] Discord's call chat " + (want ? "hidden (the call view takes the window)" : "shown again"));
            }
            Run().ContinueWith(t => Logger.Info("[video] call chat: " + t.Exception?.GetBaseException().Message), TaskContinuationOptions.OnlyOnFaulted);
        }
        /// <summary>The backend whose Discord we hid the call chat in (null = none): only that one is shown again.</summary>
        private IDiscordBackend _chatOn; private DateTime _chatAt;
        /// <summary>The call view (wanted state, session, room, videos) whose chat press did nothing: asked again only once one of them differs.</summary>
        private string _chatFailed;
        private bool _largeVideo, _following; private IDiscordBackend _largeOn;

        /// <summary>
        /// Two-way focus (owner). Discord on the user's screen (`Voice.Shown`): what they click there leads — its focused video (or grid) becomes
        /// ours. Discord hidden (parked, tray, the off-screen web session): ours leads — Discord focusing a video by itself (a stream starting: it
        /// then renders no other tile) or dropping a focus is pressed back to ours. Never during a command, and not for 3 s after any press of
        /// ours (`_syncAt`): Discord is still applying it. A picture-in-picture feed has no focus to compare.
        /// </summary>
        private void SyncFocus()
        {
            var theirs = VideoFeeds.FirstOrDefault(f => f.DiscordFocused);
            // a change Discord made while our presses were landing is ours; one outside that window Discord made by itself
            var pressing = _driving || DateTime.UtcNow < _syncAt;
            if (theirs?.Id != _theirs) { _theirs = theirs?.Id; _moved = !pressing; }
            if (!HasVideo || _running != null || pressing || FocusedVideo?.Pip == true || VideoFeeds.Any(f => f.Pip)) return;
            if (theirs?.Id == _focusedId) { _moved = false; return; }
            // shown: the user's click there leads. Hidden, ours on the grid: Discord focusing a video by itself (a stream starting) is taken up —
            // it draws that one large and, in the large hidden window, keeps the others in its strip (they used to vanish in a 1094 px window).
            // Discord merely left behind by quick clicks of ours is pressed to ours instead (taking it up flipped the view under the user)
            if (Voice.Shown || _moved && _focusedId == null && theirs != null)
            {
                _focusedId = theirs?.Id; _moved = false; ShowFocus();
                Logger.Info("[video] focus follows Discord: " + (theirs?.Id ?? "grid"));
                return;
            }
            var key = (theirs?.Id ?? "grid") + ">" + (_focusedId ?? "grid");
            if (key == _syncKey && ++_syncTries > 2) return;   // Discord did not take it twice: left as is until either side changes
            if (key != _syncKey) { _syncKey = key; _syncTries = 1; }
            _syncAt = DateTime.UtcNow.AddSeconds(3);
            var b = VoiceBackend; var mine = FocusedVideo; if (b == null) return;
            async Task Run()
            {
                var ok = await RelayoutAsync(b, () => mine != null ? b.FocusVideoAsync(mine.Username, mine.IsStream, true) : b.FocusVideoAsync(null, true, false));
                Logger.Info($"[video] Discord's focus changed by itself ({theirs?.Id ?? "grid"}): back to ours ({mine?.Id ?? "grid"}) {(ok ? "done" : "failed")}");
            }
            Run().ContinueWith(t => Logger.Info("[video] focus back: " + t.Exception?.GetBaseException().Message), TaskContinuationOptions.OnlyOnFaulted);
        }
        private DateTime _syncAt; private string _syncKey, _theirs; private int _syncTries; private bool _moved;

        /// <summary>
        /// While videos are shown: their tiles re-read every 0.4 s (the voice poll's ≥ 2 s in a call left a crop on its old place after Discord
        /// re-laid out the call: another person's picture showed under a name). Skipped in a game and while a command runs; ends with the videos.
        /// </summary>
        private async Task FollowVideosAsync()
        {
            _following = true;
            try
            {
                while (HasVideo && Voice.Connected)
                {
                    await Task.Delay(400);
                    if (_navHold != null)
                    {   // a navigation's hold outlives HoldAll's 2 s cap while it runs, and ends 1.5 s after it when the layout never changed
                        if (_running != null || DateTime.UtcNow < _navEnded.AddSeconds(1.5)) LiveCapture.HoldAll(true);
                        else { _navHold = null; _gapHeld = false; LiveCapture.HoldAll(false); Logger.Info("[video] hold ended: the layout did not change"); }
                    }
                    if (BridgeElements.AnimationsPaused || _running != null || _driving || !HasVideo) continue;
                    var b = VoiceBackend; if (b == null) continue;
                    var read = await b.VideosAsync();
                    if (read == null || !Voice.Connected || _running != null || _driving) continue;
                    // none drawn: a moment between layouts (the call view gone, the picture-in-picture not yet) or the end of the videos (the
                    // voice poll decides) — the crops' old places now show another page: their last frame instead
                    if (read.Count == 0) { LiveCapture.HoldAll(true); _gapHeld = true; continue; }
                    var held = _gapHeld && _navHold == null; if (held) _gapHeld = false;
                    Voice.Videos = read; UpdateVideoFeeds(read);
                    if (held) LiveCapture.HoldAll(false);
                }
            }
            catch (System.Exception ex) { Logger.Info("[video] follow: " + ex.Message); }
            finally { _following = false; if (_gapHeld || _navHold != null) { _gapHeld = false; _navHold = null; LiveCapture.HoldAll(false); } }
        }
        /// <summary>A hold the follow's next placed read releases (between layouts, a call view ↔ picture-in-picture switch).</summary>
        private bool _gapHeld; private string _feedsLogged;
        /// <summary>A navigation's hold: the layout when it began (`FeedShape`), held until a read differs; null = none.</summary>
        private string _navHold; private DateTime _navEnded = DateTime.MaxValue;
        private string FeedShape() => string.Join(", ", VideoFeeds.Select(f => (f.Username == null ? "?#" + f.Kind : f.Id) + (f.Pip ? " pip" : "") + " " + (f.Live?.Width ?? 0) + "x" + (f.Live?.Height ?? 0)));

        /// <summary>Commands that can move Discord off the page it shows: off the call view (the videos go picture-in-picture) or back to it.</summary>
        private static readonly HashSet<string> LeavesPage = new HashSet<string> { "guild.open", "ch.open", "dm.open", "post.open", "post.side", "post.full",
            "post.close", "friend.open", "friends.list", "dms.list", "thread.open", "link.mention", "dm.start", "newdm.create", "panel.friends" };
        /// <summary>
        /// The crops sit where the call view drew its videos; once Discord shows another page there they show that page (users saw their friends
        /// list in the feed) until a read finds the picture-in-picture — and the follow pauses while a command runs (seen: Discord switched, the
        /// layout was read 0.5–0.7 s later). From such a command's start, the last frame instead, until a read shows the layout changed (or 1.5 s
        /// after the command without a change). None when the layout stays: picture-in-picture to another page, the call view to the call itself.
        /// </summary>
        private void HoldVideoFor(string verb, string arg)
        {
            if (!HasVideo || !LeavesPage.Contains(verb)) return;
            var toCall = arg.Length > 0 && (Voice.ChannelPath ?? "").EndsWith("/" + arg, StringComparison.Ordinal);
            if (VideoFeeds.All(f => f.Pip) != toCall) return;   // already where it goes: the layout stays
            LiveCapture.HoldAll(true); _gapHeld = true; _navHold = FeedShape(); _navEnded = DateTime.MaxValue; Logger.Info("[video] last frame held for " + verb);
        }
        private void EndVideoHold() { if (_navHold != null) _navEnded = DateTime.UtcNow; }

        /// <summary>
        /// A picture-in-picture video the tier could not tie to a username (desktop: Discord shows the display name only) takes the one person
        /// of the call shown under that name (the joined room's occupants, a DM call's participants): their user id → the cached username. Else
        /// its id carries the name, so it stays one feed and is never taken for another person's.
        /// </summary>
        private void NamePip(List<VideoFeed> read)
        {
            foreach (var f in read)
            {
                if (!f.Pip || f.Username != null || string.IsNullOrEmpty(f.Name)) continue;
                var who = VoiceUsers.Where(u => u.Name == f.Name).ToList();
                var uid = who.Count == 1 ? who[0].UserId : null;
                var user = uid == null ? null : ChromiumCache.Shared?.UserById(uid)?.Username ?? _cache?.UserById(uid)?.Username;
                f.Username = user;
                f.Id = (user ?? "name:" + f.Name) + "#" + f.Kind + "#0";
            }
        }

        /// <summary>
        /// A call row says "ongoing" only while Discord shows that call live: the open DM's newest call row, while you are in its call (Discord
        /// draws its call tiles: Participants) or its panel offers Join (IncomingCall for this DM). Discord's cached page keeps a call ongoing
        /// after it ended (`SystemInfo.Ongoing`), so the cache alone never decides.
        /// </summary>
        private void UpdateCallRows()
        {
            var conv = OpenConversation; var dm = conv != null && conv.StartsWith("@me/") ? conv.Substring(4) : null;
            var live = dm != null && (Voice.Connected && Voice.Participants.Count > 0 || Voice.IncomingCall && Voice.Incoming == dm);
            MessageInfo newest = null; foreach (var m in Messages) if (m.SystemInfo?.IsCall == true) newest = m;
            foreach (var m in Messages) if (m.SystemInfo?.IsCall == true) m.SystemInfo.OngoingNow = live && ReferenceEquals(m, newest) && m.SystemInfo.Seconds == null;
        }

        private static bool Placed(VideoFeed f) => f.Live != null && f.Live.Width > 0 && f.Live.Height > 0;

        /// <summary>Focus flags, FocusedVideo and the strip (in place: a video that stays in it keeps its picture running).</summary>
        private void ShowFocus()
        {
            foreach (var f in VideoFeeds) f.Focused = f.Id == _focusedId;
            Sync(VideoStrip, VideoFeeds.Where(f => f.Id != _focusedId).ToList(), f => f.Id);
            N(nameof(FocusedVideo)); N(nameof(VideoFocused));
        }

        /// <summary>video.expand[:on|off] (bare = flip) — our state only.</summary>
        private void ExpandCall(string arg)
        {
            var on = arg == "on" || arg != "off" && !CallExpanded;
            if (on == CallExpanded) return;
            CallExpanded = on; N(nameof(CallExpanded)); N(nameof(CallExpandLabel));
        }

        /// <summary>
        /// video.focus:&lt;id&gt; focuses that video (a stream not watched is watched first); the focused one's id or a bare `video.focus` goes back
        /// to the grid. Ours changes at the click, never queued behind a command (a click while one ran was dropped or ran late, against an old
        /// state); Discord follows through one driver that always aims at the newest click (its focus is what makes the video large in its
        /// window, so in the capture). Discord not following keeps ours (the picture is then just smaller) and says so. Returns once Discord
        /// holds the newest click's state or gave up: "ok" / "failed".
        /// </summary>
        private async Task<string> FocusClickAsync(string id)
        {
            var target = id == "" || id == _focusedId ? null : VideoFeeds.FirstOrDefault(f => f.Id == id);
            if (id != "" && id != _focusedId && target == null) { Status = F("LOCDiscordBridge_Msg_NotFound", id); return "failed"; }
            if (FocusedVideo != null) _was = (FocusedVideo.Username, FocusedVideo.IsStream);
            _focusedId = target?.Id; ShowFocus();
            _want = target == null ? null : new VideoFeed { Id = target.Id, Username = target.Username, Kind = target.Kind, Watching = target.Watching, Name = target.Name };
            _wantSeq++;
            if (!_driving) _drive = DriveFocusAsync();
            return await _drive;
        }

        /// <summary>Presses Discord toward `_want` until it holds the newest click's state; a click arriving meanwhile re-aims it after the press
        /// in flight (presses are state-checked: a press already true is none).</summary>
        private async Task<string> DriveFocusAsync()
        {
            _driving = true; var result = "ok";
            try
            {
                for (var seq = -1; seq != _wantSeq;)
                {
                    seq = _wantSeq; var want = _want; var b = VoiceBackend;
                    if (b == null || !b.Available) { Status = L("LOCDiscordBridge_Msg_NoSource"); result = "failed"; break; }
                    var ok = true;
                    if (want != null && !want.Watching && want.IsStream) { ok = await b.WatchStreamAsync(want.Username); if (seq != _wantSeq) continue; }
                    if (ok) ok = want != null ? await b.FocusVideoAsync(want.Username, want.IsStream, true) : await b.FocusVideoAsync(_was.user, _was.stream, false);
                    if (seq != _wantSeq) continue;
                    result = ok ? "ok" : "failed";
                    Status = !ok ? L(want != null && !want.Watching && want.IsStream ? "LOCDiscordBridge_Msg_WatchFailed" : "LOCDiscordBridge_Msg_FocusFailed")
                        : want != null ? F("LOCDiscordBridge_Msg_VideoFocused", want.Name) : L("LOCDiscordBridge_Msg_VideoGrid");
                    Logger.Info("[video] focus " + (want?.Id ?? "grid") + " ⇒ " + result);
                }
            }
            catch (ModifierHeldException ex) { Status = L("LOCDiscordBridge_Msg_ModifierHeld"); result = ModifierHeldException.Code; Logger.Info("[video] focus: " + ex.Message); }
            catch (Exception ex) { Status = F("LOCDiscordBridge_Msg_Failed", "video.focus", ex.Message); result = "failed"; Logger.Error(ex, "[video] focus"); }
            finally { _driving = false; _syncAt = DateTime.UtcNow.AddSeconds(3); }   // Discord may still be settling: no sync against it yet
            var vb = VoiceBackend; if (vb != null) await ReadVideosNowAsync(vb);   // the tiles' new places at once
            LiveCapture.HoldAll(false);   // held by the backend once its press landed; the crops now sit on the new places
            return result;
        }
        /// <summary>One press that re-lays out the call (a focus pressed back, the call chat): the backend holds the capture once its press
        /// landed (`LiveCapture.HoldAll`: the last frame stays instead of a corner of the new layout); released once the new places are read.</summary>
        private async Task<bool> RelayoutAsync(IDiscordBackend b, Func<Task<bool>> press)
        {
            try { return await press(); }
            finally { await ReadVideosNowAsync(b); LiveCapture.HoldAll(false); }
        }
        private VideoFeed _want; private int _wantSeq; private bool _driving; private Task<string> _drive; private (string user, bool stream) _was = (null, true);

        /// <summary>Discord just re-laid out the call (a focus, a watch): the tiles' new places at once, before the command ends — a crop on the old
        /// place showed another tile's picture until the next follow (seen: a stream crop on the grid's old rectangle after a focus).</summary>
        private async Task ReadVideosNowAsync(IDiscordBackend b)
        {
            try
            {
                var read = await b.VideosAsync();
                if (read != null && read.Count > 0 && Voice.Connected) { Voice.Videos = read; UpdateVideoFeeds(read); }
                Logger.Info("[video] tiles: " + string.Join(", ", (read ?? new List<VideoFeed>()).Select(f => f.Id + (f.DiscordFocused ? " (focused)" : "") + " " + (f.Live?.Width ?? 0) + "x" + (f.Live?.Height ?? 0))));
            }
            catch (Exception ex) { Logger.Info("[video] read after a re-layout: " + ex.Message); }
        }
    }
}

using System;
using System.Collections.Generic;
using System.Linq;
using FlaUI.Core.AutomationElements;
using FlaUI.Core.Definitions;

namespace DiscordBridge
{
    /// <summary>
    /// The videos of the call Discord shows (app 1.0.9266, a DM call with a stream; parked, covered and shown): each `tile_` holds a control-view
    /// `tileChild_` Group > Button `focusTarget_` (label "&lt;words&gt;, &lt;username&gt;": the words are localized, only the participant's name is
    /// matched) + `videoWrapper_` > … > raw `media-engine-video` = where the video is drawn. A tile without that element is an avatar (no video).
    /// The rectangle, relative to the window's top-left, is what LiveCapture crops; Discord keeps decoding while parked (17 fps, measured).
    /// </summary>
    public sealed partial class DesktopDiscord
    {
        // The call's tiles, found by a window search (110–160 ms) at most every 3 s or when a kept one is gone; between searches each kept tile
        // is re-read alone (one snapshot each): its video and rectangle follow Discord's layout every poll.
        private List<AutomationElement> _tiles = new List<AutomationElement>(); private DateTime _tilesFound;
        // Picture-in-picture (Discord left the call's view: another conversation open), app 1.0.9267: `pictureInPictureVideo_` > `video__` (the
        // video; the box is empty when the person has none) + `videoControls_` > `headerTitle_` Button (Open in Theater; its `headerText_` = the
        // CHANNEL's name), `participantName_` (the person's display name, no username), a stream's `viewers_` count (absent on your own stream
        // nobody watches) and `rightTrayIcon_` Buttons: two for a stream (Pop Out + Stop Watching / Stream Settings + Stop Streaming), one for
        // a camera (Disconnect). It shows the video focused when the call view was left (else your own stream) and moves on only when that one
        // ends — not to whoever speaks (spike: 40 s of the other person speaking, focused and grid).
        private AutomationElement _pipTitle; private string _lastStream;
        // display name → username, from the call view's person tiles (avatar Image named by the display name, label ending in the username);
        // null = two usernames show that name. Names the person in the picture-in-picture.
        private readonly Dictionary<string, string> _tileNames = new Dictionary<string, string>(StringComparer.Ordinal);
        private List<VoiceUser> _people;   // the last voice read's call participants (null out of a call)
        /// <summary>The window is open on screen for the user (shown, not minimized, not our parked sliver): what they click there leads.</summary>
        public bool ShownToUser() { var h = MainHwnd(); return h != IntPtr.Zero && h != _parked && IsWindowVisible(h) && !IsIconic(h); }
        /// <summary>The videos alone, between voice reads (the view-model follows them every 0.4 s); empty out of a call or when Discord shows
        /// none; null when they could not be read (the window's box unmeasured, a UIA failure).</summary>
        public List<VideoFeed> Videos() => _people == null || !Ready() ? new List<VideoFeed>() : VideoTiles(_people, read: out var ok) is var f && ok ? f : null;
        private List<VideoFeed> VideoTiles(List<VoiceUser> people, CallScopes scopes = null) => VideoTiles(people, out _, scopes);
        private List<VideoFeed> VideoTiles(List<VoiceUser> people, out bool read, CallScopes scopes = null)
        {
            var feeds = new List<VideoFeed>(); _effects = new Dictionary<string, string>(); read = false;
            try
            {
                var h = MainHwnd(); if (h == IntPtr.Zero) return feeds;
                var measured = LiveCapture.Measure(h, out _, out _, out var win);   // the crops need the window's box; the effects do not
                var snaps = _tiles.Select(t => { try { return SnapWithRects(t); } catch { return null; } }).ToList();
                if (DateTime.UtcNow - _tilesFound > TimeSpan.FromSeconds(3) || snaps.Any(s => s == null || s.Rect.Width <= 0 && RawAll(s).All(x => x.Rect.Width <= 0)))
                {
                    List<AutomationElement> found; var sc = scopes ?? FindCallScopes();   // tiles in the call view, picture-in-picture floating (CallScopes)
                    using (ClassRequest().Activate())
                        found = FindIn(sc, sc.CallView.Concat(sc.Floating), _cf.ByControlType(ControlType.Group).Or(_cf.ByControlType(ControlType.Button))).Where(g => HasClass(g, "tileChild_") || HasClass(g, "headerTitle_")).ToList();
                    _tiles = found.Where(g => HasClass(g, "tileChild_")).ToList();
                    _pipTitle = found.FirstOrDefault(g => HasClass(g, "headerTitle_") && Ancestor(_uia.TreeWalkerFactory.GetRawViewWalker(), g, 3, "pictureInPictureVideo_"));
                    _tilesFound = DateTime.UtcNow;
                    snaps = _tiles.Select(t => { try { return SnapWithRects(t); } catch { return null; } }).ToList();
                }
                _effects = EffectsOf(snaps.Where(s => s != null));
                LearnTileNames(snaps.Where(s => s != null), _tileNames);
                if (!measured) return feeds;
                read = true;
                if (snaps.All(s => s == null)) { if (PipFeed(h, win) is VideoFeed pip) feeds.Add(pip); return feeds; }
                var walker = _uia.TreeWalkerFactory.GetRawViewWalker(); var tiles = new List<(Node, bool)>();
                for (var i = 0; i < snaps.Count; i++)
                {
                    var n = snaps[i]; if (n == null) continue;
                    bool focused; try { focused = Ancestor(walker, _tiles[i], 3, "focusedVideo_"); } catch { focused = false; }   // tileChild < tile_ < wrapper focusedVideo_
                    tiles.Add((n, focused));
                }
                AddVideoFeeds(feeds, tiles, people, h, win);
            }
            catch (Exception ex) { Log?.Invoke("video tiles: " + ex.Message); read = false; }
            var watched = feeds.Where(f => f.Watching && f.IsStream && !f.Pip).ToList();
            if (watched.Count > 0) _lastStream = watched.Count == 1 ? watched[0].Username : null;
            return feeds;
        }
        /// <summary>The voice effects the last `VideoTiles` read saw (VoiceState.Effects).</summary>
        private Dictionary<string, string> _effects = new Dictionary<string, string>();
        /// <summary>
        /// Tiles Discord draws a voice effect on (a soundboard sound or a voice reaction, ~6 s): `tileChild_` > raw `border_ voiceChannelEffect_`,
        /// the tile's `focusTarget_` label naming the username last. The effect's emoji is not in the tree (no IA2 node either): null.
        /// </summary>
        internal static Dictionary<string, string> EffectsOf(IEnumerable<Node> tiles)
        {
            var o = new Dictionary<string, string>();
            foreach (var n in tiles)
            {
                if (!RawAll(n).Any(x => x.Has("voiceChannelEffect_"))) continue;
                var user = UserOfTile(n.First(x => x.Type == ControlType.Button && x.Has("focusTarget_"))?.Name ?? "", null);
                if (user != null && !o.ContainsKey(user)) o[user] = null;
            }
            return o;
        }
        /// <param name="tiles">each `tileChild_` subtree (with rectangles) and whether it sits in Discord's `focusedVideo_` wrapper</param>
        /// <param name="win">the window's screen box: crops are relative to its top-left</param>
        private static void AddVideoFeeds(List<VideoFeed> feeds, List<(Node tile, bool focused)> tiles, List<VoiceUser> people, IntPtr h, System.Drawing.Rectangle win)
        {
            var seen = new Dictionary<string, int>();
            foreach (var (n, focused) in tiles)
            {
                var video = RawAll(n).FirstOrDefault(x => x.Has("media-engine-video") && x.Rect.Width > 0 && x.Rect.Height > 0);
                var preview = video == null && RawAll(n).Any(x => x.Has("streamPreview_"));   // a stream not watched: Discord's Watch Stream over its preview
                if (video == null && !preview) continue;
                var label = n.First(x => x.Type == ControlType.Button && x.Has("focusTarget_"))?.Name ?? "";
                var user = UserOfTile(label, people);
                var r = video?.Rect ?? default(System.Drawing.Rectangle);
                // grid and focused views alike (**spike**: 3 streams, 3 cameras)
                var stream = IsStreamTile(n);
                // the id keeps the kind: tiles reorder (a stream appearing took the camera's place) and a kept feed must stay what it is
                var key = (user ?? "?") + "#" + (stream ? "stream" : "camera"); seen.TryGetValue(key, out var k); seen[key] = k + 1;
                feeds.Add(new VideoFeed
                {
                    Id = key + "#" + k, Username = user, Name = user ?? "", Watching = video != null, Kind = stream ? "stream" : "camera", DiscordFocused = focused,
                    Live = video == null ? null : new LiveTarget { Handle = h, X = r.X - win.X, Y = r.Y - win.Y, Width = r.Width, Height = r.Height, Fps = stream ? 60 : 30 },   // a stream can be 60 fps (Nitro), a camera is 30
                });
            }
        }
        /// <summary>
        /// `VideoTiles` over a recorded window tree: every tile found at once (live keeps its tiles up to 3 s between searches), the window's
        /// box = the root's. `_lastStream` is read, never written.
        /// </summary>
        private List<VideoFeed> VideoTilesIn(Node root, List<VoiceUser> people, IntPtr h)
        {
            var feeds = new List<VideoFeed>();
            var tiles = RawAll(root).Where(n => (n.Type == ControlType.Group || n.Type == ControlType.Button) && n.Has("tileChild_")).ToList();
            if (tiles.Count == 0) { var box = LocatePip(root); if (box != null && box.Rect.Width > 0 && PipFeedOf(box, h, root.Rect, _lastStream, _tileNames) is VideoFeed pip) feeds.Add(pip); return feeds; }
            AddVideoFeeds(feeds, tiles.Select(n => (n, Ancestors(root, n).Take(3).Any(a => a.Has("focusedVideo_")))).ToList(), people, h, root.Rect);
            return feeds;
        }
        /// <summary>`Videos()` over a recorded tree: out of a call (no Disconnect) none; the call's participants from the same tree stand for the last voice read's.</summary>
        internal List<VideoFeed> ParseVideos(Node root)
        {
            if (!ConnectedIn(LocateUserPanel(root), root)) return new List<VideoFeed>();
            var people = new List<VoiceUser>(); AddParticipantsIn(people, root, false, PathIn(root));
            return VideoTilesIn(root, people, IntPtr.Zero);
        }
        /// <summary>The picture-in-picture box in a recorded tree: the `pictureInPictureVideo_` raw ancestor of a `headerTitle_` within 3 levels of it.</summary>
        private static Node LocatePip(Node root)
        {
            var title = RawAll(root).FirstOrDefault(n => (n.Type == ControlType.Group || n.Type == ControlType.Button) && n.Has("headerTitle_") && Ancestors(root, n).Take(3).Any(a => a.Has("pictureInPictureVideo_")));
            return title == null ? null : Ancestors(root, title).TakeWhile(a => a.Type != ControlType.Window).FirstOrDefault(a => a.Has("pictureInPictureVideo_"));
        }

        /// <summary>The picture-in-picture box as a feed (null when there is none): its video's box, the stream watched before.</summary>
        private VideoFeed PipFeed(IntPtr h, System.Drawing.Rectangle win)
        {
            if (_pipTitle == null) return null;
            var walker = _uia.TreeWalkerFactory.GetRawViewWalker(); AutomationElement box = null;
            try { for (var a = walker.GetParent(_pipTitle); a != null && box == null; a = walker.GetParent(a)) if (HasClass(a, "pictureInPictureVideo_")) box = a; else if (a.ControlType == ControlType.Window) break; }
            catch { _pipTitle = null; return null; }
            var n = box == null ? null : SnapWithRects(box); if (n == null || n.Rect.Width <= 0) { _pipTitle = null; return null; }
            return PipFeedOf(n, h, win, _lastStream, _tileNames);
        }
        /// <summary>
        /// The picture-in-picture as a feed; null when it draws no video. The person: the display name it shows → the one username the call
        /// view paired with it (`_tileNames`); else, with no name shown, the one stream watched before; else no username (the view-model pairs the
        /// name with the room's occupants). Stream or camera by structure (class comment above).
        /// </summary>
        /// <param name="n">the `pictureInPictureVideo_` subtree with rectangles</param>
        private static VideoFeed PipFeedOf(Node n, IntPtr h, System.Drawing.Rectangle win, string lastStream, Dictionary<string, string> shownAs)
        {
            var v = RawAll(n).FirstOrDefault(x => x.Has("video__") && x.Rect.Width > 0 && x.Rect.Height > 0); if (v == null) return null;
            var shown = RawAll(n).FirstOrDefault(x => x.Has("participantName_"));   // a Group; the name is its Text's
            var name = shown == null ? "" : shown.Name.Length > 0 ? shown.Name : RawAll(shown).FirstOrDefault(x => x.Type == ControlType.Text && x.Name.Length > 0)?.Name ?? "";
            var stream = RawAll(n).Any(x => x.Has("viewers_")) || RawAll(n).Count(x => x.Type == ControlType.Button && x.Has("rightTrayIcon_")) >= 2;
            string user = null;
            if (name.Length > 0) { if (shownAs != null && shownAs.TryGetValue(name, out var u)) user = u; }
            else if (stream) user = lastStream;
            var r = v.Rect;
            return new VideoFeed
            {
                Id = (user ?? "?") + "#" + (stream ? "stream" : "camera") + "#0", Username = user, Name = name.Length > 0 ? name : user ?? "", Kind = stream ? "stream" : "camera", Watching = true, Pip = true,
                Live = new LiveTarget { Handle = h, X = r.X - win.X, Y = r.Y - win.Y, Width = r.Width, Height = r.Height, Fps = stream ? 60 : 30 },
            };
        }
        /// <summary>Display name ↔ username from the call view's person tiles: `avatarWrapper_` Image (named by the display name) in a tile whose
        /// label ends in the username. A name two usernames show maps to none (null).</summary>
        internal static void LearnTileNames(IEnumerable<Node> tiles, Dictionary<string, string> into)
        {
            foreach (var n in tiles)
            {
                var avatar = RawAll(n).FirstOrDefault(x => x.Type == ControlType.Image && x.Has("avatarWrapper_")); if (avatar == null || avatar.Name.Length == 0) continue;
                var user = UserOfTile(n.First(x => x.Type == ControlType.Button && x.Has("focusTarget_"))?.Name, null); if (user == null) continue;
                into[avatar.Name] = into.TryGetValue(avatar.Name, out var had) && had != user ? null : user;
            }
        }
        /// <summary>Discord's picture-in-picture "Open in Theater": back to the call view (its video large again).</summary>
        private bool OpenPip() => _pipTitle != null && PressFound(() => _pipTitle, "desktop open in theater", () => { _tilesFound = DateTime.MinValue; return TilesShown(); }, 2500);
        private bool TilesShown() { try { using (ClassRequest().Activate()) return _win.FindAllDescendants(_cf.ByControlType(ControlType.Group)).Any(g => HasClass(g, "tileChild_")); } catch { return false; } }

        /// <summary>
        /// voice.watch: press Discord's Watch Stream on a stream tile (`tileChild_` with `content_ streamPreview_` > `button_`; by username when
        /// given, else the first). A call view focused on one person (`focusedVideo_`) renders no other tile: its tile is pressed first, which
        /// brings back the grid (verified). Done once that person's tile draws video (`media-engine-video`). No call view, or no tile of that
        /// name: the sidebar's LIVE occupant of that name (`WatchOccupant`).
        /// </summary>
        public bool WatchStream(string username)
        {
            if (!Ready()) return false;
            if (username != null && !TilesShown()) return WatchOccupant(username);
            bool Mine(Node n) => username == null || UserOfTile(n.First(x => x.Type == ControlType.Button && x.Has("focusTarget_"))?.Name, null) == username;
            AutomationElement InTile(Func<Node, bool> tile, Func<AutomationElement, bool> el, bool anyone = false)
            {
                List<AutomationElement> tiles;
                using (ClassRequest().Activate()) tiles = _win.FindAllDescendants(_cf.ByControlType(ControlType.Group)).Where(g => HasClass(g, "tileChild_")).ToList();
                foreach (var t in tiles)
                {
                    var n = SnapOf(t); if (n == null || !tile(n) || !anyone && !Mine(n)) continue;
                    var hit = t.FindAllDescendants(_cf.ByControlType(ControlType.Button)).FirstOrDefault(el); if (hit != null) return hit;
                }
                return null;
            }
            AutomationElement WatchButton() => InTile(n => RawAll(n).Any(x => x.Has("streamPreview_")), b => HasClass(b, "button_"));
            bool Watching() { _tilesFound = DateTime.MinValue; return VideoTiles(null).Any(f => f.Watching && f.Kind == "stream" && (username == null || f.Username == username)); }
            var walker = _uia.TreeWalkerFactory.GetRawViewWalker();
            AutomationElement Focused() => InTile(n => true, b => HasClass(b, "focusTarget_") && Ancestor(walker, b, 4, "focusedVideo_"), anyone: true);   // whoever's tile it is (your own stream, seen)
            // a stream that just started has no tile for a moment: up to 3 s for it, its Watch Stream, or a focused view hiding it
            WaitFor(() => Watching() || WatchButton() != null || Focused() != null, 3000);
            if (Watching()) return true;
            if (WatchButton() == null)
            {   // focused on someone: Discord draws only that tile until the focus is pressed off
                if (Focused() != null) PressFound(Focused, "desktop call grid", () => WatchButton() != null || Watching(), 2000);
                if (Watching()) return true;   // the grid drew it already (your own stream needs no Watch press)
            }
            if (username != null && WatchButton() == null) return WatchOccupant(username);   // a room's occupant: the name the sidebar shows, not a tile's handle
            return PressFound(WatchButton, "desktop watch stream", Watching, 5000);
        }

        /// <summary>
        /// Watch Stream as Discord's sidebar offers it: a press on the streaming occupant (`voiceUser_` with its LIVE badge, by the name it shows)
        /// opens their profile card (`user-profile-popout`), whose Streaming activity holds the stream preview (`preview_` Button "Watch Stream: Join
        /// Voice Channel"; outside the room Discord joins it first). Done once a watched stream of the card's username (`userTagUsername_`) draws.
        /// </summary>
        private bool WatchOccupant(string name)
        {
            AutomationElement Occupant()
            {
                try
                {
                    var side = _win.FindFirstDescendant(_cf.ByAutomationId("channels")); if (side == null) return null;
                    var w = Raw; var hits = new List<AutomationElement>();
                    foreach (var b in side.FindAllDescendants(_cf.ByControlType(ControlType.Button)))
                    {
                        if (HasClass(b, "link_") || HasClass(b, "voiceUser_")) continue;   // a channel row; the Invite to Voice prompt
                        var person = w.GetParent(b); if (person == null || !HasClass(person, "voiceUser_")) continue;
                        var live = false; for (var c = w.GetFirstChild(person); c != null && !live; c = w.GetNextSibling(c)) live = HasClass(c, "badge_") && HasClass(c, "notification_");
                        if (live && LiveOccupantName(b) == name) hits.Add(b);
                    }
                    return hits.Count == 1 ? hits[0] : null;   // one exact match or nothing
                }
                catch { return null; }
            }
            AutomationElement Card() { try { using (ClassRequest().Activate()) return _win.FindAllDescendants(_cf.ByControlType(ControlType.Group)).FirstOrDefault(g => HasClass(g, "user-profile-popout")); } catch { return null; } }
            AutomationElement Preview() { try { return Card()?.FindAllDescendants(_cf.ByControlType(ControlType.Button)).FirstOrDefault(b => HasClass(b, "preview_")); } catch { return null; } }
            string CardUser() { try { var t = Card()?.FindAllDescendants().FirstOrDefault(e => HasClass(e, "userTagUsername_")); return t == null ? null : (N(t).Length > 0 ? N(t) : t.FindFirstDescendant(_cf.ByControlType(ControlType.Text)) is AutomationElement x ? N(x) : null); } catch { return null; } }
            if (Occupant() == null) { Log?.Invoke("desktop watch: no live occupant of that name"); return false; }
            if (!PressFound(Occupant, "desktop live occupant", () => Preview() != null, 2500)) { CloseCard(); return false; }
            var user = CardUser();
            bool Watching() { _tilesFound = DateTime.MinValue; return VideoTiles(null).Any(f => f.Watching && f.Kind == "stream" && (user == null || f.Username == user)); }
            if (PressFound(Preview, "desktop profile watch stream", Watching, 8000)) return true;
            CloseCard(); return false;
            void CloseCard() { var h = MainHwnd(); if (h != IntPtr.Zero) Escape(h, () => Card() == null, "desktop profile card"); }
        }
        /// <summary>
        /// video.focus: Discord's call view focused on that person's stream or camera (a press on its tile; Discord then draws it large) or, `on`
        /// false, back to the grid (a press on the focused tile). A focused view renders no other tile: focusing another first presses the
        /// focused one off. Done when the tile sits in `focusedVideo_` (on) / none does (off).
        /// </summary>
        public bool FocusVideo(string username, bool stream, bool on)
        {
            if (!Ready()) return false;
            var walker = _uia.TreeWalkerFactory.GetRawViewWalker();
            List<(AutomationElement target, Node n)> Tiles()
            {
                var o = new List<(AutomationElement, Node)>();
                List<AutomationElement> tiles;
                using (ClassRequest().Activate()) tiles = _win.FindAllDescendants(_cf.ByControlType(ControlType.Group)).Where(g => HasClass(g, "tileChild_")).ToList();
                foreach (var t in tiles)
                {
                    var n = SnapOf(t); if (n == null) continue;
                    var f = t.FindAllDescendants(_cf.ByControlType(ControlType.Button)).FirstOrDefault(b => HasClass(b, "focusTarget_")); if (f != null) o.Add((f, n));
                }
                return o;
            }
            bool IsStream(Node n) => RawAll(n).Any(x => x.Has("videoContainer_") || x.Has("liveIndicator_") || x.Has("streamPreview_"));
            bool Is(Node n) => IsStream(n) == stream && (username == null || UserOfTile(n.First(x => x.Type == ControlType.Button && x.Has("focusTarget_"))?.Name, null) == username);   // null: a picture-in-picture stream of unknown name
            bool IsFocused(AutomationElement f) => Ancestor(walker, f, 4, "focusedVideo_");
            AutomationElement Target() => Tiles().Where(x => Is(x.n)).Select(x => x.target).FirstOrDefault();
            AutomationElement Focused() => Tiles().Select(x => x.target).FirstOrDefault(IsFocused);
            bool TargetFocused() { var t = Target(); return t != null && IsFocused(t); }
            // asked right after each click: from then on Discord re-lays out the call (LiveCapture.HoldAll)
            Func<bool> Landed(Func<bool> done) => () => { LiveCapture.HoldAll(true); return done(); };
            if (!on) { if (Focused() == null) return true; return PressFound(Focused, "desktop call grid", Landed(() => Focused() == null), 2000); }
            if (TargetFocused()) return true;
            if (Target() == null && Focused() == null) OpenPip();   // picture-in-picture: back to the call view first
            if (TargetFocused()) return true;
            if (Target() == null && Focused() != null) PressFound(Focused, "desktop call grid", Landed(() => Target() != null), 2000);
            return PressFound(Target, "desktop focus video " + username, Landed(TargetFocused), 2500);
        }

        /// <summary>
        /// The call view's chat under the videos (a DM call, `wrapper_ verticalSplit_`): Discord's `leftTrayIcon_ arrow_` button hides it (`up_`
        /// on the button while hidden) — the call view then takes the window's height (a focused stream 1043×587 → 1935×1088 in a 2560×1440
        /// window). A server room's call view has no chat under it (`wrapper_ noChat_`); its `leftTrayIcon_` is another button, without
        /// `arrow_` (pressed every 5 s while a stream showed there). True once the state is `hide`; false when there is no such button (a
        /// server room, no call view shown) or it did not change.
        /// </summary>
        public bool CallChat(bool hide)
        {
            if (!Ready()) return false;
            AutomationElement Toggle()
            {
                try { using (ClassRequest().Activate()) return _win.FindAllDescendants(_cf.ByControlType(ControlType.Button)).FirstOrDefault(b => IsChatToggle(b.Properties.ClassName.ValueOrDefault)); }
                catch { return null; }
            }
            bool Hidden() { var b = Toggle(); return b != null && HasClass(b, "up_"); }
            var t = Toggle(); if (t == null) return false;
            if (HasClass(t, "up_") == hide) return true;
            return PressFound(Toggle, hide ? "desktop hide call chat" : "desktop show call chat", () => { LiveCapture.HoldAll(true); return Hidden() == hide; }, 2000);
        }
        internal static bool IsChatToggle(string cls) => HasClass(cls, "leftTrayIcon_") && HasClass(cls, "arrow_");
        /// <summary>`CallChat`'s button in a recorded tree.</summary>
        internal static Node CallChatToggleIn(Node root) => RawAll(root).FirstOrDefault(n => n.Type == ControlType.Button && IsChatToggle(n.Class));

        private static bool Ancestor(FlaUI.Core.ITreeWalker w, AutomationElement e, int levels, string token)
        {
            for (var a = w.GetParent(e); a != null && levels-- > 0; a = w.GetParent(a)) if (HasClass(a, token)) return true;
            return false;
        }

        /// <summary>A stream's tile, not a person's: its video in Discord's zoomable `videoContainer_` (a camera's directly in `videoWrapper_`), the
        /// LIVE badge (`liveIndicator_`), or not watched (`streamPreview_`).</summary>
        private static bool IsStreamTile(Node n) => RawAll(n).Any(x => x.Has("videoContainer_") || x.Has("liveIndicator_") || x.Has("streamPreview_"));

        /// <summary>The participant a tile's label names: its last ", " token when that is one of the call's people (their tile Buttons), else
        /// the last token as is (a stream tile's label ends in the username) — never the words before it.</summary>
        internal static string UserOfTile(string label, List<VoiceUser> people)
        {
            var parts = (label ?? "").Split(new[] { ", " }, StringSplitOptions.RemoveEmptyEntries).Select(p => p.Trim()).Where(p => p.Length > 0).ToList();
            if (parts.Count == 0) return null;
            var names = new HashSet<string>((people ?? new List<VoiceUser>()).Select(p => p.Name), StringComparer.Ordinal);
            var known = parts.LastOrDefault(names.Contains);
            return known ?? (parts.Count > 1 ? parts.Last() : null);
        }
    }
}

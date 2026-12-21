using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;
using FlaUI.Core.AutomationElements;
using FlaUI.Core.Definitions;

namespace DiscordBridge
{
    /// <summary>Voice state, the incoming ring, call tiles and the voice presses.</summary>
    public sealed partial class DesktopDiscord
    {
        public VoiceState Voice(DesktopBackend.Timer t = null)
        {
            t = t ?? new DesktopBackend.Timer();
            var panel = t.Step("panel", () => UserPanel());   // the searches inside it, not the whole window
            var connected = t.Step("conn", () => Connected(panel));
            if (!connected) _streaming = false;
            else if (t.Step("share", () => SharingOf(WithToggles(CallBar()))) is bool live) _streaming = live;   // Discord ends a stream itself (shared window closed, stopped there)
            var switches = t.Step("switches", () => Switches(panel));
            var v = new VoiceState { Connected = connected, Muted = t.Step("mute", () => ToggleOf(SwitchOf(switches, "mute", panel))) ?? false, Deafened = t.Step("deaf", () => ToggleOf(SwitchOf(switches, "deafen", panel))) ?? false, Sharing = _streaming, ChannelText = connected ? "" : null };
            if (connected)
            {   // the panel's link "<channel> / <server>" with its path
                var path = t.Step("path", () => ConnectedPath(out var label) is string p ? Tuple.Create(p, label) : null);
                if (path != null) { v.ChannelPath = path.Item1; if (!string.IsNullOrEmpty(path.Item2)) v.ChannelText = path.Item2; }
            }
            var joinBox = System.Drawing.Rectangle.Empty;
            var scopes = t.Step("scopes", FindCallScopes);
            var join = !connected ? t.Step("ring", () => AnswerButton(out joinBox, scopes)) : null;
            // Tiles exist only beside a call: ours (connected) or one we can join (the call panel's Join button). The scan costs 0.6–0.9 s.
            // The open DM's call panel lists its participants whether or not we joined (parity with the web tier).
            if (connected || join != null) v.Participants = t.Step("tiles", () => CallParticipants(connected, scopes)); else FollowRings(null);
            if (connected) v.Camera = t.Step("camera", () => CameraOn(scopes));
            if (connected) { _people = v.Participants; v.Videos = t.Step("video", () => VideoTiles(v.Participants, scopes)); v.Effects = _effects; } else _people = null;
            v.Shown = ShownToUser();
            if (join != null) IncomingCall(v, joinBox);
            return v;
        }
        /// <summary>
        /// `Voice()` over a recorded window tree, each step searching the view its live search does. `Shown` is the window's state, not the
        /// tree's: false here. Sharing = the call bar's Share toggle (else this instance's `_streaming`), speaking the last ring read; nothing is started or stopped.
        /// </summary>
        internal VoiceState ParseVoice(Node root)
        {
            var panel = LocateUserPanel(root);
            var connected = ConnectedIn(panel, root);
            var v = new VoiceState { Connected = connected, Muted = SwitchIn(panel ?? root, "mute")?.Toggle ?? false, Deafened = SwitchIn(panel ?? root, "deafen")?.Toggle ?? false, Sharing = connected && (SharingOf(CallBarIn(root)) ?? _streaming), ChannelText = connected ? "" : null };
            if (connected && ConnectedPathIn(panel, out var label) is string path) { v.ChannelPath = path; if (!string.IsNullOrEmpty(label)) v.ChannelText = label; }
            var join = !connected ? AnswerIn(root) : null;
            if (connected || join != null) AddParticipantsIn(v.Participants, root, connected, PathIn(root));
            if (connected) { v.Camera = CameraIn(root); v.Videos = VideoTilesIn(root, v.Participants, IntPtr.Zero); v.Effects = EffectsOf(RawAll(root).Where(n => (n.Type == ControlType.Group || n.Type == ControlType.Button) && n.Has("tileChild_"))); }
            if (join != null) IncomingCallIn(v, join.Rect, () => RawAll(root).ToList(), () => PathIn(root) ?? "");
            return v;
        }
        /// <summary>`FindButton` in a recorded tree (control view): a Button named by one of the action's labels, else any element so named.</summary>
        private Node FindButtonIn(Node scope, string action)
        {
            if (scope == null || !_words.TryGetValue(action, out var labels) || labels.Count == 0) return null;
            var names = new HashSet<string>(labels, StringComparer.Ordinal);
            return scope.First(n => n.Type == ControlType.Button && names.Contains(n.Name)) ?? scope.First(n => names.Contains(n.Name));
        }
        /// <summary>`ConnectedPath` over the panel's node (control view, as its live search).</summary>
        private static string ConnectedPathIn(Node panel, out string label)
        {
            label = null; if (panel == null) return null;
            foreach (var a in panel.Desc().Where(x => x.Type == ControlType.Hyperlink))
            {
                var path = PathOf(a.Value);
                if (Regex.IsMatch(path, @"^/channels/\d+/\d+$")) { label = a.Name; return path; }
            }
            return null;
        }
        /// <summary>`AnswerButton` in a recorded tree: the same scopes (`CallScopesIn`), raw view.</summary>
        private static Node AnswerIn(Node root)
        {
            bool Join(Node x) => x.Type == ControlType.Button && x.Has("centerButton_") && x.Has("join_") && !x.Has("active_");
            var sc = CallScopesIn(root);
            return sc == null ? RawAll(root).FirstOrDefault(Join) : sc.Value.floating.Concat(sc.Value.callView).SelectMany(x => new[] { x }.Concat(RawAll(x))).FirstOrDefault(Join);
        }
        /// <summary>`CameraOn` in a recorded tree (raw view).</summary>
        private static bool? CameraIn(Node root)
        {
            var b = RawAll(root).Where(x => x.Type == ControlType.Button && x.Has("centerButton_") && x.Has("attachedButton_")).Skip(1).FirstOrDefault();
            return b == null ? (bool?)null : b.Has("active_");
        }
        /// <summary>The voice channel we are in: the voice panel's link "&lt;channel&gt; / &lt;server&gt;" (`label`), href = its path. Null when not in voice.</summary>
        private string ConnectedPath(out string label)
        {
            label = null; var p = UserPanel(); if (p == null) return null;
            try
            {
                foreach (var a in p.FindAllDescendants(_cf.ByControlType(ControlType.Hyperlink)))
                {
                    var path = PathOf(Prop<string>(a, _uia.PropertyLibrary.Value.Value) ?? "");
                    if (Regex.IsMatch(path, @"^/channels/\d+/\d+$")) { label = N(a); return path; }
                }
            }
            catch { }
            return null;
        }

        /// <summary>
        /// A call waiting for us (shared rule, see VoiceState.IncomingCall): a `centerButton_` Button with the `join_` token. Inside `callContainer_`
        /// = the open DM's call panel → that DM's id; else the ring popup, whose `title_` element holds the caller's name. Language-free.
        /// </summary>
        private void IncomingCall(VoiceState v, System.Drawing.Rectangle jb) => IncomingCallIn(v, jb, Classed, CurrentPath);
        /// <param name="elements">every element of the window, raw view in document order (class, name, box)</param>
        /// <param name="path">the page path (`CurrentPath`), asked only for the open DM's own call panel</param>
        private void IncomingCallIn(VoiceState v, System.Drawing.Rectangle jb, Func<List<Node>> elements, Func<string> path)
        {
            try
            {
                v.IncomingCall = true;
                // by containment, not by walking up from the button (the walker's GetParent on it threw NullReference every poll: it
                // came from a class-cached search without live elements, see ClassRequest). Every element's class + box in one cached search, the
                // button's center (from the search that found it) inside the container.
                if (jb.Width <= 0) return;
                var jx = jb.X + jb.Width / 2; var jy = jb.Y + jb.Height / 2;
                bool Holds(System.Drawing.Rectangle r) => r.Width > 0 && r.Contains(jx, jy);
                var all = elements();
                // still ringing = the decline button sits in the same popup / panel as the join button
                var holder = all.Where(e => (e.Has("elevationHigh_") || e.Has("callContainer_")) && Holds(e.Rect)).OrderBy(e => e.Rect.Width * e.Rect.Height).FirstOrDefault();
                if (holder != null) v.Ringing = all.Any(e => e.Has("centerButton_") && e.Has("disconnect_") && e.Rect.Width > 0 && holder.Rect.Contains(e.Rect));
                if (all.Any(e => e.Has("callContainer_") && Holds(e.Rect)))
                {   // the open DM's own call panel → that DM; anything else is the ring popup (any view), whose DM is not the open one
                    var p = path(); if (p != null && p.StartsWith("/channels/@me/")) v.Incoming = p.Split('/')[3];
                    return;
                }
                // the ring popup: the smallest `elevationHigh_` layer around the button holds the caller's name in its `title_` element
                var popup = all.Where(e => e.Has("elevationHigh_") && Holds(e.Rect)).OrderBy(e => e.Rect.Width * e.Rect.Height).FirstOrDefault();
                if (popup == null) return;
                bool Inside(System.Drawing.Rectangle r) => r.Width > 0 && popup.Rect.Contains(r);
                // a video call's popup offers Join Video Call beside Join Call (two `join_` center buttons, same classes); a voice call's only Join Call
                v.IncomingVideo = all.Count(e => e.Has("centerButton_") && e.Has("join_") && Inside(e.Rect)) >= 2;
                // `title_` is a nameless container; the caller's name is its text, the next named element in document order (
                // title_ '' → '<caller>' → subtitle_ 'Incoming Call...' → Dismiss → Join Call)
                var ti = all.FindIndex(e => e.Has("title_") && Inside(e.Rect));
                if (ti >= 0) v.IncomingName = all[ti].Name.Length > 0 ? all[ti].Name : all.Skip(ti + 1).FirstOrDefault(e => e.Name.Trim().Length > 0)?.Name;
            }
            catch (Exception ex) { Log?.Invoke("incoming call: " + ex.Message); }
        }
        /// <summary>Every element (raw view) with its class, name and box, from one cached search: only while a call rings.</summary>
        private List<Node> Classed()
        {
            // one search, each element's own three properties cached (a whole-subtree cache of the window failed with E_FAIL)
            var cr = new FlaUI.Core.CacheRequest { TreeScope = TreeScope.Element, AutomationElementMode = AutomationElementMode.None };
            var p = _uia.PropertyLibrary; cr.Add(p.Element.ClassName); cr.Add(p.Element.Name); cr.Add(p.Element.BoundingRectangle);
            using (cr.Activate())
                return _win.FindAllDescendants(FlaUI.Core.Conditions.TrueCondition.Default).Select(c =>
                {
                    var e = new Node();
                    try { e.Class = c.Properties.ClassName.ValueOrDefault ?? ""; e.Name = c.Properties.Name.ValueOrDefault ?? ""; e.Rect = c.Properties.BoundingRectangle.ValueOrDefault; } catch { }
                    return e;
                }).ToList();
        }
        private static AutomationElement RawFind(FlaUI.Core.ITreeWalker w, AutomationElement root, Func<AutomationElement, bool> test, int depth)
        {
            for (var c = w.GetFirstChild(root); c != null; c = w.GetNextSibling(c)) { if (test(c)) return c; if (depth > 1) { var d = RawFind(w, c, test, depth - 1); if (d != null) return d; } }
            return null;
        }
        /// <summary>Voice, not video: the video join Button carries `active_` too.</summary>
        private AutomationElement AnswerButton() => AnswerButton(out _, null);
        /// <summary>
        /// Every button's class and box in one call; the box read from that same search (the button pulses while it rings: callers use `box`, or
        /// search again, rather than a box read later).
        /// </summary>
        private AutomationElement AnswerButton(out System.Drawing.Rectangle box, CallScopes scopes = null)
        {
            box = System.Drawing.Rectangle.Empty;
            if (_answerRequest == null) { _answerRequest = new FlaUI.Core.CacheRequest { TreeScope = TreeScope.Element }; _answerRequest.Add(_uia.PropertyLibrary.Element.ClassName); _answerRequest.Add(_uia.PropertyLibrary.Element.BoundingRectangle); }
            scopes = scopes ?? FindCallScopes();   // the ring popup or the open DM's call panel (CallScopes)
            using (_answerRequest.Activate())
            {
                var buttons = FindIn(scopes, scopes.Floating.Concat(scopes.CallView), _cf.ByControlType(ControlType.Button));
                var b = buttons.FirstOrDefault(x => HasClass(x, "centerButton_") && HasClass(x, "join_") && !HasClass(x, "active_"));
                try { if (b != null) box = b.Properties.BoundingRectangle.ValueOrDefault; } catch { }
                return b;
            }
        }
        private FlaUI.Core.CacheRequest _answerRequest;
        /// <summary>
        /// DM call tiles: a childless Button "&lt;handle&gt;[, &lt;State&gt;]" inside ListItem &lt; nameless List, outside the sidebar and messages.
        /// The state word is Discord's own (tileMuted/tileDeafened terms, English until a pack carries them); no icon signature on this tier.
        /// </summary>
        /// <summary>
        /// Call tiles = ListItems with the `participant_` class token > Group > Button "&lt;handle&gt;[, &lt;State&gt;]" (+ the avatar Image, named
        /// with blanks — the old "exactly one named descendant" rule skipped every tile: participants were empty). One search with the
        /// items' classes cached instead of walking every ListItem's ancestors (0.6–0.9 s per in-call poll).
        /// </summary>
        /// <param name="connected">in this call: its avatar rings are read for speaking (DesktopDiscord.Speaking)</param>
        private List<VoiceUser> CallParticipants(bool connected, CallScopes scopes = null)
        {
            scopes = scopes ?? FindCallScopes();
            var out_ = new List<VoiceUser>(); var rings = new List<(string, System.Drawing.Rectangle)>();
            try
            {
                List<AutomationElement> tiles;
                using (ClassRequest().Activate())
                    tiles = FindIn(scopes, scopes.CallView, _cf.ByControlType(ControlType.ListItem)).Where(li => HasClass(li, "participant_")).ToList();
                if (tiles.Count > 0) AddParticipants(out_, tiles.Select(t => SnapWithRects(t)), connected, rings);
                else if (IsDmPath(DocumentPath()))
                {
                    using (ClassRequest().Activate())
                        tiles = FindIn(scopes, scopes.CallView, _cf.ByControlType(ControlType.Group)).Where(g => HasClass(g, "tileChild_")).ToList();
                    var walker = _uia.TreeWalkerFactory.GetRawViewWalker();
                    bool Focused(AutomationElement g) { try { return Ancestor(walker, g, 3, "focusedVideo_"); } catch { return false; } }   // tileChild < tile_ < wrapper focusedVideo_
                    // a focused tile renders no other (desktop only, also after the stream ended; the web keeps a strip): the people last read in
                    // this call stay (one who leaves meanwhile stays until the grid shows again)
                    if (AddGridParticipants(out_, tiles.Select(t => (SnapWithRects(t), Focused(t)))) && _people != null)
                        out_ = _people.Concat(out_.Where(u => _people.All(p => p.Name != u.Name))).ToList();   // in their order and last state
                }
            }
            catch (Exception ex) { Log?.Invoke("call participants: " + ex.Message); }
            FollowRings(rings);
            return out_;
        }
        /// <summary>Each tile's person; `rings` (null: not wanted) collects the avatar circles SpeakingRings reads, speaking is what it saw last.</summary>
        private void AddParticipants(List<VoiceUser> into, IEnumerable<Node> tiles, bool connected, List<(string, System.Drawing.Rectangle)> rings)
        {
            foreach (var n in tiles)
            {
                var b = n?.First(x => x.Type == ControlType.Button);
                if (b == null || b.Name.Trim().Length == 0) continue;
                var u = TileUser(b.Name, handle: true); var ring = RingOf(n);
                if (connected && ring.Width > 0) rings?.Add((u.Name, ring));
                u.Speaking = connected && _rings.IsSpeaking(u.Name);
                into.Add(u);
            }
        }
        /// <summary>
        /// A DM call while someone streams (app 1.0.9267): no `participant_` tiles, Discord's video grid instead — `tileChild_` > `focusTarget_`
        /// "&lt;words&gt;, [stream, ]&lt;username&gt;" (English "Call tile"), no state word even when muted or deafened; the streamer has a second,
        /// stream tile. A person = a non-stream tile, named by the label's last token, once; a streamer without one (the focused view) by the
        /// stream's. Server rooms draw the same grid but their people are the sidebar's occupants (display names, state): read in DMs only.
        /// </summary>
        /// <param name="tiles">each `tileChild_` subtree and whether it sits in Discord's `focusedVideo_` wrapper</param>
        /// <returns>the grid shows only some people: a focused tile (Discord draws no other) or stream tiles alone</returns>
        private static bool AddGridParticipants(List<VoiceUser> into, IEnumerable<(Node n, bool focused)> tiles)
        {
            var all = tiles.Where(t => t.n != null).Select(t => (t.focused, stream: IsStreamTile(t.n), label: t.n.First(x => x.Type == ControlType.Button && x.Has("focusTarget_"))?.Name ?? "")).ToList();
            foreach (var (_, _, label) in all.Where(t => !t.stream).Concat(all.Where(t => t.stream)))
            {
                var name = UserOfTile(label, null);
                if (name != null && !into.Any(u => u.Name == name)) into.Add(new VoiceUser { Name = name, Label = label });
            }
            return all.Any(t => t.focused) || all.Count > 0 && all.All(t => t.stream);
        }
        private static bool IsDmPath(string path) => path?.StartsWith("/channels/@me/") == true;
        /// <summary>`CallParticipants`' tiles in a recorded tree: raw-view ListItems with `participant_` (the live search runs under ClassRequest, a raw-view filter).</summary>
        private static IEnumerable<Node> ParticipantTiles(Node root) => RawAll(root).Where(n => n.Type == ControlType.ListItem && n.Has("participant_"));
        /// <summary>`CallParticipants` over a recorded tree: the `participant_` tiles, else (a DM's video grid) the grid's people.</summary>
        private void AddParticipantsIn(List<VoiceUser> into, Node root, bool connected, string path)
        {
            var tiles = ParticipantTiles(root).ToList();
            if (tiles.Count > 0) AddParticipants(into, tiles, connected, null);
            else if (IsDmPath(path)) AddGridParticipants(into, RawAll(root).Where(n => n.Type == ControlType.Group && n.Has("tileChild_")).Select(n => (n, Ancestors(root, n).Take(3).Any(a => a.Has("focusedVideo_")))));
        }

        /// <summary>A person's Button "&lt;name&gt;[, &lt;State&gt;]" (call tiles and voice-channel occupants share it): the state word is Discord's own, matched to the tileMuted/tileDeafened terms.</summary>
        private VoiceUser TileUser(AutomationElement b) => TileUser(N(b));
        /// <param name="handle">a call tile: the name is a username, which holds no separator, so it ends at the first one whatever state words
        /// follow ("<username>, Muted by you" once you muted them for yourself: a state word no pack carries)</param>
        private VoiceUser TileUser(string label, bool handle = false)
        {
            _terms.TryGetValue("tileMuted", out var muted); _terms.TryGetValue("tileDeafened", out var deafened);
            var cut = label.LastIndexOfAny(StatusSeparators); var state = cut > 0 ? label.Substring(cut + 1).Trim() : "";
            var isDeaf = state.Length > 0 && string.Equals(state, deafened, StringComparison.OrdinalIgnoreCase);
            var isMute = isDeaf || (state.Length > 0 && string.Equals(state, muted, StringComparison.OrdinalIgnoreCase));
            if (isMute) WordFallback(isDeaf ? "tileDeafened" : "tileMuted");
            var first = label.IndexOfAny(StatusSeparators);
            var name = handle && first > 0 ? label.Substring(0, first).Trim()
                     : isMute ? label.Substring(0, cut).Trim() : label.Trim();   // a comma inside a name stays when no state word follows it
            return new VoiceUser { Name = name, Label = label, Muted = isMute, Deafened = isDeaf };
        }

        /// <summary>A voice room's sidebar row as Channels() lists it: a `link_` Button, or (app 1.0.9266, the room we are in) a `link_` Hyperlink without href; a thread's `link_` Button sits under `typeThread_`.</summary>
        private AutomationElement VoiceRow(string name) => _win.FindFirstDescendant(_cf.ByAutomationId("channels"))?.FindAllDescendants(_cf.ByControlType(ControlType.Button).Or(_cf.ByControlType(ControlType.Hyperlink)))
                         .FirstOrDefault(e => RowTitle(N(e)) == name && HasClass(e, "link_") && Href(e).Length == 0 && !HasAncestor(e, a => HasClass(a, "typeThread_")));
        /// <param name="id">the channel's id when known (VoiceIds), else null: then the voice panel's label names it, in server `guild`</param>
        /// <returns>"ok"; "not-found" (no row to press); "not-joined" (pressed, Discord did not connect to it: logged by structure)</returns>
        public string JoinVoice(string channelName, string id = null, string guild = null)
        {
            if (!Ready()) return "not-found";
            ShowServer(guild);   // another server's room: its sidebar first
            var el = VoiceRow(channelName) ?? Reveal(() => VoiceRow(channelName), "desktop reveal voice '" + channelName + "'");   // the sidebar is virtualized: far rows are not in the tree
            if (el == null) { Log?.Invoke("desktop join '" + channelName + "': not found"); return "not-found"; }
            var before = DocumentPath();
            // joined = the voice panel names this channel (a Disconnect button alone is there before the click when already in a call), or, for a
            // row without id, the pressed row turned into the room we are in (a `link_` Hyperlink without href) under this server's panel link
            bool Joined()
            {
                var p = ConnectedPath(out var label); if (p == null) return false;
                if (id != null) return p.EndsWith("/" + id);
                return p.StartsWith("/channels/" + guild + "/") && (label.StartsWith(channelName + " / ") || VoiceRow(channelName)?.ControlType == ControlType.Hyperlink);
            }
            // a client mod (Vencord's VoiceChatDoubleClick) joins a room only on a double-click: after a press without a connection, one double-click
            // (on stock Discord the second press is a no-op: refused stays refused, a joined room's row only shows its view)
            if (Press(el, "desktop join '" + channelName + "'", Joined, 4000)
             || !Joined() && GhostClick(() => VoiceRow(channelName), "desktop join '" + channelName + "' double-click", Joined, 4000, twice: true))
            {
                WaitFor(() => DocumentPath() == ConnectedPath(out _), 1000);   // the click also shows the call: the tail poll follows it at once
                return "ok";
            }
            JoinEvidence(before, guild);
            return "not-joined";
        }
        /// <summary>After a press Discord did not answer with a connection: what it showed instead, by structure only (no names), for a user's log.</summary>
        private void JoinEvidence(string before, string guild)
        {
            try
            {
                var now = DocumentPath(); var panel = UserPanel(); var p = ConnectedPath(out var label);
                var join = AnswerButton(out _) != null;
                var modal = _win.FindAllDescendants(_cf.ByControlType(ControlType.Window)).Length;
                Log?.Invoke($"desktop join evidence: path {(now == before ? "unchanged" : now?.StartsWith("/channels/" + guild + "/") == true ? "moved in the server" : "moved elsewhere")}, "
                          + $"panel {(panel != null)}, connected {Connected(panel)}, panel link {(p == null ? "none" : (p.StartsWith("/channels/" + guild + "/") ? "this server" : "another server") + $", label {label?.Length ?? 0} chars, ' / ' {(label?.Contains(" / ") == true)}")}, "
                          + $"join button {join}, modal windows {modal}");
            }
            catch (Exception ex) { Log?.Invoke("desktop join evidence: " + ex.Message); }
        }
        public bool Leave() { var ok = PressFound(() => BarDisconnect(), "desktop disconnect", () => !Connected(UserPanel())); if (ok) _streaming = false; return ok; }
        public bool ToggleMute() { var was = ToggleOf(SwitchButton("mute")); return PressFound(() => SwitchButton("mute"), "desktop mute", () => ToggleOf(SwitchButton("mute")) != was); }
        public bool ToggleDeafen() { var was = ToggleOf(SwitchButton("deafen")); return PressFound(() => SwitchButton("deafen"), "desktop deafen", () => ToggleOf(SwitchButton("deafen")) != was); }
        public bool StopShare()
        {
            bool Off() => SharingOf(WithToggles(CallBar())) == false;
            // a press right after the stream started was lost (the panel had just rendered): once more while it still runs
            var ok = PressFound(() => BarStopShare(), "desktop stop share", Off, 3000) || !Off() && PressFound(() => BarStopShare(), "desktop stop share again", Off, 3000);
            if (ok) _streaming = false;
            return ok;
        }
        /// <summary>Open DM's call: join the ongoing one ("Join Call") else start one ("Start Voice Call"); done once Disconnect shows.</summary>
        public bool Call()
        {
            // after a call ends the DM header is without its call buttons for a moment (a call 0.7 s after a hang-up: "not found")
            if (InDm()) WaitFor(() => HeaderStartCall() != null, 3000);
            return PressFound(() => HeaderStartCall(), "desktop call", () => Connected(UserPanel()), 4000);
        }
        /// <summary>Decline the call that waits: the `disconnect_` center Button inside the smallest ring popup / call panel box that holds the join
        /// Button (by containment, like IncomingCall); done once that button is gone (the open DM's call panel keeps "Join Call": the call goes on).</summary>
        public bool Dismiss() => PressFound(() => Ready() ? DismissButton() : null, "desktop dismiss", () => DismissButton() == null, 3000);
        private AutomationElement DismissButton()
        {
            var join = AnswerButton(out var jb); if (join == null || jb.Width <= 0) return null;
            var jx = jb.X + jb.Width / 2; var jy = jb.Y + jb.Height / 2;
            var box = Classed().Where(e => (e.Has("elevationHigh_") || e.Has("callContainer_")) && e.Rect.Width > 0 && e.Rect.Contains(jx, jy))
                               .OrderBy(e => e.Rect.Width * e.Rect.Height).FirstOrDefault()?.Rect;
            if (box == null) return null;
            var b = box.Value;
            return _win.FindAllDescendants(_cf.ByControlType(ControlType.Button)).FirstOrDefault(x =>
            {
                if (!HasClass(x, "centerButton_") || !HasClass(x, "disconnect_")) return false;
                var r = x.BoundingRectangle; var cx = r.X + r.Width / 2; var cy = r.Y + r.Height / 2;
                return r.Width > 0 && b.Contains(cx, cy);
            });
        }
        /// <summary>The call bar's camera button: the second `attachedButton_` center Button (the first is the mic), present only while the call's
        /// conversation is open. On = `active_` (+ `greenGlow_`); off = `primaryDark_` (a DM call). Language-free.</summary>
        /// A live element (a press reads its box again and again while it settles; elements from the class-cached search threw COMException there).
        private AutomationElement CameraButton() { var s = FindCallScopes(); return FindIn(s, s.CallView, _cf.ByControlType(ControlType.Button)).Where(x => HasClass(x, "centerButton_") && HasClass(x, "attachedButton_")).Skip(1).FirstOrDefault(); }
        /// <summary>The camera button's state, from the class-cached search; read inside the activation (a cached element read live throws, and
        /// HasClass then said "off" while the camera was on).</summary>
        private bool? CameraOn(CallScopes scopes = null)
        {
            scopes = scopes ?? FindCallScopes();
            if (_answerRequest == null) AnswerButton(out _, scopes);   // the class + box cache request
            using (_answerRequest.Activate())
            {
                var b = FindIn(scopes, scopes.CallView, _cf.ByControlType(ControlType.Button)).Where(x => HasClass(x, "centerButton_") && HasClass(x, "attachedButton_")).Skip(1).FirstOrDefault();
                return b == null ? (bool?)null : HasClass(b, "active_");
            }
        }
        public string Camera(bool on)
        {
            if (!Ready()) return "not-shown";
            if (!Connected(UserPanel())) return "not-in-call";
            var now = CameraOn();
            if (now == on) return "ok";
            if (now == null) return "not-in-view";
            return PressFound(() => CameraButton(), on ? "desktop camera on" : "desktop camera off", () => CameraOn() == on, 4000) ? "ok" : "unconfirmed";
        }
        /// <summary>Join the call that waits (ring popup or the open DM's panel), whichever DM it is.</summary>
        public bool Answer()
        {
            // it pulses while it rings: each stillness read takes a fresh box
            bool Go(string what) => PressFound(() => Ready() ? AnswerButton() : null, what, () => Connected(UserPanel()), 4000, box: () => { AnswerButton(out var b); return b; });
            // a press 1.4 s after the ring began was lost (the popup still coming in): once more while it still rings
            return Go("desktop answer") || !Connected(UserPanel()) && Ready() && AnswerButton() != null && Go("desktop answer again");
        }

        /// <summary>
        /// Press what `find` returns. Hidden/minimized, Discord's tree lags or lacks parts (renderer throttled: the incoming-call
        /// "Join Call" was absent, and "Disconnect" appeared seconds after a join) → a miss there is searched again inside the ghost, once shown.
        /// Visible, the tree is current: a miss is a miss (no ghost blink for nothing).
        /// </summary>
        private bool PressFound(Func<AutomationElement> find, string what, Func<bool> done, int doneMs = 1500, Func<System.Drawing.Rectangle> box = null)
        {
            var el = find(); var h = MainHwnd();
            if (h == IntPtr.Zero || DiscordInFront(h)) return Press(el, what, done, doneMs);
            if (el == null && IsWindowVisible(h) && !IsIconic(h)) { Log?.Invoke(what + ": not found"); return false; }
            return GhostClick(find, what, done, doneMs, box);
        }
    }
}

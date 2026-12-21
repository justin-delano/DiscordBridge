using System;
using System.Collections.Generic;
using System.Drawing;
using System.Linq;
using FlaUI.Core.AutomationElements;
using FlaUI.Core.Conditions;
using FlaUI.Core.Definitions;

namespace DiscordBridge
{
    /// <summary>
    /// Speaking in a call (app 1.0.9266): tile `participant_` > Group > `wrapper_` > `callAvatarMaskContainer_` > [Image `callAvatarMask_`, `border_`]. The
    /// `border_` Group exists while the person is unmuted (absolute, inset 0, radius 50%: its box = the avatar circle) and carries the inline
    /// speaking shadow, which no tree shows → `SpeakingRings` reads its pixels between voice polls; each poll re-reads the boxes.
    /// </summary>
    public sealed partial class DesktopDiscord
    {
        private readonly SpeakingRings _rings = new SpeakingRings();
        private event Action<HashSet<string>> RoomChanged;
        /// <summary>The people speaking now, raised whenever the set changes (not by the voice poll): a DM call's usernames from the ring capture's
        /// timer, a server room's occupant names from `ReadRoomSpeaking` on the worker.</summary>
        public event Action<HashSet<string>> SpeakingChanged { add { _rings.Changed += value; RoomChanged += value; } remove { _rings.Changed -= value; RoomChanged -= value; } }

        private AutomationElement _roomRow; private HashSet<string> _roomOn = new HashSet<string>(StringComparer.Ordinal);
        /// <summary>
        /// A server room's speakers (worker thread, between polls): the joined room's row alone (live, both tiers: `usernameSpeaking_` on the person's
        /// name flips with their voice), re-found when Discord re-renders it. The joined room = the sidebar's `link_` Hyperlink with an empty href.
        /// </summary>
        public void ReadRoomSpeaking()
        {
            if (_win == null) return;
            Node Joined(Node r) => r?.First(x => x.Type == ControlType.Hyperlink && x.Has("link_") && string.IsNullOrEmpty(x.Value));
            var row = _roomRow == null ? null : Cached(() => SnapOf(_roomRow), null);
            var vb = Joined(row);
            if (vb == null) { _roomRow = Cached<AutomationElement>(FindRoomRow, null); row = _roomRow == null ? null : Cached(() => SnapOf(_roomRow), null); vb = Joined(row); }
            RaiseRoom(vb == null ? new HashSet<string>(StringComparer.Ordinal) : new HashSet<string>(Occupants(row, vb).Where(u => u.Speaking).Select(u => u.Name), StringComparer.Ordinal));
        }
        public void StopRoomSpeaking() { _roomRow = null; RaiseRoom(new HashSet<string>(StringComparer.Ordinal)); }
        private void RaiseRoom(HashSet<string> on)
        {
            if (on.SetEquals(_roomOn)) return;
            _roomOn = on;
            try { RoomChanged?.Invoke(new HashSet<string>(on, StringComparer.Ordinal)); } catch { }
        }
        /// <summary>The joined room's ListItem: its empty-href Hyperlink under `#channels`, up the control view.</summary>
        private AutomationElement FindRoomRow()
        {
            var root = _win.FindFirstDescendant(_cf.ByAutomationId("channels"));
            var link = root?.FindFirstDescendant(_cf.ByControlType(ControlType.Hyperlink).And(new PropertyCondition(_uia.PropertyLibrary.Value.Value, "")));
            var walker = _uia.TreeWalkerFactory.GetControlViewWalker();
            for (var e = link; e != null && !Equals(e, root); e = walker.GetParent(e)) if (e.ControlType == ControlType.ListItem) return e;
            return null;
        }

        /// <summary>The avatar circle's screen box: the `border_` inside `callAvatarMaskContainer_`; empty for a muted person or a video tile.</summary>
        internal static Rectangle RingOf(Node tile) => RawPairs(tile).FirstOrDefault(p => p.node.Has("border_") && p.parent.Has("callAvatarMaskContainer_")).node?.Rect ?? Rectangle.Empty;

        /// <summary>Screen boxes → window-relative crops on Discord's main window; null = stop (no call, no tiles, Web mode, dispose).</summary>
        private void FollowRings(List<(string user, Rectangle box)> rings)
        {
            _rings.Log = s => Log?.Invoke(s);
            var h = rings == null || rings.Count == 0 ? IntPtr.Zero : MainHwnd();
            if (h == IntPtr.Zero || !LiveCapture.Measure(h, out _, out _, out var win)) { _rings.Stop(); return; }
            _rings.Follow(h, rings.Select(r => new SpeakingRings.Ring { User = r.user, Rect = new Rectangle(r.box.X - win.X, r.box.Y - win.Y, r.box.Width, r.box.Height) }).ToList());
        }
    }
}

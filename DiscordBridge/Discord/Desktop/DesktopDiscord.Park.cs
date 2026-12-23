using System;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;

namespace DiscordBridge
{
    /// <summary>
    /// Live reads while Discord is minimized or in the tray: Chromium stops rendering a window it counts as hidden or occluded, and its UIA tree
    /// freezes (a new message never arrived in 15 s). Chromium's rule is geometric: some part of the window on a monitor and not under an opaque
    /// window. Parked = layered alpha 0, click-through, no-activate, topmost, placed so one pixel column of its frame lies on the rightmost monitor's edge
    /// (the rest off-screen): Chromium counts it visible, nobody sees or hits it, and `PartlyUncovered(h, 1)` checks that state every poll.
    /// The first park put it wholly off-screen at -32000: live until Chromium next re-evaluated occlusion (any window change on the system), then
    /// frozen — at random, 2–5 rounds in 10; the sliver stayed live through the same tests. Toolwindow when it came from the tray
    /// (no taskbar button, out of alt-tab); a minimized one keeps its button. When Discord takes the foreground (tray icon, taskbar button, alt-tab)
    /// it goes back where it was; Mode=Web or shutdown put it back as it was. Presses: `WithShown` moves it to its real place and back.
    /// </summary>
    public sealed partial class DesktopDiscord
    {
        [StructLayout(LayoutKind.Sequential)]
        private struct WINDOWPLACEMENT { public int length, flags, showCmd; public POINT minPos, maxPos; public RECT normal; }
        [DllImport("user32.dll")] private static extern bool GetWindowPlacement(IntPtr h, ref WINDOWPLACEMENT wp);
        [DllImport("user32.dll")] private static extern bool SetWindowPlacement(IntPtr h, ref WINDOWPLACEMENT wp);
        private delegate void WinEventProc(IntPtr hook, uint ev, IntPtr h, int obj, int child, uint thread, uint time);
        [DllImport("user32.dll")] private static extern IntPtr SetWinEventHook(uint min, uint max, IntPtr mod, WinEventProc proc, uint pid, uint tid, uint flags);
        [DllImport("user32.dll")] private static extern bool UnhookWinEvent(IntPtr hook);
        [DllImport("user32.dll")] private static extern int GetMessage(out MSG m, IntPtr h, uint min, uint max);
        [DllImport("user32.dll")] private static extern bool PostThreadMessage(uint tid, uint msg, IntPtr w, IntPtr l);
        [StructLayout(LayoutKind.Sequential)] private struct MSG { public IntPtr h; public uint msg; public IntPtr w, l; public uint time; public POINT pt; }
        // vtable order matters: every method up to AddTab must be declared
        [ComImport, Guid("56FDF342-FD6D-11d0-958A-006097C9A090"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface ITaskbarList { void HrInit(); void AddTab(IntPtr h); }
        [ComImport, Guid("56FDF344-FD6D-11d0-958A-006097C9A090")] private class TaskbarList { }

        private const int WPF_RESTORETOMAXIMIZED = 0x2;
        private IntPtr _parked; private WINDOWPLACEMENT _parkedFrom; private bool _parkedFromTray; private int _parkedEx; private Alpha _parkedAlpha;   // where/how it was before
        private bool _sliverCoveredLogged;
        private bool _parkFrontLeft;   // the foreground has been elsewhere since the park: Discord in front again is the user's doing
        private Thread _hookThread; private uint _hookTid; private WinEventProc _onForeground;   // the delegate must outlive the hook
        private int _selfUntil; private bool _selfSeen;   // Environment.TickCount when our last window operation (park, unpark, ghost) ended: window events up to then are ours
        private void SelfOpDone() { _selfUntil = Environment.TickCount; _selfSeen = true; }
        // no operation yet = nothing is ours: against 0, every event read as ours once the tick count turned negative (24.9 days of uptime)
        private bool Ours(uint eventTime) { var d = unchecked((int)eventTime - _selfUntil); return _selfSeen && d <= 0 && d > -SelfOpSpanMs; }
        private const int SelfOpSpanMs = 60000;

        private static WINDOWPLACEMENT Placement(IntPtr h) { var wp = new WINDOWPLACEMENT { length = Marshal.SizeOf(typeof(WINDOWPLACEMENT)) }; GetWindowPlacement(h, ref wp); return wp; }

        /// <summary>`on`: Discord feeds the plugin → a minimized/tray window is parked (a parked one is kept in place). Off: back as it was.</summary>
        public void KeepLive(bool on)
        {
            if (!on) _rings.Stop();   // Web mode / dispose: the voice poll no longer reads this window's tiles
            var h = MainHwnd(); if (h == IntPtr.Zero) return;
            lock (_ghostLock)
            {
                if (!on) { Unpark(true); return; }
                var visible = IsWindowVisible(h); var iconic = IsIconic(h); var shownBefore = visible;
                // parked yet back in front: the user opened it and the hook missed it (an event during our own operation) — it would stay
                // invisible. Only a return: a window minimized while in front keeps the foreground parked (unparked at once, live)
                if (_parked == h && visible && !iconic)
                {
                    var front = Within(GetForegroundWindow(), h);
                    if (!front) _parkFrontLeft = true;
                    else if (_parkFrontLeft) { Log?.Invoke("parked Discord came back to the front: unparked"); Unpark(false); return; }
                }
                if (_parked == h && visible && !iconic)
                {
                    if (_pageAsleep) { var l = FgLock(); try { WakePage(h, l); } finally { FgUnlock(l); SelfOpDone(); } }   // no lock at the park (a game in front): again each poll
                    KeepSliver(h); return;
                }
                if (visible && !iconic) return;                                                   // the user sees it: live
                var again = _parked == h; _parked = IntPtr.Zero;                                  // hidden/minimized again since: keep the first "before"
                var wp = Placement(h);
                if (again) { wp.normal = _parkedFrom.normal; wp.flags = _parkedFrom.flags; visible = !_parkedFromTray; }
                var ex = again ? _parkedEx : GetWindowLong(h, GWL_EXSTYLE); var alpha = again ? _parkedAlpha : SaveAlpha(h, ex);
                SetTransitions(h, false);
                var locked = FgLock();
                try
                {
                    if (iconic) { ShowWindow(h, 0); Handled(h); }                             // hide first: a direct un-minimize took the foreground (Ghost)
                    SetWindowLong(h, GWL_EXSTYLE, ex | WS_EX_LAYERED | WS_EX_TRANSPARENT | WS_EX_NOACTIVATE | (visible ? 0 : WS_EX_TOOLWINDOW));
                    SetLayeredWindowAttributes(h, 0, 0, 0x2 /*LWA_ALPHA*/);
                    // restored where it was (SetWindowPlacement pulls an off-screen rect onto a monitor: the first try put Discord at 0,0), then to the sliver
                    var n = wp; n.flags = 0; n.showCmd = 4 /*SW_SHOWNOACTIVATE*/;
                    SetWindowPlacement(h, ref n);
                    if (!shownBefore) WakePage(h, locked);   // a tray window: its page may sleep (Discord's own close)
                    if (_switchSeen == null) ProbeSwitch(h);   // off-screen first: whether this Discord stays live there decides the spot
                    PlaceParked(h);
                }
                finally { SetTransitions(h, true); FgUnlock(locked); SelfOpDone(); }
                _parked = h; _parkedFrom = wp; _parkedFromTray = !visible; _parkedEx = ex; _parkedAlpha = alpha; _sliverCoveredLogged = false;
                _parkFrontLeft = !Within(GetForegroundWindow(), h);
                EnsureForegroundHook();
                Log?.Invoke($"parked Discord's {(visible ? "minimized" : "tray")} window {(_liveCovered ? "off-screen" : "as an invisible sliver")} (reads stay live)");
            }
        }

        internal void TryReleasePark()
        {
            if (!Monitor.TryEnter(_ghostLock)) return;
            try { Unpark(true); }
            finally { Monitor.Exit(_ghostLock); }
        }

        /// <summary>
        /// Where a parked window lives. With Chromium's occlusion switch: wholly off-screen, not topmost — live there (10 of 10 rounds with other
        /// windows opening and closing; without the switch it froze 2–5 in 10) and nothing lies over a fullscreen game. Without it: the sliver.
        /// </summary>
        private bool PlaceParked(IntPtr h)
        {
            if (!_liveCovered) return PlaceSliver(h);
            SetWindowPos(h, (IntPtr)1 /*HWND_BOTTOM: drops topmost*/, OffScreen, OffScreen, 0, 0, NOSIZE | NOACTIVATE);
            return true;
        }
        private const int OffScreen = -32000;
        private static bool AtOffScreen(IntPtr h) => GetWindowRect(h, out var r) && r.L == OffScreen && r.T == OffScreen;
        /// <summary>
        /// One pixel column of the visible frame on the rightmost monitor's right edge, topmost (a fullscreen window must not cover it). The frame
        /// starts 7 px inside the window rect (invisible resize border): with the rect's first column alone on-screen Chromium stayed live but
        /// `PartlyUncovered` (frame bounds) saw nothing → frame-aligned, both agree.
        /// </summary>
        /// <remarks>
        /// Covered there (a user's log: covered again right after re-placing, so by a window no topmost call gets above — the taskbar, a shell or
        /// overlay band — or one that re-asserts topmost): the other free edges in turn, the first spot `PartlyUncovered` accepts wins; none → the
        /// first. Only edges with no monitor beyond them: the rest of the window stays off-screen, never over a game on another monitor. Without
        /// Chromium's occlusion switch a covered sliver froze (a user's 9 minutes in a call); with it a window wholly off-screen stays live (spike:
        /// a message sent to the open DM was read at -32000; minimized, it was not).
        /// </remarks>
        private static bool PlaceSliver(IntPtr h)
        {
            var spots = SliverSpots(h); if (spots.Count == 0) return false;
            foreach (var (x, y) in spots)
            {
                SetWindowPos(h, HWND_TOPMOST, x, y, 0, 0, NOSIZE | NOACTIVATE);
                if (spots.Count == 1 || PartlyUncovered(h, 1)) return true;
            }
            SetWindowPos(h, HWND_TOPMOST, spots[0].x, spots[0].y, 0, 0, NOSIZE | NOACTIVATE);
            return false;
        }
        /// <summary>Window positions that leave one frame column / row on a monitor edge with nothing beyond it: right edges (rightmost first), left, bottom, top; along each, both ends.</summary>
        private static System.Collections.Generic.List<(int x, int y)> SliverSpots(IntPtr h)
        {
            if (!GetWindowRect(h, out var wr)) return new System.Collections.Generic.List<(int x, int y)>();
            if (!FrameOf(h, out var fr)) fr = wr;
            return SliverSpots(wr, fr, Monitors());
        }
        /// <summary>`SliverSpots` from the window's rect, its visible frame and the monitors (testable).</summary>
        internal static System.Collections.Generic.List<(int x, int y)> SliverSpots(RECT wr, RECT fr, System.Collections.Generic.List<RECT> ms)
        {
            var spots = new System.Collections.Generic.List<(int x, int y)>(); if (ms.Count == 0) return spots;
            int fl = Math.Max(0, fr.L - wr.L), ft = Math.Max(0, fr.T - wr.T), fw = fr.R - fr.L, fh = fr.B - fr.T;
            bool Beyond(RECT m, Func<RECT, bool> side) => ms.Any(n => !n.Equals(m) && side(n));
            bool OverlapV(RECT a, RECT b) => a.T < b.B && b.T < a.B; bool OverlapH(RECT a, RECT b) => a.L < b.R && b.L < a.R;
            foreach (var m in ms.OrderByDescending(m => m.R))
                if (!Beyond(m, n => n.L >= m.R && OverlapV(n, m))) { spots.Add((m.R - 1 - fl, m.T - ft)); spots.Add((m.R - 1 - fl, m.B - fh - ft)); }
            foreach (var m in ms.OrderBy(m => m.L))
                if (!Beyond(m, n => n.R <= m.L && OverlapV(n, m))) { spots.Add((m.L + 1 - fw - fl, m.T - ft)); spots.Add((m.L + 1 - fw - fl, m.B - fh - ft)); }
            foreach (var m in ms.OrderByDescending(m => m.B))
                if (!Beyond(m, n => n.T >= m.B && OverlapH(n, m))) { spots.Add((m.L - fl, m.B - 1 - ft)); spots.Add((m.R - fw - fl, m.B - 1 - ft)); }
            foreach (var m in ms.OrderBy(m => m.T))
                if (!Beyond(m, n => n.B <= m.T && OverlapH(n, m))) { spots.Add((m.L - fl, m.T + 1 - fh - ft)); spots.Add((m.R - fw - fl, m.T + 1 - fh - ft)); }
            return spots.Distinct().ToList();
        }
        /// <summary>
        /// Call video wanted (the view-model shows the call's videos): the parked window takes the largest monitor's size, so Discord draws every
        /// tile larger and the captures get their pixels (a 1094 px window drew 380×214 grid tiles). Nobody sees it (alpha 0, one column on
        /// screen); its own size comes back with the placement saved at the park when Discord is opened or the plugin stops.
        /// </summary>
        public void ParkLarge(bool on) => _parkLarge = on;
        private bool _parkLarge;
        private void SizeParked(IntPtr h)
        {
            if (!GetWindowRect(h, out var r)) return;
            int w, ht;
            if (_parkLarge) { var ms = Monitors(); if (ms.Count == 0) return; var big = ms[0]; foreach (var x in ms) if ((x.R - x.L) * (x.B - x.T) > (big.R - big.L) * (big.B - big.T)) big = x; w = big.R - big.L; ht = big.B - big.T; }
            else { w = _parkedFrom.normal.R - _parkedFrom.normal.L; ht = _parkedFrom.normal.B - _parkedFrom.normal.T; }
            if (w <= 0 || ht <= 0 || Math.Abs(r.R - r.L - w) < 2 && Math.Abs(r.B - r.T - ht) < 2) return;
            SetWindowPos(h, IntPtr.Zero, 0, 0, w, ht, NOMOVE | NOACTIVATE | 0x4 /*NOZORDER*/); PlaceParked(h); SelfOpDone();
            Log?.Invoke($"parked Discord: {w}×{ht} ({(_parkLarge ? "call video shown" : "its own size")})");
        }
        /// <summary>The parked state Chromium needs, checked by geometry every poll: put back when a monitor change or another topmost window broke it.</summary>
        private void KeepSliver(IntPtr h)
        {
            SizeParked(h);
            if (_liveCovered) { if (!AtOffScreen(h)) { PlaceParked(h); SelfOpDone(); } return; }   // the switch came with a restart, or a press moved it
            if (PartlyUncovered(h, 1)) { _sliverCoveredLogged = false; return; }
            var free = PlaceSliver(h); SelfOpDone();
            if (free) { if (GetWindowRect(h, out var at)) Log?.Invoke($"parked Discord: its pixel column was covered, moved to {at.L},{at.T}"); return; }
            if (_sliverCoveredLogged) return;
            _sliverCoveredLogged = true;
            Log?.Invoke("parked Discord: every edge spot is covered (" + CoverOf(h) + ") — reads may freeze until Discord restarts with the occlusion switch");
        }

        /// <summary>`asItWas`: minimized / tray again. Else (the user brought it forward) where it was, shown.</summary>
        private void Unpark(bool asItWas)
        {
            var h = _parked; _parked = IntPtr.Zero; if (h == IntPtr.Zero) return;
            var wp = _parkedFrom;
            var normal = OnAMonitor(wp.normal, Monitors());   // a monitor gone while parked, or a "before" that was itself off-screen
            if (normal.L != wp.normal.L || normal.T != wp.normal.T || normal.R != wp.normal.R || normal.B != wp.normal.B) { wp.normal = normal; Log?.Invoke("unpark: its place lay off every monitor, moved onto the nearest"); }
            SetTransitions(h, false);
            try
            {
                SetWindowPos(h, HWND_NOTOPMOST, 0, 0, 0, 0, NOSIZE | NOMOVE | NOACTIVATE);
                if (asItWas && _parkedFromTray) { ShowWindow(h, 0); wp.showCmd = 0 /*SW_HIDE*/; }
                // minimized: taskbar styles back before minimizing (still alpha 0), or Windows parks it as a caption bar at the bottom-left (Ghost)
                else if (asItWas) { SetWindowLong(h, GWL_EXSTYLE, _parkedEx | WS_EX_LAYERED); wp.showCmd = SW_SHOWMINNOACTIVE; }
                else
                {
                    SetWindowLong(h, GWL_EXSTYLE, _parkedEx | WS_EX_LAYERED);
                    if (_parkedFromTray) try { var t = (ITaskbarList)new TaskbarList(); t.HrInit(); t.AddTab(h); } catch { }   // the style alone does not bring the button back on a shown window
                    wp.showCmd = (wp.flags & WPF_RESTORETOMAXIMIZED) != 0 || wp.showCmd == 3 ? 3 /*SW_SHOWMAXIMIZED*/ : 5 /*SW_SHOW*/;
                }
                SetWindowPlacement(h, ref wp);
                RestoreAlpha(h, _parkedAlpha); SetWindowLong(h, GWL_EXSTYLE, _parkedEx);   // opaque again only where it belongs
            }
            catch (Exception e) { Log?.Invoke("unpark: " + e.Message); }
            finally { SetTransitions(h, true); SelfOpDone(); _unparkedAt = Environment.TickCount | 1; }
            Log?.Invoke(asItWas ? "Discord's window back " + (_parkedFromTray ? "in the tray" : "minimized") : "Discord came to the front: unparked");
        }

        /// <summary>
        /// Discord's window took the foreground while parked → the user opened it (taskbar button, alt-tab, tray icon, a notification): back where
        /// it was at once. Only events during our own window operations are ours (a press can hand Discord the foreground for a moment).
        /// Owner: taskbar clicks left Discord parked while this re-checked the foreground after the event — during a taskbar click it is the
        /// taskbar (`Shell_TrayWnd`), so minimizing "closed" Discord. An unexpected minimize of the parked window is logged (taskbar click on a window the shell takes as active?).
        /// </summary>
        private void EnsureForegroundHook()
        {
            if (_hookThread != null) return;
            _onForeground = (hook, ev, w, obj, child, thread, time) =>
            {
                if (ev != 3 && ev != 0x16) return;
                var p = _parked; if (p == IntPtr.Zero || !Within(w, p)) return;
                lock (_ghostLock)
                {
                    if (_parked != p) return;
                    // a taskbar click during a ghost press waits on the lock and dates before the press's end; our operations never leave
                    // Discord in front → still in front now = the user's
                    if (Ours(time) && !(ev == 3 && Within(GetForegroundWindow(), p))) { Log?.Invoke($"parked Discord: {(ev == 3 ? "foreground" : "minimize")} during our own window operation — left parked"); return; }
                    if (ev == 3 /*EVENT_SYSTEM_FOREGROUND*/) Unpark(false);
                    else
                    {   // a taskbar click on the parked window's button: Windows kept the sliver as its restore place, and the next click opened Discord
                        // off the right edge (users: "on a monitor that does not exist") before the foreground unparked it → back as it was now
                        Log?.Invoke("parked Discord was minimized by something else: unparked minimized (re-parked on the next poll)");
                        Unpark(true);
                    }
                }
            };
            _hookThread = new Thread(() =>
            {
                _hookTid = GetCurrentThreadId();
                var hook = SetWinEventHook(3 /*EVENT_SYSTEM_FOREGROUND*/, 0x16 /*EVENT_SYSTEM_MINIMIZESTART*/, IntPtr.Zero, _onForeground, 0, 0, 0 /*WINEVENT_OUTOFCONTEXT*/);
                SetTimer(IntPtr.Zero, UIntPtr.Zero, FrontWatchMs, IntPtr.Zero);
                while (GetMessage(out var m, IntPtr.Zero, 0, 0) > 0) if (m.msg == 0x0113 /*WM_TIMER*/) WatchFront();
                UnhookWinEvent(hook);
            }) { IsBackground = true, Name = "DiscordBridge foreground hook" };
            _hookThread.Start();
        }

        /// <summary>
        /// The hook missed a tray-icon click (owner, Playnite 1.0.1: Discord in front, parked and invisible, no event handled; the second click
        /// unparked it) → the foreground itself, every `FrontWatchMs` on the hook thread: the parked window in front on two ticks in a row, after the
        /// foreground was elsewhere since the park, outside our own window operations (they hold `_ghostLock`) = the user's open.
        /// </summary>
        private void WatchFront()
        {
            try
            {
                var p = _parked;
                if (p == IntPtr.Zero || !Within(GetForegroundWindow(), p)) { _frontTicks = 0; if (p != IntPtr.Zero) _parkFrontLeft = true; return; }
                if (!_parkFrontLeft || ++_frontTicks < 2 || !Monitor.TryEnter(_ghostLock)) return;
                try
                {
                    if (_parked != p || !Within(GetForegroundWindow(), p)) return;
                    Log?.Invoke("parked Discord in front without a foreground event: unparked");
                    Unpark(false);
                }
                finally { Monitor.Exit(_ghostLock); _frontTicks = 0; }
            }
            catch (Exception e) { Log?.Invoke("front watch: " + e.Message); }
        }
        private int _frontTicks;
        private const uint FrontWatchMs = 100;
        [DllImport("user32.dll")] private static extern UIntPtr SetTimer(IntPtr h, UIntPtr id, uint ms, IntPtr proc);

        private void StopForegroundHook() { if (_hookThread != null && _hookTid != 0) PostThreadMessage(_hookTid, 0x12 /*WM_QUIT*/, IntPtr.Zero, IntPtr.Zero); _hookThread = null; }

        /// <summary>
        /// A parked window left behind (plugin killed): the sliver (layered, click-through, one frame column or row on a monitor edge, the rest off-screen) or the
        /// older -32000 spot → adopt it, so the hook and shutdown bring it back. Runs before HealGhost, which would make the sliver opaque in place.
        /// </summary>
        private void HealPark(IntPtr h)
        {
            if (_parked == h || !IsWindowVisible(h) || IsIconic(h) || !GetWindowRect(h, out var r)) return;
            var ms = Monitors(); var on = OnAMonitor(r, ms);
            var ex = GetWindowLong(h, GWL_EXSTYLE);
            // a sliver on any monitor edge (SliverSpots): click-through, layered, all but its column or row off-screen
            var sliver = (on.L != r.L || on.T != r.T) && (ex & WS_EX_LAYERED) != 0 && (ex & WS_EX_TRANSPARENT) != 0;
            if (!sliver && r.L > -31900) return;
            var wp = Placement(h);
            wp.normal = new RECT { L = 100, T = 100, R = 100 + Math.Max(940, r.R - r.L), B = 100 + Math.Max(600, r.B - r.T) }; wp.flags = 0;   // where it was is lost
            _parked = h; _parkedFrom = wp; _parkedFromTray = (ex & WS_EX_TOOLWINDOW) != 0; _parkedAlpha = new Alpha(); _parkFrontLeft = !Within(GetForegroundWindow(), h);
            _parkedEx = ex & ~(WS_EX_TOOLWINDOW | WS_EX_LAYERED | WS_EX_TRANSPARENT | WS_EX_NOACTIVATE | WS_EX_TOPMOST);   // Discord's own: none of these (200100 measured)
            EnsureForegroundHook();
            Log?.Invoke("adopted Discord's window left parked");
        }
    }
}

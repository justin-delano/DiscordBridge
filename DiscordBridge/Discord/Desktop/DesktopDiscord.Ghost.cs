using System;
using System.Diagnostics;
using System.Linq;
using System.Runtime.InteropServices;
using FlaUI.Core.AutomationElements;
using FlaUI.Core.Definitions;

namespace DiscordBridge
{
    /// <summary>
    /// Focus-free presses on Discord Desktop ("ghost click"), measured with tools\focus-probe.ps1 (stand-in game clicked to the front,
    /// presser started via Explorer = no foreground right, like Playnite in a game):
    /// - every UIA action (Invoke/Toggle/Select) takes the foreground inside the call (+0 ms) in every window state → never used while Discord is
    ///   not the foreground window;
    /// - WM_MOUSEMOVE/LBUTTONDOWN/LBUTTONUP posted to Discord's top-level window at the element center are processed without any activation, but
    ///   only while Chromium considers the window unoccluded (minimized, tray, off-screen or fully covered → ignored);
    /// - visible with any part uncovered → the click is posted as is, nothing on screen changes (12/12 with the mute flip checked);
    /// - otherwise the window becomes a ghost for ~0.8 s: layered alpha 0 + click-through + noactivate + topmost (+ toolwindow only from the tray,
    ///   so a minimized window keeps its taskbar button), DWM transitions off (no minimize/restore animation — owner disliked it), shown without
    ///   activation (a minimized window is hidden first — un-minimizing it directly took the foreground in 3 of 5 runs, hidden first in 0 of 5),
    ///   the click is posted, and every attribute, the show state and the z-order slot go back. Tray, minimized, covered: focus kept in every run;
    ///   mute, deafen, guild open, Join Call and Disconnect all acted.
    /// A plugin crash mid-press would leave a ghost → `HealGhost` on every attach.
    /// </summary>
    public sealed partial class DesktopDiscord
    {
        [DllImport("user32.dll")] private static extern int GetWindowLong(IntPtr h, int i);
        [DllImport("user32.dll")] private static extern int SetWindowLong(IntPtr h, int i, int v);
        [DllImport("user32.dll")] private static extern bool SetLayeredWindowAttributes(IntPtr h, uint key, byte alpha, uint flags);
        [DllImport("user32.dll")] private static extern bool GetLayeredWindowAttributes(IntPtr h, out uint key, out byte alpha, out uint flags);
        [DllImport("user32.dll")] private static extern bool SetWindowPos(IntPtr h, IntPtr after, int x, int y, int cx, int cy, uint flags);
        [DllImport("user32.dll")] private static extern IntPtr GetWindow(IntPtr h, uint cmd);
        // PostMessageW: the unnamed entry point is PostMessageA, whose WM_CHAR is one ANSI byte (👍 reached the box as "=M", œ as "S";
        // é went through the system's code page)
        [DllImport("user32.dll", EntryPoint = "PostMessageW")] private static extern bool PostMessage(IntPtr h, uint msg, IntPtr w, IntPtr l);
        [DllImport("user32.dll")] private static extern bool ScreenToClient(IntPtr h, ref POINT p);
        [DllImport("user32.dll")] private static extern bool GetClientRect(IntPtr h, out RECT r);
        [StructLayout(LayoutKind.Sequential)] private struct POINT { public int X, Y; }
        [StructLayout(LayoutKind.Sequential)] internal struct RECT { public int L, T, R, B; }
        private const int GWL_EXSTYLE = -20, WS_EX_TOPMOST = 0x8, WS_EX_TRANSPARENT = 0x20, WS_EX_TOOLWINDOW = 0x80, WS_EX_LAYERED = 0x80000, WS_EX_NOACTIVATE = 0x8000000;
        private const uint NOSIZE = 0x1, NOMOVE = 0x2, NOZORDER = 0x4, NOACTIVATE = 0x10;
        private static readonly IntPtr HWND_TOPMOST = (IntPtr)(-1), HWND_NOTOPMOST = (IntPtr)(-2);
        private readonly object _ghostLock = new object();

        // the HWND attach stored: reading it from `_win` is a cross-process UIA call that waits while Discord's UI thread is busy
        /// <summary>Discord's main window (capture source for video tiles).</summary>
        internal IntPtr Hwnd => MainHwnd();
        private IntPtr MainHwnd() { if (_win != null && _attachedHwnd != IntPtr.Zero) return _attachedHwnd; try { return _win?.Properties.NativeWindowHandle.ValueOrDefault ?? IntPtr.Zero; } catch { return IntPtr.Zero; } }

        /// <summary>The user is in Discord: its main window, shown and not minimized, holds the foreground (or a window inside it). Process
        /// equality was not enough: after a theft the foreground was the "Chrome Legacy Window" of a *minimized* Discord, the UIA
        /// press did nothing there. Its page drawn too: closed to the tray while in front, its hidden window kept the foreground and the park
        /// showed it again off-screen with a sleeping page — direct presses were dropped (`WakePage`).</summary>
        private bool DiscordInFront(IntPtr h)
        {
            var f = GetForegroundWindow(); return f != IntPtr.Zero && IsWindowVisible(h) && !IsIconic(h) && Within(f, h) && RenderShown(h);
        }
        /// <summary>`w` is `root` or a window inside it (the "Chrome Legacy Window" child takes the foreground too).</summary>
        private static bool Within(IntPtr w, IntPtr root) => w == root || GetAncestor(w, 2 /*GA_ROOT*/) == root;
        [DllImport("user32.dll")] private static extern IntPtr GetAncestor(IntPtr h, uint flags);
        private static void MoveTo(IntPtr h, int x, int y) => SetWindowPos(h, IntPtr.Zero, x, y, 0, 0, NOSIZE | NOACTIVATE | NOZORDER);

        /// <summary>Discord's own layered alpha, if it set one, so a ghost/park can go to alpha 0 and come back.</summary>
        private struct Alpha { public bool Had; public uint Key, Flags; public byte Value; }
        private static Alpha SaveAlpha(IntPtr h, int ex) { var a = new Alpha(); a.Had = (ex & WS_EX_LAYERED) != 0 && GetLayeredWindowAttributes(h, out a.Key, out a.Value, out a.Flags); return a; }
        private static void RestoreAlpha(IntPtr h, Alpha a) { if (a.Had) SetLayeredWindowAttributes(h, a.Key, a.Value, a.Flags); }

        /// <summary>
        /// Mute/deafen to a state. The switch state is read where the tree is current: directly when Discord is in front, visibly uncovered or
        /// parked, otherwise inside the ghost once shown (a read of the minimized tree 300 ms after a toggle still said "off" → no press).
        /// </summary>
        public bool? SetSwitch(string action, bool on, string what)
        {
            if (!Ready()) return null;
            var h = MainHwnd();
            if (h == IntPtr.Zero || DiscordInFront(h) || IsWindowVisible(h) && !IsIconic(h) && (PartlyUncovered(h) || _liveCovered) || _parked == h)
            {
                var b = SwitchButton(action); if (b == null) { Log?.Invoke(what + ": not found"); return null; }
                if (ToggleOf(b) == on) return on;
                return Press(b, what, () => ToggleOf(SwitchButton(action)) == on, 800) ? on : (bool?)null;   // confirmed, or the VM does not flip its button
            }
            var already = false;
            Func<bool> done = () => ToggleOf(SwitchButton(action)) == on;
            var pressed = GhostClick(() => { var b = SwitchButton(action); if (b != null && ToggleOf(b) == on) { already = true; return null; } return b; }, what, done);
            return pressed || already ? on : (bool?)null;
        }


        /// <summary>The last `PostClick` scrolled its target into view first (`GhostClick` presses again when nothing changed).</summary>
        private bool _scrolledIn;
        /// <summary>`acted` (checked while still shown) turns "clicked" into "done": false when Discord showed no change within `actedMs`.</summary>
        private bool GhostClick(Func<AutomationElement> find, string what, Func<bool> acted = null, int actedMs = 800, Func<System.Drawing.Rectangle> box = null, bool twice = false) => WithShown(what, false, (h, ghost) =>
        {
            var el = find(); if (el == null) { Log?.Invoke(what + (ghost ? ": nothing to press (window shown)" : ": not found")); return false; }
            Mark("find");
            _scrolledIn = false;
            if (!PostClick(h, el, what, box: box, twice: twice)) return false;
            Mark("click");
            // let Discord act before it goes back: hidden again too early, the (frozen) tree keeps the old state and the next poll reads it
            if (acted != null && !WaitFor(acted, actedMs))
            {
                // Discord drops a press that comes right after it scrolled the target in (live: server column, folder, reaction pill, threads)
                // → once more, now that it holds still
                if (!_scrolledIn || (el = find()) == null) { Log?.Invoke($"{what}: clicked, no change seen within {actedMs} ms"); return false; }
                Log?.Invoke($"{what}: no change after a press that scrolled — pressed again");
                if (!PostClick(h, el, what, box: box, twice: twice) || !WaitFor(acted, actedMs)) { Log?.Invoke($"{what}: clicked twice, no change seen within {actedMs} ms"); return false; }
            }
            if (acted != null) Mark("done");
            return true;
        });

        /// <summary>
        /// Run `work` while Chromium treats Discord's window as visible, so posted clicks are processed and the tree is current: as it is when Discord
        /// is in front or partly uncovered, else inside the ghost (invisible, click-through, topmost, shown without activation; a parked window is
        /// moved to its real place, since posted clicks at -32000 are dropped) and restored after. `work` gets the window handle and whether it
        /// runs in the ghost.
        /// </summary>
        private bool? _shownAs;   // inside WithShown: whether in the ghost
        private T WithShown<T>(string what, T fail, Func<IntPtr, bool, T> work)
        {
            var h = Ready() ? MainHwnd() : IntPtr.Zero; if (h == IntPtr.Zero) { Log?.Invoke(what + ": no window handle"); return fail; }
            lock (_ghostLock)
            {
                // nested (dm.open from a server: Home, then the DM): inside the showing already running
                if (_shownAs is bool outer) { try { return work(h, outer); } catch (Exception e) when (!Ends(e)) { Log?.Invoke(what + ": " + e.Message); return fail; } }
                var visible = IsWindowVisible(h); var iconic = IsIconic(h);
                // in front, visible and not fully covered, or covered with Chromium's occlusion switch in effect: Chromium does not count it occluded
                // → as is, nothing on screen changes (the ghost's topmost showing of a covered window put Discord over the owner's windows once).
                // A parked sliver is "partly uncovered" by one pixel column; its elements are off-screen → the ghost
                var uncovered = visible && !iconic && PartlyUncovered(h);
                // … and only with its page drawn: a shown window whose page sleeps (`WakePage`) takes no press as it is
                if (DiscordInFront(h) || _parked != h && visible && !iconic && (uncovered || _liveCovered) && RenderShown(h))
                {
                    _shownAs = false;
                    try { var r = work(h, false); Log?.Invoke($"{what}: direct (window {(DiscordInFront(h) ? "in front" : uncovered ? "partly uncovered" : "covered, occlusion switch")})"); return r; }
                    catch (ModifierHeldException) { CloseMenu(h); throw; }
                    catch (Exception e) when (!Ends(e)) { Log?.Invoke(what + ": " + e.Message); return fail; }
                    finally { _shownAs = null; }
                }
                var parked = _parked == h; var home = _parkedFrom.normal;
                var maySleep = !iconic && (!visible || _pageAsleep || !RenderShown(h));   // a tray window, or shown without its page; a minimized one draws on its restore
                var ex = GetWindowLong(h, GWL_EXSTYLE); var above = SlotAbove(h); var alpha = SaveAlpha(h, ex); var placed = Placement(h);
                var sw = Stopwatch.StartNew();
                SetTransitions(h, false);                                                     // no minimize/restore animation (owner)
                // Playnite in front (the user clicked its button): lock the foreground for the press — showing the minimized window still let
                // Discord take it once. Without the right (a game in front) the call fails harmlessly.
                var locked = FgLock();
                try
                {
                    if (iconic) { ShowWindow(h, 0); Handled(h); }                         // hide first: a direct un-minimize took the foreground in 3 of 5 runs (and hidden-first, 60 ms, once in 4)
                    // toolwindow only for the tray window (a shown window would get a taskbar button); a minimized one keeps its button
                    SetWindowLong(h, GWL_EXSTYLE, ex | WS_EX_LAYERED | WS_EX_TRANSPARENT | WS_EX_NOACTIVATE | (visible ? 0 : WS_EX_TOOLWINDOW));
                    SetLayeredWindowAttributes(h, 0, 0, 0x2 /*LWA_ALPHA*/);
                    // a minimized window that was maximized restores maximized, and ShowWindow(SW_SHOWNOACTIVATE) then took the foreground (24 ms
                    // in, owner's maximized Discord) → shown at its normal rect without the restore-to-maximized flag, as Park does
                    if (iconic) { var n = placed; n.flags = 0; n.showCmd = 4 /*SW_SHOWNOACTIVATE*/; SetWindowPlacement(h, ref n); }
                    else ShowWindow(h, 8 /*SW_SHOWNA*/);
                    SetWindowPos(h, HWND_TOPMOST, 0, 0, 0, 0, NOSIZE | NOMOVE | NOACTIVATE);
                    // parked: moved in from its sliver and back, never hidden/shown (a hide + show handed Discord the foreground once in 6)
                    if (parked) MoveTo(h, home.L, home.T);
                    // a tray window's page may sleep (Discord's own close): no press lands there (`WakePage`)
                    if (maySleep && !WakePage(h, locked) && _pageAsleep) { Log?.Invoke(what + ": not pressed, Discord's page sleeps"); return fail; }
                    // live all along (parked, or covered with Chromium's occlusion switch, always set): the move/show must reach Chromium — its elements'
                    // rectangles follow the window (a minimized one's sat at -32000). No fixed wait (owner: no frozen-window fallback)
                    WaitFor(() => GetWindowRect(h, out var wr) && _win.FindFirstDescendant(_cf.ByControlType(ControlType.Edit).Or(_cf.ByControlType(ControlType.Hyperlink)))?.BoundingRectangle is System.Drawing.Rectangle er && er.Width > 0 && er.X + er.Width / 2 > wr.L && er.X + er.Width / 2 < wr.R, 500);
                    _shownAs = true; Mark("ghost show");
                    var r = work(h, true);
                    Log?.Invoke($"{what}: ghost — {(parked ? "parked" : iconic ? "minimized" : visible ? "visible" : "tray")} window, {sw.ElapsedMilliseconds} ms");
                    return r;
                }
                catch (ModifierHeldException) { CloseMenu(h); throw; }   // while still shown: posted keys reach a shown window
                catch (Exception e) when (!Ends(e)) { Log?.Invoke(what + ": ghost failed: " + e.Message); return fail; }   // a cut command: restored below, then canceled
                finally
                {
                    _shownAs = null;
                    if (parked) PlaceParked(h);                                                 // back off-screen / to its pixel column (Park)
                    else
                    {
                        SetWindowPos(h, HWND_NOTOPMOST, 0, 0, 0, 0, NOSIZE | NOMOVE | NOACTIVATE);
                        if (above != IntPtr.Zero && !SetWindowPos(h, above, 0, 0, 0, 0, NOSIZE | NOMOVE | NOACTIVATE)) Log?.Invoke(what + ": z-order not restored");   // NOTOPMOST alone lifts it over every normal window
                    }
                    // order matters (owner saw a black rectangle bottom-left): minimizing while WS_EX_NOACTIVATE/TOOLWINDOW is set
                    // leaves the window without a taskbar button, and Windows then draws a minimized window as a caption bar at the bottom-left
                    // of the desktop instead of parking it at -32000 → hidden: hide first, styles after; minimized: taskbar styles back (still
                    // alpha 0), minimize, then opacity.
                    if (!visible) ShowWindow(h, 0);
                    else if (iconic) { SetWindowLong(h, GWL_EXSTYLE, ex | WS_EX_LAYERED); placed.showCmd = SW_SHOWMINNOACTIVE; SetWindowPlacement(h, ref placed); }   // its restore-to-maximized flag back
                    RestoreAlpha(h, alpha);
                    SetWindowLong(h, GWL_EXSTYLE, ex);
                    SetTransitions(h, true);
                    FgUnlock(locked);
                    SelfOpDone(); Mark("ghost restore");
                }
            }
        }

        /// <summary>What ends the command rather than failing the showing: a cut (Abort) or a press refused for a held modifier.</summary>
        private static bool Ends(Exception e) => Abort.Is(e) || e is ModifierHeldException;

        [DllImport("user32.dll")] private static extern IntPtr SendMessageTimeout(IntPtr h, uint msg, IntPtr w, IntPtr l, uint flags, uint timeoutMs, out IntPtr result);
        /// <summary>Discord's UI thread has handled everything sent to the window so far (a WM_NULL round trip, ≤ 1 s): "the hide is done" as a state,
        /// replacing the 100 ms measured against the un-minimize focus theft.</summary>
        private static void Handled(IntPtr h) => SendMessageTimeout(h, 0 /*WM_NULL*/, IntPtr.Zero, IntPtr.Zero, 0x2 /*SMTO_ABORTIFHUNG*/, 1000, out _);

        /// <summary>
        /// A posted click lands at coordinates, not on the element: while Discord re-lays out (switching channel, a list scrolling) the point can
        /// hold something else by the time Chromium processes it (owner: a channel open nearly opened the server menu with "Leave
        /// Server"). So: the rectangle must hold still (`Still`), and where the point is Discord's own (UIA hit test, a read), the element
        /// under it must be the target or inside it. In the ghost (click-through) the hit test sees the window below → stability check only.
        /// </summary>
        /// <param name="box">the element's box read afresh (a node replaced while it animates, e.g. the ringing Join button); default: its own BoundingRectangle</param>
        /// <param name="aim">where inside the element's (visible) box to click, null = nowhere fit (a context menu avoiding links: `MenuAim`); default: its
        /// center, else the center of the part its scrollers show</param>
        /// <param name="twice">a double-click (Windows' message pair), not a single click</param>
        private bool PostClick(IntPtr h, AutomationElement el, string what, bool right = false, Func<System.Drawing.Rectangle> box = null, Func<System.Drawing.Rectangle, bool, System.Drawing.Point?> aim = null, bool twice = false)
        {
            if (!Still(box ?? (() => el.BoundingRectangle), out var r, out var seen)) { Log?.Invoke(what + ": element kept moving (layout changing) — not clicked; read " + seen); return false; }
            aim = aim ?? ((b, quiet) =>
            {
                var c = new System.Drawing.Point(b.X + b.Width / 2, b.Y + b.Height / 2);
                if (UnderPoint(el, c.X, c.Y, quiet: true)) return c;
                // taller than its scroller's viewport (a long announcement in a narrow chat): the center lies outside, and no scroll brings it in →
                // the center of the part the viewport shows; the hit test still has to find the target there
                if (VisiblePart(el, b) is System.Drawing.Rectangle v && !v.IsEmpty && UnderPoint(el, v.X + v.Width / 2, v.Y + v.Height / 2, quiet)) return new System.Drawing.Point(v.X + v.Width / 2, v.Y + v.Height / 2);
                if (!quiet) UnderPoint(el, c.X, c.Y);   // logs what is there
                return null;
            });
            var p = aim(r, false);
            if (p == null)
            {   // a row scrolled out of a list keeps its rectangle: the channel rows above the viewport lay under the server-name header,
                // whose menu holds "Leave Server" → scroll it in (UIA scroll request, focus kept) and look again once it stopped moving
                Log?.Invoke(what + ": something else is under the click point — scrolling it into view"); _scrolledIn = true;
                try { if (el.Patterns.ScrollItem.IsSupported) el.Patterns.ScrollItem.Pattern.ScrollIntoView(); } catch { }
                var moved = r; WaitFor(() => el.BoundingRectangle != moved, 400);
                // the UIA box jumps to its scrolled place before the page has scrolled there: the hit test still answers the chat container
                // (a right-click then lands mid-scroll and the menu is lost) → wait until the target itself is under the point
                WaitFor(() => Still(box ?? (() => el.BoundingRectangle), out r, out _) && (p = aim(r, true)) != null, 1500);
                if (p == null && (p = aim(r, false)) == null) { Log?.Invoke(what + ": still covered — not clicked"); return false; }
            }
            if (r.Width <= 0) { Log?.Invoke(what + ": element has no box"); return false; }
            return PostAt(h, p.Value.X, p.Value.Y, right, what, twice);
        }

        /// <summary>
        /// The rectangle once its center held still over two reads 50 ms apart (±1 px, ≤ 600 ms): the click point must not move. The center, not the
        /// whole box (an element that pulses changes size around a fixed center). `read` gives the box afresh each time; `seen` = what it read.
        /// </summary>
        private static bool Still(Func<System.Drawing.Rectangle> read, out System.Drawing.Rectangle rect, out string seen)
        {
            var last = System.Drawing.Rectangle.Empty; var r = last; var reads = new System.Text.StringBuilder();
            var ok = WaitFor(() =>
            {
                try { r = read(); } catch (Exception e) { reads.Append(e.GetType().Name).Append(' '); throw; }
                reads.Append(r.X).Append(',').Append(r.Y).Append(' ').Append(r.Width).Append('x').Append(r.Height).Append("; ");
                var same = r.Width > 0 && last.Width > 0 && Math.Abs((r.X + r.Width / 2) - (last.X + last.Width / 2)) <= 1 && Math.Abs((r.Y + r.Height / 2) - (last.Y + last.Height / 2)) <= 1;
                last = r; return same;
            }, 600);
            rect = r; seen = reads.ToString(); return ok;
        }

        /// <summary>The posted click itself, at a screen point inside the window (a slider's track position; PostClick's element center).</summary>
        private bool PostAt(IntPtr h, int sx, int sy, bool right, string what, bool twice = false)
        {
            var p = new POINT { X = sx, Y = sy };
            ScreenToClient(h, ref p); GetClientRect(h, out var cr);
            if (p.X < 0 || p.Y < 0 || p.X >= cr.R || p.Y >= cr.B) { Log?.Invoke(what + ": point not inside the window (" + sx + "," + sy + ")"); return false; }
            // Chromium ORs the key state (GetKeyState) into a posted click's flags: with Ctrl/Shift/Alt down a link click opened Discord in the
            // user's browser (owner, at the first dm.open), and Shift+Delete skips Discord's confirmation → no click while a modifier is down
            try { NoModifier(what); } catch (ModifierHeldException) { Log?.Invoke(what + ": a modifier key is held — not clicked, the command ends"); throw; }
            var lp = (IntPtr)((p.Y << 16) | (p.X & 0xFFFF));
            PostMessage(h, 0x0200, IntPtr.Zero, lp);                                        // WM_MOUSEMOVE (posted messages are handled in order: no pacing)
            if (right) { PostMessage(h, 0x0204, (IntPtr)2, lp); PostMessage(h, 0x0205, IntPtr.Zero, lp); return true; }   // WM_RBUTTONDOWN (MK_RBUTTON) / UP → contextmenu
            PostMessage(h, 0x0201, (IntPtr)1, lp);                                          // WM_LBUTTONDOWN (MK_LBUTTON)
            PostMessage(h, 0x0202, IntPtr.Zero, lp);                                        // WM_LBUTTONUP
            if (twice) { PostMessage(h, 0x0203, (IntPtr)1, lp); PostMessage(h, 0x0202, IntPtr.Zero, lp); }   // WM_LBUTTONDBLCLK + UP: Windows' own second press of a double-click
            return true;
        }

        /// <summary>The element's box cut by every ancestor's box up to the first native window (scrollers' boxes are their viewports); empty when none of it shows.</summary>
        private System.Drawing.Rectangle VisiblePart(AutomationElement el, System.Drawing.Rectangle box)
        {
            var v = new System.Drawing.Rectangle((int)box.X, (int)box.Y, (int)box.Width, (int)box.Height);
            try
            {
                var walker = _uia.TreeWalkerFactory.GetRawViewWalker();
                for (var (a, i) = (walker.GetParent(el), 0); a != null && i < 25 && a.Properties.NativeWindowHandle.ValueOrDefault == IntPtr.Zero; a = walker.GetParent(a), i++)
                {
                    var ar = a.BoundingRectangle;
                    if (ar.Width > 0 && ar.Height > 0) v.Intersect(new System.Drawing.Rectangle((int)ar.X, (int)ar.Y, (int)ar.Width, (int)ar.Height));
                }
            }
            catch { return System.Drawing.Rectangle.Empty; }
            var panel = PanelOver(el);
            if (!panel.IsEmpty && v.IntersectsWith(panel) && panel.Left <= v.Left && panel.Right >= v.Right)
                v = panel.Top > v.Top ? new System.Drawing.Rectangle(v.X, v.Y, v.Width, panel.Top - v.Y) : System.Drawing.Rectangle.Empty;
            return v;
        }
        /// <summary>
        /// The sidebar's bottom section (`panels_`, `UserPanel`) floats over the channel list's last ~20 px: a row there lies inside its
        /// scroller's box and a covered window has no hit test, so a click on its visible strip landed on the user panel (a forum row: nothing
        /// opened; in a short window a whole row lies under it). Empty when the target is inside the panel (by ancestry: a row's box can lie
        /// wholly inside the panel's).
        /// </summary>
        private System.Drawing.Rectangle PanelOver(AutomationElement el)
        {
            try
            {
                var panel = UserPanel(); var p = panel?.BoundingRectangle ?? System.Drawing.Rectangle.Empty; if (p.Width <= 0) return System.Drawing.Rectangle.Empty;
                var walker = _uia.TreeWalkerFactory.GetRawViewWalker();
                for (var (a, i) = (el, 0); a != null && i < 25 && a.ControlType != ControlType.Window; a = walker.GetParent(a), i++) if (a.Equals(panel)) return System.Drawing.Rectangle.Empty;
                return new System.Drawing.Rectangle((int)p.X, (int)p.Y, (int)p.Width, (int)p.Height);
            }
            catch { return System.Drawing.Rectangle.Empty; }
        }

        /// <summary>True unless the hit test at (x, y) finds another element of Discord's process that is neither the target nor inside it.</summary>
        private bool UnderPoint(AutomationElement el, int x, int y, bool quiet = false)
        {
            try
            {
                var walker = _uia.TreeWalkerFactory.GetRawViewWalker();
                // works hidden too: the point must lie inside every ancestor's box (a scroller's box is its viewport, so a row scrolled out fails)
                // up to the first native window: the "Chrome Legacy Window" child HWND kept a stale box (0,0) while Discord was parked at -32000
                //; window boxes are PostClick's client-rect check
                var inMenu = false; var folder = false;
                for (var (a, i) = (walker.GetParent(el), 0); a != null && i < 25 && a.Properties.NativeWindowHandle.ValueOrDefault == IntPtr.Zero; a = walker.GetParent(a), i++)
                {
                    var ar = a.BoundingRectangle;
                    // an open server folder holds its servers under its button: the TreeItem, `folderHeader__` and the folder's `listItem__` all
                    // have only the 80 px button's box (live: Cast Party "outside" each) → their boxes do not count
                    folder |= HasClass(a, "folderButton__");
                    var skip = folder; if (folder && HasClass(a, "listItem__")) folder = false;
                    if (ar.Width > 0 && ar.Height > 0 && !ar.Contains(x, y) && !skip) { if (!quiet) Log?.Invoke("hit test: (" + x + "," + y + ") outside " + Describe(a) + " / target " + Describe(el)); return false; }
                    inMenu |= a.ControlType == FlaUI.Core.Definitions.ControlType.Menu || a.ControlType == FlaUI.Core.Definitions.ControlType.Window;   // the walk stops below the native window
                    // a submenu sits in the DOM under its parent item but draws beside it: the boxes above the nearest Menu do not hold its items
                    if (a.ControlType == FlaUI.Core.Definitions.ControlType.Menu) break;
                }
                // context menus and modals (role=dialog → Window) are Discord's top layers by construction; the accessibility hit test answers the chat content under them
                if (inMenu) return true;
                if (PanelOver(el).Contains(x, y)) { if (!quiet) Log?.Invoke("hit test: (" + x + "," + y + ") under the user panel / target " + Describe(el)); return false; }
                // parked at -32000: no other window can be there, and the hit test answers a large container, not the target
                if (!Monitors().Exists(m => x >= m.L && x < m.R && y >= m.T && y < m.B)) return true;
                var hit = _uia.FromPoint(new System.Drawing.Point(x, y));
                if (hit == null || hit.Properties.ProcessId.ValueOrDefault != el.Properties.ProcessId.ValueOrDefault) return true;   // covered / ghost: the box check above is all we have
                // Discord's layer container (menus, popouts, modals) spans the window with pointer-events:none; the hit test answers it wherever no
                // layer content is (an open menu next to the target): the click passes through to the page
                if (HasClass(hit, "layerContainer_")) return true;
                for (var (e, i) = (hit, 0); e != null && i < 15; e = walker.GetParent(e), i++) if (e.Equals(el)) return true;
                // the hit is an ancestor (a container whose own box the target fills, e.g. a row around its link): accept only a close fit
                var hr = hit.BoundingRectangle; var er = el.BoundingRectangle;
                for (var (e, i) = (el, 0); e != null && i < 4; e = walker.GetParent(e), i++)
                    if (e.Equals(hit)) return hr.Width * hr.Height <= 4 * er.Width * er.Height;
                if (!quiet) Log?.Invoke("hit test: target " + Describe(el) + " / hit " + string.Join(" < ", Chain(walker, hit, 5)));
                return false;
            }
            catch (Exception ex) { Log?.Invoke("hit test: " + ex.Message); return true; }
        }

        private static System.Collections.Generic.IEnumerable<string> Chain(FlaUI.Core.ITreeWalker w, AutomationElement e, int n)
        {
            for (var i = 0; e != null && i < n; e = w.GetParent(e), i++) yield return Describe(e);
        }

        private static string Describe(AutomationElement e)
        {
            try { return e.ControlType + " '" + e.Properties.Name.ValueOrDefault + "' #" + e.Properties.AutomationId.ValueOrDefault + " ." + e.Properties.ClassName.ValueOrDefault + " " + e.BoundingRectangle; }
            catch (Exception ex) { return "(" + ex.GetType().Name + ")"; }
        }

        [DllImport("user32.dll")] private static extern bool LockSetForegroundWindow(uint code);
        // The foreground lock as [focus] lines see it: held since when (0 = not held), and when a parked Discord last came back.
        private static int _fgLockAt, _unparkedAt;
        private bool FgLock() { var l = LockSetForegroundWindow(1 /*LSFW_LOCK*/); if (l) _fgLockAt = Environment.TickCount | 1; return l; }
        private void FgUnlock(bool locked)
        {
            if (!locked) return;
            LockSetForegroundWindow(2 /*LSFW_UNLOCK*/);
            var ms = unchecked(Environment.TickCount - _fgLockAt); _fgLockAt = 0;
            if (ms >= 500) Log?.Invoke($"foreground lock held {ms} ms");
        }
        /// <summary>"lock 340 ms, window op, unparked 1200 ms ago" — which of our window work runs right now (a taskbar click that did not take).</summary>
        internal string FocusState()
        {
            var at = _fgLockAt; var un = _unparkedAt; var op = !System.Threading.Monitor.TryEnter(_ghostLock); if (!op) System.Threading.Monitor.Exit(_ghostLock);
            return (at == 0 ? "no lock" : "lock " + unchecked(Environment.TickCount - at) + " ms") + (op ? ", window op" : "") + (_parked != IntPtr.Zero ? ", parked" : "")
                + (un == 0 ? "" : ", unparked " + unchecked(Environment.TickCount - un) + " ms ago");
        }
        [DllImport("user32.dll")] private static extern short GetAsyncKeyState(int vk);
        private static bool ModifierDown() => new[] { 0x10, 0x11, 0x12, 0x5B, 0x5C }.Any(vk => (GetAsyncKeyState(vk) & 0x8000) != 0);   // Shift, Ctrl, Alt, Win
        [DllImport("dwmapi.dll")] private static extern int DwmSetWindowAttribute(IntPtr h, int attr, ref int value, int size);
        [DllImport("dwmapi.dll")] private static extern int DwmGetWindowAttribute(IntPtr h, int attr, out int value, int size);
        private static void SetTransitions(IntPtr h, bool on) { var v = on ? 0 : 1; DwmSetWindowAttribute(h, 3 /*DWMWA_TRANSITIONS_FORCEDISABLED*/, ref v, 4); }

        /// <summary>A ghost left behind (plugin killed mid-press): transparent click-through topmost → normal again.</summary>
        private void HealGhost(IntPtr h)
        {
            var ex = GetWindowLong(h, GWL_EXSTYLE);
            if (_parked == h) return;                                                         // adopted by HealPark: the park's own state
            if ((ex & (WS_EX_TRANSPARENT | WS_EX_NOACTIVATE)) == 0 || (ex & WS_EX_LAYERED) == 0) return;
            if (GetLayeredWindowAttributes(h, out _, out var a, out var fl) && (fl & 0x2) != 0 && a > 0) return;
            SetWindowPos(h, HWND_NOTOPMOST, 0, 0, 0, 0, NOSIZE | NOMOVE | NOACTIVATE);
            SetLayeredWindowAttributes(h, 0, 255, 0x2);
            SetWindowLong(h, GWL_EXSTYLE, ex & ~(WS_EX_TRANSPARENT | WS_EX_TOOLWINDOW | WS_EX_NOACTIVATE));   // layered stays: Discord may own that bit
            Log?.Invoke("restored Discord's window from a leftover ghost state");
        }
    }
}

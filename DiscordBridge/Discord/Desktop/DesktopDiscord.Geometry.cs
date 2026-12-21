using System;
using System.Runtime.InteropServices;

namespace DiscordBridge
{
    /// <summary>Window geometry for the ghost and the park: what of Discord's window shows, its visible frame, the monitors, its z-order slot.</summary>
    public sealed partial class DesktopDiscord
    {
        [DllImport("user32.dll")] private static extern bool GetWindowRect(IntPtr h, out RECT r);
        [DllImport("gdi32.dll")] private static extern IntPtr CreateRectRgn(int l, int t, int r, int b);
        [DllImport("gdi32.dll")] private static extern int CombineRgn(IntPtr dest, IntPtr a, IntPtr b, int mode);
        [DllImport("gdi32.dll")] private static extern bool DeleteObject(IntPtr o);

        /// <summary>
        /// Some of the window is on a screen and not under a visible, opaque, uncloaked window above it — roughly Chromium's own occlusion rule
        /// (layered/transparent windows do not occlude). Then posted clicks are processed without the ghost.
        /// </summary>
        private static bool PartlyUncovered(IntPtr h, int minSide = 50)
        {
            // visible frame bounds, not GetWindowRect: a maximized window's invisible 7 px resize border reached onto the other monitor and made a
            // Discord fully covered by a browser count as "partly uncovered" → posted clicks were dropped
            if (!FrameOf(h, out var wr)) return false;
            var rgn = CreateRectRgn(0, 0, 0, 0);
            try
            {
                foreach (var m in Monitors())
                {   // only what lies on a monitor counts (the virtual-screen box has holes between monitors of different sizes)
                    var part = CreateRectRgn(Math.Max(wr.L, m.L), Math.Max(wr.T, m.T), Math.Min(wr.R, m.R), Math.Min(wr.B, m.B));
                    if (Math.Min(wr.R, m.R) > Math.Max(wr.L, m.L) && Math.Min(wr.B, m.B) > Math.Max(wr.T, m.T)) CombineRgn(rgn, rgn, part, 2 /*RGN_OR*/);
                    DeleteObject(part);
                }
                for (var w = GetWindow(h, 3 /*GW_HWNDPREV*/); w != IntPtr.Zero; w = GetWindow(w, 3))
                {
                    if (!IsWindowVisible(w) || IsIconic(w)) continue;
                    if (DwmGetWindowAttribute(w, 14 /*DWMWA_CLOAKED*/, out var cloaked, 4) == 0 && cloaked != 0) continue;
                    if ((GetWindowLong(w, GWL_EXSTYLE) & (WS_EX_LAYERED | WS_EX_TRANSPARENT)) != 0) continue;
                    if (!FrameOf(w, out var r)) continue;
                    var o = CreateRectRgn(r.L, r.T, r.R, r.B);
                    var kind = CombineRgn(rgn, rgn, o, 4 /*RGN_DIFF*/); DeleteObject(o);
                    if (kind == 1 /*NULLREGION*/) return false;
                }
                GetRgnBox(rgn, out var box);
                return box.R - box.L >= minSide && box.B - box.T >= minSide;   // 50 for posted clicks (a sliver is not worth a dropped click: the ghost always works); 1 for the park
            }
            finally { DeleteObject(rgn); }
        }
        /// <summary>
        /// The nearest window above `h` that covers its frame the way `PartlyUncovered` counts, as "&lt;class&gt; in &lt;exe&gt;" — never a title (a user's
        /// window titles are theirs). For the log: which window keeps a parked sliver covered on a user's machine.
        /// </summary>
        private static string CoverOf(IntPtr h)
        {
            if (!FrameOf(h, out var wr)) return "unknown";
            for (var w = GetWindow(h, 3 /*GW_HWNDPREV*/); w != IntPtr.Zero; w = GetWindow(w, 3))
            {
                if (!IsWindowVisible(w) || IsIconic(w)) continue;
                if (DwmGetWindowAttribute(w, 14 /*DWMWA_CLOAKED*/, out var cloaked, 4) == 0 && cloaked != 0) continue;
                if ((GetWindowLong(w, GWL_EXSTYLE) & (WS_EX_LAYERED | WS_EX_TRANSPARENT)) != 0) continue;
                if (!FrameOf(w, out var r) || r.R <= wr.L || wr.R <= r.L || r.B <= wr.T || wr.B <= r.T) continue;
                var c = new System.Text.StringBuilder(64); GetClassName(w, c, 64);
                GetWindowThreadProcessId(w, out var pid); string exe;
                try { using (var p = System.Diagnostics.Process.GetProcessById((int)pid)) exe = p.ProcessName; } catch { exe = "?"; }
                return $"{c} in {exe}{((GetWindowLong(w, GWL_EXSTYLE) & 0x8 /*WS_EX_TOPMOST*/) != 0 ? ", topmost" : "")}";
            }
            return "no window above it (off every monitor?)";
        }
        [DllImport("dwmapi.dll", EntryPoint = "DwmGetWindowAttribute")] private static extern int DwmGetWindowRect(IntPtr h, int attr, out RECT value, int size);
        [DllImport("gdi32.dll")] private static extern int GetRgnBox(IntPtr rgn, out RECT box);
        private static bool FrameOf(IntPtr w, out RECT r) => DwmGetWindowRect(w, 9 /*DWMWA_EXTENDED_FRAME_BOUNDS*/, out r, Marshal.SizeOf(typeof(RECT))) == 0 || GetWindowRect(w, out r);
        /// <summary>
        /// `r` when at least half of it lies on today's monitors, else the same size (at most the monitor's) centered on the monitor nearest to it:
        /// a rect saved while parked (the sliver: all but one column right of the rightmost monitor) or before a monitor went away.
        /// </summary>
        internal static RECT OnAMonitor(RECT r, System.Collections.Generic.List<RECT> ms)
        {
            if (ms.Count == 0) return r;
            long w = Math.Max(1, r.R - r.L), ht = Math.Max(1, r.B - r.T), on = 0;
            foreach (var m in ms) on += (long)Math.Max(0, Math.Min(r.R, m.R) - Math.Max(r.L, m.L)) * Math.Max(0, Math.Min(r.B, m.B) - Math.Max(r.T, m.T));
            if (on * 2 >= w * ht) return r;
            double cx = (r.L + r.R) / 2.0, cy = (r.T + r.B) / 2.0;
            var near = ms[0]; double best = double.MaxValue;
            foreach (var m in ms)
            {
                var dx = Math.Max(0, Math.Max(m.L - cx, cx - m.R)); var dy = Math.Max(0, Math.Max(m.T - cy, cy - m.B));
                if (dx * dx + dy * dy < best) { best = dx * dx + dy * dy; near = m; }
            }
            var nw = (int)Math.Min(w, near.R - near.L); var nh = (int)Math.Min(ht, near.B - near.T);
            var l = near.L + (near.R - near.L - nw) / 2; var t = near.T + (near.B - near.T - nh) / 2;
            return new RECT { L = l, T = t, R = l + nw, B = t + nh };
        }
        private delegate bool MonitorProc(IntPtr mon, IntPtr hdc, ref RECT r, IntPtr data);
        [DllImport("user32.dll")] private static extern bool EnumDisplayMonitors(IntPtr hdc, IntPtr clip, MonitorProc cb, IntPtr data);
        private static System.Collections.Generic.List<RECT> Monitors()
        {
            var list = new System.Collections.Generic.List<RECT>();
            EnumDisplayMonitors(IntPtr.Zero, IntPtr.Zero, (IntPtr m, IntPtr dc, ref RECT r, IntPtr d) => { list.Add(r); return true; }, IntPtr.Zero);
            return list;
        }

        /// <summary>
        /// The window to put Discord back under after the ghost: the nearest one above it that Discord does not own. Discord's own windows (its
        /// "Default IME", owned by the main window) sit directly above it and travel with it, so restoring under them left Discord over every
        /// window — Playnite included, at startup (owner). A topmost neighbour = Discord was the top normal window → Zero (stays on top).
        /// </summary>
        private static IntPtr SlotAbove(IntPtr h)
        {
            for (var w = GetWindow(h, 3 /*GW_HWNDPREV*/); w != IntPtr.Zero; w = GetWindow(w, 3))
            {
                var owned = false; for (var o = GetWindow(w, 4 /*GW_OWNER*/); o != IntPtr.Zero && !owned; o = GetWindow(o, 4)) owned = o == h;
                if (owned) continue;
                return (GetWindowLong(w, GWL_EXSTYLE) & WS_EX_TOPMOST) != 0 ? IntPtr.Zero : w;
            }
            return IntPtr.Zero;
        }
    }
}

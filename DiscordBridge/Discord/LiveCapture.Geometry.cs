using System;
using System.Collections.Generic;
using System.Drawing;
using System.Runtime.InteropServices;

namespace DiscordBridge
{
    public sealed partial class LiveCapture
    {
        /// <summary>
        /// Where a window's capture texture sits on screen and its scale (texture px per screen px). The texture is a uniformly scaled copy of
        /// either the DWM frame bounds or the outer window rect (resize border included); the candidate whose two axes agree on one scale wins
        /// (PlayniteAchievements' CaptureCropMath: a DPI-unaware window's surface is smaller than its rect). All rects physical, read per-monitor-aware.
        /// </summary>
        internal static bool Mapping(int texW, int texH, Rectangle frame, Rectangle outer, out Point origin, out double scale)
        {
            origin = Point.Empty; scale = 0;
            var f = Fit(texW, texH, frame, out var fs, out var fskew); var o = Fit(texW, texH, outer, out var os, out var oskew);
            if (f && (!o || fskew <= oskew)) { origin = frame.Location; scale = fs; return true; }
            if (o) { origin = outer.Location; scale = os; return true; }
            return false;
        }
        private static bool Fit(int texW, int texH, Rectangle r, out double scale, out double skew)
        {
            scale = 0; skew = double.MaxValue;
            if (r.Width <= 0 || r.Height <= 0 || texW <= 0 || texH <= 0) return false;
            double sx = (double)texW / r.Width, sy = (double)texH / r.Height, rel = Math.Abs(sx - sy) / Math.Max(sx, sy);
            if (rel > 0.02) return false;
            scale = (sx + sy) / 2; skew = rel; return true;
        }
        /// <summary>A screen rect in texture pixels, clamped inside the texture; empty when nothing of it is inside.</summary>
        internal static Rectangle Project(Rectangle screen, Point origin, double scale, int texW, int texH)
        {
            int l = (int)Math.Round((screen.Left - origin.X) * scale), t = (int)Math.Round((screen.Top - origin.Y) * scale);
            int r = (int)Math.Round((screen.Right - origin.X) * scale), b = (int)Math.Round((screen.Bottom - origin.Y) * scale);
            l = Math.Max(0, l); t = Math.Max(0, t); r = Math.Min(texW, r); b = Math.Min(texH, b);
            return r - l < 2 || b - t < 2 ? Rectangle.Empty : Rectangle.FromLTRB(l, t, r, b);
        }

        /// <summary>The window's client area, DWM frame bounds and outer rect in one coordinate space: a system-aware host gets a virtualized
        /// GetClientRect beside a physical DwmGetWindowAttribute on a monitor of another DPI, so all three are read per-monitor-v2.</summary>
        internal static bool Measure(IntPtr h, out Rectangle client, out Rectangle frame, out Rectangle outer)
        {
            client = frame = outer = Rectangle.Empty;
            var prev = PerMonitorV2();
            try
            {
                if (GetClientRect(h, out var c)) { var p = new POINT { X = c.Left, Y = c.Top }; if (c.Right > c.Left && c.Bottom > c.Top && ClientToScreen(h, ref p)) client = new Rectangle(p.X, p.Y, c.Right - c.Left, c.Bottom - c.Top); }
                try { if (DwmGetWindowAttribute(h, 9, out var f, Marshal.SizeOf(typeof(RECT))) == 0) frame = f.Rect; } catch { }   // DWMWA_EXTENDED_FRAME_BOUNDS
                if (GetWindowRect(h, out var o)) outer = o.Rect;
                return !outer.IsEmpty;
            }
            finally { if (prev != IntPtr.Zero) SetThreadDpiAwarenessContext(prev); }
        }
        /// <summary>A child window's top-level window and where its client area starts relative to that window's top-left (GetWindowRect): a crop
        /// of a web view's page is page pixels + this offset.</summary>
        public static bool ChildOffset(IntPtr child, out IntPtr root, out Point offset)
        {
            offset = Point.Empty; root = child == IntPtr.Zero ? IntPtr.Zero : GetAncestor(child, 2);   // GA_ROOT
            if (root == IntPtr.Zero) return false;
            var prev = PerMonitorV2();
            try
            {
                var p = new POINT(); if (!ClientToScreen(child, ref p) || !GetWindowRect(root, out var r)) return false;
                offset = new Point(p.X - r.Left, p.Y - r.Top); return true;
            }
            finally { if (prev != IntPtr.Zero) SetThreadDpiAwarenessContext(prev); }
        }
        [DllImport("user32.dll")] private static extern IntPtr GetAncestor(IntPtr h, uint flags);
        private static IntPtr PerMonitorV2() { try { return SetThreadDpiAwarenessContext(new IntPtr(-4)); } catch { return IntPtr.Zero; } }

        /// <summary>The monitors in display-device order (DISPLAY1, DISPLAY2, …), as screen capture pickers number them ("Screen n" = index n-1)
        /// (**spike**: checked against Discord's own thumbnails).</summary>
        public static List<IntPtr> Monitors()
        {
            var byName = new Dictionary<string, IntPtr>(StringComparer.OrdinalIgnoreCase);
            EnumDisplayMonitors(IntPtr.Zero, IntPtr.Zero, (m, dc, r, d) =>
            {
                var mi = new MONITORINFOEX { cbSize = Marshal.SizeOf(typeof(MONITORINFOEX)) };
                if (GetMonitorInfoW(m, ref mi)) byName[mi.szDevice] = m;
                return true;
            }, IntPtr.Zero);
            var list = new List<IntPtr>();
            var dd = new DISPLAY_DEVICE { cb = Marshal.SizeOf(typeof(DISPLAY_DEVICE)) };
            for (uint i = 0; EnumDisplayDevicesW(null, i, ref dd, 0); i++, dd.cb = Marshal.SizeOf(typeof(DISPLAY_DEVICE)))
                if ((dd.StateFlags & 1) != 0 && byName.TryGetValue(dd.DeviceName, out var m)) list.Add(m);   // DISPLAY_DEVICE_ATTACHED_TO_DESKTOP
            return list;
        }
        internal static Rectangle MonitorRect(IntPtr m)
        {
            var mi = new MONITORINFOEX { cbSize = Marshal.SizeOf(typeof(MONITORINFOEX)) };
            var prev = PerMonitorV2();
            try { return GetMonitorInfoW(m, ref mi) ? mi.rcMonitor.Rect : Rectangle.Empty; }
            finally { if (prev != IntPtr.Zero) SetThreadDpiAwarenessContext(prev); }
        }

        [StructLayout(LayoutKind.Sequential)] private struct RECT { public int Left, Top, Right, Bottom; public Rectangle Rect => Right > Left && Bottom > Top ? Rectangle.FromLTRB(Left, Top, Right, Bottom) : Rectangle.Empty; }
        [StructLayout(LayoutKind.Sequential)] private struct POINT { public int X, Y; }
        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        private struct MONITORINFOEX { public int cbSize; public RECT rcMonitor, rcWork; public uint dwFlags; [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)] public string szDevice; }
        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        private struct DISPLAY_DEVICE
        {
            public int cb; [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)] public string DeviceName; [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)] public string DeviceString;
            public int StateFlags; [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)] public string DeviceID; [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)] public string DeviceKey;
        }
        private delegate bool MonitorEnumProc(IntPtr m, IntPtr dc, IntPtr r, IntPtr d);
        [DllImport("user32.dll")] private static extern bool EnumDisplayMonitors(IntPtr dc, IntPtr clip, MonitorEnumProc f, IntPtr d);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern bool GetMonitorInfoW(IntPtr m, ref MONITORINFOEX mi);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern bool EnumDisplayDevicesW(string device, uint i, ref DISPLAY_DEVICE dd, uint flags);
        [DllImport("user32.dll")] private static extern IntPtr SetThreadDpiAwarenessContext(IntPtr ctx);
        [DllImport("user32.dll")] private static extern bool GetWindowRect(IntPtr h, out RECT r);
        [DllImport("user32.dll")] private static extern bool GetClientRect(IntPtr h, out RECT r);
        [DllImport("user32.dll")] private static extern bool ClientToScreen(IntPtr h, ref POINT p);
        [DllImport("dwmapi.dll")] private static extern int DwmGetWindowAttribute(IntPtr h, int attr, out RECT r, int size);
    }
}

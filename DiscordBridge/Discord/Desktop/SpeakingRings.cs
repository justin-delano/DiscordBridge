using System;
using System.Collections.Generic;
using System.Drawing;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;

namespace DiscordBridge
{
    /// <summary>
    /// Who speaks in a DM call on Discord Desktop. Discord marks it only with an inline, animated box-shadow on the avatar's `border_` (green
    /// 2 px inset over black 3 px inset; none while silent), which UIA and IA2 do not expose → the ring's pixels, one small readback crop per
    /// avatar on the window's capture session (LiveCapture: works parked and covered). Runs while a call's tiles are read, games included.
    /// </summary>
    public sealed class SpeakingRings : IDisposable
    {
        /// <summary>An avatar circle: `Rect` relative to the window's top-left (GetWindowRect), as LiveCapture crops.</summary>
        public sealed class Ring { public string User; public Rectangle Rect; }
        public event Action<HashSet<string>> Changed;
        public Action<string> Log;
        private const int Fps = 10;
        private readonly object _lock = new object();
        private IntPtr _hwnd; private double _css = 1;
        private readonly Dictionary<string, (LiveCapture.Crop crop, Rectangle rect)> _crops = new Dictionary<string, (LiveCapture.Crop, Rectangle)>(StringComparer.Ordinal);
        private readonly HashSet<string> _on = new HashSet<string>(StringComparer.Ordinal);
        private Timer _timer;

        public bool IsSpeaking(string user) { lock (_lock) return user != null && _on.Contains(user); }

        /// <summary>The call's avatar rings as last read (empty / no window = stop). A name on two tiles is ambiguous: neither is read.</summary>
        public void Follow(IntPtr hwnd, List<Ring> rings)
        {
            var want = (rings ?? new List<Ring>()).Where(r => !string.IsNullOrEmpty(r.User) && r.Rect.Width > 4 && r.Rect.Height > 4).GroupBy(r => r.User).Where(g => g.Count() == 1).ToDictionary(g => g.Key, g => g.First().Rect);
            if (hwnd == IntPtr.Zero || !LiveCapture.IsSupported) want.Clear();
            bool changed;
            lock (_lock)
            {
                if (hwnd != _hwnd) { Close(_crops.Keys.ToList()); _hwnd = hwnd; }
                Close(_crops.Keys.Where(k => !want.ContainsKey(k)).ToList());
                foreach (var w in want)
                {
                    if (_crops.TryGetValue(w.Key, out var c)) { if (c.rect != w.Value) { c.crop.Rect = w.Value; _crops[w.Key] = (c.crop, w.Value); } continue; }
                    var crop = LiveCapture.Open(hwnd, false, w.Value, 0, Fps); if (crop != null) _crops[w.Key] = (crop, w.Value);
                    Log?.Invoke($"[speaking] ring {w.Key} {w.Value}{(crop == null ? ": no capture" : "")}");
                }
                if (_crops.Count > 0) { _css = Dpi(hwnd) / 96.0; if (_timer == null) _timer = new Timer(Tick, null, 1000 / Fps, 1000 / Fps); }
                else { _timer?.Dispose(); _timer = null; }
                changed = _on.RemoveWhere(u => !_crops.ContainsKey(u)) > 0;
            }
            if (changed) Raise();
        }
        public void Stop() => Follow(IntPtr.Zero, null);
        public void Dispose() => Stop();

        private void Close(List<string> users) { foreach (var u in users) { _crops[u].crop.Dispose(); _crops.Remove(u); } }

        private void Tick(object _)
        {
            var changed = false;
            lock (_lock)
            {
                foreach (var kv in _crops)
                {
                    var f = kv.Value.crop.TakeLatest(); if (f == null) continue;   // no new frame = the window did not change: the state stands
                    try
                    {
                        var px = _css * f.Width / Math.Max(1, kv.Value.rect.Width);
                        var lit = Lit(f.Bgra, f.Width, f.Height, px);
                        if (lit ? _on.Add(kv.Key) : _on.Remove(kv.Key)) changed = true;
                    }
                    finally { kv.Value.crop.Return(f); }
                }
            }
            if (changed) Raise();
        }
        private void Raise() { HashSet<string> now; lock (_lock) now = new HashSet<string>(_on, StringComparer.Ordinal); try { Changed?.Invoke(now); } catch { } }

        internal const int Angles = 32;
        /// <summary>
        /// The ring is lit when, on at least 3/4 of `Angles` radii, the outer band (0–2.5 CSS px in from the circle's edge) holds a pixel of
        /// Discord's green and the band under it (1.5–4.5 px) a dark one: green alone is also a green avatar (Discord's default green avatar
        /// is nearly the same color), dark alone a dark one. A crop that is not the whole circle (clipped by the window) reads unlit.
        /// `px` = texture pixels per CSS pixel.
        /// </summary>
        public static bool Lit(byte[] bgra, int w, int h, double px) => LitRadii(bgra, w, h, px) * 4 >= Angles * 3;
        internal static int LitRadii(byte[] bgra, int w, int h, double px)
        {
            if (bgra == null || w < 8 || h < 8 || Math.Abs(w - h) > Math.Max(2, w / 20) || bgra.Length < w * h * 4) return 0;
            px = Math.Max(0.5, px);
            double cx = w / 2.0, cy = h / 2.0, r = Math.Min(w, h) / 2.0; var n = 0;
            for (var i = 0; i < Angles; i++)
            {
                double a = 2 * Math.PI * i / Angles, dx = Math.Cos(a), dy = Math.Sin(a);
                bool At(double depth, Func<byte, byte, byte, bool> test)
                {
                    int x = (int)Math.Floor(cx + (r - depth) * dx), y = (int)Math.Floor(cy + (r - depth) * dy);
                    if (x < 0 || y < 0 || x >= w || y >= h) return false;
                    var o = (y * w + x) * 4; return test(bgra[o + 2], bgra[o + 1], bgra[o]);
                }
                bool Any(double from, double to, Func<byte, byte, byte, bool> test) { for (var d = from; d <= to; d += 0.5) if (At(d, test)) return true; return false; }
                if (Any(0.5, 2.5 * px, Green) && Any(1.5 * px, 4.5 * px, Dark)) n++;
            }
            return n;
        }
        /// <summary>Discord's speaking green rgb(61,158,96): G over R by 97, over B by 62. Half those margins = the green at ≥ ~1/2 opacity over
        /// a neutral pixel (the fade's midpoint); never a gray, red, blue or yellow.</summary>
        internal static bool Green(byte r, byte g, byte b) => g - r >= 48 && g - b >= 30;
        /// <summary>The black inset at ≥ ~4/5 opacity over anything.</summary>
        internal static bool Dark(byte r, byte g, byte b) => r <= 50 && g <= 50 && b <= 50;

        private static int Dpi(IntPtr h) { try { var d = GetDpiForWindow(h); return d > 0 ? (int)d : 96; } catch { return 96; } }
        [DllImport("user32.dll")] private static extern uint GetDpiForWindow(IntPtr h);
    }
}

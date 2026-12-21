using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Xunit;
using Xunit.Abstractions;

namespace DiscordBridge.Tests
{
    /// <summary>
    /// LiveCapture timed on this machine (`DISCORDBRIDGE_CAPTURE=1`, else a note): Discord Desktop's window and monitor 1, native and shrunk;
    /// a 60 Hz consumer writes each frame into a WriteableBitmap as BridgeElements.Live does. Results + last frames → %TEMP%\DiscordBridge.Tests\capture-*.
    /// </summary>
    public class LiveCaptureSpikeTests
    {
        private readonly ITestOutputHelper _out;
        public LiveCaptureSpikeTests(ITestOutputHelper o) { _out = o; }

        [Fact]
        public void Capture_costs()
        {
            if (Environment.GetEnvironmentVariable("DISCORDBRIDGE_CAPTURE") != "1") { _out.WriteLine("set DISCORDBRIDGE_CAPTURE=1 to run"); return; }
            var dir = Path.Combine(Path.GetTempPath(), "DiscordBridge.Tests"); Directory.CreateDirectory(dir);
            var discord = Process.GetProcessesByName("Discord").Select(p => p.MainWindowHandle).FirstOrDefault(h => h != IntPtr.Zero);
            var screen = LiveCapture.Monitors().FirstOrDefault();
            var lines = new List<string> { $"discord hwnd {discord} iconic={IsIconic(discord)} layered alpha={Alpha(discord)} rect={Rect(discord)}" };
            LiveCapture.Log = s => lines.Add(s);
            void Case(string name, IntPtr h, bool mon, int width, int fps, int n = 1)
            {
                if (h == IntPtr.Zero) { lines.Add(name + ": no source"); return; }
                lines.Add(Run(name, h, mon, width, fps, n, dir));
            }
            var only = Environment.GetEnvironmentVariable("DISCORDBRIDGE_CAPTURE_ONLY");
            if (only != "chromium")
            {
                Case("discord-native", discord, false, 0, 30);
                Case("screen1-native", screen, true, 0, 30);
                Case("screen1-1280", screen, true, 1280, 30);
                Case("screen1-thumb240x12", screen, true, 240, 5, 12);
            }
            // the park's shape on a window of our own (Discord untouched): content changing every frame; shown, alpha 0, alpha 0 + one pixel column on-screen
            foreach (var chromium in new[] { false, true })
                using (var w = new Probe(chromium))
                {
                    var k = chromium ? "chromium" : "wpf";
                    Case(k + "-shown", w.Hwnd, false, 640, 30);
                    w.Park(false); Case(k + "-alpha0", w.Hwnd, false, 640, 30);
                    w.Park(true); lines.Add(k + " parked at " + Rect(w.Hwnd)); Case(k + "-alpha0-sliver", w.Hwnd, false, 640, 30);
                }
            File.WriteAllLines(Path.Combine(dir, "capture-results.txt"), lines);
            foreach (var l in lines) _out.WriteLine(l);
        }

        /// <summary>
        /// WPF playback (`DISCORDBRIDGE_PLAYBACK=1`; a window shows on screen, never activated): a parked 1920×1080 Chromium probe repainting every
        /// frame plays in an on-screen Image through BridgeElements.LiveSource, as a theme would show a stream. Per case: frames captured / drawn,
        /// WritePixels ms, WPF frame intervals (p50/p95/max: a long one = a visible hitch), CPU of this process. → %TEMP%\DiscordBridge.Tests\playback-results.txt
        /// </summary>
        [Fact]
        public void Playback_costs()
        {
            if (Environment.GetEnvironmentVariable("DISCORDBRIDGE_PLAYBACK") != "1") { _out.WriteLine("set DISCORDBRIDGE_PLAYBACK=1 to run"); return; }
            var dir = Path.Combine(Path.GetTempPath(), "DiscordBridge.Tests"); Directory.CreateDirectory(dir);
            var lines = new List<string>(); LiveCapture.Log = s => lines.Add(s);
            // the viewer goes on a monitor without the foreground window (the owner's game)
            var game = MonitorFromWindow(GetForegroundWindow(), 2);
            var other = LiveCapture.Monitors().FirstOrDefault(m => m != game); if (other == IntPtr.Zero) { _out.WriteLine("one monitor only: not run"); return; }
            var at = LiveCapture.MonitorRect(other); lines.Add($"viewer on {at}, game monitor {game}");
            using (var src = new Probe(true, 1920, 1080))
            {
                src.Park(true);
                foreach (var (w, h, mode) in new[] { (1280, 720, BitmapScalingMode.Linear), (1280, 720, BitmapScalingMode.HighQuality), (640, 360, BitmapScalingMode.Linear), (640, 360, BitmapScalingMode.HighQuality), (1920, 1080, BitmapScalingMode.Linear) })
                    lines.Add(Play(src.Hwnd, w, h, mode, at.Location));
            }
            File.WriteAllLines(Path.Combine(dir, "playback-results.txt"), lines);
            foreach (var l in lines) _out.WriteLine(l);
        }

        private static string Play(IntPtr source, int w, int h, BitmapScalingMode mode, System.Drawing.Point at)
        {
            string result = null;
            var t = new Thread(() =>
            {
                var win = new Window { Width = w + 16, Height = h + 39, Left = 0, Top = 0, ShowActivated = false, ShowInTaskbar = false, Title = "playback probe", Background = Brushes.Black };
                var img = new System.Windows.Controls.Image { Width = w, Height = h, Stretch = Stretch.Uniform, UseLayoutRounding = true };
                RenderOptions.SetBitmapScalingMode(img, mode);
                win.Content = img; win.Show();
                SetWindowPos(new System.Windows.Interop.WindowInteropHelper(win).Handle, IntPtr.Zero, at.X + 40, at.Y + 40, 0, 0, 0x0001 | 0x0004 | 0x0010);   // physical px: nosize, nozorder, noactivate
                BridgeElements.SetLiveSource(img, new LiveTarget { Handle = source, Fps = 60 });
                var ticks = new List<double>(); TimeSpan last = TimeSpan.Zero; var proc = Process.GetCurrentProcess(); TimeSpan cpu0 = TimeSpan.Zero;
                long drawn0 = 0, drawTicks0 = 0, read0 = 0; var wall = new Stopwatch();
                EventHandler tick = (s, e) =>
                {
                    var rt = ((RenderingEventArgs)e).RenderingTime; if (rt == last) return;
                    if (wall.IsRunning && last != TimeSpan.Zero) ticks.Add((rt - last).TotalMilliseconds); last = rt;
                };
                CompositionTarget.Rendering += tick;
                var timer = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };   // 1 s warm-up, 5 s measured
                var phase = 0;
                timer.Tick += (s, e) =>
                {
                    if (phase++ == 0) { drawn0 = BridgeElements.LiveDrawn; drawTicks0 = BridgeElements.LiveDrawTicks; read0 = LiveCapture.ReadBack; cpu0 = proc.TotalProcessorTime; wall.Start(); timer.Interval = TimeSpan.FromSeconds(5); return; }
                    timer.Stop(); CompositionTarget.Rendering -= tick;
                    var secs = wall.Elapsed.TotalSeconds; var drawn = BridgeElements.LiveDrawn - drawn0;
                    var cpu = (proc.TotalProcessorTime - cpu0).TotalMilliseconds / wall.Elapsed.TotalMilliseconds * 100;
                    var sorted = ticks.OrderBy(x => x).ToList(); double P(double q) => sorted.Count == 0 ? 0 : sorted[Math.Min(sorted.Count - 1, (int)(q * sorted.Count))];
                    var size = img.Source is BitmapSource b ? $"bitmap {b.PixelWidth}x{b.PixelHeight}" : img.Source is System.Windows.Interop.D3DImage d3 ? $"d3d {d3.PixelWidth}x{d3.PixelHeight}" : "nothing";
                    result = $"{w}x{h} {mode}: {size} wait {LiveCapture.GpuWait}, captured {(LiveCapture.ReadBack - read0) / secs:0.0}/s, drawn {drawn / secs:0.0}/s " +
                             $"({(drawn == 0 ? 0 : (BridgeElements.LiveDrawTicks - drawTicks0) * 1000.0 / Stopwatch.Frequency / drawn):0.00} ms each), WPF frames {ticks.Count / secs:0.0}/s " +
                             $"p50 {P(0.5):0.0} p95 {P(0.95):0.0} max {(sorted.Count == 0 ? 0 : sorted.Last()):0.0} ms, cpu {cpu:0.0}% of a core";
                    BridgeElements.SetLiveSource(img, null); win.Close(); System.Windows.Threading.Dispatcher.CurrentDispatcher.InvokeShutdown();
                };
                timer.Start();
                System.Windows.Threading.Dispatcher.Run();
            });
            t.SetApartmentState(ApartmentState.STA); t.Start(); t.Join();
            return result;
        }

        private static string Run(string name, IntPtr h, bool mon, int width, int fps, int n, string dir)
        {
            string result = null;
            var t = new Thread(() =>
            {
                LiveCapture.Delivered = LiveCapture.ReadBack = LiveCapture.ReadTicks = 0;
                var proc = Process.GetCurrentProcess(); var cpu0 = proc.TotalProcessorTime; var wall = Stopwatch.StartNew();
                var crops = Enumerable.Range(0, n).Select(_ => LiveCapture.Open(h, mon, System.Drawing.Rectangle.Empty, width, fps)).ToList();
                var bmps = new WriteableBitmap[n]; long drawn = 0, writeTicks = 0, changed = 0, first = -1; byte[] last = null; int fw = 0, fh = 0;
                while (wall.ElapsedMilliseconds < 4000)
                {
                    for (var i = 0; i < n; i++)
                    {
                        var f = crops[i].TakeLatest(); if (f == null) continue;
                        if (first < 0) first = wall.ElapsedMilliseconds;
                        var t0 = Stopwatch.GetTimestamp();
                        if (bmps[i] == null || bmps[i].PixelWidth != f.Width || bmps[i].PixelHeight != f.Height) bmps[i] = new WriteableBitmap(f.Width, f.Height, 96, 96, PixelFormats.Bgr32, null);
                        bmps[i].WritePixels(new Int32Rect(0, 0, f.Width, f.Height), f.Bgra, f.Width * 4, 0);
                        writeTicks += Stopwatch.GetTimestamp() - t0; drawn++;
                        if (i == 0)
                        {
                            if (last != null && last.Length == f.Bgra.Length) for (var k = 0; k < last.Length; k += 4 * 97) if (last[k] != f.Bgra[k] || last[k + 1] != f.Bgra[k + 1]) { changed++; break; }
                            last = (byte[])f.Bgra.Clone(); fw = f.Width; fh = f.Height;
                        }
                        crops[i].Return(f);
                    }
                    Thread.Sleep(16);   // a 60 Hz render tick stands in for CompositionTarget.Rendering
                }
                foreach (var c in crops) c?.Dispose();
                var cpu = (proc.TotalProcessorTime - cpu0).TotalMilliseconds / wall.ElapsedMilliseconds * 100;
                double luma = 0;
                if (last != null)
                {
                    for (var k = 0; k < last.Length; k += 4) luma += 0.114 * last[k] + 0.587 * last[k + 1] + 0.299 * last[k + 2];
                    luma /= last.Length / 4;
                    if (name.StartsWith("probe") || name.StartsWith("wpf") || name.StartsWith("chromium"))   // only our own probe windows: a screen or Discord shows what the owner has open
                    using (var fs = File.Create(Path.Combine(dir, $"capture-{name}.png"))) { var enc = new PngBitmapEncoder(); enc.Frames.Add(BitmapFrame.Create(BitmapSource.Create(fw, fh, 96, 96, PixelFormats.Bgr32, null, last, fw * 4))); enc.Save(fs); }
                }
                double Ms(long ticks, long k) => k == 0 ? 0 : Math.Round(ticks * 1000.0 / Stopwatch.Frequency / k, 2);
                result = $"{name}: {fw}x{fh} first {first} ms, delivered {LiveCapture.Delivered}, readback {LiveCapture.ReadBack} ({Ms(LiveCapture.ReadTicks, LiveCapture.ReadBack)} ms each), drawn {drawn} ({Ms(writeTicks, drawn)} ms each), changed {changed}, cpu {cpu:0.0}% of a core, luma {luma:0.0}";
            });
            t.SetApartmentState(ApartmentState.STA); t.Start(); t.Join();
            return result;
        }

        /// <summary>A WPF window on its own thread whose background changes every frame; never activated; parked like Discord (`Park.cs`).</summary>
        private sealed class Probe : IDisposable
        {
            public IntPtr Hwnd; private Window _w; private readonly Thread _t;
            public Probe(bool chromium = false, int width = 800, int height = 600)
            {
                var ready = new ManualResetEventSlim();
                _t = new Thread(() =>
                {
                    _w = new Window { Width = width, Height = height, Left = 100, Top = 100, ShowActivated = false, ShowInTaskbar = false, WindowStyle = WindowStyle.ToolWindow, Title = "capture probe" };
                    if (!chromium) { var n = 0; CompositionTarget.Rendering += (s, e) => _w.Background = new SolidColorBrush(Color.FromRgb((byte)(n * 7), (byte)(n++ * 3), 200)); }
                    _w.Show(); Hwnd = new System.Windows.Interop.WindowInteropHelper(_w).Handle;
                    if (!chromium) ready.Set();
                    else
                    {   // Chromium as in Discord: a page repainting every animation frame
                        var wv = new Microsoft.Web.WebView2.Wpf.WebView2(); _w.Content = wv;
                        wv.CoreWebView2InitializationCompleted += (s, e) => wv.NavigateToString("<body style='margin:0'><script>let n=0;(function f(){document.body.style.background='rgb('+(n*7%256)+','+(n++*3%256)+',200)';requestAnimationFrame(f)})()</script>");
                        wv.NavigationCompleted += (s, e) => ready.Set();
                        _w.Dispatcher.InvokeAsync(async () => await wv.EnsureCoreWebView2Async(await Microsoft.Web.WebView2.Core.CoreWebView2Environment.CreateAsync(null, Path.Combine(Path.GetTempPath(), "DiscordBridge.Tests", "webview2-capture"))));
                    }
                    System.Windows.Threading.Dispatcher.Run();
                });
                _t.SetApartmentState(ApartmentState.STA); _t.Start(); ready.Wait();
            }
            public void Park(bool sliver)
            {
                SetWindowLong(Hwnd, -20, GetWindowLong(Hwnd, -20) | 0x80000 | 0x20 | 0x8000000);   // layered, transparent, noactivate
                SetLayeredWindowAttributes(Hwnd, 0, 0, 2);
                if (sliver)
                {
                    var right = LiveCapture.Monitors().Select(LiveCapture.MonitorRect).Max(r => r.Right);
                    SetWindowPos(Hwnd, IntPtr.Zero, right - 8, 100, 0, 0, 0x0001 | 0x0004 | 0x0010);   // nosize, nozorder, noactivate: 8 px (frame + 1) inside
                }
            }
            public void Dispose() { _w.Dispatcher.Invoke(() => _w.Close()); _w.Dispatcher.InvokeShutdown(); _t.Join(); }
        }
        [DllImport("user32.dll")] private static extern int GetWindowLong(IntPtr h, int i);
        [DllImport("user32.dll")] private static extern int SetWindowLong(IntPtr h, int i, int v);
        [DllImport("user32.dll")] private static extern bool SetLayeredWindowAttributes(IntPtr h, uint key, byte alpha, uint flags);
        [DllImport("user32.dll")] private static extern bool SetWindowPos(IntPtr h, IntPtr after, int x, int y, int cx, int cy, uint flags);
        [DllImport("user32.dll")] private static extern bool IsIconic(IntPtr h);
        [DllImport("user32.dll")] private static extern IntPtr GetForegroundWindow();
        [DllImport("user32.dll")] private static extern IntPtr MonitorFromWindow(IntPtr h, uint flags);
        [DllImport("user32.dll")] private static extern bool GetLayeredWindowAttributes(IntPtr h, out uint key, out byte alpha, out uint flags);
        [DllImport("user32.dll")] private static extern bool GetWindowRect(IntPtr h, out RECT r);
        [StructLayout(LayoutKind.Sequential)] private struct RECT { public int L, T, R, B; }
        private static string Alpha(IntPtr h) => GetLayeredWindowAttributes(h, out _, out var a, out var f) && (f & 2) != 0 ? a.ToString() : "-";
        private static string Rect(IntPtr h) => GetWindowRect(h, out var r) ? $"{r.L},{r.T} {r.R - r.L}x{r.B - r.T}" : "-";
    }
}

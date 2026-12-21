using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Newtonsoft.Json;

namespace DiscordBridge.Dashboard
{
    /// <summary>
    /// LiveCapture spike, timed: `video &lt;discord|hwnd:&lt;hex&gt;|screen:&lt;n&gt;&gt; [width=0] [seconds=5] [fps=30] [x,y,w,h]` captures one crop (window-relative
    /// rect; none = the client area) through the shipped path, draws every frame into a WriteableBitmap on the UI thread as BridgeElements.Live
    /// does, and answers: frames WGC delivered, crops read back + mean GPU copy/readback ms, frames drawn + mean WritePixels ms, frames whose
    /// pixels changed, this process's CPU % (of one core), the mean luminance (≈ 0 = black capture); a trailing `png` saves the last frame of a
    /// window (never a monitor) as %TEMP%\video-last.png.
    /// </summary>
    public partial class MainWindow
    {
        /// <summary>`video feeds [seconds=6]`: every watched VideoFeed of the view-model played at once as a theme would (an Image each with
        /// LiveSource = its Live, 480 px wide), in a window that never activates, on a monitor without the foreground window; answers frames
        /// drawn per feed, the path (d3d / bitmap), CPU and the feeds read.</summary>
        private async Task<string> FeedsVerb(int seconds)
        {
            var feeds = await Dispatcher.InvokeAsync(() => Vm().VideoFeeds.ToList());
            var watched = feeds.Where(f => f.Watching && f.Live != null).ToList();
            if (watched.Count == 0) return JsonConvert.SerializeObject(new { error = "no watched video feeds", feeds = feeds.Select(f => new { f.Id, f.Kind, f.Watching }), voice = await Dispatcher.InvokeAsync(() => Vm().Voice.ToString()) });
            var fgMon = MonitorFromWindow(GetForegroundWindow(), 2); var other = LiveCapture.Monitors().FirstOrDefault(m => m != fgMon);
            if (other == IntPtr.Zero) return "{\"error\":\"one monitor: the viewer would cover the foreground\"}";
            var at = LiveCapture.MonitorRect(other);
            var proc = Process.GetCurrentProcess(); Window win = null; var imgs = new List<System.Windows.Controls.Image>(); TimeSpan cpu0 = TimeSpan.Zero; long total0 = 0;
            var drawn = new long[watched.Count];
            EventHandler count = null;
            await Dispatcher.InvokeAsync(() =>
            {
                var panel = new WrapPanel { Width = 1000 };
                win = new Window { Width = 1020, Height = 600, ShowActivated = false, ShowInTaskbar = false, Title = "video feed probe", Background = Brushes.Black, WindowStartupLocation = WindowStartupLocation.Manual, Left = -32000, Content = panel };
                foreach (var f in watched)
                {
                    var img = new System.Windows.Controls.Image { Width = 480, Height = 270, Margin = new Thickness(4), UseLayoutRounding = true }; panel.Children.Add(img); imgs.Add(img);
                    img.SetBinding(BridgeElements.LiveSourceProperty, new System.Windows.Data.Binding(nameof(VideoFeed.Live)) { Source = f });
                }
                win.Show();
                SetWindowPos(new System.Windows.Interop.WindowInteropHelper(win).Handle, IntPtr.Zero, at.X + 40, at.Y + 40, 0, 0, 0x0001 | 0x0004 | 0x0010);
                // a frame drawn into a D3DImage raises its Changed; a WriteableBitmap the same: counted per image
                count = (s, e) => { for (var i = 0; i < imgs.Count; i++) if (imgs[i].Source != null && !imgs[i].Source.IsFrozen && imgs[i].Tag as ImageSource != imgs[i].Source) { imgs[i].Tag = imgs[i].Source; imgs[i].Source.Changed += (o, a) => { var k = imgs.FindIndex(x => x.Source == o); if (k >= 0) drawn[k]++; }; } };
                CompositionTarget.Rendering += count;
                cpu0 = proc.TotalProcessorTime; total0 = BridgeElements.LiveDrawn;
            });
            var wall = Stopwatch.StartNew(); await Task.Delay(seconds * 1000);
            var paths = new List<string>();
            await Dispatcher.InvokeAsync(() =>
            {
                CompositionTarget.Rendering -= count;
                foreach (var img in imgs)
                {
                    var d = img.Source as System.Windows.Interop.D3DImage; var b = img.Source as BitmapSource;
                    paths.Add(d != null ? $"d3d {d.PixelWidth}x{d.PixelHeight}" : b != null ? $"bitmap {b.PixelWidth}x{b.PixelHeight}" : "nothing");
                    BindingOperations.ClearBinding(img, BridgeElements.LiveSourceProperty);
                }
                win.Close();
            });
            var cpu = (proc.TotalProcessorTime - cpu0).TotalMilliseconds / wall.ElapsedMilliseconds * 100;
            return JsonConvert.SerializeObject(new
            {
                feeds = watched.Select((f, i) => new { f.Id, f.Kind, f.Rect, path = paths[i], drawnPerSecond = Math.Round(drawn[i] / wall.Elapsed.TotalSeconds, 1) }),
                drawnAllPerSecond = Math.Round((BridgeElements.LiveDrawn - total0) / wall.Elapsed.TotalSeconds, 1), notWatched = feeds.Where(f => !f.Watching).Select(f => f.Id), cpuPctOneCore = Math.Round(cpu, 1), gpuWait = LiveCapture.GpuWait
            });
        }
        [System.Runtime.InteropServices.DllImport("user32.dll")] private static extern IntPtr MonitorFromWindow(IntPtr h, uint flags);

        /// <summary>`video screenmatch`: for every watched feed, which monitor it shows — a 64 px frame of the feed and of each monitor (bytes in
        /// memory only, never saved), compared by mean absolute difference; the smallest = the monitor shared. A camera matches none (all high):
        /// a camera feed matching a monitor = it shows a screen share (a wrong crop).</summary>
        private async Task<string> ScreenMatch()
        {
            var feeds = await Dispatcher.InvokeAsync(() => Vm().VideoFeeds.Where(f => f.Watching && f.Live != null).ToList());
            if (feeds.Count == 0) return "{\"error\":\"no watched feed\"}";
            async Task<LiveCapture.Frame> Grab(IntPtr h, bool mon, System.Drawing.Rectangle r)
            {
                var c = LiveCapture.Open(h, mon, r, 64, 10); if (c == null) return null;
                try { for (var i = 0; i < 40; i++) { var f = c.TakeLatest(); if (f != null) return f; await Task.Delay(50); } return null; }
                finally { c.Dispose(); }
            }
            var mons = LiveCapture.Monitors(); var shots = new List<LiveCapture.Frame>();
            foreach (var m in mons) shots.Add(await Grab(m, true, System.Drawing.Rectangle.Empty));
            var outp = new List<object>();
            foreach (var feed in feeds)
            {
                var t = feed.Live; var s = await Grab(t.Handle, false, new System.Drawing.Rectangle(t.X, t.Y, t.Width, t.Height));
                if (s == null) { outp.Add(new { feed = feed.Id, error = "no frame" }); continue; }
                var diffs = new List<double>();
                foreach (var m in shots)
                {
                    if (m == null) { diffs.Add(-1); continue; }
                    double sum = 0; int count = 0;   // nearest-pixel resample of the monitor frame onto the feed frame's grid
                    for (var y = 0; y < s.Height; y++) for (var x = 0; x < s.Width; x++)
                    {
                        int mx = x * m.Width / s.Width, my = y * m.Height / s.Height, si = (y * s.Width + x) * 4, mi = (my * m.Width + mx) * 4;
                        for (var k = 0; k < 3; k++) sum += Math.Abs(s.Bgra[si + k] - m.Bgra[mi + k]); count += 3;
                    }
                    diffs.Add(Math.Round(sum / count, 1));
                }
                outp.Add(new { feed = feed.Id, kind = feed.Kind, rect = feed.Rect, size = $"{s.Width}x{s.Height}", diffByScreen = diffs });
            }
            return JsonConvert.SerializeObject(new { screens = mons.Select(m => LiveCapture.MonitorRect(m).ToString()), feeds = outp });
        }

        private async Task<string> VideoVerb(string arg)
        {
            if (arg == "screenmatch") return await ScreenMatch();
            var p = arg.Split(' '); int Int(int i, int def) => p.Length > i && int.TryParse(p[i], out var v) ? v : def;
            if (p[0] == "feeds") return await FeedsVerb(Int(1, 6));
            IntPtr h; var monitor = false;
            var rect = System.Drawing.Rectangle.Empty; string tile = null;
            if (p[0] == "discord") { var d = Desk(); await Task.Run(() => d.Servers()); h = d.Hwnd; }
            else if (p[0] == "discord-tile")
            {   // the first call tile's video (raw view `media-engine-video`), relative to the window's top-left
                var d = Desk(); h = d.Hwnd;
                var found = await Task.Run(() =>
                {
                    var root = d.Root; if (root == null) return (System.Drawing.Rectangle?)null;
                    var raw = root.Automation.TreeWalkerFactory.GetRawViewWalker(); var stack = new System.Collections.Generic.Stack<FlaUI.Core.AutomationElements.AutomationElement>(); stack.Push(root);
                    while (stack.Count > 0)
                    {
                        var e = stack.Pop();
                        if (DesktopDiscord.ClassOf(e).Split(' ').Contains("media-engine-video")) return e.BoundingRectangle;
                        for (var c = raw.GetFirstChild(e); c != null; c = raw.GetNextSibling(c)) stack.Push(c);
                    }
                    return null;
                });
                if (found == null) return "{\"error\":\"no media-engine-video\"}";
                LiveCapture.Measure(h, out _, out _, out var outer); var r0 = found.Value;
                rect = new System.Drawing.Rectangle(r0.X - outer.X, r0.Y - outer.Y, r0.Width, r0.Height); tile = $"{r0} window {outer}";
            }
            else if (p[0].StartsWith("hwnd:")) h = new IntPtr(Convert.ToInt64(p[0].Substring(5), 16));
            else if (p[0].StartsWith("screen:")) { var ms = LiveCapture.Monitors(); var n = int.Parse(p[0].Substring(7)); h = n >= 1 && n <= ms.Count ? ms[n - 1] : IntPtr.Zero; monitor = true; }
            else return "{\"error\":\"video <discord|hwnd:hex|screen:n> [width] [seconds] [fps] [x,y,w,h]\"}";
            if (h == IntPtr.Zero) return "{\"error\":\"no window\"}";
            if (p.Length > 4) { var r = p[4].Split(','); rect = new System.Drawing.Rectangle(int.Parse(r[0]), int.Parse(r[1]), int.Parse(r[2]), int.Parse(r[3])); }
            int width = Int(1, 0), seconds = Int(2, 5), fps = Int(3, 30);

            LiveCapture.Log = Log; LiveCapture.Delivered = LiveCapture.ReadBack = LiveCapture.ReadTicks = 0;
            var proc = Process.GetCurrentProcess(); var cpu0 = proc.TotalProcessorTime; var wall = Stopwatch.StartNew();
            var crop = LiveCapture.Open(h, monitor, rect, width, fps); if (crop == null) return "{\"error\":\"capture unsupported\"}";
            WriteableBitmap bmp = null; long drawn = 0, writeTicks = 0, changed = 0, firstMs = -1; byte[] last = null; int fw = 0, fh = 0;
            EventHandler draw = (s, e) =>
            {
                var f = crop.TakeLatest(); if (f == null) return;
                try
                {
                    if (firstMs < 0) firstMs = wall.ElapsedMilliseconds;
                    var t0 = Stopwatch.GetTimestamp();
                    if (bmp == null || bmp.PixelWidth != f.Width || bmp.PixelHeight != f.Height) bmp = new WriteableBitmap(f.Width, f.Height, 96, 96, PixelFormats.Bgr32, null);
                    bmp.WritePixels(new Int32Rect(0, 0, f.Width, f.Height), f.Bgra, f.Width * 4, 0);
                    writeTicks += Stopwatch.GetTimestamp() - t0; drawn++;
                    if (last == null || last.Length != f.Bgra.Length) last = new byte[f.Bgra.Length];
                    else for (var i = 0; i < last.Length; i += 4 * 97) if (last[i] != f.Bgra[i] || last[i + 1] != f.Bgra[i + 1]) { changed++; break; }   // a sparse sample: changed or not
                    Buffer.BlockCopy(f.Bgra, 0, last, 0, last.Length); fw = f.Width; fh = f.Height;
                }
                finally { crop.Return(f); }
            };
            await Dispatcher.InvokeAsync(() => CompositionTarget.Rendering += draw);
            await Task.Delay(seconds * 1000);
            await Dispatcher.InvokeAsync(() => CompositionTarget.Rendering -= draw);
            crop.Dispose();
            var cpu = (proc.TotalProcessorTime - cpu0).TotalMilliseconds / wall.ElapsedMilliseconds * 100;

            double luma = 0; string png = null;
            if (last != null) { for (var i = 0; i < last.Length; i += 4) luma += 0.114 * last[i] + 0.587 * last[i + 1] + 0.299 * last[i + 2]; luma /= last.Length / 4; }
            if (last != null && !monitor && arg.EndsWith(" png"))   // opt-in, never a monitor: a shared or captured screen shows whatever the owner has open
            {
                png = Path.Combine(Path.GetTempPath(), "video-last.png");
                var src = BitmapSource.Create(fw, fh, 96, 96, PixelFormats.Bgr32, null, last, fw * 4);
                using (var fs = File.Create(png)) { var enc = new PngBitmapEncoder(); enc.Frames.Add(BitmapFrame.Create(src)); enc.Save(fs); }
            }
            double Ms(long ticks, long n) => n == 0 ? 0 : Math.Round(ticks * 1000.0 / Stopwatch.Frequency / n, 2);
            return JsonConvert.SerializeObject(new
            {
                window = Desc(h), tile, size = $"{fw}x{fh}", firstFrameMs = firstMs, delivered = LiveCapture.Delivered, readBack = LiveCapture.ReadBack,
                readMs = Ms(LiveCapture.ReadTicks, LiveCapture.ReadBack), drawn, writeMs = Ms(writeTicks, drawn), changed,
                fpsDrawn = Math.Round(drawn / (wall.ElapsedMilliseconds / 1000.0), 1), cpuPctOneCore = Math.Round(cpu, 1), luma = Math.Round(luma, 1), png
            });
        }
    }
}

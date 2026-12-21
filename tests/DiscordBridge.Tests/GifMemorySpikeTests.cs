using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Markup;
using System.Windows.Media;
using System.Windows.Threading;
using Xunit;
using Xunit.Abstractions;

namespace DiscordBridge.Tests
{
    /// <summary>
    /// The GIF popout's memory over the real site (`DISCORDBRIDGE_GIFSITE=1`): the sidebar view off-screen, six searches each scrolled to the
    /// end of its first page, private bytes and the animated clip cache after each. → %TEMP%\DiscordBridge.Tests\gif-memory.txt.
    /// </summary>
    [Collection("Wpf")]
    public class GifMemorySpikeTests : IDisposable
    {
        private readonly ITestOutputHelper _out;
        private readonly string _db = Path.Combine(Path.GetTempPath(), "DiscordBridge.Tests", Guid.NewGuid().ToString("N") + ".db");
        public GifMemorySpikeTests(ITestOutputHelper o) { _out = o; }
        public void Dispose() { try { File.Delete(_db); } catch { } }

        [Fact]
        public void Searching_and_scrolling_gifs_keeps_memory_bounded()
        {
            if (Environment.GetEnvironmentVariable("DISCORDBRIDGE_GIFSITE") != "1") { _out.WriteLine("set DISCORDBRIDGE_GIFSITE=1 to run"); return; }
            var lines = new List<string>(); Exception failed = null;
            var t = new Thread(() =>
            {
                var d = Dispatcher.CurrentDispatcher;
                SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext(d));
                d.InvokeAsync(async () =>
                {
                    try { await Run(lines); } catch (Exception ex) { failed = ex; } finally { d.InvokeShutdown(); }
                });
                Dispatcher.Run();
            });
            t.SetApartmentState(ApartmentState.STA); t.IsBackground = true; t.Start(); t.Join(TimeSpan.FromMinutes(5));
            var outDir = Path.Combine(Path.GetTempPath(), "DiscordBridge.Tests"); Directory.CreateDirectory(outDir);
            File.WriteAllLines(Path.Combine(outDir, "gif-memory.txt"), lines);
            foreach (var l in lines) _out.WriteLine(l);
            if (failed != null) throw new Exception("run failed", failed);
        }

        private async Task Run(List<string> lines)
        {
            var app = Application.Current ?? new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
            var theme = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Playnite", "Themes", "Desktop", "Default", "Constants.xaml");
            if (File.Exists(theme)) using (var s = File.OpenRead(theme)) app.Resources.MergedDictionaries.Add((ResourceDictionary)XamlReader.Load(s));
            BridgeElements.RegisterResources();
            var web = new FakeBackend { Name = "web" };
            using (var cache = new CacheStore(_db))
            using (var site = new GifSite(Path.Combine(Path.GetTempPath(), "DiscordBridge.Tests", "gifs"), s => { }))
            {
                var vm = new BridgeViewModel(web, new FakeBackend { Name = "desktop", Caps = Caps.Read }, cache, null) { Mode = BridgeViewModel.BackendMode.Web, GifSite = site };
                await vm.RunAsync("refresh"); await vm.RunAsync("dm.open:300");
                var w = new Window { Content = new DiscordSidebarView(vm, null), Width = 1280, Height = 800, Left = -20000, Top = -20000, ShowActivated = false, ShowInTaskbar = false, WindowStyle = WindowStyle.None };
                w.Show();
                long Mb() { GC.Collect(); GC.WaitForPendingFinalizers(); GC.Collect(); using (var p = Process.GetCurrentProcess()) return p.PrivateMemorySize64 >> 20; }
                lines.Add($"start: private {Mb()} MB");
                await vm.RunAsync("panel.gifs");
                var clock = Stopwatch.StartNew();
                foreach (var q in new[] { "", "cat", "happy birthday", "dog", "dance", "thumbs up" })
                {
                    clock.Restart();
                    if (q.Length > 0) await vm.RunAsync("gifs.list:" + q);
                    await Wait.UntilAsync(() => Task.FromResult(!vm.GifsLoading && vm.Gifs.Count > 0), 20000);
                    var sv = Visuals(w).OfType<ListBox>().First(l => l.ItemsSource == vm.Gifs);
                    var scroller = Visuals(sv).OfType<ScrollViewer>().First();
                    var decoded = await Settle();
                    for (var y = 0.0; y < scroller.ScrollableHeight; y += scroller.ViewportHeight * 0.8)
                    {
                        scroller.ScrollToVerticalOffset(y); decoded += await Settle();
                    }
                    var stalls = await UiStall();
                    lines.Add($"'{q}': {vm.Gifs.Count} gifs, {clock.ElapsedMilliseconds} ms incl. scroll, private {Mb()} MB, clip cache {AnimatedImage.CachedBytes >> 20} MB / {AnimatedImage.CachedCount}, UI tick max {stalls} ms");
                    Assert.True(AnimatedImage.CachedBytes <= AnimatedImage.CacheBytes + AnimatedImage.MaxBytes, "clip cache over its budget");
                }
                await vm.RunAsync("panel.gifs:off"); await Settle();
                lines.Add($"closed: private {Mb()} MB, clip cache {AnimatedImage.CachedBytes >> 20} MB");
                Assert.True(AnimatedImage.CachedBytes == 0, "the closed picker's clips are kept");
                w.Close(); await vm.StopAsync();
            }
        }

        /// <summary>Waits until no animated image is decoding (≤ 15 s); answers the ms spent.</summary>
        private static async Task<int> Settle()
        {
            var sw = Stopwatch.StartNew();
            await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
            await Wait.UntilAsync(() => Task.FromResult(AnimatedImage.Decoding == 0), 15000);
            await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
            return (int)sw.ElapsedMilliseconds;
        }

        /// <summary>The longest gap between 16 ms dispatcher ticks over one second with the GIFs moving (the UI thread's worst stall).</summary>
        private static async Task<long> UiStall()
        {
            var sw = Stopwatch.StartNew(); long last = 0, max = 0;
            while (sw.ElapsedMilliseconds < 1000) { await Task.Delay(16); var now = sw.ElapsedMilliseconds; max = Math.Max(max, now - last); last = now; }
            return max;
        }

        private static IEnumerable<DependencyObject> Visuals(DependencyObject d)
        {
            for (var i = 0; i < VisualTreeHelper.GetChildrenCount(d); i++) { var c = VisualTreeHelper.GetChild(d, i); yield return c; foreach (var x in Visuals(c)) yield return x; }
        }
    }
}

using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading;
using System.Windows.Threading;
using Xunit;
using Xunit.Abstractions;

namespace DiscordBridge.Tests
{
    /// <summary>
    /// The real GIF site (`DISCORDBRIDGE_GIFSITE=1`, else a note): a search, two more pages, the front page, a second search. Results →
    /// %TEMP%\DiscordBridge.Tests\gifsite-results.txt. No Discord involved.
    /// </summary>
    public class GifSiteSpikeTests
    {
        private readonly ITestOutputHelper _out;
        public GifSiteSpikeTests(ITestOutputHelper o) { _out = o; }

        [Fact]
        public void Site_searches_and_pages()
        {
            if (Environment.GetEnvironmentVariable("DISCORDBRIDGE_GIFSITE") != "1") { _out.WriteLine("set DISCORDBRIDGE_GIFSITE=1 to run"); return; }
            var lines = new List<string>();
            var t = new Thread(() =>
            {
                var d = Dispatcher.CurrentDispatcher;
                d.InvokeAsync(async () =>
                {
                    try
                    {
                        var dir = Path.Combine(Path.GetTempPath(), "DiscordBridge.Tests", "gifs");
                        using (var site = new GifSite(dir, s => lines.Add("log: " + s)))
                        {
                            void Show(string what, GifPage p, Stopwatch sw)
                            {
                                lines.Add($"{what}: {(p == null ? "null" : p.Gifs.Count + " gifs, done=" + p.Done + ", error=" + p.Error)} in {sw.ElapsedMilliseconds} ms");
                                foreach (var g in p?.Gifs.Take(2) ?? Enumerable.Empty<GifInfo>()) lines.Add($"  {g.Id} {g.Page} {g.Url} {g.Width}x{g.Height}");
                            }
                            var w = Stopwatch.StartNew(); Show("search cat", await site.SearchAsync("cat"), w);
                            w.Restart(); Show("more 1", await site.MoreAsync(), w);
                            w.Restart(); Show("more 2", await site.MoreAsync(), w);
                            w.Restart(); Show("front page", await site.SearchAsync(""), w);
                            w.Restart(); Show("search happy birthday", await site.SearchAsync("happy birthday"), w);
                        }
                    }
                    catch (Exception ex) { lines.Add("exception: " + ex); }
                    finally { d.BeginInvokeShutdown(DispatcherPriority.Background); }
                });
                Dispatcher.Run();
            });
            t.SetApartmentState(ApartmentState.STA); t.Start(); t.Join(TimeSpan.FromSeconds(120));
            var outDir = Path.Combine(Path.GetTempPath(), "DiscordBridge.Tests"); Directory.CreateDirectory(outDir);
            File.WriteAllLines(Path.Combine(outDir, "gifsite-results.txt"), lines);
            foreach (var l in lines) _out.WriteLine(l);
        }

        /// <summary>Spike: the decoded size of the featured GIFs (frames × pixels) at their own size and at the picker cell's width. → gifsite-decode.txt.</summary>
        [Fact]
        public void Decoded_previews_cost()
        {
            if (Environment.GetEnvironmentVariable("DISCORDBRIDGE_GIFSITE") != "1") { _out.WriteLine("set DISCORDBRIDGE_GIFSITE=1 to run"); return; }
            var lines = new List<string>(); List<GifInfo> gifs = null;
            var t = new Thread(() =>
            {
                var d = Dispatcher.CurrentDispatcher;
                d.InvokeAsync(async () =>
                {
                    try { using (var site = new GifSite(Path.Combine(Path.GetTempPath(), "DiscordBridge.Tests", "gifs"), s => { })) gifs = (await site.SearchAsync(""))?.Gifs; }
                    catch (Exception ex) { lines.Add("exception: " + ex); }
                    finally { d.BeginInvokeShutdown(DispatcherPriority.Background); }
                });
                Dispatcher.Run();
            });
            t.SetApartmentState(ApartmentState.STA); t.Start(); t.Join(TimeSpan.FromSeconds(60));
            long full = 0, cell = 0, files = 0, frames = 0; var msFull = 0L; var msCell = 0L; var still = 0;
            using (var wc = new System.Net.WebClient())
                foreach (var g in gifs ?? new List<GifInfo>())
                {
                    var bytes = wc.DownloadData(g.Url); files += bytes.Length;
                    var w = Stopwatch.StartNew(); var a = AnimatedImage.Decode(bytes, 0); msFull += w.ElapsedMilliseconds;
                    w.Restart(); var b = AnimatedImage.Decode(bytes, 128); msCell += w.ElapsedMilliseconds;
                    if (a == null) { still++; continue; }
                    full += a.Bytes; cell += b?.Bytes ?? 0; frames += a.Frames.Length;
                }
            lines.Add($"{gifs?.Count} gifs, files {files >> 10} KB, {still} still, {frames} frames; decoded full {full >> 20} MB in {msFull} ms; at 128 px {cell >> 20} MB in {msCell} ms");
            var outDir = Path.Combine(Path.GetTempPath(), "DiscordBridge.Tests"); Directory.CreateDirectory(outDir);
            File.WriteAllLines(Path.Combine(outDir, "gifsite-decode.txt"), lines);
            foreach (var l in lines) _out.WriteLine(l);
        }

        /// <summary>Spike: `Script.Fetch` from a shown tenor.com page (cells, ms) and the first cell's picture sources. → gifsite-fetch.txt.</summary>
        [Fact]
        public void Fetch_reads_the_server_html()
        {
            if (Environment.GetEnvironmentVariable("DISCORDBRIDGE_GIFSITE") != "1") { _out.WriteLine("set DISCORDBRIDGE_GIFSITE=1 to run"); return; }
            var lines = new List<string>();
            var t = new Thread(() =>
            {
                var d = Dispatcher.CurrentDispatcher;
                d.InvokeAsync(async () =>
                {
                    System.Windows.Window win = null;
                    try
                    {
                        var view = new Microsoft.Web.WebView2.Wpf.WebView2();
                        win = new System.Windows.Window { Width = 480, Height = 1200, Left = -32000, Top = -32000, ShowActivated = false, ShowInTaskbar = false, WindowStyle = System.Windows.WindowStyle.None, Content = view };
                        win.Show();
                        var env = await Microsoft.Web.WebView2.Core.CoreWebView2Environment.CreateAsync(null, Path.Combine(Path.GetTempPath(), "DiscordBridge.Tests", "gifs-fetch"));
                        await view.EnsureCoreWebView2Async(env);
                        var cw = view.CoreWebView2; cw.IsMuted = true;
                        var nav = new System.Threading.Tasks.TaskCompletionSource<bool>();
                        cw.NavigationCompleted += (s, e) => nav.TrySetResult(e.IsSuccess);
                        var w = Stopwatch.StartNew(); cw.Navigate("https://tenor.com/"); lines.Add("front nav " + await nav.Task + " in " + w.ElapsedMilliseconds + " ms");
                        async System.Threading.Tasks.Task<string> Eval(string js)
                        {
                            var r = await cw.CallDevToolsProtocolMethodAsync("Runtime.evaluate", "{\"expression\":" + Newtonsoft.Json.JsonConvert.SerializeObject(js) + ",\"awaitPromise\":true,\"returnByValue\":true}");
                            return Newtonsoft.Json.Linq.JObject.Parse(r)["result"]?["value"]?.ToString(Newtonsoft.Json.Formatting.None) ?? r;
                        }
                        foreach (var q in new[] { "cat", "happy birthday", "", "zzqxwv nonsense 1234", "cat" })
                        {
                            w.Restart(); var json = await Eval(GifSite.Script.Fetch(GifSite.UrlOf(q)));
                            var o = Newtonsoft.Json.Linq.JObject.Parse(json);
                            lines.Add($"fetch '{q}': grid={o["grid"]} status={o["status"]} cells={o["cells"]?.Count()} in {w.ElapsedMilliseconds} ms; first {o["cells"]?.FirstOrDefault()?["url"]}");
                        }
                        var pic = await Eval("(async () => { const t = await (await fetch('/search/cat-gifs?format=gifs')).text(); const doc = new DOMParser().parseFromString(t, 'text/html'); const p = [...doc.querySelectorAll('.UniversalGifList figure.UniversalGifListItem picture')].slice(0, 2); return p.map(x => x.outerHTML).join('\\n'); })()");
                        lines.Add("pictures: " + pic);
                    }
                    catch (Exception ex) { lines.Add("exception: " + ex); }
                    finally { try { win?.Close(); } catch { } d.BeginInvokeShutdown(DispatcherPriority.Background); }
                });
                Dispatcher.Run();
            });
            t.SetApartmentState(ApartmentState.STA); t.Start(); t.Join(TimeSpan.FromSeconds(90));
            var outDir = Path.Combine(Path.GetTempPath(), "DiscordBridge.Tests"); Directory.CreateDirectory(outDir);
            File.WriteAllLines(Path.Combine(outDir, "gifsite-fetch.txt"), lines);
            foreach (var l in lines) _out.WriteLine(l);
        }
    }
}

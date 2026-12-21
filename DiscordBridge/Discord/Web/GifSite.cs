using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.Wpf;
using Newtonsoft.Json;

namespace DiscordBridge
{
    /// <summary>A page of GIF results: the new ones in the site's order; `Done` = nothing more below; `Error` = no-browser | load-failed | no-grid (the site changed its page).</summary>
    public sealed class GifPage
    {
        public List<GifInfo> Gifs { get; set; } = new List<GifInfo>();
        public bool Done { get; set; }
        public string Error { get; set; }
    }

    /// <summary>The plugin's own GIF search. A newer search makes an older one still running answer null.</summary>
    public interface IGifSite : IDisposable
    {
        /// <summary>The first results for `query`; "" = the site's featured GIFs.</summary>
        Task<GifPage> SearchAsync(string query);
        /// <summary>The next results of the last search (the GIFs not answered before).</summary>
        Task<GifPage> MoreAsync();
        /// <summary>Nobody looks at the results any more: the browser closes a minute later unless searched again.</summary>
        void Idle();
        /// <summary>A GIF page's moving picture (Tenor's medium GIF), null when the page names none: a favorite Discord stored with only a video link.</summary>
        Task<string> PictureAsync(string page);
    }

    /// <summary>
    /// Klipy's public website (Discord's GIF provider now), Tenor's as the fallback, in an off-screen WebView2 (-32000, never activated, not in
    /// alt-tab, muted, its own profile; as `MediaPlayer`): no API key, no Discord page or session. Klipy's page renders its results as cells
    /// near the view and appends more on a button under the grid; Tenor's server HTML holds ~50 (`GifSite.Script.cs`). Navigation stays on
    /// klipy.com and tenor.com. Started on the first search, closed `IdleMs` after `Idle`. UI thread only.
    /// </summary>
    public sealed partial class GifSite : IGifSite
    {
        public const string Origin = "https://tenor.com", KlipyOrigin = "https://klipy.com";
        private const int IdleMs = 60000, WidthDip = 480, HeightDip = 1200, LoadMs = 10000, MoreMs = 5000;
        private readonly string _dataDir;
        private readonly Action<string> _log;
        private Window _window;
        private WebView2 _view;
        private TaskCompletionSource<bool> _ready;
        private System.Windows.Threading.DispatcherTimer _idle;
        private readonly HashSet<string> _seen = new HashSet<string>();
        private int _gen;
        private bool _done, _searched;
        private bool _onSite, _shownSearch;   // a tenor.com document is shown (fetches run from it) / the last search's own page is shown (paging)
        private bool _klipy;                  // the last search is Klipy's (its page shown and read); false = Tenor's, the fallback
        private string _url;                  // the last search's page

        public GifSite(string dataDir, Action<string> log) { _dataDir = dataDir; _log = log; }

        public static bool Available => DiscordHost.RuntimeVersion() != null;

        /// <summary>
        /// Tenor's search page: words joined by "-", then "-gifs", on its GIFs tab ("happy birthday" → /search/happy-birthday-gifs?format=gifs; the
        /// default tab mixes in stickers). "" = the front page (featured GIFs only).
        /// </summary>
        /// <summary>Klipy's search page: words joined by "-" (the site's own form: "happy birthday" → /search/happy-birthday); "" = /gifs, its trending GIFs.</summary>
        public static string KlipyUrlOf(string query)
        {
            var words = (query ?? "").Split(new[] { ' ', '\t', '-', '/', '?', '#', '\\' }, StringSplitOptions.RemoveEmptyEntries);
            return words.Length == 0 ? KlipyOrigin + "/gifs" : KlipyOrigin + "/search/" + string.Join("-", words.Select(w => Uri.EscapeDataString(w.ToLowerInvariant())));
        }

        public static string UrlOf(string query)
        {
            var words = (query ?? "").Split(new[] { ' ', '\t', '-', '/', '?', '#', '\\' }, StringSplitOptions.RemoveEmptyEntries);
            return words.Length == 0 ? Origin + "/" : Origin + "/search/" + string.Join("-", words.Select(w => Uri.EscapeDataString(w.ToLowerInvariant()))) + "-gifs?format=gifs";
        }

        /// <summary>
        /// A search = one fetch of its page's server HTML from the tenor.com document shown (`Script.Fetch`: ~49 GIFs in 0.3–0.6 s live, no
        /// navigation). The first search of a browser shows `robots.txt` for the origin (tiny, none of Tenor's scripts run). A fetched page
        /// without the grid falls back to showing the search page and reading its rendered cells (`ShownSearchAsync`).
        /// </summary>
        public async Task<GifPage> SearchAsync(string query)
        {
            var gen = ++_gen; _idle?.Stop();
            if (!await EnsureAsync()) return new GifPage { Error = "no-browser", Done = true };
            if (gen != _gen) return null;
            var sw = System.Diagnostics.Stopwatch.StartNew();
            // Klipy first (Discord's GIF provider now: its picker's results and stored links are klipy.com's), its page shown and read; Tenor
            // when Klipy's page fails or shows no GIF
            _seen.Clear(); _done = false; _searched = false; _klipy = true; _url = KlipyUrlOf(query); _shownSearch = false; _onSite = false;
            var k = await ShownSearchAsync(gen, _url, sw, KlipyLoadMs);
            if (gen != _gen || k == null) return null;
            if (k.Error == null && k.Gifs.Count > 0) return k;
            _log?.Invoke("gifs: klipy " + (k.Error ?? "showed none") + " — tenor");
            var url = UrlOf(query);
            _seen.Clear(); _done = false; _searched = false; _klipy = false; _url = url; _shownSearch = false;
            if (!_onSite)
            {
                if (!await NavigateAsync(Origin + "/robots.txt")) { if (gen != _gen) return null; _log?.Invoke("gifs: site failed"); return new GifPage { Error = "load-failed", Done = true }; }
                if (gen != _gen) return null;
                _onSite = true;
            }
            var read = await FetchAsync(url);
            if (gen != _gen) return null;
            if (read == null || !read.grid)
            {
                _log?.Invoke("gifs: fetched page without the grid (" + (read == null ? "no answer" : "status " + read.status) + "), showing it");
                return await ShownSearchAsync(gen, url, sw);
            }
            _searched = true; _done = read.cells.Count == 0;
            var page = new GifPage { Gifs = Take(read), Done = _done };
            _log?.Invoke($"gifs: {page.Gifs.Count} in {sw.ElapsedMilliseconds} ms (fetched)");
            return page;
        }

        /// <summary>The search page shown and its rendered cells read (the grid renders only those near the view: steps down to `PageSize`).</summary>
        private async Task<GifPage> ShownSearchAsync(int gen, string url, System.Diagnostics.Stopwatch sw, int loadMs = LoadMs)
        {
            if (!await NavigateAsync(url)) { if (gen != _gen) return null; _log?.Invoke("gifs: page failed"); return new GifPage { Error = "load-failed", Done = true }; }
            if (gen != _gen) return null;
            _shownSearch = true;
            Cells read = null;
            await Wait.UntilAsync(async () => { read = await ReadAsync(); return gen != _gen || read != null && (read.cells.Count > 0 || read.ready); }, loadMs);
            if (gen != _gen) return null;
            if (read == null || !read.grid) { _log?.Invoke("gifs: no result grid on the page (" + (read == null ? "no answer" : read.ready ? "loaded" : "still loading") + ")"); return new GifPage { Error = "no-grid", Done = true }; }
            _searched = true;
            var page = new GifPage { Gifs = Take(read) };
            var steps = await StepAsync(gen, page.Gifs, PageSize, waitAtEnd: false);   // a first page that fills the panel; a short one answers at once
            if (steps < 0) return null;
            page.Done = _done;
            _log?.Invoke($"gifs: {(_klipy ? "klipy" : "tenor")} {page.Gifs.Count} in {sw.ElapsedMilliseconds} ms, {steps} scroll steps" + (_done ? " (end)" : ""));
            return page;
        }

        /// <summary>
        /// Past the fetched cells: the search page is shown once and jumped to its end (the cells above were answered already), where the site
        /// appends its next results; then stepped as `StepAsync`.
        /// </summary>
        public async Task<GifPage> MoreAsync()
        {
            var gen = _gen;
            if (!_searched || _done || _view?.CoreWebView2 == null) return new GifPage { Done = true };
            _idle?.Stop();
            var sw = System.Diagnostics.Stopwatch.StartNew();
            if (!_shownSearch)
            {
                if (!await NavigateAsync(_url)) { if (gen != _gen) return null; _log?.Invoke("gifs: page failed"); _done = true; return new GifPage { Done = true }; }
                if (gen != _gen) return null;
                _shownSearch = true;
                await Wait.UntilAsync(async () => { var r = await ReadAsync(); return gen != _gen || r != null && r.grid && r.cells.Count > 0; }, LoadMs);
                if (gen != _gen) return null;
                await EvalAsync(Script.ScrollEnd);
            }
            var page = new GifPage();
            var steps = await StepAsync(gen, page.Gifs, PageSize, waitAtEnd: true);
            if (steps < 0) return null;
            page.Done = _done;
            _log?.Invoke($"gifs: {page.Gifs.Count} more in {sw.ElapsedMilliseconds} ms, {steps} scroll steps" + (_done ? " (end)" : ""));
            return page;
        }

        private const int PageSize = 30, StepMs = 300, MaxSteps = 40, KlipyLoadMs = 6000;   // Klipy renders its results client-side: no result in 6 s = none (then Tenor)

        /// <summary>
        /// The grid renders only the cells near the view (live: 10 of the 50 the page was sent with): one viewport down at a time, taking the
        /// cells not answered before, until `want` were added. At the page's end the site appends its next results (the page grows); nothing
        /// within `MoreMs` = the end (`_done`). `waitAtEnd` false: the end answers what was added at once (not the end yet: paging asks again).
        /// Answers the steps taken, -1 when a newer search took over.
        /// </summary>
        private async Task<int> StepAsync(int gen, List<GifInfo> into, int want, bool waitAtEnd)
        {
            var steps = 0; var clock = System.Diagnostics.Stopwatch.StartNew(); var pressed = new System.Diagnostics.Stopwatch();
            while (into.Count < want)
            {
                var read = await ReadAsync();
                if (gen != _gen) return -1;
                if (read == null) { _done = true; break; }
                var got = Take(read);
                if (got.Count > 0) { into.AddRange(got); clock.Restart(); continue; }
                var atEnd = read.y + read.vh >= read.sh - 2;
                if (atEnd && !waitAtEnd && into.Count > 0) break;
                if (atEnd && _klipy && clock.ElapsedMilliseconds >= StepMs)
                {   // Klipy appends only on its button below the grid (gone while its next page loads): none after that wait = the end
                    if (await EvalAsync(Script.KlipyMore) == "true") { steps++; pressed.Restart(); clock.Restart(); continue; }
                    if (!pressed.IsRunning || pressed.ElapsedMilliseconds >= MoreMs) { _done = true; break; }
                    await Task.Delay(50); continue;
                }
                if (clock.ElapsedMilliseconds >= (atEnd ? MoreMs : StepMs))
                {
                    if (atEnd || steps >= MaxSteps) { _done = atEnd; break; }
                    await EvalAsync(Script.ScrollStep); steps++; clock.Restart();
                    continue;
                }
                await Task.Delay(50);
            }
            return steps;
        }

        private List<GifInfo> Take(Cells read) => read.cells.Where(c => _seen.Add(c.id)).Select(c => new GifInfo { Id = c.id, Page = c.page, Url = c.url, Width = c.w, Height = c.h }).ToList();

        private sealed class Cell { public string id { get; set; } public string page { get; set; } public string url { get; set; } public int w { get; set; } public int h { get; set; } }
        private sealed class Cells { public List<Cell> cells { get; set; } = new List<Cell>(); public bool grid { get; set; } public bool ready { get; set; } public int y { get; set; } public int vh { get; set; } public int sh { get; set; } public int status { get; set; } }

        private async Task<Cells> ReadAsync() => Parse(await EvalAsync(_klipy ? Script.KlipyRead : Script.Read));

        /// <summary>
        /// The page's `og:image` (fetched from the tenor.com document shown, as a search) as Tenor's medium GIF of the same id (`&lt;11&gt;AAAAM`, the
        /// size the search shows). Only tenor.com pages.
        /// </summary>
        public async Task<string> PictureAsync(string page)
        {
            if (!OnSite(page)) return null;
            _idle?.Stop();
            if (!await EnsureAsync()) return null;
            if (!_onSite) { if (!await NavigateAsync(Origin + "/robots.txt")) return null; _onSite = true; _shownSearch = false; }   // a Klipy search page shown is left: paging shows it again
            var cw = _view?.CoreWebView2; if (cw == null) return null;
            try
            {
                var call = cw.CallDevToolsProtocolMethodAsync("Runtime.evaluate", "{\"expression\":" + JsonConvert.SerializeObject(Script.PagePicture(page)) + ",\"awaitPromise\":true,\"returnByValue\":true}");
                if (await Task.WhenAny(call, Task.Delay(LoadMs)) != call) { var _ = call.ContinueWith(t => t.Exception, TaskContinuationOptions.OnlyOnFaulted); return null; }
                var og = (string)Newtonsoft.Json.Linq.JObject.Parse(await call)["result"]?["value"];
                return MediumGif(og);
            }
            catch (Exception ex) { _log?.Invoke("gifs picture: " + ex.Message); return null; }
            finally { Idle(); }
        }
        /// <summary>Any Tenor media link of a GIF (`media1.tenor.com/m/&lt;11&gt;AAAAC/slug.gif`, …AAAPo/slug.mp4) → its medium GIF; null otherwise.</summary>
        internal static string MediumGif(string link)
        {
            var m = System.Text.RegularExpressions.Regex.Match(link ?? "", @"^https://media\d*\.tenor\.com/(?:m/)?([A-Za-z0-9_-]{11})AAA[A-Za-z0-9_-]{2}/([^/?#]+?)\.(?:gif|mp4|webp)");
            return m.Success ? "https://media.tenor.com/" + m.Groups[1].Value + "AAAAM/" + m.Groups[2].Value + ".gif" : null;
        }

        /// <summary>`Script.Fetch` awaited in the page (CDP Runtime.evaluate, awaitPromise), capped at `LoadMs`.</summary>
        private async Task<Cells> FetchAsync(string url)
        {
            var cw = _view?.CoreWebView2; if (cw == null) return null;
            try
            {
                var call = cw.CallDevToolsProtocolMethodAsync("Runtime.evaluate", "{\"expression\":" + JsonConvert.SerializeObject(Script.Fetch(url)) + ",\"awaitPromise\":true,\"returnByValue\":true}");
                if (await Task.WhenAny(call, Task.Delay(LoadMs)) != call) { var _ = call.ContinueWith(t => t.Exception, TaskContinuationOptions.OnlyOnFaulted); _log?.Invoke("gifs: fetch timed out"); return null; }
                var v = Newtonsoft.Json.Linq.JObject.Parse(await call)["result"]?["value"];
                return v == null ? null : v.ToObject<Cells>();
            }
            catch (Exception ex) { _log?.Invoke("gifs fetch: " + ex.Message); return null; }
        }

        private static Cells Parse(string json)
        {
            try { return string.IsNullOrEmpty(json) || json == "null" ? null : JsonConvert.DeserializeObject<Cells>(json); } catch { return null; }
        }

        private async Task<string> EvalAsync(string js)
        {
            try { return _view?.CoreWebView2 == null ? null : await _view.CoreWebView2.ExecuteScriptAsync(js); }
            catch (Exception ex) { _log?.Invoke("gifs script: " + ex.Message); return null; }
        }

        private async Task<bool> NavigateAsync(string url)
        {
            var cw = _view?.CoreWebView2; if (cw == null) return false;
            var done = new TaskCompletionSource<bool>(); ulong id = 0;
            void Started(object s, CoreWebView2NavigationStartingEventArgs e) { if (id == 0 && e.Uri == url) id = e.NavigationId; }
            void Completed(object s, CoreWebView2NavigationCompletedEventArgs e) { if (id != 0 && e.NavigationId == id) done.TrySetResult(e.IsSuccess); }
            cw.NavigationStarting += Started; cw.NavigationCompleted += Completed;
            try
            {
                cw.Navigate(url);
                return await Task.WhenAny(done.Task, Task.Delay(LoadMs)) == done.Task && done.Task.Result;
            }
            finally { cw.NavigationStarting -= Started; cw.NavigationCompleted -= Completed; }
        }

        private static bool OnSite(string uri) => Uri.TryCreate(uri, UriKind.Absolute, out var u) && u.Scheme == "https" && (Host(u, "tenor.com") || Host(u, "klipy.com"));
        private static bool Host(Uri u, string site) => u.Host == site || u.Host.EndsWith("." + site, StringComparison.Ordinal);

        private async Task<bool> EnsureAsync()
        {
            if (_ready != null) return await _ready.Task;
            _ready = new TaskCompletionSource<bool>();
            try
            {
                _view = new WebView2();
                _window = new Window { Title = "DiscordBridge (gifs)", Width = WidthDip, Height = HeightDip, WindowStyle = WindowStyle.None, ResizeMode = ResizeMode.NoResize, ShowInTaskbar = false, ShowActivated = false, Left = -32000, Top = -32000, Content = _view };
                _window.SourceInitialized += (s, e) =>
                {
                    var h = new System.Windows.Interop.WindowInteropHelper(_window).Handle;
                    SetWindowLong(h, -20 /*GWL_EXSTYLE*/, (GetWindowLong(h, -20) | 0x80 /*WS_EX_TOOLWINDOW*/ | 0x08000000 /*WS_EX_NOACTIVATE*/) & ~0x40000 /*WS_EX_APPWINDOW*/);
                };
                _window.Show();
                var env = await CoreWebView2Environment.CreateAsync(null, Path.Combine(_dataDir, "webview2"));
                await _view.EnsureCoreWebView2Async(env);
                var cw = _view.CoreWebView2;
                cw.Settings.AreDefaultContextMenusEnabled = false; cw.Settings.IsStatusBarEnabled = false; cw.Settings.AreDevToolsEnabled = false;
                cw.IsMuted = true;
                cw.NewWindowRequested += (s, e) => e.Handled = true;
                cw.LaunchingExternalUriScheme += (s, e) => e.Cancel = true;
                cw.PermissionRequested += (s, e) => e.State = CoreWebView2PermissionState.Deny;
                cw.NavigationStarting += (s, e) => { if (!OnSite(e.Uri)) { e.Cancel = true; _log?.Invoke("gifs: left the site refused (" + (Uri.TryCreate(e.Uri, UriKind.Absolute, out var u) ? u.Host : "?") + ")"); } };
                cw.ProcessFailed += (s, e) => { _log?.Invoke("gifs process failed: " + e.ProcessFailedKind); Close(); };
                _log?.Invoke("gifs: browser ready");
                _ready.TrySetResult(true);
                return true;
            }
            catch (Exception ex) { _log?.Invoke("gifs: " + ex.Message); var r = _ready; Close(); r.TrySetResult(false); return false; }
        }

        public void Idle()
        {
            if (_window == null) return;
            if (_idle == null) { _idle = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromMilliseconds(IdleMs) }; _idle.Tick += (s, e) => { _idle.Stop(); Close(); }; }
            _idle.Stop(); _idle.Start();
        }

        /// <summary>The browser processes exit; the next search starts them again.</summary>
        private void Close()
        {
            _idle?.Stop(); _ready = null; _searched = false; _onSite = false; _shownSearch = false; _gen++;
            try { _view?.Dispose(); } catch { }
            try { _window?.Close(); } catch { }
            var was = _view != null; _view = null; _window = null;
            if (was) _log?.Invoke("gifs: browser closed");
        }
        public void Dispose() => Close();

        [System.Runtime.InteropServices.DllImport("user32.dll")] private static extern int GetWindowLong(IntPtr h, int i);
        [System.Runtime.InteropServices.DllImport("user32.dll")] private static extern int SetWindowLong(IntPtr h, int i, int v);
    }
}

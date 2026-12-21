using System;
using System.IO;
using System.Threading.Tasks;
using Xunit;

namespace DiscordBridge.Tests
{
    /// <summary>The web host before Discord's first page: what that page's own scripts see.</summary>
    [Collection("WebView2")]
    public class WebHostTests
    {
        [Fact]
        public Task Navigation_wait_tracks_the_requested_document_when_another_navigation_is_pending() => Ui(async () =>
        {
            if (DiscordHost.RuntimeVersion() == null) return;
            var dir = Path.Combine(Path.GetTempPath(), "DiscordBridge.Tests", "navigation-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(dir);
            File.WriteAllText(Path.Combine(dir, "old.html"), "<html><body>old</body></html>");
            File.WriteAllText(Path.Combine(dir, "wanted.html"), "<html><body>wanted</body></html>");
            using (var host = new DiscordHost(Path.Combine(dir, "webview2")))
            {
                host.AttachOffscreen(); await host.InitializeAsync(navigateHome: false);
                host.View.CoreWebView2.SetVirtualHostNameToFolderMapping(DiscordHost.FixtureHost, dir, Microsoft.Web.WebView2.Core.CoreWebView2HostResourceAccessKind.Allow);
                for (var i = 0; i < 6; i++)
                {
                    host.Navigate("https://" + DiscordHost.FixtureHost + "/old.html?" + i);
                    Assert.True(await host.NavigateAndWaitAsync("https://" + DiscordHost.FixtureHost + "/wanted.html?" + i), "the requested navigation was confused with the previous one");
                    Assert.Equal("\"wanted\"", await host.EvalAsync("document.body.textContent"));
                }
            }
        });

        [Fact]
        public Task A_timed_out_navigation_does_not_complete_the_next_pages_wait() => Ui(async () =>
        {
            if (DiscordHost.RuntimeVersion() == null) return;
            var dir = Path.Combine(Path.GetTempPath(), "DiscordBridge.Tests", "navigation-timeout-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(dir); File.WriteAllText(Path.Combine(dir, "wanted.html"), "<html><body>wanted</body></html>");
            using (var host = new DiscordHost(Path.Combine(dir, "webview2")))
            {
                host.AttachOffscreen(); await host.InitializeAsync(navigateHome: false);
                var cw = host.View.CoreWebView2;
                cw.SetVirtualHostNameToFolderMapping(DiscordHost.FixtureHost, dir, Microsoft.Web.WebView2.Core.CoreWebView2HostResourceAccessKind.Allow);
                // Mapped files bypass the request hook; this origin is answered entirely by the handler below.
                var blocked = "https://navigation.discordbridge.invalid/blocked.html";
                var requested = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
                Microsoft.Web.WebView2.Core.CoreWebView2Deferral held = null;
                cw.AddWebResourceRequestedFilter(blocked, Microsoft.Web.WebView2.Core.CoreWebView2WebResourceContext.All);
                EventHandler<Microsoft.Web.WebView2.Core.CoreWebView2WebResourceRequestedEventArgs> handler = (s, e) =>
                {
                    held = e.GetDeferral();
                    e.Response = cw.Environment.CreateWebResourceResponse(new MemoryStream(System.Text.Encoding.UTF8.GetBytes("<html><body>old</body></html>")), 200, "OK", "Content-Type: text/html");
                    requested.TrySetResult(true);
                };
                cw.WebResourceRequested += handler;
                try
                {
                    var timedOut = host.NavigateAndWaitAsync(blocked, 250);
                    Assert.True(await Task.WhenAny(requested.Task, Task.Delay(10000)) == requested.Task, "the stalled request was not intercepted");
                    Assert.False(await timedOut);
                    var wanted = host.NavigateAndWaitAsync("https://" + DiscordHost.FixtureHost + "/wanted.html");
                    held.Complete(); held = null;
                    Assert.True(await wanted);
                    Assert.Equal("\"wanted\"", await host.EvalAsync("document.body.textContent"));
                }
                finally { held?.Complete(); cw.WebResourceRequested -= handler; }
            }
        });

        [Fact]
        public Task The_memory_read_answers_and_the_low_target_is_applied_again_when_the_page_restarts() => Ui(async () =>
        {
            if (DiscordHost.RuntimeVersion() == null) return;
            var dir = Path.Combine(Path.GetTempPath(), "DiscordBridge.Tests", "memory-" + Guid.NewGuid().ToString("N"));
            using (var host = new DiscordHost(dir))
            {
                Assert.Null(await host.MemoryAsync());                                  // no session, nothing read (and nothing started)
                host.AttachOffscreen(); await host.InitializeAsync(navigateHome: false);
                var m = await host.MemoryAsync();
                Assert.True(m.BrowserCommit > 0 && m.TotalWs > 0, m.ToString());
                Assert.False(m.Low);
                host.LowMemory = true;
                Assert.Equal(Microsoft.Web.WebView2.Core.CoreWebView2MemoryUsageTargetLevel.Low, host.View.CoreWebView2.MemoryUsageTargetLevel);
                Assert.True((await host.MemoryAsync()).Low);
                host.Close(); await host.InitializeAsync(navigateHome: false);
                Assert.Equal(Microsoft.Web.WebView2.Core.CoreWebView2MemoryUsageTargetLevel.Low, host.View.CoreWebView2.MemoryUsageTargetLevel);
                host.LowMemory = false;
                Assert.Equal(Microsoft.Web.WebView2.Core.CoreWebView2MemoryUsageTargetLevel.Normal, host.View.CoreWebView2.MemoryUsageTargetLevel);
            }
        });

        private static Task Ui(Func<Task> body) => StaTest.Run(body);

        [Fact]
        public Task A_stalled_native_call_times_out_and_marks_the_session_unavailable() => Ui(async () =>
        {
            if (DiscordHost.RuntimeVersion() == null) return;
            var dir = Path.Combine(Path.GetTempPath(), "DiscordBridge.Tests", "native-timeout-" + Guid.NewGuid().ToString("N"));
            using (var host = new DiscordHost(dir))
            {
                await host.InitializeAsync(navigateHome: false);
                host.CallTimeoutMs = 200;
                var version = host.ReadVersion; string crash = null;
                host.Crashed += kind => crash = kind;
                await Assert.ThrowsAsync<TimeoutException>(() => host.EvalAwaitAsync("new Promise(() => {})"));
                Assert.False(host.IsReady); Assert.Equal("operation-timeout", crash); Assert.True(host.ReadVersion > version);
                await Assert.ThrowsAsync<InvalidOperationException>(() => host.EvalAsync("true"));
                host.Close();
            }
        });

        [Fact]
        public Task Read_caches_are_isolated_between_hosts_and_invalidated_by_navigation() => Ui(async () =>
        {
            if (DiscordHost.RuntimeVersion() == null) return;
            var dir = Path.Combine(Path.GetTempPath(), "DiscordBridge.Tests", "cache-session-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(dir);
            File.WriteAllText(Path.Combine(dir, "app.html"), "<html><body><a href='/channels/@me/1'>dm</a></body></html>");
            File.WriteAllText(Path.Combine(dir, "out.html"), "<html><body>logged out</body></html>");
            using (var host = new DiscordHost(Path.Combine(dir, "webview2")))
            using (var other = new DiscordHost(Path.Combine(dir, "other-profile")))
            {
                var reader = new DiscordReader(host); var otherReader = new DiscordReader(other);
                await host.InitializeAsync(navigateHome: false);
                await other.InitializeAsync(navigateHome: false);
                var version = host.ReadVersion;
                Assert.True(await host.LoadFixtureAsync(dir, "app.html")); Assert.True(host.ReadVersion > version);
                Assert.True(await other.LoadFixtureAsync(dir, "out.html"));
                Assert.True(await reader.IsLoggedInAsync()); Assert.False(await otherReader.IsLoggedInAsync());
                Assert.True(await host.LoadFixtureAsync(dir, "out.html")); Assert.False(await reader.IsLoggedInAsync());
                version = host.ReadVersion;
                await host.ClearSessionAsync("https://" + DiscordHost.FixtureHost + "/app.html"); Assert.True(host.ReadVersion > version);
            }
        });

        [Fact]
        public Task Canceling_a_queued_script_prevents_it_from_executing() => Ui(async () =>
        {
            if (DiscordHost.RuntimeVersion() == null) return;
            var dir = Path.Combine(Path.GetTempPath(), "DiscordBridge.Tests", "canceled-script-" + Guid.NewGuid().ToString("N"));
            using (var host = new DiscordHost(dir))
            using (var cancellation = new System.Threading.CancellationTokenSource())
            {
                await host.InitializeAsync(navigateHome: false);
                Abort.Current = cancellation.Token;
                try
                {
                    var queued = host.EvalAsync("document.body.setAttribute('data-never', 'ran')");
                    cancellation.Cancel();
                    await Assert.ThrowsAnyAsync<OperationCanceledException>(() => queued);
                }
                finally { Abort.Current = default; }
                Assert.True(host.IsReady);
                Assert.Equal("null", await host.EvalAsync("document.body.getAttribute('data-never')"));
            }
        });

        /// <summary>
        /// A first start registered `{}` as the page's selectors and pushed the real ones after the first navigation began: a page created in
        /// between kept `{}`, the logged-in check never matched, and the login window never closed (Discord's login changes no document).
        /// Pushed before init, the very first page has them.
        /// </summary>
        [Fact]
        public Task Selectors_pushed_before_init_reach_the_first_page() => Ui(async () =>
        {
            if (DiscordHost.RuntimeVersion() == null) return;
            var dir = Path.Combine(Path.GetTempPath(), "DiscordBridge.Tests", "first-page-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(dir); File.WriteAllText(Path.Combine(dir, "first.html"), "<html><body>first page</body></html>");
            var host = new DiscordHost(Path.Combine(dir, "webview2"));
            try
            {
                host.AttachOffscreen();
                var reader = new DiscordReader(host, Selectors.LoadOrDefault(Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "selectors.json")));
                await reader.SyncSelectorsAsync();                                   // as StartWebAsync does now
                await host.InitializeAsync(navigateHome: false);
                Assert.True(await host.LoadFixtureAsync(dir, "first.html"), "first page did not load");
                var marker = (await host.EvalAsync("(window.__dbS&&window.__dbS.LoginMarker)||''")).Trim('"');
                Assert.Contains("guildsnav___home", marker);
            }
            finally { host.Dispose(); }
        });

        /// <summary>Log out: Discord keeps its login in memory and can write it back to Local Storage while the page unloads; cleared while
        /// the page was still open, the next load found it again. Cookies and Local Storage are gone after `ClearSessionAsync`.</summary>
        [Fact]
        public Task Log_out_clears_storage_and_cookies_even_when_the_page_writes_back_on_unload() => Ui(async () =>
        {
            if (DiscordHost.RuntimeVersion() == null) return;
            var dir = Path.Combine(Path.GetTempPath(), "DiscordBridge.Tests", "logout-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(dir);
            File.WriteAllText(Path.Combine(dir, "app.html"), "<html><body><script>addEventListener('pagehide',()=>localStorage.setItem('token','t'));" +
                "addEventListener('beforeunload',()=>localStorage.setItem('token','t'));</script></body></html>");
            var host = new DiscordHost(Path.Combine(dir, "webview2"));
            try
            {
                host.AttachOffscreen();
                await host.InitializeAsync(navigateHome: false);
                Assert.True(await host.LoadFixtureAsync(dir, "app.html"), "page did not load");
                await host.EvalAsync("localStorage.setItem('token','t'); document.cookie='session=1; path=/; max-age=3600'; true");
                Assert.Contains("session=1", await host.EvalAsync("document.cookie"));
                await host.ClearSessionAsync("https://" + DiscordHost.FixtureHost + "/app.html");
                Assert.Equal("null", await host.EvalAsync("localStorage.getItem('token')"));
                Assert.Equal("\"\"", await host.EvalAsync("document.cookie"));
            }
            finally { host.Dispose(); }
        });
    }
}

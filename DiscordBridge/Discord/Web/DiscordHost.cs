using System;
using System.Globalization;
using System.IO;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.Wpf;
using Newtonsoft.Json;

namespace DiscordBridge
{
    /// <summary>
    /// One unmodified Discord web session in a WebView2. Never touches cookies/storage/token, never calls the API.
    /// Hidden mode = off-screen window (Visibility=Hidden would freeze Discord's lists). Input via DevTools protocol.
    /// </summary>
    public sealed partial class DiscordHost : IDisposable
    {
        public const string Home = "https://discord.com/channels/@me";

        public WebView2 View { get; private set; } = new WebView2();
        public bool IsReady { get; private set; }
        public bool IsSuspended { get; private set; }
        public string CurrentUrl { get; private set; } = "";

        public event Action<string> Log;
        public event Action<string> UrlChanged;
        /// <summary>Renderer/browser process died or became unresponsive. Call RecreateAsync() to recover.</summary>
        public event Action<string> Crashed;

        private readonly string _dataDir;
        private Window _offscreen;
        private ContentControl _lastContainer;
        private string _selectorsJson = "{}";
        private string _docCreatedScriptId;

        // No browser switches: screen share goes through Chromium's own picker, driven hidden (SharePicker). The auto-select switches tried before
        // chose without the user and needed a browser restart — a dropped call — for every change.
        public DiscordHost(string userDataFolder) { _dataDir = userDataFolder; }

        /// <summary>Top-level window the web view sits in right now (the off-screen host or the panel's window): Chromium's share picker lives under it.</summary>
        /// <summary>The WebView2 browser process (Chromium's own windows — the share picker, the "sharing your screen" bar — belong to it); 0 before init.</summary>
        public uint BrowserPid => View.Dispatcher.Invoke(() => { try { return View.CoreWebView2?.BrowserProcessId ?? 0; } catch { return 0u; } });
        /// <summary>The web view's own window (a child of whatever hosts it: the off-screen window, the dashboard, DiscordWindow).</summary>
        public IntPtr ViewHwnd => View.Dispatcher.Invoke(() => View.Handle);
        public IntPtr HostHwnd =>View.Dispatcher.Invoke(() => { var w = Window.GetWindow(View); return w == null ? IntPtr.Zero : new System.Windows.Interop.WindowInteropHelper(w).Handle; });

        /// <summary>Installed WebView2 (Edge) runtime version, or null when missing — check before InitializeAsync.</summary>
        public static string RuntimeVersion()
        {   // asked three times at startup (web session, player, GIF site): a native loader + registry probe each on the UI thread
            if (_runtime != null) return _runtime;
            try { return _runtime = CoreWebView2Environment.GetAvailableBrowserVersionString(); } catch { return null; }
        }
        private static string _runtime;

        /// <param name="navigateHome">false = stay blank (tests load fixtures instead of discord.com).</param>
        public async Task InitializeAsync(bool navigateHome = true)
        {
            if (_disposed) throw new ObjectDisposedException(nameof(DiscordHost));
            if (IsReady) return;
            Directory.CreateDirectory(_dataDir);
            if (View.Parent == null) AttachOffscreen();

            var opts = new CoreWebView2EnvironmentOptions();   // defaults: no custom UA, no flags
            var view = View;
            var env = await TaskDeadline.Within(CoreWebView2Environment.CreateAsync(null, _dataDir, opts), 30000, Abort.Current);
            if (_disposed || !ReferenceEquals(view, View)) throw new OperationCanceledException("web-session-changed");
            await TaskDeadline.Within(view.EnsureCoreWebView2Async(env), 30000, Abort.Current);
            if (_disposed || !ReferenceEquals(view, View)) throw new OperationCanceledException("web-session-changed");
            var cw = view.CoreWebView2;

            cw.Settings.AreDefaultContextMenusEnabled = false;
            cw.Settings.IsStatusBarEnabled = false;
            // Discord web notifies only with the permission granted, and asks for it only from its own banner: granted up front (a host setting, like
            // a user's Allow; no page script), its notifications arrive as NotificationReceived below
            // Microphone and Camera with it: PermissionRequested below is not raised for a state the profile already holds, so a stored Deny (a
            // prompt once answered in the web window) kept a call without a microphone for good
            foreach (var kind in new[] { CoreWebView2PermissionKind.Notifications, CoreWebView2PermissionKind.Microphone, CoreWebView2PermissionKind.Camera })
                try { await TaskDeadline.Within(cw.Profile.SetPermissionStateAsync(kind, "https://discord.com", CoreWebView2PermissionState.Allow), CallTimeoutMs, Abort.Current); } catch (Exception ex) { Log?.Invoke(kind + " permission: " + ex.Message); }
            if (_disposed || !ReferenceEquals(view, View)) throw new OperationCanceledException("web-session-changed");

            cw.PermissionRequested += (s, e) =>
            {
                switch (e.PermissionKind)
                {
                    case CoreWebView2PermissionKind.Microphone:
                    case CoreWebView2PermissionKind.Camera:
                    case CoreWebView2PermissionKind.Notifications:
                    case CoreWebView2PermissionKind.ClipboardRead:
                        e.State = CoreWebView2PermissionState.Allow; break;
                }
            };
            // Discord web's own notifications (it notifies while its page is not focused, which the off-screen page never is): handled here, so no
            // Windows toast comes from msedgewebview2; Discord's onclick (ReportClicked) opens the conversation in this session
            cw.NotificationReceived += (s, e) =>
            {
                var n = e.Notification; e.Handled = true;
                try { n.ReportShown(); } catch { }
                // a DM message (live): title = the author's display name, tag = the message id, icon = the avatar as a data: URI (no URL, no user id)
                var icon = (n.IconUri ?? "").StartsWith("http") ? n.IconUri : null;
                Log?.Invoke("notification: tag=" + n.Tag + " | icon " + (icon != null ? "url" : (n.IconUri ?? "").Split(',')[0]) + " | body " + (n.Body ?? "").Length + " chars");
                var author = ChromiumCache.UserOfAvatar(icon) ?? "";   // a server avatar's address names its user too
                NotificationHub.Shared.Raise(new DiscordNotification
                {
                    Kind = "message", Source = "web", Author = n.Title, AuthorId = author == "" ? null : author, ImageUrl = icon, Title = "", Text = n.Body,
                    MessageId = System.Text.RegularExpressions.Regex.IsMatch(n.Tag ?? "", @"^\d{17,20}$") ? n.Tag : null,
                    Click = () => View.Dispatcher.BeginInvoke(new Action(() => { try { n.ReportClicked(); } catch { } })),
                });
            };
            cw.ScreenCaptureStarting += (s, e) => { Log?.Invoke("screen capture starting (" + (e.OriginalSourceFrameInfo?.Source ?? "?") + ")"); };
            // the browser gets http(s) only: a discord:// handoff (Discord's "open in the app") would start or switch Discord Desktop mid-login
            cw.NewWindowRequested += (s, e) =>
            {
                e.Handled = true;
                if (Uri.TryCreate(e.Uri, UriKind.Absolute, out var u) && (u.Scheme == Uri.UriSchemeHttps || u.Scheme == Uri.UriSchemeHttp)) { try { System.Diagnostics.Process.Start(u.AbsoluteUri); } catch { } }
                else Log?.Invoke("new window refused: " + (u?.Scheme ?? "?") + ":");
            };
            cw.LaunchingExternalUriScheme += (s, e) => { e.Cancel = true; Log?.Invoke("external app refused: " + (Uri.TryCreate(e.Uri, UriKind.Absolute, out var u) ? u.Scheme : "?") + ":"); };
            cw.NavigationStarting += (s, e) => InvalidateReads();
            cw.SourceChanged += (s, e) => { InvalidateReads(); CurrentUrl = cw.Source; UrlChanged?.Invoke(CurrentUrl); };
            cw.NavigationCompleted += (s, e) => Log?.Invoke("navigated: " + cw.Source + (e.IsSuccess ? "" : " (failed: " + e.WebErrorStatus + ")"));
            cw.ProcessFailed += (s, e) =>
            {
                Log?.Invoke("process failed: " + e.ProcessFailedKind + " " + e.Reason);
                if (e.ProcessFailedKind == CoreWebView2ProcessFailedKind.BrowserProcessExited ||
                    e.ProcessFailedKind == CoreWebView2ProcessFailedKind.RenderProcessExited ||
                    e.ProcessFailedKind == CoreWebView2ProcessFailedKind.RenderProcessUnresponsive)
                {
                    if (!ReferenceEquals(view, View) || _disposed) return;
                    IsReady = false; InvalidateReads();
                    Crashed?.Invoke(e.ProcessFailedKind.ToString());
                }
            };

            await ApplySelectorsScriptAsync();
            cw.IsMuted = _muted;
            ApplyMemoryTarget(cw);
            IsReady = true;
            if (navigateHome) cw.Navigate(Home);
        }

        /// <summary>Tear down and rebuild the WebView after a crash. Keeps the same user-data folder (session survives).</summary>
        public async Task RecreateAsync()
        {
            if (_disposed) throw new ObjectDisposedException(nameof(DiscordHost));
            InvalidateReads();
            Log?.Invoke("recreating WebView2");
            IsReady = false; IsSuspended = false;
            try { Detach(); } catch { }
            try { View.Dispose(); } catch { }
            View = new WebView2();
            if (_lastContainer != null) AttachTo(_lastContainer); else AttachOffscreen();
            await InitializeAsync();
        }

        /// <summary>Closes the page and its browser processes (no sound, no CPU); InitializeAsync starts it again, logged in (same user-data folder).</summary>
        public void Close()
        {
            InvalidateReads();
            if (_disposed) return;
            Log?.Invoke("closing WebView2");
            IsReady = false; IsSuspended = false;
            try { Detach(); } catch { }
            try { View.Dispose(); } catch { }
            View = new WebView2();
            try { _offscreen?.Hide(); } catch { }
        }

        /// <summary>
        /// Log out: Discord's page is left first (a blank page), then the profile's whole browsing data (cookies, Local Storage, IndexedDB,
        /// cache) is cleared, then `then` loads (Discord: its login). A page that writes its in-memory login back while it unloads would
        /// otherwise put it back after the clear.
        /// </summary>
        public async Task ClearSessionAsync(string then = Home)
        {
            InvalidateReads();
            var cw = View.CoreWebView2; if (cw == null) return;
            if (!await NavigateAndWaitAsync("about:blank")) throw new InvalidOperationException("logout-navigation-failed");
            await TaskDeadline.Within(cw.Profile.ClearBrowsingDataAsync(), CallTimeoutMs, Abort.Current);
            await NavigateAndWaitAsync(then);
            Log?.Invoke("session cleared");
        }

        /// <summary>All of the page's sound: notification sounds and call audio. Kept across a recreate.</summary>
        public bool Muted
        {
            get => _muted;
            set { _muted = value; View.Dispatcher.Invoke(() => { if (View.CoreWebView2 != null && View.CoreWebView2.IsMuted != value) { View.CoreWebView2.IsMuted = value; Log?.Invoke(value ? "muted" : "unmuted"); } }); }
        }
        private bool _muted;

        /// <summary>The off-screen window's height in screen pixels (Discord Desktop's window: both render about the same rows).</summary>
        public void SetOffscreenHeight(int px)
        {
            _matchedPx = px;
            if (_offscreen == null || px < 400 || _large) return;
            _offscreen.Dispatcher.Invoke(() =>
            {
                var dip = px / System.Windows.Media.VisualTreeHelper.GetDpi(_offscreen).DpiScaleY;
                if (Math.Abs(_offscreen.Height - dip) >= 1) { _offscreen.Height = dip; Log?.Invoke($"offscreen height {px} px"); }
            });
        }
        private int _matchedPx; private bool _large, _wantLarge;
        /// <summary>Call video shown: the off-screen window takes the largest monitor's size (Discord draws the call's tiles larger: the captures get
        /// their pixels; a 1280-wide window drew 253×142 tiles); off: 1280 wide, Discord Desktop's height again.</summary>
        public void SetLarge(bool on)
        {
            _wantLarge = on;   // kept: a view shown in a window now gets it when it is parked off-screen again (AttachOffscreen)
            if (_offscreen == null || on == _large) return;
            _large = on;
            _offscreen.Dispatcher.Invoke(() =>
            {
                var s = System.Drawing.Rectangle.Empty;
                foreach (var m in LiveCapture.Monitors()) { var r = LiveCapture.MonitorRect(m); if (r.Width * r.Height > s.Width * s.Height) s = r; }
                if (s.IsEmpty) s = new System.Drawing.Rectangle(0, 0, 1920, 1080);
                var dpi = System.Windows.Media.VisualTreeHelper.GetDpi(_offscreen);
                _offscreen.Width = on ? s.Width / dpi.DpiScaleX : 1280;
                _offscreen.Height = on ? s.Height / dpi.DpiScaleY : (_matchedPx >= 400 ? _matchedPx / dpi.DpiScaleY : 800);
                Log?.Invoke($"offscreen window {(on ? "large for call video" : "back to its size")}: {_offscreen.Width:0}×{_offscreen.Height:0} dip");
            });
        }

        // ---------- selectors injected once ----------

        /// <summary>Make the selector set available to page scripts as window.__dbS (now, and after any reload).</summary>
        public async Task PushSelectorsAsync(Selectors s)
        {
            var json = JsonConvert.SerializeObject(s);
            if (_selectorsJson != json) InvalidateReads();
            _selectorsJson = json;
            if (!IsReady) return;
            await ApplySelectorsScriptAsync();
            await EvalAsync(Scripts.SetSelectors(_selectorsJson));
        }

        private async Task ApplySelectorsScriptAsync()
        {
            var cw = View.CoreWebView2; if (cw == null) return;
            if (_docCreatedScriptId != null) { try { cw.RemoveScriptToExecuteOnDocumentCreated(_docCreatedScriptId); } catch { } }
            _docCreatedScriptId = await CallAsync(core => core.AddScriptToExecuteOnDocumentCreatedAsync(Scripts.SetSelectors(_selectorsJson)), requireReady: false);
        }

        // ---------- placement ----------

        /// <summary>The window shown empty first, the view moved in by a later dispatcher operation: Playnite's input and rendering run between
        /// the two (one block of 0.7–1.2 s at Playnite's start).</summary>
        public async Task AttachOffscreenAsync()
        {
            if (_offscreen == null) { NewOffscreen(); _offscreen.Show(); await System.Windows.Threading.Dispatcher.Yield(System.Windows.Threading.DispatcherPriority.Background); }
            AttachOffscreen();
        }

        public void AttachOffscreen()
        {
            Detach();
            if (_offscreen == null) NewOffscreen();
            _offscreen.Content = View;
            if (!_offscreen.IsVisible) _offscreen.Show();
            if (_wantLarge != _large) SetLarge(_wantLarge);
        }

        /// <summary>The off-screen host window (zero before it exists). UI thread.</summary>
        internal IntPtr OffscreenHwnd => _offscreen == null ? IntPtr.Zero : new System.Windows.Interop.WindowInteropHelper(_offscreen).Handle;

        private void NewOffscreen()
        {
            _offscreen = new Window { Title = "DiscordBridge (offscreen host)", Width = 1280, Height = 800, WindowStyle = WindowStyle.None, ResizeMode = ResizeMode.NoResize, ShowInTaskbar = false, ShowActivated = false, Left = -32000, Top = -32000 };
            // ShowInTaskbar=false still lists the window in alt-tab (owner); a toolwindow is not listed and Chromium keeps rendering it.
            // Never activated (as the player's and the GIF site's windows): an invisible active window of Playnite's thread would take its activation
            _offscreen.SourceInitialized += (s, e) =>
            {
                var h = new System.Windows.Interop.WindowInteropHelper(_offscreen).Handle;
                SetWindowLong(h, -20 /*GWL_EXSTYLE*/, (GetWindowLong(h, -20) | 0x80 /*WS_EX_TOOLWINDOW*/ | 0x08000000 /*WS_EX_NOACTIVATE*/) & ~0x40000 /*WS_EX_APPWINDOW*/);
            };
        }

        [System.Runtime.InteropServices.DllImport("user32.dll")] private static extern int GetWindowLong(IntPtr h, int i);
        [System.Runtime.InteropServices.DllImport("user32.dll")] private static extern int SetWindowLong(IntPtr h, int i, int v);

        public void AttachTo(ContentControl container) { Detach(); container.Content = View; _lastContainer = container; Relayout(); }

        /// <summary>
        /// WebView2 (an HwndHost) sets the page's pixel bounds only when HwndHost sees its rectangle change. Moved into a window on a monitor with
        /// another scale (the off-screen host → DiscordWindow), the DIP rectangle stays the same and the page kept the old pixels: a quarter of the
        /// window at 2×. One real change after layout (1 px narrower, then back) makes it set the bounds at the current scale.
        /// </summary>
        public void Relayout() => View.Dispatcher.BeginInvoke(new Action(() =>
        {
            var m = View.Margin;
            View.Margin = new Thickness(m.Left, m.Top, m.Right + 1, m.Bottom); View.UpdateLayout();
            View.Margin = m; View.UpdateLayout();
        }), System.Windows.Threading.DispatcherPriority.Loaded);

        public void Detach()
        {
            var cc = View.Parent as ContentControl; if (cc != null) { cc.Content = null; return; }
            var w = View.Parent as Window; if (w != null && ReferenceEquals(w.Content, View)) { w.Content = null; return; }
            var p = View.Parent as Panel; if (p != null) p.Children.Remove(View);
        }

        /// <summary>Hidden = off-screen window (page stays live). Visible = back into the last container.</summary>
        public void SetVisible(bool visible)
        {
            if (!visible) { var cc = View.Parent as ContentControl; if (cc != null && !ReferenceEquals(cc.Parent, _offscreen)) _lastContainer = cc; AttachOffscreen(); }
            else if (_lastContainer != null) AttachTo(_lastContainer);
        }

        public bool IsParkedOffscreen => _offscreen != null && ReferenceEquals(View.Parent, _offscreen);

        // ---------- suspend (e.g. while a game runs) ----------

        /// <summary>Opt-in only: freezes the page (voice stops). Not used by the plugin.</summary>
        public async Task<bool> SuspendAsync()
        {
            if (!IsReady || IsSuspended) return false;
            View.Visibility = Visibility.Hidden;              // TrySuspend requires a hidden view: once the page reports itself hidden
            await Wait.UntilAsync(async () => await EvalAsync("document.visibilityState") == "\"hidden\"", 1000, 25);
            try { IsSuspended = await View.CoreWebView2.TrySuspendAsync(); } catch (Exception ex) { Log?.Invoke("suspend failed: " + ex.Message); IsSuspended = false; }
            if (!IsSuspended) View.Visibility = Visibility.Visible;
            Log?.Invoke("suspended=" + IsSuspended);
            return IsSuspended;
        }

        public void Resume()
        {
            if (!IsSuspended) return;
            try { View.CoreWebView2.Resume(); } catch { }
            View.Visibility = Visibility.Visible;
            IsSuspended = false;
            Log?.Invoke("resumed");
        }

        // ---------- navigation / scripting ----------

        public void Navigate(string url) => View.Dispatcher.Invoke(() => View.CoreWebView2.Navigate(url));

        /// <summary>Navigate and wait for NavigationCompleted (fixtures, tests).</summary>
        public async Task<bool> NavigateAndWaitAsync(string url, int timeoutMs = 15000)
        {
            var target = new Uri(url, UriKind.Absolute);
            var tcs = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            var dispatcher = View.Dispatcher;
            CoreWebView2 cw = null; ulong? navigation = null;
            EventHandler<CoreWebView2NavigationStartingEventArgs> starting = (s, e) =>
            {
                if (!navigation.HasValue && Uri.TryCreate(e.Uri, UriKind.Absolute, out var uri) && uri.Equals(target)) navigation = e.NavigationId;
            };
            EventHandler<CoreWebView2NavigationCompletedEventArgs> completed = (s, e) =>
            {
                if (navigation == e.NavigationId) tcs.TrySetResult(e.IsSuccess);
            };
            using (var timeout = new System.Threading.CancellationTokenSource())
            {
                try
                {
                    await dispatcher.InvokeAsync(() =>
                    {
                        cw = View.CoreWebView2;
                        cw.NavigationStarting += starting; cw.NavigationCompleted += completed;
                        cw.Navigate(url);
                    });
                    var done = await Task.WhenAny(tcs.Task, Task.Delay(timeoutMs, timeout.Token));
                    return done == tcs.Task && await tcs.Task;
                }
                finally
                {
                    timeout.Cancel();
                    await dispatcher.InvokeAsync(() =>
                    {
                        if (cw != null) { cw.NavigationStarting -= starting; cw.NavigationCompleted -= completed; }
                    });
                }
            }
        }

        public const string FixtureHost = "fixtures.discordbridge.local";
        /// <summary>Serve a folder of captured pages at https://fixtures.discordbridge.local/ and open one. Selectors are injected as usual.</summary>
        public Task<bool> LoadFixtureAsync(string folder, string fileName)
        {
            View.Dispatcher.Invoke(() => View.CoreWebView2.SetVirtualHostNameToFolderMapping(FixtureHost, folder, CoreWebView2HostResourceAccessKind.Allow));
            return NavigateAndWaitAsync("https://" + FixtureHost + "/" + fileName);
        }
        public void Reload() => View.Dispatcher.Invoke(() => View.CoreWebView2.Reload());
        public void OpenDevTools() => View.Dispatcher.Invoke(() => View.CoreWebView2.OpenDevToolsWindow());

        public Task<string> EvalAsync(string js) => CallAsync(core => core.ExecuteScriptAsync(js));
        /// <summary>The page done rendering a new view: its element count unchanged for `quietMs` (read continuously, capped). For dev tools that
        /// capture or dump whatever a navigation shows; product code waits for its own target.</summary>
        public Task<bool> RenderedAsync(int capMs = 4000, int quietMs = 250) =>
            Wait.SteadyAsync(() => EvalAsync("document.getElementsByTagName('*').length"), capMs, quietMs);

        public void FocusPage() => View.Dispatcher.Invoke(() => { View.Focus(); System.Windows.Input.Keyboard.Focus(View); });

        public Task<string> CdpAsync(string method, string paramsJson) => CallAsync(core => core.CallDevToolsProtocolMethodAsync(method, paramsJson));

        private static string N(double v) => v.ToString(CultureInfo.InvariantCulture);

        /// <summary>Trusted left click (move/press/release). modifiers: 1=Alt 2=Ctrl 4=Meta 8=Shift (Shift+click on Delete skips Discord's confirm).</summary>
        public async Task ClickAtAsync(double x, double y, int modifiers = 0)
        {
            var m = ",\"modifiers\":" + modifiers;
            await CdpAsync("Input.dispatchMouseEvent", "{\"type\":\"mouseMoved\",\"x\":" + N(x) + ",\"y\":" + N(y) + m + "}");
            await CdpAsync("Input.dispatchMouseEvent", "{\"type\":\"mousePressed\",\"x\":" + N(x) + ",\"y\":" + N(y) + ",\"button\":\"left\",\"buttons\":1,\"clickCount\":1" + m + "}");
            await CdpAsync("Input.dispatchMouseEvent", "{\"type\":\"mouseReleased\",\"x\":" + N(x) + ",\"y\":" + N(y) + ",\"button\":\"left\",\"buttons\":0,\"clickCount\":1" + m + "}");
        }

        /// <summary>Trusted right click: opens Discord's context menus (device pickers and volume sliders live on the mic/headphone buttons).</summary>
        public async Task RightClickAtAsync(double x, double y)
        {
            await CdpAsync("Input.dispatchMouseEvent", "{\"type\":\"mouseMoved\",\"x\":" + N(x) + ",\"y\":" + N(y) + "}");
            await CdpAsync("Input.dispatchMouseEvent", "{\"type\":\"mousePressed\",\"x\":" + N(x) + ",\"y\":" + N(y) + ",\"button\":\"right\",\"buttons\":2,\"clickCount\":1}");
            await CdpAsync("Input.dispatchMouseEvent", "{\"type\":\"mouseReleased\",\"x\":" + N(x) + ",\"y\":" + N(y) + ",\"button\":\"right\",\"buttons\":0,\"clickCount\":1}");
        }

        /// <summary>Evaluate an expression that returns a Promise and wait for it (ExecuteScriptAsync would return {} for a promise).</summary>
        public async Task<string> EvalAwaitAsync(string js)
        {
            var r = await CdpAsync("Runtime.evaluate", "{\"expression\":" + JsonConvert.SerializeObject(js) + ",\"awaitPromise\":true,\"returnByValue\":true}");
            var o = Newtonsoft.Json.Linq.JObject.Parse(r);
            var v = o["result"]?["value"];
            return v == null ? "null" : v.ToString(Formatting.None);
        }

        /// <summary>Trusted hover. With modifiers=8 (Shift) Discord shows the Delete button in the message toolbar.</summary>
        public Task HoverAtAsync(double x, double y, int modifiers = 0) =>
            CdpAsync("Input.dispatchMouseEvent", "{\"type\":\"mouseMoved\",\"x\":" + N(x) + ",\"y\":" + N(y) + ",\"modifiers\":" + modifiers + "}");

        public Task InsertTextAsync(string text) => CdpAsync("Input.insertText", "{\"text\":" + JsonConvert.SerializeObject(text) + "}");

        public async Task PressKeyAsync(string key, string code, int vk, int modifiers = 0, string text = null)
        {
            var t = text == null ? "" : ",\"text\":" + JsonConvert.SerializeObject(text) + ",\"unmodifiedText\":" + JsonConvert.SerializeObject(text);
            var common = "\"key\":" + JsonConvert.SerializeObject(key) + ",\"code\":" + JsonConvert.SerializeObject(code) + ",\"windowsVirtualKeyCode\":" + vk + ",\"nativeVirtualKeyCode\":" + vk + ",\"modifiers\":" + modifiers;
            await CdpAsync("Input.dispatchKeyEvent", "{\"type\":\"keyDown\"," + common + t + "}");
            await CdpAsync("Input.dispatchKeyEvent", "{\"type\":\"keyUp\"," + common + "}");
        }

        public Task PressEnterAsync() => PressKeyAsync("Enter", "Enter", 13, 0, "\r");
        public Task PressShiftEnterAsync() => PressKeyAsync("Enter", "Enter", 13, 8, "\r");
        public Task PressEscapeAsync() => PressKeyAsync("Escape", "Escape", 27);
        public Task PressShiftEscapeAsync() => PressKeyAsync("Escape", "Escape", 27, 8);
        public Task PressCtrlKAsync() => PressKeyAsync("k", "KeyK", 75, 2);
        public Task PressCtrlAAsync() => PressKeyAsync("a", "KeyA", 65, 2);
        public Task PressArrowUpAsync() => PressKeyAsync("ArrowUp", "ArrowUp", 38);

        internal void Note(string s) => Log?.Invoke(s);

        public void Dispose()
        {
            _disposed = true; InvalidateReads();
            IsReady = false; IsSuspended = false;
            try { Detach(); } catch { }
            try { _offscreen?.Close(); } catch { }
            try { View.Dispose(); } catch { }
        }
    }
}

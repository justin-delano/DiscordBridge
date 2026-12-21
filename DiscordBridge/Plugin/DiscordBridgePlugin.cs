using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using Playnite.SDK;
using Playnite.SDK.Events;
using Playnite.SDK.Plugins;

namespace DiscordBridge
{
    /// <summary>
    /// Theme-agnostic Playnite plugin.
    ///   Themes:   <ContentControl x:Name="DiscordBridge_Panel"/> + {PluginSettings Plugin=DiscordBridge, Path=…} (BridgeViewModel DSL)
    ///   Sidebar:  "Discord" view (Desktop mode) with every list/button — the built-in way to use and test the hybrid without a theme
    ///   Settings: login / Discord settings / desktop control; polling and limits are hardcoded (Consts).
    /// Tier 0 = Discord Desktop via UIA (no login). Tier 1 = hidden web session (login) adds sending, images, reactions.
    /// The page stays fully live while games run (voice); only the poll slows down.
    /// </summary>
    public class DiscordBridgePlugin : GenericPlugin
    {
        private static readonly BridgeLog Logger = BridgeLog.Instance;        // discordbridge.log in the data folder; nothing goes to Playnite's log
        public override Guid Id { get; } = Guid.Parse("7f3c2a1e-5b7d-4c0e-9a2f-1d2e3f4a5b6c");

        public static class Consts
        {
            public const int PollMs = 1000, PollWhileGamingMs = 5000, HealthMinutes = 10, MaxMessagesKept = 600, BootMaxMs = 8000;
            public const int WebCallMaxMs = 10000, ShutdownMaxMs = 5000;
            /// <summary>An empty server list while the poll sees servers re-runs `refresh` at most this often.</summary>
            public const int EmptyServersRetryMs = 10000;
            /// <summary>The emoji browser re-reads server emojis from Discord's picker when shown at most this often (stored ones show at once).</summary>
            public const int ServerEmojisMinutes = 60;
            /// <summary>The sticker list re-reads Discord's sticker picker (web) or the HTTP caches (desktop) when shown at most this often (stored ones show at once).</summary>
            public const int StickersMinutes = 60;
            /// <summary>The soundboard picker read at most this often (a server's new sound shows after it; the read opens Discord's picker).</summary>
            public const int SoundsMinutes = 30;
            /// <summary>People Discord's New Message dialog takes at once (a group DM holds ten, you included: **spike**, the dialog's own limit untested).</summary>
            public const int GroupDmMax = 9;
            /// <summary>Discord Desktop: IA2 time per read for message images not read yet (the rest follow on the next poll; ~25 ms per row, newest first).</summary>
            public const int MediaBudgetMs = 200;
            /// <summary>Discord Desktop: rendered rows IA2 did not find (search/pins panels, a call view over the rows) are searched for again after this.</summary>
            public const int MediaRetrySeconds = 30;
            /// <summary>Rows without an author or image rescan Discord's HTTP cache after this, not its 30 s (`ChromiumCache.RefreshSoon`).</summary>
            public const int CacheRescanSoonMs = 1500;
            /// <summary>Work a typed value starts (the emoji search's filter) waits until typing paused this long (`BridgeViewModel.AfterTyping`).</summary>
            public const int TypingSettleMs = 50;   // 120 felt slow (owner) once a narrowed search kept its cells
            /// <summary>The GIF search asks Tenor once typing paused this long (a fetch per pause, not per key); Enter asks at once.</summary>
            public const int GifTypingSettleMs = 350;
            /// <summary>Suggestions a search box shows at most (`BridgeViewModel.Search.cs`).</summary>
            public const int SuggestionsMax = 50;
            /// <summary>Older pages (~50 messages each, Discord's own paging) one msgs.jump may ask for before giving up.</summary>
            public const int JumpPagesMax = 5;
            /// <summary>Discord Desktop: sidebar scroll steps (each way) tried for a row that is not rendered before the quick switcher (`DesktopDiscord.Switch`).</summary>
            public const int RevealStepsBeforeSwitcher = 1;   // ~0.3 s a step; the switcher ~1.1 s
            /// <summary>Discord Desktop: text longer than this (or with newlines) is pasted through the editor's menu rather than posted one character at a time
            /// (`DesktopDiscord.TypeText`): a 299-character paste took 1.0 s on the ghost against 1.6 s typed; a burst of thousands of keys is dropped whole.</summary>
            public const int PasteOverChars = 300;
            /// <summary>Discord's message limit in characters as the plugin knows it (Nitro's 4,000 is not read), and how close to it Discord shows its counter (`ComposeCount`).</summary>
            public const int MessageLimit = 2000, CountShowWithin = 200;
            /// <summary>Discord Desktop: the poll re-reads an open member panel at most this often while the conversation stays (~200 ms a read in a big server).</summary>
            public const int MembersPollMs = 5000, MembersAbsentPollMs = 30000;
            /// <summary>Discord Desktop with Playnite in front and no call: a change Discord pushed is read this soon after the last poll ended (a call's
            /// speaking ring changes all the time: then 2 s; in a game or the background `PollWhileGamingMs`).</summary>
            public const int ChangeFloorMs = 500, ChangeFloorInCallMs = 2000;
            public const int MirrorAfterFrontMs = 2000;   // Playnite in front this long before the web session catches up
            /// <summary>The web session's memory: logged this often (and `WebMemorySettleMs` after its target changed); the low target once Playnite
            /// has not been in front this long (`BridgeViewModel.WebUnseen`).</summary>
            public const int WebMemoryLogMs = 600000, WebMemorySettleMs = 30000, WebLowMemoryAfterMs = 30000;
            /// <summary>The web page is checked this often for a dialog of Discord's over it; there on two checks in a row = blocked (`BridgeViewModel.WebCoverAsync`).</summary>
            public const int WebCoverCheckMs = 10000;
            /// <summary>Discord Desktop in a server room: the joined room's row re-read this often for who speaks (`DesktopBackend.FollowRoom`, ~5 ms a read; live lag
            /// behind the speaker's own view 187 ms median incl. Discord's relay; a DM call's rings run at 10/s).</summary>
            public const int RoomSpeakingMs = 100;
        }

        private readonly DiscordHost _host;
        private readonly DiscordReader _reader;
        private readonly DiscordActions _actions;
        private readonly DesktopDiscord _desktop;
        private readonly DesktopBackend _desktopBackend;
        private readonly CacheStore _cache;
        private readonly DispatcherTimer _health = new DispatcherTimer();
        private readonly DiscordBridgeSettingsViewModel _settingsVm;
        private bool _gaming, _webStarted, _stopping;
        private readonly System.Diagnostics.Stopwatch _built = new System.Diagnostics.Stopwatch();   // since the constructor's end
        private Task _webStart = Task.CompletedTask, _recovery = Task.CompletedTask, _desktopStart = Task.CompletedTask, _shutdown;

        public BridgeViewModel Bridge { get; }
        public DiscordBridgeSettings Settings => _settingsVm.Settings;
        public DesktopDiscord Desktop => _desktop;


        public DiscordBridgePlugin(IPlayniteAPI api) : base(api)
        {
            var steps = new BridgeLog.Steps();   // all of it on Playnite's UI thread
            System.Threading.Tasks.Task.Run(() => DesktopDiscord.IsRunning);   // its first ask enumerates processes (150–220 ms): off this thread, done before the first poll asks
            _settingsVm = new DiscordBridgeSettingsViewModel(this);
            Properties = new GenericPluginProperties { HasSettings = true };

            var dir = GetPluginUserDataPath();
            Logger.Open(Path.Combine(dir, "discordbridge.log"));
            UiStalls.Stage = "Playnite's start (ours: [perf] start)"; UiStalls.Start(Application.Current?.Dispatcher);
            // beside this thread's own work (measured here: the store's open ~190 ms, the catalog ~85 ms, the runtime probe): waited for only where needed
            ChromiumCache.Shared.AddDir(ChromiumCache.WebViewDir(Path.Combine(dir, "webview2")));   // merged with Discord Desktop's: images for both tiers
            ChromiumCache.Shared.Log = s => Logger.Debug("[cache] " + s);
            var cache = System.Threading.Tasks.Task.Run(() => OpenCache(Path.Combine(dir, "discord_cache.db")));
            System.Threading.Tasks.Task.Run(() => { var n = ElementCatalog.All.Length; DiscordHost.RuntimeVersion(); });
            steps.Mark("settings");
            var pluginDir = Path.GetDirectoryName(typeof(DiscordBridgePlugin).Assembly.Location) ?? "";
            var userFile = Path.Combine(dir, "selectors.json");
            var selectors = Selectors.LoadOrDefault(File.Exists(userFile) ? userFile : Path.Combine(pluginDir, "selectors.json"));

            _host = new DiscordHost(Path.Combine(dir, "webview2"));
            VoiceStore.Shared.Desktop = VoiceStore.DesktopDir; VoiceStore.Shared.Web = VoiceStore.WebViewDir(Path.Combine(dir, "webview2"));
            VoiceStore.Shared.Log = s => Logger.Info("[voice] " + s);
            PresenceStore.Shared.Desktop = VoiceStore.DesktopDir; PresenceStore.Shared.Web = VoiceStore.Shared.Web; PresenceStore.Shared.Log = s => Logger.Info("[presence] " + s);
            _host.Log += s => Logger.Debug("[discord] " + s);
            _host.Crashed += kind => Application.Current.Dispatcher.InvokeAsync(() => { if (!_stopping && _recovery.IsCompleted) _recovery = RecoverAsync(kind); });
            _reader = new DiscordReader(_host, selectors); _reader.Log += s => Logger.Debug("[discord] " + s);
            _reader.MaxMessagesKept = Consts.MaxMessagesKept;
            _actions = new DiscordActions(_host, selectors); _actions.Log += s => Logger.Debug("[discord] " + s);
            steps.Mark("selectors");
            BridgeElements.RegisterResources();                                                                                                         // DiscordBridge_DefaultTemplate_* / ImageConverter / StatusBrush_* for themes; before the store is waited for
            steps.Mark("resources");

            _desktop = new DesktopDiscord { LaunchRecordPath = Path.Combine(dir, "discord_launch.json") };
            _desktop.Log += s => Logger.Debug("[desktop] " + s);
            if (Application.Current != null)
            {
                Application.Current.Activated += AppActivated;
                Application.Current.Deactivated += AppDeactivated;
                FocusLog.Start(_desktop.FocusState, () => _host.OffscreenHwnd);
            }

            try { _cache = cache.GetAwaiter().GetResult(); } catch (Exception ex) { Logger.Error(ex, "DiscordBridge: cache disabled"); }
            steps.Mark("cache");
            _desktopBackend = new DesktopBackend(_desktop);
            _desktopBackend.LoadWordsAsync(Path.Combine(pluginDir, "lang"), selectors);
            Bridge = new BridgeViewModel(new WebBackend(_host, _reader, _actions), _desktopBackend, _cache, api, Consts.MaxMessagesKept);
            Bridge.ShowView = ShowSidebarView;
            if (MediaPlayer.Available) Bridge.Player = _player = new MediaPlayer(Path.Combine(dir, "player"), s => Logger.Info("[media] " + s));
            if (GifSite.Available) Bridge.GifSite = _gifs = new GifSite(Path.Combine(dir, "gifs"), s => Logger.Info("[gifs] " + s));
            Bridge.MediaFullscreenChanged += on => MediaWindow.Set(Bridge, on);
            Bridge.PropertyChanged += (s, e) => { if (e.PropertyName == nameof(BridgeViewModel.LoggedIn) && Bridge.LoggedIn && !Settings.WebSignedIn) { Settings.WebSignedIn = true; SavePluginSettings(Settings); } };
            Bridge.OpenDiscordRequested += show => { if (show) OpenDiscordWindow(); else DiscordWindow.CloseIfOpen(); };
            DiscordWindow.OpenChanged += WebWindowChanged;
            Bridge.OpenSettingsRequested += OpenDiscordSettings;
            Bridge.OpenPluginSettingsRequested += () => OpenSettingsView();
            Bridge.InitShareAudio(Settings.ShareSystemAudio);
            Bridge.ShareAudioChanged += on => { Settings.ShareSystemAudio = on; SavePluginSettings(Settings); };
            steps.Mark("view model");

            BridgeElements.Host = Bridge;                                                                                                               // pieces in a theme's own ItemsControl run through it
            AddCustomElementSupport(new AddCustomElementSupportArgs { SourceName = "DiscordBridge", ElementList = ElementCatalog.Names.Concat(ElementCatalog.FaceNames).ToList() });   // every button/list/text from the catalog, + <Name>Icon / <Name>Row faces
            AddSettingsSupport(new AddSettingsSupportArgs { SourceName = "DiscordBridge", SettingsRoot = "Bridge" });

            _health.Interval = TimeSpan.FromMinutes(Consts.HealthMinutes);
            _health.Tick += async (s, e) => await Bridge.HealthCheckAsync();
            steps.At("total"); Logger.Info("[perf] start constructor: " + steps.Line);
            _built.Start();
        }

        // ---------- lifecycle ----------
        public override void OnApplicationStarted(OnApplicationStartedEventArgs args)
        {
            var between = _built.ElapsedMilliseconds;   // Playnite and the extensions between: none of it ours
            ApplySettings();
            if (Settings.Mode != BridgeViewModel.BackendMode.Web && DesktopDiscord.IsInstalledOrRunning)
            {   // tray attach; started minimized if closed, restarted once for the occlusion switch; never steals focus. Lists without waiting for the web session
                var span = Logger.Span("desktop attach");
                _desktopStart = _desktopBackend.AttachAtStartAsync()
                    .ContinueWith(t => { span.Dispose(); if (t.IsFaulted) Logger.Error(t.Exception, "DiscordBridge desktop attach"); if (!_stopping && t.Status == TaskStatus.RanToCompletion && t.Result) Application.Current.Dispatcher.InvokeAsync(async () => await Bridge.RunAsync("refresh")); });
            }
            Bridge.PollingEnabled = true;                                        // desktop tier polls right away
            if (WebWanted) Application.Current.Dispatcher.InvokeAsync(async () => await StartWebAsync());
            else Logger.Info("DiscordBridge: web session off (" + (Settings.Mode == BridgeViewModel.BackendMode.Desktop ? "Desktop mode" : "not logged in yet") + ")");
            Logger.Info("[perf] start: " + between + " ms from the constructor to OnApplicationStarted (Playnite, other extensions), OnApplicationStarted " + (_built.ElapsedMilliseconds - between) + " ms");
            UiStalls.Stage = null;   // later extensions' OnApplicationStarted still run before the dispatcher does: that ping is already posted
        }

        private Task StartWebAsync()
        {
            if (_stopping) return Task.CompletedTask;
            if (!_webStart.IsCompleted) return _webStart;
            return _webStart = StartWebCoreAsync();
        }

        private async Task StartWebCoreAsync()
        {
            if (_webStarted) return;
            var rt = DiscordHost.RuntimeVersion();
            if (rt == null) { PlayniteApi.Notifications.Add(new NotificationMessage("discordbridge-runtime", L("LOCDiscordBridge_Notify_NoRuntime"), NotificationType.Error)); return; }
            try
            {
                _webStarted = true;
                using (Logger.Span("web start"))
                {
                    await System.Windows.Threading.Dispatcher.Yield(System.Windows.Threading.DispatcherPriority.ApplicationIdle);   // after Playnite's own start work
                    using (Logger.Span("web attach")) await _host.AttachOffscreenAsync();
                    // before the first navigation: the page script registered at init carries the selectors (it carried `{}`, and a first page
                    // created before the later push kept it — Discord's login changes no document, so the login was never seen)
                    await _reader.SyncSelectorsAsync();
                    using (Logger.Span("web init")) await _host.InitializeAsync();
                    if (_stopping) return;
                    using (Logger.Span("web selectors")) await _reader.SyncSelectorsAsync();
                    using (Logger.Span("web boot")) await BootedAsync();
                    using (Logger.Span("web lists")) await Bridge.RunAsync("refresh");   // queued: the desktop startup refresh may be running
                    using (Logger.Span("web health")) await Bridge.HealthCheckAsync();
                }
                if (!_stopping) _health.Start();
                Logger.Info("DiscordBridge: web session started (WebView2 " + rt + ")");
            }
            catch (Exception ex)
            {
                _webStarted = false;
                if (_stopping) return;
                Logger.Error(ex, "DiscordBridge web session failed");
                PlayniteApi.Notifications.Add(new NotificationMessage("discordbridge-init", string.Format(L("LOCDiscordBridge_Notify_WebFailed"), ex.Message), NotificationType.Error));
            }
        }

        /// <summary>Discord's page is up: logged-in markers present, or the login page.</summary>
        private Task BootedAsync() => Wait.UntilAsync(async () => (_host.CurrentUrl ?? "").Contains("/login") || await _reader.IsLoggedInAsync(true), Consts.BootMaxMs, 250);

        private int _recoveries;
        private async Task RecoverAsync(string kind)
        {
            if (_stopping) return;
            if (++_recoveries > 3) { PlayniteApi.Notifications.Add(new NotificationMessage("discordbridge-crash", L("LOCDiscordBridge_Notify_Crashing"), NotificationType.Error)); return; }
            Logger.Warn("DiscordBridge: recovering from " + kind);
            try { await _reader.SyncSelectorsAsync(); await _host.RecreateAsync(); await _reader.SyncSelectorsAsync(); await BootedAsync(); await Bridge.RefreshListsAsync(); }
            catch (Exception ex) { Logger.Error(ex, "DiscordBridge recovery failed"); }
        }

        /// <summary>Desktop mode never uses the web session, Auto only once it was logged in: otherwise it does not run (no second set of Discord's sounds,
        /// no CPU); Open Discord / Log in still starts it.</summary>
        private bool WebWanted => Settings.Mode == BridgeViewModel.BackendMode.Web || Settings.Mode == BridgeViewModel.BackendMode.Auto && Settings.WebSignedIn;

        public void ApplySettings()
        {
            if (_stopping) return;
            if (Settings.Mode == BridgeViewModel.BackendMode.Desktop && Bridge.Mode != BridgeViewModel.BackendMode.Desktop && _webStarted)
            {   // switched to Desktop: closed (a game start re-applies settings too: only the switch closes it, never a window the user opened)
                _health.Stop(); _host.Close(); _webStarted = false; Logger.Info("DiscordBridge: web session closed (Desktop mode)");
            }
            Bridge.Mode = Settings.Mode;
            ApplyPollInterval();
            Bridge.NotifyOnUnread = Settings.NotifyOnUnread;
            Bridge.NotifyOnProblems = Settings.NotifyOnProblems;
            if (WebWanted && !_webStarted) Application.Current.Dispatcher.InvokeAsync(async () => await StartWebAsync());
        }

        /// <summary>1 s while Playnite is the active app; 5 s in a game or with Playnite in the background (nobody looks at the lists then; rings and
        /// unread notifications arrive ≤ 5 s late). Desktop: the cap after a change; the floor between change-driven polls is `ChangeFloor`.</summary>
        private void ApplyPollInterval()
        {
            Bridge.PollInterval = TimeSpan.FromMilliseconds(_gaming || _background ? Consts.PollWhileGamingMs : Consts.PollMs);
            Bridge.PlayniteInFront = !_gaming && !_background;
            BridgeElements.AnimationsPaused = _gaming || Application.Current?.MainWindow?.WindowState == WindowState.Minimized;   // GIFs stand still: nobody looks
            if (BridgeElements.AnimationsPaused) Bridge.PauseMediaUnseen();
        }
        private bool _background, _windowHooked;
        private DiscordSidebarView _sidebarView;
        private Window _hookedWindow;
        private MediaPlayer _player;
        private GifSite _gifs;
        private void AppActivated(object sender, EventArgs e) { _background = false; HookMainWindow(); ApplyPollInterval(); FocusLog.Gained(); }
        private void AppDeactivated(object sender, EventArgs e) { _background = true; ApplyPollInterval(); FocusLog.Lost(); }
        private void MainWindowStateChanged(object sender, EventArgs e) => ApplyPollInterval();
        private void WebWindowChanged(bool open) => Bridge.WebWindowShown = open;
        private void HookMainWindow()
        {
            var w = Application.Current?.MainWindow; if (_windowHooked || w == null) return;
            _windowHooked = true; _hookedWindow = w; w.StateChanged += MainWindowStateChanged;
        }

        public override void OnGameStarted(OnGameStartedEventArgs args) { _gaming = true; ApplySettings(); }   // page stays live (voice); poll slows
        public override void OnGameStopped(OnGameStoppedEventArgs args) { _gaming = false; ApplySettings(); }
        public override void OnApplicationStopped(OnApplicationStoppedEventArgs args) => BeginShutdown();

        private void BeginShutdown() { if (_shutdown == null) _shutdown = ShutdownAsync(); }

        public override void Dispose()
        {
            var ui = Application.Current?.Dispatcher;
            if (_shutdown == null && ui != null && !ui.HasShutdownStarted) ui.Invoke(BeginShutdown);
            // Playnite's ReleaseResources disposes extensions on its progress worker while the dispatcher keeps running.
            if (ui?.CheckAccess() != true) _shutdown?.GetAwaiter().GetResult();
        }

        private async Task ShutdownAsync()
        {
            _stopping = true; _health.Stop(); DiscordWindow.CloseIfOpen();
            if (Application.Current != null) { Application.Current.Activated -= AppActivated; Application.Current.Deactivated -= AppDeactivated; }
            if (_hookedWindow != null) _hookedWindow.StateChanged -= MainWindowStateChanged;
            DiscordWindow.OpenChanged -= WebWindowChanged;
            var sw = System.Diagnostics.Stopwatch.StartNew();
            // The web start, a recovery and the desktop attach are not waited for: they stop at their next step (`_stopping`), and an exit during
            // Playnite's start waited the whole grace for them (a restart or a mode switch starts the next Playnite only after this returns).
            var drain = Task.WhenAll(Bridge.StopAsync(), Task.Run(() => ChromiumCache.Shared.DetachAsync(_cache)));
            // Discord's window back at once when no window work runs: the release below queues behind a read still running on the worker,
            // and one that outlasts the grace left Discord parked (off-screen, invisible). Done again there; nothing to do then.
            TaskDeadline.Observe(Task.Run(() => _desktopBackend.Desktop.TryReleasePark()));
            await Shutdown.RunAsync(drain, () => { try { _player?.Dispose(); _gifs?.Dispose(); } finally { _host.Dispose(); } }, async () =>
            {
                try { await _desktopBackend.DisposeAsync().ConfigureAwait(false); }
                finally { _cache?.Dispose(); }
            }, ex => Logger.Error(ex, "DiscordBridge shutdown"), () => _desktopBackend.Desktop.TryReleasePark());
            Logger.Info("[perf] stop: " + sw.ElapsedMilliseconds + " ms");
        }

        // ---------- actions used by settings / menu ----------
        /// <summary>The web session's window. Opened logged out it is the login: it closes by itself once Discord shows the logged-in page.</summary>
        public void OpenDiscordWindow() => Application.Current.Dispatcher.InvokeAsync(async () =>
        {
            if (_stopping) return;
            await StartWebAsync();
            // a session still starting (Web mode starts it with Playnite) returned at once: the watch waited for nothing and never ran
            if (!_host.IsReady) await Wait.UntilAsync(() => Task.FromResult(_host.IsReady), Consts.BootMaxMs + 15000, 250);
            if (_stopping) return;
            var w = DiscordWindow.Show(_host, IsFullscreen);
            if (!_host.IsReady) { Logger.Warn("DiscordBridge: Discord window: web session not ready, no login watch"); return; }
            await BootedAsync();
            if (await LoggedInAsync()) { Logger.Info("DiscordBridge: Discord window opened, logged in"); return; }
            Logger.Info("DiscordBridge: Discord window opened logged out: watching for the login");
            try { await _reader.SyncSelectorsAsync(); } catch (Exception ex) { Logger.Warn("login watch: selectors: " + ex.Message); }   // the page shown now has them, whatever loaded it
            while (!_stopping && DiscordWindow.Current == w)   // closing the window ends the watch
            {
                await Task.Delay(500);
                if (DiscordWindow.Current != w || !await LoggedInAsync()) continue;
                Logger.Info("DiscordBridge: web login done, window closed");
                DiscordWindow.CloseIfOpen();
                await Bridge.RunAsync("refresh");
                return;
            }
        });
        private async Task<bool> LoggedInAsync() { try { return _host.IsReady && await _reader.IsLoggedInAsync(true); } catch { return false; } }

        public void OpenDiscordSettings()
        {
            OpenDiscordWindow();
            // once the page is up, the gear (Ctrl+, through DevTools never reached Discord's shortcut handler: SettingsNav)
            Application.Current.Dispatcher.InvokeAsync(async () => { await StartWebAsync(); await BootedAsync(); if (_host.IsReady) await SettingsNav.OpenAsync(_host, m => Logger.Info(m)); });
        }
        /// <summary>
        /// Log out. A running session clears its own profile (cookies, storage) and goes back to the login page; the host was disposed here
        /// before, kept `IsReady` and its dead view, so the next Log in never started and its window never closed. A stopped one: the folder goes.
        /// </summary>
        public async void ClearWebSession()
        {
            if (MessageBox.Show(L("LOCDiscordBridge_Dialog_ClearSession"), L("LOCDiscordBridge_Dialog_Title"), MessageBoxButton.YesNo) != MessageBoxResult.Yes) return;
            _health.Stop();
            if (_host.IsReady) { try { await _host.ClearSessionAsync(); } catch (Exception ex) { Logger.Warn("clear session: " + ex.Message); } }
            else try { Directory.Delete(Path.Combine(GetPluginUserDataPath(), "webview2"), true); } catch (Exception ex) { Logger.Warn("clear session: " + ex.Message); }
            Settings.WebSignedIn = false; SavePluginSettings(Settings);
            if (!WebWanted && _webStarted) { _host.Close(); _webStarted = false; }   // Auto without a login runs no web session
            else if (_webStarted) _health.Start();
            PlayniteApi.Notifications.Add(new NotificationMessage("discordbridge-logout", L("LOCDiscordBridge_Notify_SessionCleared"), NotificationType.Info));
        }
        public string HistoryPath => _cache?.Path;
        internal static string L(string key) => ResourceProvider.GetString(key);

        /// <summary>SQLite via Playnite's own SQLNado + sqlite3; if that pairing ever fails to load, the bridge runs without a cache.</summary>
        [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.NoInlining)]
        private static CacheStore OpenCache(string path)
        {
            CacheStore.Log = m => Logger.Info(m);
            var c = new CacheStore(path); if (c.Note != null) Logger.Info("[cache] " + c.Note);
            ChromiumCache.Shared.AttachInBackground(c);   // the store set before the desktop backend (it seeds server ids from it); the rules' maps fill off this thread
            return c;
        }
        private bool IsFullscreen => PlayniteApi.ApplicationInfo.Mode == ApplicationMode.Fullscreen;

        // ---------- Playnite integration points ----------
        public override Control GetGameViewControl(GetGameViewControlArgs args)
        {
            var e = ElementCatalog.Resolve(args.Name, out var face);
            return e == null ? null : BridgeElements.Create(e, Bridge, _host, face);
        }
        public override ISettings GetSettings(bool firstRunSettings) => _settingsVm;
        public override UserControl GetSettingsView(bool firstRunSettings) => new DiscordBridgeSettingsView(this);

        /// <summary>Desktop-mode sidebar entry "Discord" opening the full test/usage view.</summary>
        public override IEnumerable<SidebarItem> GetSidebarItems()
        {
            yield return _sidebar = new SidebarItem
            {
                Title = "Discord",
                Type = SiderbarItemType.View,
                Icon = Brand.SidebarIcon(20),
                Opened = () => _sidebarView ?? (_sidebarView = new DiscordSidebarView(Bridge, _host))   // Playnite asks on every selection and keeps none: one view, its state kept
            };
        }
        private SidebarItem _sidebar; private bool _sidebarMissed;
        /// <summary>
        /// Desktop mode: Playnite's own sidebar entry of ours, selected. The SDK has no call for it: Playnite.DesktopApp's main view model lists
        /// `SidebarItems` (wrappers: `SideItem` = the plugin's item, `Selected`, `Command`), read by name. A shape not found is logged once.
        /// </summary>
        private void ShowSidebarView()
        {
            if (IsFullscreen || _sidebar == null) return;
            try
            {
                var vm = Application.Current?.MainWindow?.DataContext;
                var items = vm?.GetType().GetProperty("SidebarItems")?.GetValue(vm) as System.Collections.IEnumerable;
                if (items == null) { SidebarMissed("SidebarItems"); return; }
                foreach (var w in items)
                {
                    var t = w.GetType();
                    if (!ReferenceEquals(t.GetProperty("SideItem")?.GetValue(w), _sidebar)) continue;
                    if (t.GetProperty("Selected")?.GetValue(w) is bool on && on) return;
                    if (t.GetProperty("Command")?.GetValue(w) is System.Windows.Input.ICommand c) c.Execute(null); else SidebarMissed("Command");
                    return;
                }
                SidebarMissed("our item");
            }
            catch (Exception ex) { SidebarMissed(ex.GetType().Name); }
        }
        private void SidebarMissed(string what) { if (!_sidebarMissed) Logger.Warn("[notify] sidebar view: " + what + " not found"); _sidebarMissed = true; }

        public override IEnumerable<MainMenuItem> GetMainMenuItems(GetMainMenuItemsArgs args)
        {
            var section = "@" + L("LOCDiscordBridge_Menu_Section");
            yield return new MainMenuItem { MenuSection = section, Description = L("LOCDiscordBridge_Menu_OpenDiscord"), Action = a => OpenDiscordWindow() };
            yield return new MainMenuItem { MenuSection = section, Description = L("LOCDiscordBridge_Menu_HealthCheck"), Action = a => { var _ = Bridge.HealthCheckAsync(true); } };
        }
    }
}

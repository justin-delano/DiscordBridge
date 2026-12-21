using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Threading;

namespace DiscordBridge.Dashboard
{
    public partial class MainWindow : Window
    {
        private DiscordHost _host;
        private Task _webRecovery = Task.CompletedTask;
        private DiscordReader _reader;
        private DiscordActions _actions;
        private Selectors _selectors;
        private readonly DispatcherTimer _poll = new DispatcherTimer { Interval = TimeSpan.FromSeconds(2) };
        private bool _shareAudio = true, _shareAudioSync;   // the Voice tab checkbox mirrors the harness VM's voice.shareaudio (ShareAudioSaved)
        private readonly string _dataDir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "DiscordBridgeDashboard", "webview2");
        // Running from tools\Dashboard\bin\<cfg>\net462: LEARN results and language packs are written straight into the plugin's source folder.
        private static readonly string RepoRoot = Path.GetFullPath(Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "..", "..", "..", "..", ".."));
        private static readonly string PluginDir = Directory.Exists(Path.Combine(RepoRoot, "DiscordBridge")) ? Path.Combine(RepoRoot, "DiscordBridge") : AppDomain.CurrentDomain.BaseDirectory;
        private readonly string _selectorsPath = Path.Combine(PluginDir, "selectors.json");
        private string _openGuild;

        public MainWindow()
        {
            InitializeComponent();
            UiStalls.Start(Dispatcher);
            if (Environment.GetCommandLineArgs().Contains("--yes"))
            {   // scripted starts (the harness) may run while the owner games: WPF's first Show activated the window despite a minimized start.
                // Off-screen, not minimized: a minimized window hides the web view's page (Discord throttles, menus and modals stall)
                ShowActivated = false; WindowStartupLocation = WindowStartupLocation.Manual; Left = -32000; Top = -32000;
            }
        }

        // ---------------- lifecycle ----------------

        private async void OnLoaded(object sender, RoutedEventArgs e)
        {
            if (!Disclosure.Accepted()) { Close(); return; }

            _selectors = Selectors.LoadOrDefault(_selectorsPath);
            SelectorsJson.Text = _selectors.ToJson();

            _host = new DiscordHost(_dataDir);
            _host.Log += Log;
            ChromiumCache.Shared.AddDir(ChromiumCache.WebViewDir(_dataDir)); ChromiumCache.Shared.Log = s => Log("[cache] " + s);
            VoiceStore.Shared.Desktop = VoiceStore.DesktopDir; VoiceStore.Shared.Web = VoiceStore.WebViewDir(_dataDir); VoiceStore.Shared.Log = s => Log("[voice] " + s);
            PresenceStore.Shared.Desktop = VoiceStore.DesktopDir; PresenceStore.Shared.Web = VoiceStore.Shared.Web; PresenceStore.Shared.Log = s => Log("[presence] " + s);
            _host.UrlChanged += u => Dispatcher.Invoke(() => UrlText.Text = u);
            _reader = new DiscordReader(_host, _selectors);
            _reader.Log += Log;
            _msgs = _reader.NewMessagePager();
            _actions = new DiscordActions(_host, _selectors);
            _actions.Log += Log;

            _host.AttachTo(WebHost);                 // visible first; the plugin can park it off-screen later
            try
            {
                await _host.InitializeAsync();
                if (_closing) return;
                await _reader.SyncSelectorsAsync();
                if (_closing) return;
                _host.Crashed += kind => Dispatcher.InvokeAsync(() => { if (!_closing && _webRecovery.IsCompleted) _webRecovery = RecoverWebAsync(kind); });
                Status("ready — log in on the right, then use the tabs");
                _host.UrlChanged += async u => { await _host.RenderedAsync(); await ShowLanguageAsync(); };
                UpdateLearnText();
                StartHarness();
            }
            catch (Exception ex)
            {
                Status("WebView2 init failed: " + ex.Message + "  (install the Evergreen WebView2 Runtime)");
            }
            _poll.Tick += async (s, a) => await PollAsync();
        }

        /// <summary>Informational only — nothing depends on the page language any more.</summary>
        private async Task ShowLanguageAsync()
        {
            try
            {
                var lang = await _reader.GetPageLanguageAsync();
                await Dispatcher.InvokeAsync(() => LangText.Text = "page lang: " + (string.IsNullOrEmpty(lang) ? "?" : lang) + " (runtime is language-agnostic)");
            }
            catch { }
        }

        private void UpdateLearnText()
        {
            var missing = _selectors.MissingIcons().ToList();
            LearnText.Text = missing.Count == 0 ? "icons learned: all" : "icons missing: " + string.Join(", ", missing);
        }

        private bool _closing, _closed;
        private async Task RecoverWebAsync(string kind)
        {
            try
            {
                Status("browser crashed (" + kind + ") — recreating");
                await _host.RecreateAsync();
                if (!_closing) await _reader.SyncSelectorsAsync();
            }
            catch (Exception ex) { if (!_closing) Log("browser recovery: " + ex.Message); }
        }

        private async void OnClosing(object sender, System.ComponentModel.CancelEventArgs e)
        {
            if (_closed) return;
            e.Cancel = true; if (_closing) return; _closing = true;
            _poll.Stop();
            var player = _vm?.Player as IDisposable; var gifs = _vm?.GifSite;
            try
            {
                var drain = Task.WhenAll(_vm?.StopAsync() ?? Task.CompletedTask, _webRecovery, Task.Run(() => ChromiumCache.Shared.DetachAsync(_store)));
                await Shutdown.RunAsync(drain, () => { try { player?.Dispose(); gifs?.Dispose(); } finally { _host?.Dispose(); } }, async () =>
                {
                    try { if (_deskBackend != null) await _deskBackend.DisposeAsync().ConfigureAwait(false); else _desk?.Dispose(); }
                    finally { _store?.Dispose(); }
                }, ex => Log("shutdown: " + ex.Message), () => _desk?.TryReleasePark());
            }
            catch (Exception ex) { Log("shutdown: " + ex.Message); }
            finally { _closed = true; Close(); }
        }

        // ---------------- helpers ----------------

        // Also appended to %LocalAppData%\DiscordBridgeDashboard\dashboard.log so a run can be inspected after the window is closed.
        private static readonly string LogPath = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "DiscordBridgeDashboard", "dashboard.log");
        private void Log(string s)
        {
            var line = $"[{DateTime.Now:HH:mm:ss.fff}] {s}\n";
            try { Directory.CreateDirectory(Path.GetDirectoryName(LogPath)); File.AppendAllText(LogPath, line); } catch { }
            Dispatcher.InvokeAsync(() => { LogBox.AppendText(line); LogBox.ScrollToEnd(); });
        }

        private void Status(string s) { StatusText.Text = s; Log(s); }

        private static UserGesture G([System.Runtime.CompilerServices.CallerMemberName] string src = "") => UserGesture.FromUi(src);

        private async Task<T> Timed<T>(string what, Func<Task<T>> f)
        {
            var sw = Stopwatch.StartNew();
            try
            {
                var r = await f();
                var n = (r as System.Collections.ICollection)?.Count;
                Status($"{what}: {(n.HasValue ? n + " items, " : "")}{sw.ElapsedMilliseconds} ms");
                return r;
            }
            catch (Exception ex) { Status($"{what} FAILED: {ex.Message}"); return default(T); }
        }

        private bool _polling;
        private MessagePager _msgs;
        private DiscordReader.ListPager<DmInfo> _dmPager;
        private DiscordReader.ListPager<ChannelInfo> _chPager;
        private DiscordReader.ListPager<MemberInfo> _memPager;

        /// <summary>Light tier: in-view reads only (voice, DM unread, open conversation). Never scrolls.</summary>
        private async Task PollAsync()
        {
            if (_polling) return;
            _polling = true;
            var sw = Stopwatch.StartNew();
            try
            {
                var r = await _reader.PollAsync(_msgs.NewestId, _openGuild);   // ONE round trip
                var v = r.Voice; var dms = r.Dms;
                var fresh = _msgs.Merge(r.Tail);
                var added = fresh.Count;
                if (added > 0) ShowMessages();
                var rendered = new List<MessageInfo>(new MessageInfo[r.RenderedMessages]);

                var cs = r.Composer;
                ComposerStateText.Text = cs.ToString();
                PollText.Text = $"{DateTime.Now:HH:mm:ss}  {sw.ElapsedMilliseconds} ms  {v}   unread DMs in view: {dms.Count(d => d.Unread)} (total mentions {r.HomeMentions})   msgs rendered: {rendered.Count} (+{added})   composer: {cs.Reason}";
                VoiceText.Text = "voice: " + v;
                SpeakingList.ItemsSource = v.Speaking;
            }
            catch (Exception ex) { PollText.Text = "poll error: " + ex.Message; }
            finally { _polling = false; }
        }
    }

    internal static class Disclosure
    {
        public static bool Accepted()
        {
            if (Environment.GetCommandLineArgs().Contains("--yes")) return true;   // scripted starts (the harness): the owner accepted by passing it
            const string msg =
                "DiscordBridge test\n\n" +
                "This loads the official Discord web app, unmodified, in an embedded browser you log into yourself.\n" +
                "Buttons in this window relay YOUR clicks to that page and read what it displays. It never uses your token or calls Discord's API itself.\n\n" +
                "Automating a user account outside Discord's official APIs is against Discord's rules; a 1:1 relay of your own actions is the least-risky form of this, " +
                "but the risk is on your account. Use a test account if unsure.\n\nContinue?";
            return MessageBox.Show(msg, "Before you start", MessageBoxButton.YesNo, MessageBoxImage.Information) == MessageBoxResult.Yes;
        }
    }
}

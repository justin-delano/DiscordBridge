using System;
using System.IO;
using System.Threading.Tasks;
using System.Windows;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.Wpf;
using Newtonsoft.Json;

namespace DiscordBridge
{
    /// <summary>What the player reports: `state` playing | paused | ended | loading | error | peaks; seconds; the picture's rectangle in page pixels.</summary>
    public sealed class MediaState
    {
        [JsonProperty("state")] public string State { get; set; }
        [JsonProperty("time")] public double Time { get; set; }
        [JsonProperty("duration")] public double Duration { get; set; }
        [JsonProperty("muted")] public bool Muted { get; set; }
        [JsonProperty("error")] public string Error { get; set; }
        [JsonProperty("x")] public int X { get; set; }
        [JsonProperty("y")] public int Y { get; set; }
        [JsonProperty("w")] public int W { get; set; }
        [JsonProperty("h")] public int H { get; set; }
        /// <summary>`peaks`: the file asked for and its bars (Discord's waveform format: base64, one byte 0–255 each); null with `error`.</summary>
        [JsonProperty("src")] public string Src { get; set; }
        [JsonProperty("peaks")] public string Peaks { get; set; }
        /// <summary>`recording`: the microphone's peak level 0–1 of the last tenth of a second (Time = seconds recorded).</summary>
        [JsonProperty("level")] public double Level { get; set; }
        /// <summary>`recorded`: the file (base64) and its type ("audio/mp4;codecs=mp4a.40.2", else WebM/Opus); Duration = seconds.</summary>
        [JsonProperty("data")] public string Data { get; set; }
        [JsonProperty("mime")] public string Mime { get; set; }
    }

    /// <summary>Plays one video or audio at a time where nobody sees or hears it but the user; a video's picture is captured (`Live`). A source is a video file URL, "audio:&lt;url&gt;" or "youtube:&lt;id&gt;".</summary>
    public interface IMediaPlayer : IDisposable
    {
        Task<bool> PlayAsync(string source, double start, int volume, bool muted);
        void Pause();
        void Resume();
        void Seek(double seconds);
        void SetVolume(int volume);
        void SetMuted(bool muted);
        /// <summary>Playback speed of what plays now and next (1 = normal).</summary>
        void SetRate(double rate);
        /// <summary>The audio file's `count` bars, answered by a `peaks` state (a voice message whose waveform no read carried).</summary>
        void Peaks(string url, int count);
        /// <summary>Starts recording the default microphone; false when it could not (no device, refused). `recording` states follow.</summary>
        Task<bool> RecordAsync();
        /// <summary>Ends the recording: the `recorded` state (file, type, length, waveform); null when nothing was recorded.</summary>
        Task<MediaState> StopRecordingAsync();
        void CancelRecording();
        void Stop();
        /// <summary>Renders at this pixel size (a fullscreen view); 0 = the default 1280×720.</summary>
        void Resize(int width, int height);
        /// <summary>The picture: the player's window and the video's rectangle in it (null before the first frame).</summary>
        LiveTarget Live { get; }
        event Action<MediaState> Changed;
    }

    /// <summary>
    /// The plugin's own player: a WebView2 in an off-screen tool window (-32000, never activated, not in alt-tab: as `DiscordHost`'s), its own
    /// profile, a page of ours (`MediaPlayer.Page.cs`) served from a virtual host. Not Discord: no Discord page or session is involved; a file plays
    /// from its cdn link like any image the plugin loads, YouTube through its nocookie embed. Started on the first play, closed `IdleMs` after a stop.
    /// UI thread only.
    /// </summary>
    public sealed partial class MediaPlayer : IMediaPlayer
    {
        public const string Host = "player.discordbridge.local";
        private const int IdleMs = 60000, WidthDip = 1280, HeightDip = 720;
        private readonly string _dataDir;
        private readonly Action<string> _log;
        private Window _window;
        private WebView2 _view;
        private TaskCompletionSource<bool> _ready;
        private System.Windows.Threading.DispatcherTimer _idle;
        private LiveTarget _live;
        public LiveTarget Live => _live;
        public event Action<MediaState> Changed;

        public MediaPlayer(string dataDir, Action<string> log) { _dataDir = dataDir; _log = log; }

        public static bool Available => DiscordHost.RuntimeVersion() != null;

        private async Task<bool> EnsureAsync()
        {
            _idle?.Stop();
            if (_ready != null) return await _ready.Task;
            _ready = new TaskCompletionSource<bool>();
            try
            {
                var page = Path.Combine(_dataDir, "page"); Directory.CreateDirectory(page);
                File.WriteAllText(Path.Combine(page, "player.html"), Page);
                _view = new WebView2();
                _window = new Window { Title = "DiscordBridge (player)", Width = WidthDip, Height = HeightDip, WindowStyle = WindowStyle.None, ResizeMode = ResizeMode.NoResize, ShowInTaskbar = false, ShowActivated = false, Left = -32000, Top = -32000, Content = _view };
                _window.SourceInitialized += (s, e) =>
                {
                    var h = new System.Windows.Interop.WindowInteropHelper(_window).Handle;
                    SetWindowLong(h, -20 /*GWL_EXSTYLE*/, (GetWindowLong(h, -20) | 0x80 /*WS_EX_TOOLWINDOW*/ | 0x08000000 /*WS_EX_NOACTIVATE*/) & ~0x40000 /*WS_EX_APPWINDOW*/);
                };
                _window.Show();
                // our page plays at once on the user's click in Playnite: the browser's gesture rule has no gesture to see in a hidden window
                var opts = new CoreWebView2EnvironmentOptions("--autoplay-policy=no-user-gesture-required");
                var env = await CoreWebView2Environment.CreateAsync(null, Path.Combine(_dataDir, "webview2"), opts);
                await _view.EnsureCoreWebView2Async(env);
                var cw = _view.CoreWebView2;
                cw.Settings.AreDefaultContextMenusEnabled = false; cw.Settings.IsStatusBarEnabled = false; cw.Settings.AreDevToolsEnabled = false;
                cw.SetVirtualHostNameToFolderMapping(Host, page, CoreWebView2HostResourceAccessKind.Allow);
                cw.NewWindowRequested += (s, e) => e.Handled = true;
                // a voice message: the microphone for our own page only (no Discord page lives in this view)
                cw.PermissionRequested += (s, e) => e.State = e.PermissionKind == CoreWebView2PermissionKind.Microphone && e.Uri.StartsWith("https://" + Host + "/", StringComparison.OrdinalIgnoreCase) ? CoreWebView2PermissionState.Allow : CoreWebView2PermissionState.Deny;   // a click through to youtube.com never opens a window
                cw.ProcessFailed += (s, e) => { _log?.Invoke("player process failed: " + e.ProcessFailedKind); Close(); Changed?.Invoke(new MediaState { State = "error", Error = "process" }); };
                cw.WebMessageReceived += (s, e) => Received(e.WebMessageAsJson);
                var loaded = new TaskCompletionSource<bool>();
                void Done(object s, CoreWebView2NavigationCompletedEventArgs e) { cw.NavigationCompleted -= Done; loaded.TrySetResult(e.IsSuccess); }
                cw.NavigationCompleted += Done;
                cw.Navigate("https://" + Host + "/player.html");
                var ok = await loaded.Task;
                _log?.Invoke("player " + (ok ? "ready" : "page failed"));
                _ready.TrySetResult(ok);
                return ok;
            }
            catch (Exception ex) { _log?.Invoke("player: " + ex.Message); var r = _ready; Close(); r.TrySetResult(false); return false; }
        }

        private void Received(string json)
        {
            MediaState st; try { st = JsonConvert.DeserializeObject<MediaState>(json); } catch { return; }
            if (st == null) return;
            if (st.W > 1 && st.H > 1 && _view != null && LiveCapture.ChildOffset(_view.Handle, out var root, out var off))
            {
                var t = new LiveTarget { Handle = root, X = off.X + st.X, Y = off.Y + st.Y, Width = st.W, Height = st.H, Fps = 60 };
                if (_live == null || _live.Handle != t.Handle || _live.X != t.X || _live.Y != t.Y || _live.Width != t.Width || _live.Height != t.Height) _live = t;
            }
            if (st.State == "error") _log?.Invoke("player error: " + st.Error);
            if (st.State == "recording") _recStart?.TrySetResult(true);
            else if (st.State == "record-error") { _log?.Invoke("recorder: " + st.Error); _recStart?.TrySetResult(false); _recStop?.TrySetResult(null); Recorded(); }
            else if (st.State == "recorded") { _recStop?.TrySetResult(st); Recorded(); }
            else if (st.State == "record-cancelled") { _recStop?.TrySetResult(null); Recorded(); }
            Changed?.Invoke(st);
        }

        public async Task<bool> PlayAsync(string source, double start, int volume, bool muted)
        {
            if (string.IsNullOrEmpty(source) || !await EnsureAsync()) return false;
            _live = null;
            _playing = true;
            var yt = source.StartsWith("youtube:", StringComparison.Ordinal); var audio = source.StartsWith("audio:", StringComparison.Ordinal);
            Post(new { cmd = "play", kind = yt ? "youtube" : audio ? "audio" : "file", src = yt ? source.Substring(8) : audio ? source.Substring(6) : source, start, volume, muted });
            return true;
        }
        public void Resize(int width, int height)
        {
            if (_window == null) return;
            var m = PresentationSource.FromVisual(_window)?.CompositionTarget?.TransformToDevice.M11 ?? 1;
            _window.Width = width > 0 ? width / m : WidthDip; _window.Height = height > 0 ? height / m : HeightDip;   // the page answers with its new box (resize event)
        }
        public void Pause() => Post(new { cmd = "pause" });
        public void Resume() => Post(new { cmd = "resume" });
        public void Seek(double seconds) => Post(new { cmd = "seek", time = seconds });
        public void SetVolume(int volume) => Post(new { cmd = "volume", volume });
        public void SetMuted(bool muted) => Post(new { cmd = "mute", muted });
        public void SetRate(double rate) => Post(new { cmd = "rate", rate });
        public async void Peaks(string url, int count) { if (!string.IsNullOrEmpty(url) && await EnsureAsync()) Post(new { cmd = "peaks", src = url, count }); }
        public void Stop()
        {
            Post(new { cmd = "stop" }); _live = null; _playing = false;
            if (!_recording) Idle();   // closing would end a recording
        }
        private void Idle()
        {
            if (_window == null) return;
            if (_idle == null) { _idle = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromMilliseconds(IdleMs) }; _idle.Tick += (s, e) => { _idle.Stop(); Close(); }; }
            _idle.Stop(); _idle.Start();
        }
        private bool _playing, _recording;
        private TaskCompletionSource<bool> _recStart; private TaskCompletionSource<MediaState> _recStop;
        private const int RecordStartMs = 10000, RecordStopMs = 15000;
        public async Task<bool> RecordAsync()
        {
            if (!await EnsureAsync()) return false;
            _recording = true; var start = _recStart = new TaskCompletionSource<bool>();
            Post(new { cmd = "record" });
            if (await Task.WhenAny(start.Task, Task.Delay(RecordStartMs)) == start.Task && start.Task.Result) return true;
            CancelRecording(); return false;
        }
        public async Task<MediaState> StopRecordingAsync()
        {
            if (!_recording) return null;
            var stop = _recStop = new TaskCompletionSource<MediaState>();
            Post(new { cmd = "recstop" });
            return await Task.WhenAny(stop.Task, Task.Delay(RecordStopMs)) == stop.Task ? stop.Task.Result : null;
        }
        public void CancelRecording() { if (_recording) Post(new { cmd = "reccancel" }); }
        /// <summary>The recording ended (stopped, cancelled, failed): the player closes `IdleMs` later unless something plays.</summary>
        private void Recorded() { _recording = false; if (!_playing) Idle(); }

        private void Post(object msg)
        {
            try { if (_view?.CoreWebView2 != null && _ready?.Task.IsCompleted == true) _view.CoreWebView2.PostWebMessageAsJson(JsonConvert.SerializeObject(msg)); }
            catch (Exception ex) { _log?.Invoke("player post: " + ex.Message); }
        }

        /// <summary>The browser processes exit; the next play starts them again.</summary>
        private void Close()
        {
            _idle?.Stop(); _live = null; _ready = null;
            try { _view?.Dispose(); } catch { }
            try { _window?.Close(); } catch { }
            _view = null; _window = null;
            _log?.Invoke("player closed");
        }
        public void Dispose() => Close();

        [System.Runtime.InteropServices.DllImport("user32.dll")] private static extern int GetWindowLong(IntPtr h, int i);
        [System.Runtime.InteropServices.DllImport("user32.dll")] private static extern int SetWindowLong(IntPtr h, int i, int v);
    }
}

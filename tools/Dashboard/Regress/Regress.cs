using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace DiscordBridge.Dashboard
{
    /// <summary>
    /// The regression runner (tools/regress/scenarios.json) inside the dashboard, over both tiers at once:
    ///   regress setup              find the test server, its channels and seeded messages; post the seeds the plugin can post
    ///   regress run [s1,s2…]       every scenario (or those named): setup per tier, capture, reads + invariants + parity, actions + read-back;
    ///                              then the window states (unfiltered, or named `window-states`)
    ///   regress capture [s1,s2…]   setup and capture only
    ///   regress status | stop
    /// A run writes %LocalAppData%\DiscordBridgeDashboard\regress\&lt;stamp&gt;\ (report.json, report.html, captures). It refuses to start while
    /// Playnite runs (mode flips and window tests then moved Playnite's parked Discord).
    /// </summary>
    public partial class MainWindow
    {
        private static readonly string RegressHome = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "DiscordBridgeDashboard", "regress");
        private RegressRun _regress;
        private WebBackend _webBackend;
        private CacheStore _store;

        private string Regress(string arg)
        {
            var p = arg.Split(new[] { ' ' }, 2); var what = p[0]; var names = p.Length > 1 ? p[1].Split(',').Select(s => s.Trim()).Where(s => s.Length > 0).ToList() : new List<string>();
            switch (what)
            {
                case "status": return _regress == null ? "{\"state\":\"idle\"}" : _regress.Status().ToString(Formatting.None);
                case "stop": _regress?.Cancel.Cancel(); return "{\"stopping\":true}";
                case "setup": case "run": case "capture":
                    if (_regress != null && !_regress.Done) return "{\"error\":\"a run is in progress (regress status)\"}";
                    if (Process.GetProcessesByName("Playnite.DesktopApp").Concat(Process.GetProcessesByName("Playnite.FullscreenApp")).Any())
                        return "{\"error\":\"Playnite is running: close it first (mode flips and window tests move its parked Discord)\"}";
                    Vm(); Dispatcher.Invoke(() => _vm.PollingEnabled = false);
                    _regress = new RegressRun(this, what, names);
                    _ = Task.Run(_regress.RunAsync);
                    return JsonConvert.SerializeObject(new { started = what, dir = _regress.Dir });
                default: return "{\"error\":\"regress setup|run|capture [scenarios]|status|stop\"}";
            }
        }

        /// <summary>One run: its folder, its log, its results. Steps run one at a time; UI-thread work goes through the dashboard's dispatcher.</summary>
        internal sealed partial class RegressRun
        {
            private readonly MainWindow _w; private readonly string _kind; private readonly List<string> _only;
            public readonly string Dir; public readonly CancellationTokenSource Cancel = new CancellationTokenSource();
            public bool Done { get; private set; }
            private readonly JObject _manifest; private readonly RegressConfig _config;
            private readonly Dictionary<string, string> _vars = new Dictionary<string, string>();
            private readonly List<JObject> _results = new List<JObject>();
            private readonly List<string> _log = new List<string>();
            private string _phase = "starting", _current; private int _tagN;
            private readonly string _runId = DateTime.Now.ToString("MMddHHmmss");

            public RegressRun(MainWindow w, string kind, List<string> only)
            {
                _w = w; _kind = kind; _only = only;
                Dir = Path.Combine(RegressHome, DateTime.Now.ToString("yyyyMMdd-HHmmss") + "-" + kind); Directory.CreateDirectory(Dir);
                _manifest = JObject.Parse(File.ReadAllText(Path.Combine(RepoRoot, "tools", "regress", "scenarios.json")));
                _config = RegressConfig.Load();
            }

            public JObject Status() => new JObject
            {
                ["state"] = Done ? "done" : "running", ["kind"] = _kind, ["phase"] = _phase, ["current"] = _current, ["dir"] = Dir,
                ["passed"] = _results.Count(r => (string)r["result"] == "pass"), ["failed"] = _results.Count(r => (string)r["result"] == "fail"),
                ["blocked"] = _results.Count(r => (string)r["result"] == "blocked"), ["known"] = _results.Count(r => (string)r["result"] == "known"), ["warned"] = _results.Count(r => (string)r["result"] == "warn"), ["report"] = Done ? Path.Combine(Dir, "report.html") : null,
                ["tail"] = new JArray(_log.Skip(Math.Max(0, _log.Count - 8))),
            };

            private void Note(string s) { lock (_log) _log.Add(DateTime.Now.ToString("HH:mm:ss ") + s); _w.Log("regress: " + s); }

            public async Task RunAsync()
            {
                try
                {
                    _phase = "preflight"; await PreflightAsync();
                    _phase = "setup"; await SetupAsync();
                    if (_kind != "setup")
                        foreach (var s in _manifest["scenarios"].OfType<JObject>().Where(s => _only.Count == 0 || _only.Contains((string)s["name"])))
                        {
                            if (Cancel.IsCancellationRequested) { Note("stopped"); break; }
                            _current = (string)s["name"]; _phase = "scenario"; await ScenarioAsync(s);
                        }
                    if (_kind == "run" && !Cancel.IsCancellationRequested && (_only.Count == 0 || _only.Contains(WindowStatesName))) { _current = WindowStatesName; _phase = "window states"; await WindowStatesAsync(); }
                    _phase = "census"; Census();
                }
                catch (Exception ex) { Note("run failed: " + ex); Result("run", "-", "run", "fail", ex.Message); }
                finally
                {
                    _phase = "report";
                    try { WriteReport(); } catch (Exception ex) { Note("report failed: " + ex.Message); }
                    try { await _w.Dispatcher.InvokeAsync(() => { _w._vm.Mode = BridgeViewModel.BackendMode.Auto; }); } catch { }
                    _phase = "done"; Done = true;
                }
            }

            // ---------- results ----------
            private JObject Result(string scenario, string tier, string step, string result, string why, long ms = -1, JObject extra = null)
            {
                var r = new JObject { ["scenario"] = scenario, ["tier"] = tier, ["step"] = step, ["result"] = result };
                if (!string.IsNullOrEmpty(why)) r["why"] = why;
                if (ms >= 0) r["ms"] = ms;
                if (extra != null) foreach (var p in extra.Properties()) r[p.Name] = p.Value;
                lock (_results) _results.Add(r);
                if (result != "pass") Note($"{result.ToUpperInvariant()} {scenario} {tier} {step}: {why}");
                return r;
            }

            // ---------- placeholders ----------
            /// <summary>{name} → its value; an unknown one stays as written and makes the step blocked.</summary>
            private string Fill(string s) => s == null ? null : Regex.Replace(s, @"\{([\w.\-]+)\}", m => m.Groups[1].Value == "tag" ? NewTag() : _vars.TryGetValue(m.Groups[1].Value, out var v) && v != null ? v : m.Value);
            private string _lastTag;
            private string NewTag() => _lastTag = $"regress-{_runId}-{++_tagN}";
            private static string Unfilled(string s) => s == null ? null : Regex.Match(s, @"\{[\w.\-]+\}") is Match m && m.Success ? m.Value : null;

            // ---------- tiers ----------
            private static readonly string[] Tiers = { "desktop", "web" };
            private static string Other(string tier) => tier == "desktop" ? "web" : "desktop";
            private Task ModeAsync(string tier)
            {
                if (_peers.TryGetValue(tier, out var p)) { _vars["peer"] = p.id; _vars["peerusername"] = p.username; _vars["peername"] = p.name; }
                return _w.Dispatcher.InvokeAsync(() => _w._vm.Mode = tier == "web" ? BridgeViewModel.BackendMode.Web : BridgeViewModel.BackendMode.Desktop).Task;
            }

            /// <summary>A DSL command through the VM (the routing under test), with the foreground watched every 5 ms while it runs.</summary>
            private async Task<(string status, long ms, string focus)> DslAsync(string cmd)
            {
                // the command's own ending (LastResult set for it): a background load's status ("busy: refresh queued") can replace its text before
                // the command returns, never its outcome
                string outcome = null, said = null;
                void Ended(object o, System.ComponentModel.PropertyChangedEventArgs e) { if (e.PropertyName == nameof(BridgeViewModel.LastResult) && _w._vm.LastCommand == cmd) { outcome = _w._vm.LastResult; said = _w._vm.Status; } }
                var r = await WatchedAsync(async () =>
                {
                    await _w.Dispatcher.InvokeAsync(() => _w._vm.PropertyChanged += Ended);
                    try
                    {
                        await _w.Dispatcher.InvokeAsync(() => _w._vm.RunAsync(cmd)).Task.Unwrap();
                        // queued behind a load ("refresh…"): the command has not run yet — wait for the VM to go idle (≤ 20 s)
                        for (var i = 0; i < 100 && await _w.Dispatcher.InvokeAsync(() => _w._vm.Busy); i++) await Task.Delay(200);
                        var status = await _w.Dispatcher.InvokeAsync(() => said ?? _w._vm.Status);
                        return outcome == "failed" || outcome == "refused" || outcome == "unsupported" ? outcome + ": " + status : status;
                    }
                    finally { await _w.Dispatcher.InvokeAsync(() => _w._vm.PropertyChanged -= Ended); }
                });
                return (r.value, r.ms, r.focus);
            }

            /// <summary>`work` with the foreground sampled every 5 ms: every window of ours (Discord, the WebView2 session, this dashboard) that took
            /// it, in order (null = none did). The owner or another session switching between their own windows meanwhile is not ours.</summary>
            private async Task<(T value, long ms, string focus)> WatchedAsync<T>(Func<Task<T>> work)
            {
                var before = GetForegroundWindow(); var moved = new List<string>(); var stop = false;
                var sampler = new Thread(() => { var last = before; while (!Volatile.Read(ref stop)) { var f = GetForegroundWindow(); if (f != last) { if (Ours(f)) lock (moved) moved.Add(Desc(f)); last = f; } Thread.Sleep(5); } }) { IsBackground = true };
                sampler.Start(); var sw = Stopwatch.StartNew(); T value;
                try { value = await work(); }
                finally { Volatile.Write(ref stop, true); sampler.Join(200); }
                return (value, sw.ElapsedMilliseconds, moved.Count == 0 ? null : string.Join(" → ", moved));
            }

            /// <summary>One tier's reader output: web through the page scripts, desktop through UIA (worker-free: polling is off during a run).</summary>
            private static readonly int Self = Process.GetCurrentProcess().Id;
            private static bool Ours(IntPtr h)
            {
                GetWindowThreadProcessId(h, out var pid); if (pid == Self) return true;
                try { var n = Process.GetProcessById((int)pid).ProcessName; return n.StartsWith("Discord", StringComparison.OrdinalIgnoreCase) || n.Equals("msedgewebview2", StringComparison.OrdinalIgnoreCase); }
                catch { return false; }
            }

            private async Task<JToken> ReadAsync(string tier, string reader)
            {
                // what the user is shown: the backend's read (desktop rows completed from the HTTP cache, IA2, the store), where one exists
                var b = tier == "web" ? (IDiscordBackend)_w._webBackend : _w._deskBackend;
                Task<T> On<T>(Func<IDiscordBackend, Task<T>> f) => tier == "web" ? _w.Dispatcher.InvokeAsync(() => f(b)).Task.Unwrap() : f(b);
                switch (reader)
                {
                    case "messages": return JsonDiff.Shape(await On(x => x.MessagesAsync()));
                    case "pins": return JsonDiff.Shape(await On(x => x.PinnedAsync()));
                    case "composer": return JsonDiff.Shape(await On(x => x.ComposerAsync()));
                    case "voice": return JsonDiff.Shape(await On(x => x.VoiceAsync()));
                    case "members": return JsonDiff.Shape(await On(x => x.MembersAsync(false)));
                    case "servers": return JsonDiff.Shape(await On(x => x.ServersAsync()));
                    case "posts":
                        {   // through the backend on both tiers: the web reads cards only through its pager; desktop ids resolve there (`label:` → the
                            // first message's id, as the web's data-item-id)
                            var m = System.Text.RegularExpressions.Regex.Match(await On(x => x.PathAsync()) ?? "", @"^/channels/(\d+)/(\d+)");
                            return m.Success ? JsonDiff.Shape(await On(x => x.PostsAsync(m.Groups[1].Value, m.Groups[2].Value, false))) : JValue.CreateNull();
                        }
                }
                if (tier == "web")
                    return WebReplay.Readers.Contains(reader) ? await _w.Dispatcher.InvokeAsync(() => WebReplay.ReadAsync(reader, _w._host, _w._reader)).Task.Unwrap() : null;
                return DesktopDiscord.Readers.Contains(reader) ? await Task.Run(() => JsonDiff.Shape(_w.Desk().Live(reader))) : null;
            }
            private static bool Knows(string tier, string reader) => tier == "web" ? WebReplay.Readers.Contains(reader) || reader == "posts" : DesktopDiscord.Readers.Contains(reader);

            /// <summary>The VM's success forms: "ok(...)", "&lt;verb&gt;: done", "pinned…", or the command still queued behind a load ("…").</summary>
            private static bool Succeeded(string status) =>
                status != null && (status.StartsWith("ok") || status.Contains(": done") || status.Contains("pinned") || status.StartsWith("busy") || status.EndsWith("…")
                                   || status.StartsWith("web: ") || status.StartsWith("desktop: ") || Regex.IsMatch(status, @"^\d+ \w+")
                                   || SuccessTexts.Value.Any(rx => rx.IsMatch(status)));

            /// <summary>The VM's success sentences (voice, camera, share, staged files, status, volume, diagnostics), by resource key — the dashboard merges en_US.xaml.</summary>
            private static readonly Lazy<List<Regex>> SuccessTexts = new Lazy<List<Regex>>(() =>
                new[] { "Joining", "Calling", "Answered", "AnsweredUnknown", "Dismissed", "DismissedUnknown", "Left", "CameraOn", "CameraOff",
                        "SharingStarted", "ShareChoose", "ShareCanceled", "ShareRequested", "FilesStaged",
                        "StatusSet", "CustomStatusSet", "CustomStatusCleared", "Volume", "UserVolume", "DiagnosticsSaved",
                        "Muted", "Unmuted", "NotifyLevel", "NotifyFlagOn", "NotifyFlagOff", "DeviceSet", "Recording",
                        "UserMuted", "UserUnmuted", "VideoGrid", "VideoFocused", "Watching", "ShareAudioOn", "ShareAudioOff", "ForwardingFrom", "SoundPlayed" }
                    .Select(k => System.Windows.Application.Current?.TryFindResource("LOCDiscordBridge_Msg_" + k) as string).Where(t => !string.IsNullOrEmpty(t))
                    .Select(t => new Regex("^" + Regex.Replace(Regex.Escape(t), @"\\\{\d+}", ".*") + "$")).ToList());

            private static string Matches(string status, string expect)
            {
                if (string.IsNullOrEmpty(expect) || expect == "*") return null;
                if (expect == "ok*") return Succeeded(status) ? null : $"status '{status}'";
                var rx = "^" + Regex.Escape(expect).Replace("\\*", ".*") + "$";
                return Regex.IsMatch(status ?? "", rx) ? null : $"status '{status}', expected '{expect}'";
            }
        }
    }

    /// <summary>%LocalAppData%\DiscordBridgeDashboard\regress\config.json: what the runner cannot find by itself; ids found once are kept.</summary>
    internal sealed class RegressConfig
    {
        private static string File_ => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "DiscordBridgeDashboard", "regress", "config.json");
        public string ServerName { get; set; } = "DiscordBridge Testing";
        public string Server { get; set; }
        public string Dm { get; set; } = "1564407124858114148";   // jdd ↔ jdd2
        public string Group { get; set; }
        public string PeerUserId { get; set; }
        public string PeerUsername { get; set; }
        public string PeerName { get; set; }
        public static RegressConfig Load() { try { return File.Exists(File_) ? JsonConvert.DeserializeObject<RegressConfig>(File.ReadAllText(File_)) : new RegressConfig(); } catch { return new RegressConfig(); } }
        public void Save() { Directory.CreateDirectory(Path.GetDirectoryName(File_)); File.WriteAllText(File_, JsonConvert.SerializeObject(this, Formatting.Indented)); }
    }
}

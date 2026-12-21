using System;
using System.IO;
using System.Linq;
using Playnite.SDK;

namespace DiscordBridge
{
    /// <summary>
    /// The plugin's only log: discordbridge.log in the extension data folder (next to discord_cache.db), every level, one rotation at 2 MB (.1).
    /// Nothing goes to Playnite's logger (owner's choice: extensions.log is shared and rotates). Before Open (dashboard, tests) lines are dropped;
    /// the dashboard shows the layers' Log events itself.
    /// </summary>
    public sealed class BridgeLog : ILogger
    {
        public static readonly BridgeLog Instance = new BridgeLog();
        private const long MaxBytes = 2 * 1024 * 1024;
        private readonly object _lock = new object();
        public string Path { get; private set; }

        public void Open(string path)
        {
            lock (_lock) Path = path;
            Info("--- log opened (" + typeof(BridgeLog).Assembly.GetName().Version + ")");
        }

        /// <summary>Every line, opened or not (the dashboard appends them to its own log).</summary>
        public event Action<string> Line;

        /// <summary>`using (Logger.Span("x"))` → "[perf] x 123 ms" when it took at least `minMs` (per-poll spans would fill the log).</summary>
        public IDisposable Span(string name, int minMs = 0) => new PerfSpan(this, name, minMs);
        private sealed class PerfSpan : IDisposable
        {
            internal static readonly System.Collections.Concurrent.ConcurrentDictionary<PerfSpan, byte> Open = new System.Collections.Concurrent.ConcurrentDictionary<PerfSpan, byte>();
            private readonly BridgeLog _log; internal readonly string Name; private readonly int _min; internal readonly System.Diagnostics.Stopwatch Clock = System.Diagnostics.Stopwatch.StartNew();
            public PerfSpan(BridgeLog log, string name, int min) { _log = log; Name = name; _min = min; Open[this] = 0; }
            public void Dispose() { Open.TryRemove(this, out _); var ms = Clock.ElapsedMilliseconds; if (ms >= _min) _log.Info("[perf] " + Name + " " + ms + " ms"); }
        }
        /// <summary>Spans still open on any thread, longest first ("web boot 12034, refresh 11980"): what a UI stall happened during.</summary>
        public static string OpenSpans() => string.Join(", ", PerfSpan.Open.Keys.OrderByDescending(s => s.Clock.ElapsedMilliseconds).Take(4).Select(s => s.Name + " " + s.Clock.ElapsedMilliseconds));

        /// <summary>
        /// One command's time by step: `Mark("x")` = ms since the previous mark, `At("x")` = ms since the start (a moment the user sees: cached
        /// rows painted, live rows painted). `Line` → "queue 0 open 640 rows 210 … | paint 4 live 860".
        /// </summary>
        public sealed class Steps
        {
            private readonly System.Diagnostics.Stopwatch _sw = System.Diagnostics.Stopwatch.StartNew();
            private readonly System.Text.StringBuilder _steps = new System.Text.StringBuilder(), _moments = new System.Text.StringBuilder();
            private long _mark;
            public void Mark(string name) { var now = _sw.ElapsedMilliseconds; _steps.Append(name).Append(' ').Append(now - _mark).Append(' '); _mark = now; }
            public void At(string name) { if (_moments.ToString().Contains(name + " ")) return; _moments.Append(name).Append(' ').Append(_sw.ElapsedMilliseconds).Append(' '); }   // the first time only
            public string Line => (_steps.ToString().TrimEnd() + " | " + _moments.ToString().TrimEnd()).Trim(' ', '|');
        }

        /// <summary>
        /// What a user wrote, as it goes into the log: its length and a short hash (two lines about the same text match), never the words —
        /// users send this log for support. Ids, usernames, classes and timings stay readable.
        /// </summary>
        public static string Text(string s)
        {
            if (string.IsNullOrEmpty(s)) return "<empty>";
            uint h = 2166136261; foreach (var c in s) { h ^= c; h *= 16777619; }
            return "<" + s.Length + " chars #" + (h & 0xFFFFFF).ToString("x6") + ">";
        }
        /// <summary>A media link for the log: no query (signed tokens) and an attachment's file name as its extension (file names are the user's words).</summary>
        public static string Url(string url)
        {
            if (string.IsNullOrEmpty(url)) return url;
            var q = url.IndexOf('?'); if (q >= 0) url = url.Substring(0, q);
            if (url.StartsWith("data:")) return url.Split(',')[0];
            var slash = url.LastIndexOf('/'); if (!url.Contains("/attachments/") || slash < 0) return url;
            var dot = url.LastIndexOf('.'); return url.Substring(0, slash + 1) + "*" + (dot > slash ? url.Substring(dot) : "");
        }
        /// <summary>Free-text verbs' argument (after the `id|` it may start with) as `Text`; every other command as is.</summary>
        public static string Command(string cmd)
        {
            var i = cmd?.IndexOf(':') ?? -1; if (i < 0) return cmd;
            var verb = cmd.Substring(0, i); var arg = cmd.Substring(i + 1);
            if (verb.StartsWith("find.") && verb.EndsWith(".pick")) return cmd;
            switch (verb)
            {
                case "msg.send": case "msg.sendfiles": case "msg.sendvoice": case "msg.editlast": case "status.custom": case "clip.copy": case "search": case "attach.add": case "gifs.list": break;
                case "link.open": return verb + ":" + Url(arg);
                case "msg.forward": { var bar = arg.IndexOf('|'); if (bar < 0) return verb + ":" + Text(arg); var text = arg.IndexOf('|', bar + 1); return text < 0 ? cmd : verb + ":" + arg.Substring(0, text + 1) + Text(arg.Substring(text + 1)); }
                case "msg.reply": case "msg.edit": { var bar = arg.IndexOf('|'); return bar < 0 ? verb + ":" + Text(arg) : verb + ":" + arg.Substring(0, bar + 1) + Text(arg.Substring(bar + 1)); }
                default: if (!verb.StartsWith("find.")) return cmd; break;
            }
            return verb + ":" + Text(arg);
        }

        private void Write(string level, string msg, Exception ex)
        {
            var failure = ex == null ? "" : " | " + Failure(ex);
            try { Line?.Invoke(level.Trim() + " " + msg + failure); } catch { }
            var line = DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss.fff") + " " + level + " " + msg + failure;
            lock (_lock)
            {
                if (Path == null) return;
                try
                {
                    var fi = new FileInfo(Path);
                    if (fi.Exists && fi.Length > MaxBytes) { var old = Path + ".1"; File.Delete(old); File.Move(Path, old); }
                    File.AppendAllText(Path, line + Environment.NewLine);
                }
                catch { }   // a locked or unwritable log must never take the plugin down
            }
        }

        // SQLite/JSON exceptions can quote the user's query or message.
        internal static string Failure(Exception ex) => ex.GetType().FullName + " 0x" + ex.HResult.ToString("x8") + " " + Text(ex.Message)
            + (ex.StackTrace == null ? "" : Environment.NewLine + ex.StackTrace) + (ex.InnerException == null ? "" : Environment.NewLine + Failure(ex.InnerException));

        public void Info(string m) => Write("INFO ", m, null);
        public void Info(Exception e, string m) => Write("INFO ", m, e);
        public void Debug(string m) => Write("DEBUG", m, null);
        public void Debug(Exception e, string m) => Write("DEBUG", m, e);
        public void Warn(string m) => Write("WARN ", m, null);
        public void Warn(Exception e, string m) => Write("WARN ", m, e);
        public void Error(string m) => Write("ERROR", m, null);
        public void Error(Exception e, string m) => Write("ERROR", m, e);
        public void Trace(string m) => Write("TRACE", m, null);
        public void Trace(Exception e, string m) => Write("TRACE", m, e);
    }
}

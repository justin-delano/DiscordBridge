using System;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text;
using System.Threading.Tasks;

namespace DiscordBridge
{
    /// <summary>
    /// A support bundle (diagnostics.save, the settings page's Save diagnostics): one zip with the logs, a state report, the web page and Discord
    /// Desktop's tree as structure only. Reads what is shown, never navigates or presses; nothing a user wrote goes in (BridgeLog.Text, DumpPage's
    /// anonymizer, DumpTree's lengths).
    /// </summary>
    public sealed partial class BridgeViewModel
    {
        private string _diagnosticsPath = "";
        /// <summary>The last support zip diagnostics.save wrote ("" before one).</summary>
        public string DiagnosticsPath { get { return _diagnosticsPath; } private set { _diagnosticsPath = value ?? ""; N(); } }
        /// <summary>Writes `diagnostics-<time>.zip` next to the log (the system temp folder without one) and returns its path.</summary>
        public async Task<string> SaveDiagnosticsAsync()
        {
            var log = BridgeLog.Instance.Path;
            var dir = log != null ? Path.GetDirectoryName(log) : Path.Combine(Path.GetTempPath(), "DiscordBridge");
            Directory.CreateDirectory(dir);
            var stamp = "diagnostics-" + DateTime.Now.ToString("yyyyMMdd-HHmmss"); var zip = Path.Combine(dir, stamp + ".zip");
            for (var n = 2; File.Exists(zip); n++) zip = Path.Combine(dir, stamp + "-" + n + ".zip");   // two saves within one second
            if (Data != null && Data.Available) await HealthCheckAsync();
            Logger.Info("[bridge] diagnostics → " + zip);
            await WebAudioAsync(); await WebMemoryAsync();
            var report = Report();
            string page = null, tree = null;
            try { if (_web is WebBackend w && w.Available) page = PageOf(await w.DumpPageAsync()); } catch (Exception ex) { page = "<!-- dump failed: " + ex.Message + " -->"; }
            try { if (_desktop is DesktopBackend d && d.Running) tree = string.Join(Environment.NewLine, await d.DumpTreeAsync()); } catch (Exception ex) { tree = "dump failed: " + ex.Message; }
            await Task.Run(() =>
            {
                using (var z = ZipFile.Open(zip, ZipArchiveMode.Create))
                {
                    void Text(string name, string text) { if (text == null) return; using (var s = new StreamWriter(z.CreateEntry(name, CompressionLevel.Optimal).Open(), new UTF8Encoding(false))) s.Write(text); }
                    // the log is open for appends: copied through a shared read
                    void Copy(string path, string name) { if (path == null || !File.Exists(path)) return; using (var f = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete)) using (var e = z.CreateEntry(name, CompressionLevel.Optimal).Open()) f.CopyTo(e); }
                    Text("report.txt", report);
                    Copy(log, "discordbridge.log"); Copy(log == null ? null : log + ".1", "discordbridge.log.1");
                    Text("web-page.html", page);
                    Text("desktop-tree.txt", tree);
                }
            });
            return zip;
        }

        private static string PageOf(string json)
        {
            var t = Newtonsoft.Json.Linq.JToken.Parse(json);
            return t.Type == Newtonsoft.Json.Linq.JTokenType.String ? (string)t : "<!-- dump failed: " + ((t as Newtonsoft.Json.Linq.JObject)?["error"] ?? json) + " -->";
        }

        /// <summary>The release a report comes from: `Version:` in the extension.yaml beside the DLL (the assembly version never changes).</summary>
        private static string ExtensionVersion()
        {
            try
            {
                var yaml = Path.Combine(Path.GetDirectoryName(new Uri(typeof(BridgeViewModel).Assembly.CodeBase).LocalPath) ?? "", "extension.yaml");
                var line = File.Exists(yaml) ? File.ReadLines(yaml).FirstOrDefault(l => l.StartsWith("Version:", StringComparison.Ordinal)) : null;
                return line?.Substring(8).Trim() ?? "unknown";
            }
            catch (Exception ex) { return "unknown (" + ex.GetType().Name + ")"; }
        }
        /// <summary>The state a support question starts from; ids and flags only (no account names: whether they match is enough).</summary>
        private string Report()
        {
            var s = new StringBuilder();
            void Line(string k, object v) => s.Append(k).Append(": ").Append(v).AppendLine();
            Line("time", DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss zzz"));
            Line("plugin", ExtensionVersion() + " (assembly " + typeof(BridgeViewModel).Assembly.GetName().Version + ")");
            Line("playnite", _api?.ApplicationInfo?.ApplicationVersion?.ToString() ?? "none (dashboard)");
            Line("windows", WindowsVersion() + (Environment.Is64BitOperatingSystem ? " x64" : " x86"));
            Line("display scale", ImageConverter.Scale);
            Line("mode", Mode);
            Line("data", DataSource); Line("voice", VoiceBackend?.Name ?? "none");
            Line("desktop", $"available={DesktopAvailable} running={DesktopRunning} restart needed={RestartNeeded} version={(_desktop as DesktopBackend)?.AppVersion ?? "unknown"}");
            if (_desktop is DesktopBackend dw && DesktopRunning) Line("desktop window", dw.Desktop.WindowReport());
            Line("web", $"available={_web?.Available} logged in={LoggedIn} webview2={WebView2Version()}");
            if (_webAudio != null) Line("web audio", _webAudio);
            if (_webMemory != null) Line("web memory", _webMemory);
            if (WebBlocked) Line("web blocked", _cover);
            Line("accounts", AccountsMatch ? "match" : AccountsDiffer ? "differ" : "unknown");
            Line("can type", CanType);
            foreach (var b in new[] { _desktop, _web }.Where(x => x != null)) Line("caps " + b.Name, b.Caps);
            Line("healthy", Healthy); Line("health", HealthMessage == "" ? "ok" : HealthMessage);
            Line("open", OpenConversation ?? OpenForum ?? "none");
            Line("rows shown", Messages.Count + (MessagesLive ? " live" : " stored"));
            Line("last command", BridgeLog.Command(LastCommand) + " → " + LastResult);
            Line("history db", _cache?.Path ?? "none");
            return s.ToString();
        }
        /// <summary>The real build (Environment.OSVersion answers 6.2 to an app without a Windows 10 manifest, Playnite's plugins included).</summary>
        private static string WindowsVersion()
        {
            try
            {
                using (var k = Microsoft.Win32.Registry.LocalMachine.OpenSubKey(@"SOFTWARE\Microsoft\Windows NT\CurrentVersion"))
                    return $"{k?.GetValue("ProductName")} {k?.GetValue("DisplayVersion")} build {k?.GetValue("CurrentBuild")}.{k?.GetValue("UBR")}";
            }
            catch { return Environment.OSVersion.VersionString; }
        }
        private static string WebView2Version() { try { return Microsoft.Web.WebView2.Core.CoreWebView2Environment.GetAvailableBrowserVersionString(); } catch (Exception ex) { return "none (" + ex.GetType().Name + ")"; } }
    }
}

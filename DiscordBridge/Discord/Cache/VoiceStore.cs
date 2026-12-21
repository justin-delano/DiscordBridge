using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;
using Newtonsoft.Json.Linq;

namespace DiscordBridge
{
    /// <summary>Discord's voice settings as the client stored them; levels 0–100 as Playnite shows them.</summary>
    public sealed class VoiceSettings
    {
        public string InputDeviceId { get; set; }
        public string OutputDeviceId { get; set; }
        public string VideoDeviceId { get; set; }
        public int? InputVolume { get; set; }
        public int? OutputVolume { get; set; }
        /// <summary>People you muted for yourself (user ids).</summary>
        public HashSet<string> LocalMutes { get; set; } = new HashSet<string>();
        /// <summary>Per-person volume by user id, 0–100 (the app's 0–200 slider halved; the web's runs 0–100); absent = Discord's default.</summary>
        public Dictionary<string, int> LocalVolumes { get; set; } = new Dictionary<string, int>();
        /// <summary>The level an absent entry stands for: amplitude 100 = the app's 100 of 200 (50 here), the web's 100 of 100.</summary>
        public int DefaultUserVolume { get; set; } = 50;

        /// <summary>`MediaEngineStore` JSON, context `default` (`stream` is Go Live's). Volumes are stored as amplitude (100 = 0 dB): Discord
        /// Desktop's output slider at 200 stored 199.53 = +6 dB. The app's output slider runs 0–200, halved to 0–100 like every other level.
        /// `localVolumes` {userId: amplitude} hold the same scale (199.53 seen = the app's user slider at 200); the web's user slider runs 0–100 (no boost).</summary>
        public static VoiceSettings Parse(string json, bool desktop)
        {
            if (string.IsNullOrEmpty(json)) return null;
            var d = JObject.Parse(json)["default"] as JObject; if (d == null) return null;
            int? Num(JToken v, double max) => v?.Type is JTokenType t && (t == JTokenType.Float || t == JTokenType.Integer) ? (int?)Math.Min(100, Math.Round(Perceptual((double)v) * 100 / max)) : null;
            var s = new VoiceSettings
            {
                InputDeviceId = (string)d["inputDeviceId"], OutputDeviceId = (string)d["outputDeviceId"], VideoDeviceId = (string)d["videoDeviceId"],
                InputVolume = Num(d["inputVolume"], 100), OutputVolume = Num(d["outputVolume"], desktop ? 200 : 100), DefaultUserVolume = desktop ? 50 : 100,
            };
            if (d["localMutes"] is JObject mutes) foreach (var p in mutes.Properties()) if (p.Value.Type == JTokenType.Boolean && (bool)p.Value) s.LocalMutes.Add(p.Name);
            if (d["localVolumes"] is JObject vols)
                foreach (var p in vols.Properties()) if (p.Value.Type == JTokenType.Float || p.Value.Type == JTokenType.Integer) s.LocalVolumes[p.Name] = (int)Math.Min(100, Math.Round(Math.Round(UserSlider((double)p.Value)) * 100 / (desktop ? 200 : 100)));   // as Discord's own readback rounds a whole slider step
            return s;
        }
        /// <summary>Discord's user-volume slider position (0–200) for a stored amplitude. Above 0 dB +6 dB per 100 like the output slider; below,
        /// amplitude = 100·(s/100)^2.8, s a whole step (Discord Desktop: 16 → 0.591, 66 → 31.24, 79 → 51.68; web: 50 → 14.36).</summary>
        public static double UserSlider(double amplitude) => amplitude <= 0 ? 0 : amplitude >= 100 ? Perceptual(amplitude) : 100 * Math.Pow(amplitude / 100, 1 / 2.8);
        /// <summary>A person's level as the plugin shows it: stored, else Discord's default.</summary>
        public int VolumeOf(string userId) => userId != null && LocalVolumes.TryGetValue(userId, out var v) ? v : DefaultUserVolume;
        /// <summary>Discord's slider position for a stored amplitude: +6 dB per 100 above 0 dB (measured at 200); below, 50 dB down to 0 (**spike**).</summary>
        public static double Perceptual(double amplitude)
        {
            if (amplitude <= 0) return 0;
            var db = 20 * Math.Log10(amplitude / 100);
            return db > 0 ? 100 * (1 + db / 6) : Math.Max(0, 100 * (1 + db / 50));
        }
        public override string ToString() => $"in {InputVolume} {InputDeviceId} · out {OutputVolume} {OutputDeviceId} · video {VideoDeviceId}";
    }

    /// <summary>
    /// Watches the voice tier's Local Storage for Discord's `MediaEngineStore` (a level or device changed in Discord itself): no UI touched, no
    /// focus, like <see cref="ChromiumCache"/>. Chromium commits Local Storage in batches, so a change arrives a few seconds after it was made.
    /// Inert until the host sets the directories (tests never do).
    /// </summary>
    public sealed class VoiceStore
    {
        public static readonly VoiceStore Shared = new VoiceStore();
        public static string DesktopDir => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "discord", "Local Storage", "leveldb");
        public static string WebViewDir(string userDataFolder) => Path.Combine(userDataFolder, "EBWebView", "Default", "Local Storage", "leveldb");

        public string Desktop { get; set; }
        public string Web { get; set; }
        public Action<string> Log { get; set; }
        /// <summary>Raised on a thread-pool thread with what Discord stored, whenever it differs from the last one read.</summary>
        public event Action<VoiceSettings> Changed;
        public VoiceSettings Current { get; private set; }

        private readonly object _lock = new object();
        private FileSystemWatcher _watcher; private bool? _desktop; private string _last;
        private Timer _quiet;

        /// <summary>Watch the tier carrying voice; a switch reads the new tier's store at once. Called every poll: cheap when nothing changes.</summary>
        public void Follow(bool desktop)
        {
            try { Watch(desktop); } catch (Exception ex) { Log?.Invoke("voice store: " + ex.Message); }   // never breaks the poll that calls it
        }
        private void Watch(bool desktop)
        {
            lock (_lock)
            {
                if (_desktop == desktop && _watcher != null) return;
                var dir = desktop ? Desktop : Web; if (dir == null || !Directory.Exists(dir)) return;
                _watcher?.Dispose(); _desktop = desktop; _last = null;
                _quiet = _quiet ?? new Timer(_ => Read());
                _watcher = new FileSystemWatcher(dir) { NotifyFilter = NotifyFilters.LastWrite | NotifyFilters.FileName | NotifyFilters.Size };
                FileSystemEventHandler on = (s, e) => _quiet.Change(300, Timeout.Infinite);   // a commit writes several files: read once they went quiet
                _watcher.Changed += on; _watcher.Created += on; _watcher.Renamed += (s, e) => on(s, e);
                _watcher.EnableRaisingEvents = true;
                Log?.Invoke("voice store: watching " + (desktop ? "Discord Desktop" : "the web session"));
            }
            ThreadPool.QueueUserWorkItem(_ => Read());
        }

        private void Read()
        {
            string dir; bool desktop;
            lock (_lock) { if (_desktop == null) return; desktop = _desktop.Value; dir = desktop ? Desktop : Web; }
            try
            {
                var json = LocalStorage.Read(dir, "https://discord.com", "MediaEngineStore");
                VoiceSettings s;
                lock (_lock) { if (_desktop != desktop || json == null || json == _last) return; _last = json; Current = s = VoiceSettings.Parse(json, desktop); }
                if (s == null) return;
                Log?.Invoke("voice store: " + s);
                Changed?.Invoke(s);
            }
            catch (Exception ex) { Log?.Invoke("voice store: " + ex.Message); }
        }
    }
}

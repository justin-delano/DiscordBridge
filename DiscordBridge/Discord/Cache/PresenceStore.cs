using System;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using Newtonsoft.Json.Linq;

namespace DiscordBridge
{
    /// <summary>Your own presence as Discord stored it: status code and custom status.</summary>
    public sealed class Presence
    {
        /// <summary>online | idle | dnd | invisible; "" when the settings hold none.</summary>
        public string Status { get; set; } = "";
        /// <summary>The custom status text, "" when none (or expired).</summary>
        public string Text { get; set; } = "";
        /// <summary>The custom status emoji: the character for a standard one, the name for a server emoji (EmojiId set), "" when none.</summary>
        public string EmojiName { get; set; } = "";
        public string EmojiId { get; set; }
        /// <summary>When Discord clears the custom status (unix ms), 0 = never.</summary>
        public long ExpiresAtMs { get; set; }
        /// <summary>The settings' data version (field 1 → 3): the server raises it by one per change, so it orders writes; 0 = none stored.</summary>
        public long Version { get; set; }

        /// <summary>
        /// PreloadedUserSettings (base64 in Local Storage `UserSettingsProtoStore-Cache` → `_state["1"].proto`), field 11 = status settings:
        /// 1 status (StringValue: online|idle|dnd|invisible), 2 custom status {1 text, 2 emoji_id fixed64, 3 emoji_name, 4 expires_at_ms fixed64,
        /// 5 created_at_ms}. An expired custom status reads as none (Discord clears it then). Null when the settings carry no field 11.
        /// </summary>
        public static Presence FromSettings(byte[] settings, long nowMs)
        {
            var st = GuildFolders.Fields(settings).Where(f => f.No == 11 && f.Bytes != null).Select(f => f.Bytes).LastOrDefault(); if (st == null) return null;
            var p = new Presence();
            var ver = GuildFolders.Fields(settings).Where(f => f.No == 1 && f.Bytes != null).Select(f => f.Bytes).FirstOrDefault();
            if (ver != null) p.Version = (long)(GuildFolders.Fields(ver).Where(f => f.No == 3 && f.Varint.HasValue).Select(f => f.Varint).FirstOrDefault() ?? 0);
            foreach (var f in GuildFolders.Fields(st))
            {
                if (f.No == 1 && f.Bytes != null) p.Status = Str(GuildFolders.Fields(f.Bytes).Where(v => v.No == 1).Select(v => v.Bytes).FirstOrDefault());
                else if (f.No == 2 && f.Bytes != null)
                    foreach (var c in GuildFolders.Fields(f.Bytes))
                        if (c.No == 1) p.Text = Str(c.Bytes);
                        else if (c.No == 2 && c.Fixed.HasValue && c.Fixed.Value != 0) p.EmojiId = c.Fixed.Value.ToString();
                        else if (c.No == 3) p.EmojiName = Str(c.Bytes);
                        else if (c.No == 4 && c.Fixed.HasValue) p.ExpiresAtMs = (long)c.Fixed.Value;
            }
            if (p.ExpiresAtMs > 0 && p.ExpiresAtMs <= nowMs) { p.Text = ""; p.EmojiName = ""; p.EmojiId = null; }
            if (p.Status != "online" && p.Status != "idle" && p.Status != "dnd" && p.Status != "invisible") p.Status = "";   // the known set only
            return p;
        }
        private static string Str(byte[] b) => b == null ? "" : Encoding.UTF8.GetString(b);

        public static Presence Parse(string json, long nowMs)
        {
            if (string.IsNullOrEmpty(json)) return null;
            try
            {
                var b64 = (string)JObject.Parse(json)["_state"]?["1"]?["proto"]; if (string.IsNullOrEmpty(b64)) return null;
                return FromSettings(Convert.FromBase64String(b64), nowMs);
            }
            catch (Exception e) when (e is FormatException || e is Newtonsoft.Json.JsonException || e is ArgumentOutOfRangeException || e is IndexOutOfRangeException) { return null; }
        }

        public bool SameAs(Presence o) => o != null && Status == o.Status && Text == o.Text && EmojiName == o.EmojiName && EmojiId == o.EmojiId;
        public override string ToString() => $"{(Status == "" ? "?" : Status)}" + (Text != "" || EmojiName != "" ? $" · {EmojiName}{(EmojiId != null ? "(" + EmojiId + ")" : "")} {Text}".TrimEnd() : "") + (ExpiresAtMs > 0 ? $" until {ExpiresAtMs}" : "");
        internal string LogSummary => $"{Status} custom={BridgeLog.Text(Text)} emoji={EmojiId ?? BridgeLog.Text(EmojiName)} version={Version}";
    }

    /// <summary>
    /// Watches the data tier's Local Storage for your status and custom status (`UserSettingsProtoStore-Cache`, field 11): no UI touched, no focus,
    /// one source for both tiers (the web user panel's status mask turns into generated ids once the status changes live; Discord Desktop's UIA
    /// has the status only as a localized word). Chromium commits Local Storage in batches: Discord Desktop's change arrived ~6 s after it was
    /// made, the web session's ~19 s. Inert until the host sets the directories (tests never do).
    /// </summary>
    public sealed class PresenceStore
    {
        public static readonly PresenceStore Shared = new PresenceStore();

        public string Desktop { get; set; }
        public string Web { get; set; }
        public Action<string> Log { get; set; }
        /// <summary>Raised on a thread-pool thread with what Discord stored, whenever it differs from the last one read.</summary>
        public event Action<Presence> Changed;
        public Presence Current { get; private set; }
        /// <summary>Raised on a thread-pool thread with the same store's favorites and frequently used lists (`_state["2"]`), whenever they change.</summary>
        public event Action<Frecency> FrecencyChanged;
        public Frecency CurrentFrecency { get; private set; }

        private readonly object _lock = new object();
        private FileSystemWatcher _watcher; private bool? _desktop; private string _last, _lastFrecency;
        private Timer _quiet;

        /// <summary>Watch the tier the lists come from; a switch reads the new tier's store at once. Called every poll: cheap when nothing changes.</summary>
        public void Follow(bool desktop)
        {
            try { Watch(desktop); } catch (Exception ex) { Log?.Invoke("presence store: " + ex.Message); }   // never breaks the poll that calls it
        }
        private void Watch(bool desktop)
        {
            lock (_lock)
            {
                if (_desktop == desktop && _watcher != null) return;
                var dir = desktop ? Desktop : Web; if (dir == null || !Directory.Exists(dir)) return;
                _watcher?.Dispose(); _desktop = desktop; _last = null; _lastFrecency = null;
                _quiet = _quiet ?? new Timer(_ => Read());
                _watcher = new FileSystemWatcher(dir) { NotifyFilter = NotifyFilters.LastWrite | NotifyFilters.FileName | NotifyFilters.Size };
                FileSystemEventHandler on = (s, e) => _quiet.Change(300, Timeout.Infinite);   // a commit writes several files: read once they went quiet
                _watcher.Changed += on; _watcher.Created += on; _watcher.Renamed += (s, e) => on(s, e);
                _watcher.EnableRaisingEvents = true;
                Log?.Invoke("presence store: watching " + (desktop ? "Discord Desktop" : "the web session"));
            }
            ThreadPool.QueueUserWorkItem(_ => Read());
        }

        private void Read()
        {
            string dir; bool desktop;
            lock (_lock) { if (_desktop == null) return; desktop = _desktop.Value; dir = desktop ? Desktop : Web; }
            try
            {
                var json = LocalStorage.Read(dir, "https://discord.com", "UserSettingsProtoStore-Cache");
                Frecency fr = null;
                lock (_lock)
                {
                    var f = _desktop == desktop && json != null ? Frecency.Parse(json) ?? new Frecency() : null;   // none stored = none shown (a tier switch never keeps the other account's)
                    if (f != null && f.Signature != _lastFrecency) { _lastFrecency = f.Signature; CurrentFrecency = fr = f; }
                }
                if (fr != null)
                {
                    Log?.Invoke($"settings store: favorites {fr.FavoriteEmojis.Count} emojis, {fr.FavoriteStickers.Count} stickers, {fr.FavoriteGifs.Count} GIFs; frequent {fr.FrequentEmojis.Count} emojis, {fr.FrequentStickers.Count} stickers");
                    FrecencyChanged?.Invoke(fr);
                }
                Presence p;
                lock (_lock)
                {
                    if (_desktop != desktop || json == null) return;
                    p = Presence.Parse(json, DateTimeOffset.UtcNow.ToUnixTimeMilliseconds()); if (p == null) return;
                    var key = p.ToString(); if (key == _last) return; _last = key; Current = p;
                }
                Log?.Invoke("presence store: " + p.LogSummary);
                Changed?.Invoke(p);
            }
            catch (Exception ex) { Log?.Invoke("presence store: " + ex.Message); }
        }
    }
}

using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;

namespace DiscordBridge
{
    public sealed partial class BridgeViewModel
    {
        /// <summary>The soundboard's cells as Discord's picker lists them (sections in its order), or those whose name or section holds `SoundSearch`.</summary>
        public BulkCollection<SoundInfo> Sounds { get; } = new BulkCollection<SoundInfo>();
        private List<SoundInfo> _sounds = new List<SoundInfo>();
        private DateTime _soundsAt = DateTime.MinValue;   // the last live read
        private string _soundsAccount;   // whose they are: the voice tier's account (Web mode after the app: the web account's picker, not the app's)

        private string _soundSearch = "";
        public string SoundSearch { get { return _soundSearch; } set { _soundSearch = value ?? ""; N(); AfterTyping(nameof(SoundSearch), FilterSounds, now: _soundSearch.Length == 0); } }

        private int? _soundboardVolume;
        /// <summary>Discord's Soundboard Volume, 0–100 (the picker's volume menu); null until read.</summary>
        public int? SoundboardVolume { get { return _soundboardVolume; } private set { if (_soundboardVolume == value) return; _soundboardVolume = value; N(); } }

        /// <summary>
        /// voice.sounds (whenever the soundboard is shown): this account's last read, else Discord's own sounds from the HTTP cache, at once; then
        /// the voice tier's picker read while in voice (Discord offers the soundboard only there), at most every `Consts.SoundsMinutes`. An empty read keeps what is stored.
        /// </summary>
        private async Task ListSoundsAsync(IDiscordBackend b)
        {
            var account = AccountOf(b) ?? b.Name;
            if (account != _soundsAccount) { _soundsAccount = account; _sounds = new List<SoundInfo>(); _soundsAt = DateTime.MinValue; }
            if (_sounds.Count == 0)
            {
                _sounds = Cached<SoundInfo>(b, "sounds");
                if (_sounds.Count == 0) _sounds = await Task.Run(() => CachedSounds());
            }
            FilterSounds();
            if (!b.Has(Caps.Soundboard)) { Status = Unsupported(F("LOCDiscordBridge_Msg_NotAvailableOn", "voice.sounds", b.Name)); return; }
            if (!Voice.Connected || DateTime.UtcNow - _soundsAt < TimeSpan.FromMinutes(DiscordBridgePlugin.Consts.SoundsMinutes)) return;
            var live = await b.SoundsAsync();
            if (live == null || live.Count == 0) return;
            _soundsAt = DateTime.UtcNow; _sounds = live;
            if (_cache != null) Save(b, "sounds", live, s => s.Key);
            FilterSounds();
        }

        /// <summary>The HTTP cache's sounds under Discord's own section name and each server's.</summary>
        private List<SoundInfo> CachedSounds()
        {
            var own = L("LOCDiscordBridge_Noun_DiscordSounds");
            var list = ChromiumCache.Shared.Sounds();
            foreach (var s in list) s.Section = s.ServerId == null ? own : ServerName(s.ServerId) ?? s.ServerId;
            return list;
        }

        private void FilterSounds()
        {
            var q = _soundSearch.Trim();
            var shown = q.Length == 0 ? _sounds
                : _sounds.Where(s => (s.Name ?? "").IndexOf(q, StringComparison.CurrentCultureIgnoreCase) >= 0 || (s.Section ?? "").IndexOf(q, StringComparison.CurrentCultureIgnoreCase) >= 0)
                         .GroupBy(s => s.Id).Select(g => g.First())   // a search lists each sound once (Favorites repeat them)
                         .OrderBy(s => (s.Name ?? "").StartsWith(q, StringComparison.CurrentCultureIgnoreCase) ? 0 : 1).ToList();
            Sounds.Show(shown);
        }

        /// <summary>voice.sound:&lt;id&gt; — Discord plays it in the call through its own picker (exact id; a locked one is refused here).</summary>
        private async Task PlaySoundAsync(IDiscordBackend b, string id)
        {
            if (!b.Has(Caps.Soundboard)) { Status = Unsupported(F("LOCDiscordBridge_Msg_NotAvailableOn", "voice.sound", b.Name)); return; }
            if (!Voice.Connected) { Status = Refused(L("LOCDiscordBridge_Msg_SoundNeedsVoice")); return; }
            var known = (AccountOf(b) ?? b.Name) == _soundsAccount ? _sounds : new List<SoundInfo>();   // another account's picker says nothing about this one's
            var s = known.FirstOrDefault(x => x.Id == id) ?? (id.All(char.IsDigit) ? new SoundInfo { Id = id, Name = id } : null);
            if (s == null) { Status = NotFound("Sound", id); return; }
            // Favorites and Frequently Used show a sound unmarked that its own server's section marks locked
            if (known.Any(x => x.Id == id && x.Locked)) { Status = Refused(F("LOCDiscordBridge_Msg_SoundLocked", s.Name)); return; }
            var code = Unquote(await b.PlaySoundAsync(s));
            Status = code == "not-in-voice" ? Refused(L("LOCDiscordBridge_Msg_SoundNeedsVoice"))
                   : code == "sound-locked" ? Refused(F("LOCDiscordBridge_Msg_SoundLocked", s.Name))
                   : code == "sound-not-found" ? NotFound("Sound", s.Name)
                   : Succeeded(code) ? F("LOCDiscordBridge_Msg_SoundPlayed", s.Text) : Reply(code);
        }

        /// <summary>audio.soundboardvolume[:n|+n|-n] — Discord's Soundboard Volume read, or set to n / moved by n (0–100).</summary>
        private async Task SoundboardVolumeAsync(IDiscordBackend b, string arg)
        {
            if (!b.Has(Caps.Soundboard)) { Status = Unsupported(F("LOCDiscordBridge_Msg_NotAvailableOn", "audio.soundboardvolume", b.Name)); return; }
            if (!Voice.Connected) { Status = Refused(L("LOCDiscordBridge_Msg_SoundNeedsVoice")); return; }
            int? target = null;
            if (arg != "")
            {
                if (!int.TryParse(arg, out var n)) { Status = Failed("audio.soundboardvolume needs 0-100, +n or -n"); return; }
                if (arg[0] == '+' || arg[0] == '-') { var cur = SoundboardVolume ?? await b.SoundboardVolumeAsync(null) ?? 100; target = cur + n; } else target = n;
                target = Math.Max(0, Math.Min(100, target.Value));
            }
            var v = await b.SoundboardVolumeAsync(target);
            if (v != null) SoundboardVolume = v;
            Status = v == null ? Failed(L("LOCDiscordBridge_Msg_VolumeUnavailable")) : F("LOCDiscordBridge_Msg_Volume", Noun("Soundboard"), v);
        }

        /// <summary>The voice effect Discord draws on this person's call view tile (VoiceState.Effects: by tile username = their name or user id).</summary>
        private void StampEffect(VoiceUser u)
        {
            string emoji = null; var on = false; var mine = AccountOf(VoiceBackend);
            // your own tile names your username, your row your server nickname
            foreach (var e in Voice.Effects ?? new Dictionary<string, string>())
                if (e.Key == u.Name || u.UserId != null && IdOfUsername(e.Key) == u.UserId || e.Key == mine && IsMe(u.Name, u.UserId, ConnectedChannel?.GuildId))
                { on = true; emoji = e.Value; break; }
            u.Effect = on; u.EffectEmoji = on ? emoji : null;
        }
    }
}

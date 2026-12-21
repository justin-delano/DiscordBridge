using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;

namespace DiscordBridge
{
    /// <summary>
    /// Your own Mute and User Volume of one person in the call / voice channel you are in (Discord's right-click menu on them). Shown state comes
    /// from what Discord stores (`MediaEngineStore` localMutes / localVolumes by user id, VoiceStore), a person without a known id from their
    /// menu once it was read. Changes show at once; what Discord's menu read back stays until the store agrees or shows a change made in
    /// Discord itself; a refusal undoes them.
    /// </summary>
    public sealed partial class BridgeViewModel
    {
        /// <summary>
        /// What Discord's menu last read back for a person (by user id) while the store still says otherwise. Discord Desktop's Local Storage
        /// went minutes without a commit after a change, also after leaving the call: an 8 s hold painted the old level back (a user had to
        /// leave and rejoin per change). The store wins once it holds the read-back, or a value off its baseline the plugin never set.
        /// </summary>
        private sealed class UserVoiceHold
        {
            public bool Muted; public int? Volume;
            public bool BaseMuted; public int BaseVolume;   // the store at the first set
            public readonly HashSet<bool> Mutes = new HashSet<bool>(); public readonly HashSet<int> Volumes = new HashSet<int>();   // every value set or read back
            public bool Agrees(bool muted, int volume) => muted == Muted && (Volume == null || Math.Abs(volume - Volume.Value) <= 2);
            public bool Ours(bool muted, int volume) => (muted == BaseMuted || Mutes.Contains(muted)) && (volume == BaseVolume || Volumes.Any(v => Math.Abs(volume - v) <= 2));
        }
        private readonly Dictionary<string, UserVoiceHold> _userVoiceHold = new Dictionary<string, UserVoiceHold>();
        /// <summary>What Discord stored, as last handed to ApplyVoiceSettings (the voice tier's store), else the store's current read.</summary>
        private VoiceSettings StoredVoice => _storedVoice ?? VoiceStore.Shared.Current;
        private VoiceSettings _storedVoice;

        /// <summary>What Discord stores for this row's person, else what their menu read back while the store lags; rows without a user id keep what they show.</summary>
        private void StampUserVoice(VoiceUser u, VoiceSettings s)
        {
            u.Other = !string.IsNullOrEmpty(u.Name) && !IsMe(u.Name, u.UserId, ConnectedChannel?.GuildId);   // a voice room shows your server nickname (BridgeViewModel.Me.cs)
            if (!u.Other) { u.LocalMuted = null; u.Volume = null; return; }   // a mode switch can make the other row you
            if (u.UserId == null) return;
            if (_userVoiceHold.TryGetValue(u.UserId, out var h))
            {
                if (s == null || !h.Agrees(s.LocalMutes.Contains(u.UserId), s.VolumeOf(u.UserId)) && h.Ours(s.LocalMutes.Contains(u.UserId), s.VolumeOf(u.UserId)))
                { u.LocalMuted = h.Muted; if (h.Volume != null) u.Volume = h.Volume; return; }
                _userVoiceHold.Remove(u.UserId);
            }
            if (s == null) return;
            u.LocalMuted = s.LocalMutes.Contains(u.UserId); u.Volume = s.VolumeOf(u.UserId);
        }

        /// <summary>Discord's menu read back <paramref name="r"/> for this person after the plugin set <paramref name="mute"/> / <paramref name="volume"/> (both null = a read).</summary>
        private void HoldUserVoice(string userId, bool? mute, int? volume, UserVoiceState r)
        {
            if (userId == null) return;
            var s = StoredVoice;
            if (!_userVoiceHold.TryGetValue(userId, out var h))
            {
                if (s != null && mute == null && volume == null && (r.Volume == null || Math.Abs(s.VolumeOf(userId) - r.Volume.Value) <= 2) && s.LocalMutes.Contains(userId) == r.Muted) return;   // a read the store already agrees with
                h = _userVoiceHold[userId] = new UserVoiceHold { BaseMuted = s != null && s.LocalMutes.Contains(userId), BaseVolume = s?.VolumeOf(userId) ?? -100 };
            }
            if (mute != null) h.Mutes.Add(mute.Value); if (volume != null) h.Volumes.Add(volume.Value);
            h.Muted = r.Muted; h.Mutes.Add(r.Muted);
            if (r.Volume != null) { h.Volume = r.Volume; h.Volumes.Add(r.Volume.Value); }
        }

        /// <summary>A volume drag queued a command per step, each a ~2.8 s desktop menu round (a user's log: the last value landed 20 s late):
        /// the newest waiting value for a person cancels the older waiting one, which ends "superseded (never started)". A running one is never cut.</summary>
        private readonly Dictionary<string, System.Threading.CancellationTokenSource> _volumeWaiting = new Dictionary<string, System.Threading.CancellationTokenSource>();
        /// <returns>the person this waiting command holds the slot for, else null</returns>
        private string WaitForNewerVolume(string verb, string arg, System.Threading.CancellationTokenSource own)
        {
            if (verb != "voice.uservolume") return null;
            var bar = arg.LastIndexOf('|'); if (bar <= 0 || bar == arg.Length - 1) return null;   // a bare read is never superseded
            if (arg[bar + 1] == '+' || arg[bar + 1] == '-') return null;   // steps add up: each one counts
            var name = arg.Substring(0, bar);
            System.Threading.CancellationTokenSource older;
            lock (_volumeWaiting) { _volumeWaiting.TryGetValue(name, out older); _volumeWaiting[name] = own; }
            older?.Cancel();
            return name;
        }
        private void StopWaitingVolume(string name, System.Threading.CancellationTokenSource own)
        {
            if (name == null) return;
            lock (_volumeWaiting) if (_volumeWaiting.TryGetValue(name, out var c) && c == own) _volumeWaiting.Remove(name);
        }

        /// <summary>voice.usermute:&lt;name&gt;[|on|off] (bare = flip) · voice.uservolume:&lt;name&gt;[|n|+n|-n] (bare = read).</summary>
        private async Task<bool> DispatchUserVoiceAsync(IDiscordBackend b, string verb, string arg)
        {
            if (verb != "voice.usermute" && verb != "voice.uservolume") return false;
            if (!b.Has(Caps.UserVoice)) { Status = Unsupported(F("LOCDiscordBridge_Msg_NotAvailableOn", verb, b.Name)); return true; }
            var name = arg; var value = "";
            var bar = arg.LastIndexOf('|'); if (bar >= 0) { name = arg.Substring(0, bar); value = arg.Substring(bar + 1).Trim(); }
            if (name.Length == 0) { Status = Failed(verb + " needs a name"); return true; }
            var row = VoiceUsers.FirstOrDefault(u => u.Name == name);
            if (IsMe(name, row?.UserId, ConnectedChannel?.GuildId)) { Status = Refused(L("LOCDiscordBridge_Msg_UserVoiceSelf")); return true; }
            bool? mute = null; int? volume = null;
            if (verb == "voice.usermute") mute = value == "on" ? true : value == "off" ? false : !(row?.LocalMuted ?? false);
            else if (value.Length > 0 && int.TryParse(value, out var n))
                volume = Math.Max(0, Math.Min(100, value[0] == '+' || value[0] == '-' ? (row?.Volume ?? 50) + n : n));
            else if (value.Length > 0) { Status = Failed(verb + " needs <name>|<0-100|+n|-n>"); return true; }

            var before = row == null ? null : new UserVoiceState { Muted = row.LocalMuted ?? false, Volume = row.Volume };
            if (row != null) { if (mute != null) row.LocalMuted = mute; if (volume != null) row.Volume = volume; }   // shows at once; a desktop menu round takes ~1–2 s
            // not in your call: a sidebar occupant, whose room's row the backend scrolls in (one room so listing them, else none)
            var rooms = row != null ? new List<ChannelInfo>() : _allChannels.Where(c => c.IsVoice && c.Users != null && c.Users.Any(u => u.Name == name)).Take(2).ToList();
            var r = await b.UserVoiceAsync(name, row?.UserId, mute, volume, rooms.Count == 1 ? rooms[0] : null);
            if (r == null)
            {
                if (row != null && before != null) { row.LocalMuted = before.Muted; row.Volume = before.Volume; }
                Status = Failed(F("LOCDiscordBridge_Msg_UserVoiceNotFound", name)); return true;
            }
            HoldUserVoice(row?.UserId ?? (rooms.Count == 1 ? rooms[0].Users.FirstOrDefault(u => u.Name == name)?.UserId : null), mute, volume, r);
            if (row != null) { row.LocalMuted = r.Muted; if (r.Volume != null) row.Volume = r.Volume; }
            var ok = (mute == null || r.Muted == mute) && (volume == null || r.Volume == null || Math.Abs(r.Volume.Value - volume.Value) <= 2);
            var said = verb == "voice.usermute" ? F(r.Muted ? "LOCDiscordBridge_Msg_UserMuted" : "LOCDiscordBridge_Msg_UserUnmuted", name) : F("LOCDiscordBridge_Msg_UserVolume", name, r.Volume);
            Status = ok ? said : Failed(said);
            return true;
        }
    }
}

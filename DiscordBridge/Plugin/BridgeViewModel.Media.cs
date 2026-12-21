using System;
using System.Globalization;
using System.Linq;
using System.Threading.Tasks;

namespace DiscordBridge
{
    public partial class BridgeViewModel
    {
        private IMediaPlayer _player;
        /// <summary>The plugin's own video player (`MediaPlayer`; tests a fake). Null: `media.play` answers `no-player`.</summary>
        public IMediaPlayer Player
        {
            get => _player;
            set { if (_player != null) _player.Changed -= MediaChanged; _player = value; if (_player != null) _player.Changed += MediaChanged; N(nameof(CanRecordVoice)); }
        }
        private MediaPlayback _playing;
        /// <summary>The video playing inline (a message's video attachment or YouTube embed), its picture and state; null when none.</summary>
        public MediaPlayback PlayingMedia { get => _playing; private set { if (ReferenceEquals(_playing, value)) return; _playing = value; N(nameof(PlayingMedia)); N(nameof(IsMediaPlaying)); } }
        public bool IsMediaPlaying => _playing != null;
        private string _playMessage, _playSlot;   // the message and "a<n>" / "e<n>" the playing item sits at: rows are swapped by reads, the item follows
        private int _mediaVolume = 100; private bool _mediaMuted; private double _mediaRate = 1;

        /// <summary>media.play:&lt;message&gt;|a&lt;n&gt; (attachment n) or e&lt;n&gt; (embed n) | media.pause | media.resume | media.toggle | media.seek:&lt;s&gt; | media.volume:&lt;0-100&gt; | media.mute[:on|off] | media.fullscreen[:on|off] | media.rate[:&lt;x&gt;] (bare: Discord's next voice-message speed) | media.stop.</summary>
        private async Task<string> MediaAsync(string verb, string arg)
        {
            var pb = _playing;
            switch (verb)
            {
                case "media.play": return await PlayAsync(arg);
                case "media.stop": StopMedia(); return "ok";
                case "media.pause": if (pb == null) return "nothing-playing"; _player.Pause(); return "ok";
                case "media.resume": if (pb == null) return "nothing-playing"; _player.Resume(); return "ok";
                case "media.toggle": if (pb == null) return "nothing-playing"; if (pb.Paused) _player.Resume(); else _player.Pause(); return "ok";
                case "media.seek":
                    if (pb == null) return "nothing-playing";
                    if (!double.TryParse(arg, NumberStyles.Float, CultureInfo.InvariantCulture, out var s) || s < 0) return "usage: media.seek:<seconds>";
                    _player.Seek(pb.Duration > 0 ? Math.Min(s, pb.Duration) : s); return "ok";
                case "media.volume":
                    if (!int.TryParse(arg, out var v)) return "usage: media.volume:<0-100>";
                    _mediaVolume = Math.Max(0, Math.Min(100, v)); if (pb != null) pb.Volume = _mediaVolume; return "ok";
                case "media.fullscreen":
                    if (pb == null) return "nothing-playing";
                    var full = arg == "on" || arg != "off" && !pb.Fullscreen;
                    if (full == pb.Fullscreen) return "ok";
                    pb.Fullscreen = full; if (!full) _player.Resize(0, 0);
                    MediaFullscreenChanged?.Invoke(full); return "ok";
                case "media.rate":
                    double r;
                    if (string.IsNullOrEmpty(arg)) r = MediaPlayback.NextRate(pb?.Rate ?? _mediaRate);
                    else if (!double.TryParse(arg, NumberStyles.Float, CultureInfo.InvariantCulture, out r) || r < 0.25 || r > 4) return "usage: media.rate[:<0.25-4>]";
                    _mediaRate = r; if (pb != null) { pb.Rate = r; _player?.SetRate(r); }
                    return "ok";
                case "media.mute":
                    _mediaMuted = arg == "on" || arg != "off" && !_mediaMuted;
                    if (pb != null) { pb.Muted = _mediaMuted; _player.SetMuted(_mediaMuted); }
                    return "ok";
            }
            return "unknown: " + verb;
        }

        private async Task<string> PlayAsync(string arg)
        {
            var bar = arg.IndexOf('|'); if (bar <= 0) return "usage: media.play:<message>|a<n>|e<n>";
            var mid = arg.Substring(0, bar); var slot = arg.Substring(bar + 1);
            var source = SourceAt(mid, slot, out var item);
            if (item == null) return "not-found";
            if (source == null) return "not-playable";
            if (_player == null) { Status = L("LOCDiscordBridge_Msg_MediaUnavailable"); return "no-player"; }
            if (mid == _playMessage && slot == _playSlot && _playing != null) { if (_playing.Paused) _player.Resume(); return "ok"; }
            StopMedia(keepPlayer: true);
            var pb = new MediaPlayback { Muted = _mediaMuted };
            pb.Volume = _mediaVolume;
            pb.Seeker = s => _player?.Seek(s);
            pb.Leveler = v => { _mediaVolume = v; _player?.SetVolume(v); };
            _playMessage = mid; _playSlot = slot; PlayingMedia = pb; Show(item);
            if (await _player.PlayAsync(source, 0, _mediaVolume, _mediaMuted))
            {
                if (item is AttachmentInfo a && a.IsAudio)
                {
                    pb.Rate = _mediaRate; _player.SetRate(_mediaRate);   // Discord keeps one voice-message speed too
                    if (a.Voice && string.IsNullOrEmpty(a.Waveform)) _player.Peaks(a.Url, WavePeaks);
                }
                return "ok";
            }
            StopMedia(); Status = L("LOCDiscordBridge_Msg_MediaUnavailable"); return "player-failed";
        }

        /// <summary>Bars the player measures when no read carried Discord's waveform (Discord's own: up to 256).</summary>
        private const int WavePeaks = 64;
        /// <summary>The item at `slot` of the shown message and what the player plays for it: a video attachment's link, "audio:&lt;link&gt;" for
        /// an audio file or voice message, "youtube:&lt;id&gt;" for an embed.</summary>
        private string SourceAt(string mid, string slot, out object item)
        {
            item = null;
            var m = Messages.FirstOrDefault(x => x.Id == mid) ?? _shown.All.FirstOrDefault(x => x.Id == mid);
            if (m == null || slot.Length < 2 || !int.TryParse(slot.Substring(1), out var n) || n < 0) return null;
            if (slot[0] == 'a' && n < m.Attachments.Count) { var a = m.Attachments[n]; item = a; return string.IsNullOrEmpty(a.Url) ? null : a.MediaKind == MediaKind.Video ? a.Url : a.MediaKind == MediaKind.Audio ? "audio:" + a.Url : null; }
            if (slot[0] == 'e' && n < m.Embeds.Count) { var e = m.Embeds[n]; item = e; return e.YouTubeId != null ? "youtube:" + e.YouTubeId : null; }
            return null;
        }
        /// <summary>A shown row's attachments and embeds learn their message and place (`RemoveCommand`, `PlayCommand`).</summary>
        private static void Place(MessageInfo m)
        {
            for (var i = 0; i < m.Attachments.Count; i++) { m.Attachments[i].MessageId = m.Id; m.Attachments[i].Index = i; }
            for (var i = 0; i < m.Embeds.Count; i++) { m.Embeds[i].MessageId = m.Id; m.Embeds[i].Index = i; }
        }
        private object _playItem;   // the instance drawing the playback now
        /// <summary>`item` draws the playback; the instance that drew it before (a read swapped the row) shows its poster again.</summary>
        private void Show(object item)
        {
            if (ReferenceEquals(item, _playItem)) return;
            Set(_playItem, null); _playItem = item; Set(item, _playing);
        }
        private static void Set(object item, MediaPlayback pb) { if (item is AttachmentInfo a) a.Playback = pb; else if (item is EmbedInfo e) e.Playback = pb; }

        /// <summary>Ends the playing video: its row shows the poster again. `keepPlayer`: another play follows at once.</summary>
        private void StopMedia(bool keepPlayer = false)
        {
            Show(null);
            var was = _playing != null; var full = _playing?.Fullscreen == true; _playMessage = _playSlot = null; PlayingMedia = null;
            if (full) { _player?.Resize(0, 0); MediaFullscreenChanged?.Invoke(false); }
            if (was && !keepPlayer) _player?.Stop();
        }

        /// <summary>Reads swap rows (a new instance per changed message): the playing item's new instance takes the playback; its message gone (deleted,
        /// another conversation) stops it.</summary>
        private void FollowPlaying()
        {
            if (_playing == null || _playMessage == null) return;
            if (!Messages.Any(x => x.Id == _playMessage)) { StopMedia(); return; }
            SourceAt(_playMessage, _playSlot, out var item);
            if (item == null) { StopMedia(); return; }
            Show(item);
        }

        /// <summary>A game started or Playnite was minimized: nobody looks (the capture stops there too); the video waits paused, never resumes by itself, and leaves fullscreen.</summary>
        public void PauseMediaUnseen() { if (_playing == null) return; if (!_playing.Paused) _player?.Pause(); if (_playing.Fullscreen) { var _ = RunAsync("media.fullscreen:off"); } }

        /// <summary>The fullscreen window opens (true) or closes (false): the plugin shows `MediaWindow`.</summary>
        public event Action<bool> MediaFullscreenChanged;
        /// <summary>The fullscreen window's size in pixels: the hidden player renders at it (sharp when captured).</summary>
        internal void MediaViewSize(int width, int height) { if (_playing?.Fullscreen == true) _player?.Resize(width, height); }
        /// <summary>The fullscreen window closed by itself (Alt+F4, its owner closing): our state follows.</summary>
        internal void FullscreenClosed() { if (_playing?.Fullscreen == true) { var _ = RunAsync("media.fullscreen:off"); } }

        private void MediaChanged(MediaState st)
        {
            if (st?.State == "peaks") { Measured(st); return; }
            if (st?.State == "recording") { RecordingTick(st); return; }
            if (st?.State == "record-error" || st?.State == "recorded" || st?.State == "record-cancelled") return;   // the recorder's own answers (`IMediaPlayer.StopRecordingAsync`)
            var pb = _playing; if (pb == null || st == null) return;
            if (st.State == "error") { Logger.Warn("[media] " + st.Error); StopMedia(); Status = L("LOCDiscordBridge_Msg_MediaFailed"); return; }
            if (st.Duration > 0) pb.Duration = st.Duration;
            pb.Position = st.Time;
            pb.Ended = st.State == "ended";
            pb.Paused = st.State == "paused" || pb.Ended;
            if (st.State == "playing" || st.State == "paused") pb.Loading = false;
            if (_player?.Live != null) pb.Live = _player.Live;
        }

        /// <summary>A voice message's bars measured by the player: every shown copy of that file takes them, stored with the row (a fill, never over Discord's).</summary>
        private void Measured(MediaState st)
        {
            if (string.IsNullOrEmpty(st.Peaks)) { Logger.Info("[media] no waveform: " + st.Error); return; }
            var path = MediaUrls.PathOf(st.Src); if (path == null) return;
            var rows = Messages.Where(m => m.Attachments.Any(a => a.IsAudio && string.IsNullOrEmpty(a.Waveform) && MediaUrls.PathOf(a.Url) == path)).ToList();
            foreach (var m in rows) foreach (var a in m.Attachments.Where(a => a.IsAudio && string.IsNullOrEmpty(a.Waveform) && MediaUrls.PathOf(a.Url) == path)) a.Waveform = st.Peaks;
            if (rows.Count > 0 && _cache != null && OpenConversation != null && !OpenConversation.EndsWith("?")) Persist(OpenConversation, rows);
        }
    }
}

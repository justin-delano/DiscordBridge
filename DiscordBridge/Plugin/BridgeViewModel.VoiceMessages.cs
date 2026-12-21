using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;

namespace DiscordBridge
{
    /// <summary>
    /// Voice messages from Playnite: Discord records them only in clients we cannot drive (no record button on the web, Discord Desktop's behind
    /// an experiment), so the plugin's player records the default microphone (`IMediaPlayer.RecordAsync`) and the clip goes out as an audio file
    /// (`voice-message.m4a`) through the upload path of the tier that sends files (`Caps.Attach`). Discord shows it in its audio player, not as a
    /// voice message bubble. Recording is ours (never queued); the send is a Discord action (`msg.sendvoice`, also a parameterless msg.send while
    /// recording). Another conversation cancels it; Discord's own length cap stops it (never sent by itself).
    /// </summary>
    public sealed partial class BridgeViewModel
    {
        /// <summary>Discord's voice-message cap (its recorder stops at 1199.5 s).</summary>
        internal const double MaxRecordSeconds = 1199.5;
        private const int RecordingBarCount = 40;
        private bool _recording; private double _recordingSeconds; private string _recordingIn; private Task<MediaState> _recorded;
        private readonly List<double> _levels = new List<double>();

        /// <summary>The microphone is being recorded for a voice message (VoiceRecordSend / VoiceRecordCancel show; the composer's box gives way).</summary>
        public bool RecordingVoice { get => _recording; private set { if (_recording == value) return; _recording = value; N(); N(nameof(CanRecordVoice)); System.Windows.Input.CommandManager.InvalidateRequerySuggested(); } }
        /// <summary>Seconds recorded so far and as "0:05".</summary>
        public double RecordingSeconds { get => _recordingSeconds; private set { _recordingSeconds = value; N(); N(nameof(RecordingTime)); } }
        public string RecordingTime => MediaPlayback.Clock(_recordingSeconds);
        /// <summary>The last `RecordingBarCount` tenths of a second as bar heights 0–1 (the microphone's level, newest at the right).</summary>
        public IList<double> RecordingBars { get; private set; } = Waveforms.Bars(null, RecordingBarCount);
        /// <summary>A voice message can be recorded and sent here: a conversation is open, files can be sent (CanAttach), the player exists.</summary>
        public bool CanRecordVoice => _player != null && CanAttach && !string.IsNullOrEmpty(OpenConversation) && !OpenConversation.EndsWith("?") && !_recording;

        /// <summary>voicemsg.record | voicemsg.cancel | voicemsg.done (the clip staged as a file) — our state only.</summary>
        private async Task<string> VoiceMessageAsync(string verb)
        {
            switch (verb)
            {
                case "voicemsg.record":
                    if (_recording) return "ok";
                    if (_player == null) { Status = L("LOCDiscordBridge_Msg_MediaUnavailable"); return "no-player"; }
                    if (!CanRecordVoice) { Status = Refused(L("LOCDiscordBridge_Msg_VoiceMessageUnavailable")); return "refused"; }
                    _recordingIn = OpenConversation; _recorded = null; _levels.Clear(); RecordingSeconds = 0; Bars();
                    RecordingVoice = true;
                    if (await _player.RecordAsync()) { Status = L("LOCDiscordBridge_Msg_Recording"); return "ok"; }
                    EndRecording(); Status = Failed(L("LOCDiscordBridge_Msg_MicUnavailable")); return "mic-unavailable";
                case "voicemsg.cancel":
                    if (!_recording) return "not-recording";
                    _player?.CancelRecording(); EndRecording(); return "ok";
                case "voicemsg.done":
                    {   // the clip joins the staged files: text and other files go with it in one message (msg.sendfiles)
                        if (!_recording) { Status = Refused(L("LOCDiscordBridge_Msg_NotRecording")); return "not-recording"; }
                        var clip = await (_recorded ?? _player.StopRecordingAsync()); EndRecording();
                        var path = Save(clip);
                        if (path == null) { Status = Failed(L("LOCDiscordBridge_Msg_RecordingFailed")); return "failed"; }
                        Stage(new List<string> { path }); return "ok";
                    }
            }
            return "unknown: " + verb;
        }

        /// <summary>msg.sendvoice: the recording ends and goes to the open conversation as one audio file (the text box stays as it is).</summary>
        private async Task SendVoiceAsync(Func<IDiscordBackend> b, Func<Caps, Task<bool>> can)
        {
            if (!_recording) { Status = Refused(L("LOCDiscordBridge_Msg_NotRecording")); return; }
            if (OpenConversation != _recordingIn) { _player?.CancelRecording(); EndRecording(); Status = Refused(L("LOCDiscordBridge_Msg_NotRecording")); return; }
            if (!await can(Caps.Attach)) return;   // still recording: another press may send it
            var clip = await (_recorded ?? _player.StopRecordingAsync()); EndRecording();
            var path = Save(clip);
            if (path == null) { Status = Failed(L("LOCDiscordBridge_Msg_RecordingFailed")); return; }
            try { Status = Reply(await b().SendFilesAsync("", new List<string> { path })); }
            finally { try { Directory.Delete(Path.GetDirectoryName(path), true); } catch { } }
        }

        /// <summary>The clip as a file Discord takes (`voice-message.m4a`, WebM/Opus `.webm`) in a folder of its own; null when nothing was recorded.</summary>
        internal static string Save(MediaState clip)
        {
            if (clip == null || string.IsNullOrEmpty(clip.Data)) return null;
            byte[] bytes; try { bytes = Convert.FromBase64String(clip.Data); } catch (FormatException) { return null; }
            if (bytes.Length == 0) return null;
            var dir = Path.Combine(Path.GetTempPath(), "DiscordBridge", "voice", Guid.NewGuid().ToString("N")); Directory.CreateDirectory(dir);
            var path = Path.Combine(dir, "voice-message" + ((clip.Mime ?? "").StartsWith("audio/webm") ? ".webm" : ".m4a"));
            File.WriteAllBytes(path, bytes); return path;
        }

        /// <summary>The player's `recording` reports: time and level; Discord's cap stops it (kept for Send, never sent by itself).</summary>
        private void RecordingTick(MediaState st)
        {
            if (!_recording) return;
            RecordingSeconds = st.Time; _levels.Add(st.Level); if (_levels.Count > RecordingBarCount) _levels.RemoveAt(0); Bars();
            if (st.Time >= MaxRecordSeconds && _recorded == null) { _recorded = _player.StopRecordingAsync(); Status = L("LOCDiscordBridge_Msg_RecordingFull"); }
        }
        private void Bars()
        {
            var pad = Enumerable.Repeat(Waveforms.Floor, RecordingBarCount - _levels.Count);
            RecordingBars = pad.Concat(_levels.Select(l => Math.Max(Waveforms.Floor, Math.Min(1, l * 2)))).ToList(); N(nameof(RecordingBars));   // speech peaks sit well under full scale
        }
        private void EndRecording() { _recordingIn = null; _levels.Clear(); RecordingSeconds = 0; Bars(); RecordingVoice = false; }
        /// <summary>Another conversation: the recording goes (it was meant for the one it started in).</summary>
        private void RecordingFollows(string key) { if (_recording && key != _recordingIn) { _player?.CancelRecording(); EndRecording(); } }
    }
}

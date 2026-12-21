using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Xunit;

namespace DiscordBridge.Tests
{
    /// <summary>Inline video: posters and YouTube ids from links, the `media.*` verbs against a fake player.</summary>
    public class MediaPlaybackTests : IDisposable
    {
        private const string Video = "https://cdn.discordapp.com/attachments/300/1500/clip.mp4?ex=6ae4befc&is=6ae36d7c&hm=abc&";

        [Fact]
        public void A_video_attachments_poster_is_the_proxys_frame_of_the_same_link()
        {
            Assert.Equal("https://media.discordapp.net/attachments/300/1500/clip.mp4?ex=6ae4befc&is=6ae36d7c&hm=abc&format=webp", MediaUrls.VideoPoster(Video));
            Assert.Null(MediaUrls.VideoPoster("https://cdn.discordapp.com/attachments/300/1500/a.png?ex=1&"));
            Assert.Null(MediaUrls.VideoPoster("https://example.com/attachments/300/1500/clip.mp4"));
            Assert.False(MediaUrls.IsVideo(MediaUrls.VideoPoster(Video)));                                       // the frame is an image
            var a = new AttachmentInfo { Type = "video", Url = Video };
            Assert.Equal(MediaUrls.VideoPoster(Video), a.Poster); Assert.False(a.MediaMissing);
            a.LoadFailed(a.Poster); Assert.True(a.MediaMissing);                                                 // a poster that fails: the placeholder
            Assert.Null(new AttachmentInfo { Type = "image", Url = "https://cdn.discordapp.com/attachments/300/1/a.png" }.Poster);
        }

        [Fact]
        public void A_link_to_a_videos_frame_is_the_video()
        {
            var frame = "https://media.discordapp.net/attachments/300/1500/clip.mp4?ex=6ae4befc&is=6ae36d7c&hm=abc&format=webp&width=400&height=225";
            Assert.Equal("video", MediaUrls.TypeOf(frame));
            Assert.Equal("video", MediaUrls.TypeOf(Video));
            Assert.Equal("https://media.discordapp.net/attachments/300/1500/clip.mp4?ex=6ae4befc&is=6ae36d7c&hm=abc&", MediaUrls.VideoFile(frame));
            Assert.Equal(Video, MediaUrls.VideoFile(Video));
            Assert.NotNull(MediaUrls.VideoPoster(MediaUrls.VideoFile(frame)));
            Assert.Equal("file", MediaUrls.TypeOf("https://cdn.discordapp.com/attachments/300/1500/a.zip?ex=1&"));
        }

        [Fact]
        public void A_video_read_as_its_download_link_becomes_a_video_from_another_read()
        {
            var shown = new List<AttachmentInfo> { new AttachmentInfo { Type = "file", Url = Video, Name = "clip.mp4" } };
            Assert.True(AttachmentInfo.FillFrom(shown, new List<AttachmentInfo> { new AttachmentInfo { Type = "video", Url = Video, Name = "clip.mp4" } }));
            Assert.Equal("video", shown[0].Type); Assert.False(shown[0].IsFile); Assert.NotNull(shown[0].Poster);
            var zip = new List<AttachmentInfo> { new AttachmentInfo { Type = "file", Url = "u", Name = "a.zip" } };
            AttachmentInfo.FillFrom(zip, new List<AttachmentInfo> { new AttachmentInfo { Type = "file", Url = "u", Name = "a.zip" } });
            Assert.Equal("file", zip[0].Type);
        }

        [Theory]
        [InlineData("https://www.youtube.com/watch?v=dQw4w9WgXcQ", "dQw4w9WgXcQ")]
        [InlineData("https://youtube.com/watch?feature=share&v=dQw4w9WgXcQ&t=10", "dQw4w9WgXcQ")]
        [InlineData("https://m.youtube.com/watch?v=dQw4w9WgXcQ", "dQw4w9WgXcQ")]
        [InlineData("https://youtu.be/dQw4w9WgXcQ?si=abc", "dQw4w9WgXcQ")]
        [InlineData("https://youtube.com/shorts/4_22ylb9pok?si=tYH0aI6Xd6MHgIPM", "4_22ylb9pok")]
        [InlineData("https://www.youtube-nocookie.com/embed/dQw4w9WgXcQ", "dQw4w9WgXcQ")]
        [InlineData("https://www.youtube.com/live/dQw4w9WgXcQ", "dQw4w9WgXcQ")]
        [InlineData("https://www.youtube.com/user/teamcherrygames", null)]
        [InlineData("https://www.youtube.com/", null)]
        [InlineData("https://notyoutube.com/watch?v=dQw4w9WgXcQ", null)]
        [InlineData("https://www.youtube.com/watch?v=short", null)]
        [InlineData(null, null)]
        public void YouTube_ids_come_from_the_link_alone(string url, string id) => Assert.Equal(id, MediaUrls.YouTubeId(url));

        [Fact]
        public void A_youtube_card_read_with_its_providers_link_still_names_its_video_by_the_thumbnail()
        {
            Assert.Equal("aqz-KE-bpKQ", MediaUrls.YouTubeThumbId("https://images-ext-1.discordapp.net/external/Y3mpBF/https/i.ytimg.com/vi/aqz-KE-bpKQ/maxresdefault.jpg"));
            Assert.Equal("4_22ylb9pok", MediaUrls.YouTubeThumbId("https://i.ytimg.com/vi/4_22ylb9pok/maxresdefault.jpg"));
            Assert.Null(MediaUrls.YouTubeThumbId("https://i.ytimg.com/an_webp/x/mqdefault_6s.webp"));
            Assert.Null(MediaUrls.YouTubeThumbId("https://example.com/vi/aqz-KE-bpKQ/a.jpg"));
            var e = new EmbedInfo { Url = "https://www.youtube.com/", ImageUrl = "https://images-ext-1.discordapp.net/external/Y3mpBF/https/i.ytimg.com/vi/aqz-KE-bpKQ/maxresdefault.jpg" };
            Assert.Equal("aqz-KE-bpKQ", e.YouTubeId);
            var raised = new List<string>(); e.PropertyChanged += (s, a) => raised.Add(a.PropertyName);
            e.MessageId = "1501"; Assert.Contains(nameof(EmbedInfo.PlayCommand), raised);                   // stamped after the card bound: the button appears
        }

        [Fact]
        public void A_seek_bar_held_by_the_mouse_stays_where_it_is_and_seeks_once_on_release()
        {
            var seeks = new List<double>(); var pb = new MediaPlayback { Seeker = s => seeks.Add(s) };
            pb.Position = 10; var raised = new List<string>(); pb.PropertyChanged += (s, a) => raised.Add(a.PropertyName);
            pb.BeginSeek(); pb.Position = 11; pb.SeekPosition = 40;                                             // the player's report, a bar's write
            Assert.DoesNotContain(nameof(MediaPlayback.SeekPosition), raised); Assert.Empty(seeks);
            pb.EndSeek(42); Assert.Equal(new[] { 42.0 }, seeks); Assert.Equal(42, pb.Position);
        }

        [Fact]
        public void A_youtube_embed_is_a_video_card_and_a_gif_never_is()
        {
            var e = new EmbedInfo { Title = "t", Url = "https://youtu.be/dQw4w9WgXcQ", ImageUrl = "https://i.ytimg.com/vi/dQw4w9WgXcQ/hqdefault.jpg" };
            Assert.Equal(MediaKind.Video, e.MediaKind); Assert.True(e.Card); Assert.Null(e.PlayCommand);         // no message id yet
            e.MessageId = "1500"; Assert.Equal("media.play:1500|e0", e.PlayCommand);
            Assert.Null(new EmbedInfo { Gifv = true, Url = "https://youtu.be/dQw4w9WgXcQ" }.YouTubeId);
        }

        private readonly FakeBackend _web = new FakeBackend { Name = "web" };
        private readonly FakeBackend _desktop = new FakeBackend { Name = "desktop" };
        private readonly string _db = Path.Combine(Path.GetTempPath(), "DiscordBridge.Tests", Guid.NewGuid().ToString("N") + ".db");
        private readonly CacheStore _cache;
        private readonly BridgeViewModel _vm;
        private readonly FakePlayer _player = new FakePlayer();
        public MediaPlaybackTests()
        {
            _cache = new CacheStore(_db);
            _vm = new BridgeViewModel(_web, _desktop, _cache, null) { Mode = BridgeViewModel.BackendMode.Web, Player = _player };
            _web.Messages.Add(new MessageInfo { Id = "1500", Author = "friend", Text = "", Attachments = { new AttachmentInfo { Type = "video", Url = Video, Name = "clip.mp4" } } });
            _web.Messages.Add(new MessageInfo { Id = "1501", Author = "friend", Text = "https://youtu.be/dQw4w9WgXcQ", Embeds = { new EmbedInfo { Title = "A video", Url = "https://youtu.be/dQw4w9WgXcQ", ImageUrl = "https://i.ytimg.com/vi/x/hq.jpg" } } });
        }
        public void Dispose() { _cache.Dispose(); try { File.Delete(_db); } catch { } }
        private const string Ogg = "https://cdn.discordapp.com/attachments/300/1502/voice-message.ogg?ex=1";
        private AttachmentInfo Voice => _vm.Messages.Single(m => m.Id == "1502").Attachments[0];
        private AttachmentInfo Clip => _vm.Messages.Single(m => m.Id == "1500").Attachments[0];
        private EmbedInfo Tube => _vm.Messages.Single(m => m.Id == "1501").Embeds[0];

        [Fact]
        public async Task One_video_plays_inline_at_a_time_and_its_row_follows_reads()
        {
            await _vm.RunAsync("dm.open:300");
            Assert.Equal("media.play:1500|a0", Clip.PlayCommand);
            await _vm.RunAsync(Clip.PlayCommand);
            Assert.Equal(Video, _player.Source); Assert.True(Clip.IsPlaying); Assert.Same(_vm.PlayingMedia, Clip.Playback);
            _player.Report("playing", 3, 60); Assert.False(Clip.Playback.Loading); Assert.Equal(3, Clip.Playback.Position); Assert.Equal("0:03 / 1:00", Clip.Playback.PositionText);
            Assert.NotNull(Clip.Playback.Live);

            // a read swaps the row (a new instance): the playback moves to it
            var old = Clip; _web.Messages[_web.Messages.FindIndex(m => m.Id == "1500")] = new MessageInfo { Id = "1500", Author = "friend", Text = "edited", Attachments = { new AttachmentInfo { Type = "video", Url = Video, Name = "clip.mp4" } } };
            await _vm.RunAsync("refresh");
            if (!ReferenceEquals(old, Clip)) { Assert.False(old.IsPlaying); Assert.True(Clip.IsPlaying); }

            await _vm.RunAsync(Tube.PlayCommand);                                                               // another video: the first stops
            Assert.Equal("youtube:dQw4w9WgXcQ", _player.Source); Assert.False(Clip.IsPlaying); Assert.True(Tube.IsPlaying);
            await _vm.RunAsync("media.stop");
            Assert.False(Tube.IsPlaying); Assert.Null(_vm.PlayingMedia); Assert.Equal(1, _player.Stops);
        }

        [Fact]
        public async Task Controls_reach_the_player_and_its_reports_reach_the_row()
        {
            await _vm.RunAsync("dm.open:300"); await _vm.RunAsync(Clip.PlayCommand);
            var pb = Clip.Playback;
            await _vm.RunAsync("media.toggle"); Assert.Equal("pause", _player.Last);
            _player.Report("paused", 10, 60); Assert.True(pb.Paused);
            await _vm.RunAsync("media.toggle"); Assert.Equal("resume", _player.Last);
            await _vm.RunAsync("media.seek:30"); Assert.Equal("seek 30", _player.Last);
            pb.SeekPosition = 45; Assert.Equal("seek 45", _player.Last);                                       // a theme's slider
            pb.Volume = 40; Assert.Equal("volume 40", _player.Last);
            await _vm.RunAsync("media.mute:on"); Assert.Equal("mute True", _player.Last); Assert.True(pb.Muted);
            _player.Report("ended", 60, 60); Assert.True(pb.Ended); Assert.True(pb.Paused);
            await _vm.RunAsync("media.stop"); await _vm.RunAsync(Tube.PlayCommand);
            Assert.Equal(40, _player.Volume); Assert.True(_player.Muted);                                       // level and mute carry to the next video
        }

        [Fact]
        public async Task Fullscreen_opens_at_the_screens_size_and_closes_with_the_video_or_a_game()
        {
            var shown = new List<bool>(); _vm.MediaFullscreenChanged += on => shown.Add(on);
            await _vm.RunAsync("dm.open:300");
            await _vm.RunAsync("media.fullscreen"); Assert.Equal("nothing-playing", _vm.LastResult);
            await _vm.RunAsync(Clip.PlayCommand);
            await _vm.RunAsync(Clip.Playback.FullscreenCommand); Assert.True(_vm.PlayingMedia.Fullscreen); Assert.Equal(new[] { true }, shown);
            _vm.MediaViewSize(2560, 1440); Assert.Equal("2560x1440", _player.Size);
            await _vm.RunAsync("media.fullscreen"); Assert.False(_vm.PlayingMedia.Fullscreen); Assert.Equal("0x0", _player.Size); Assert.Equal(new[] { true, false }, shown);
            await _vm.RunAsync("media.fullscreen:on"); _vm.PauseMediaUnseen();                                 // a game starts
            Assert.Equal("pause", _player.Last); Assert.False(_vm.PlayingMedia.Fullscreen);
            await _vm.RunAsync("media.fullscreen:on"); await _vm.RunAsync("media.stop");
            Assert.Equal(new[] { true, false, true, false, true, false }, shown);
        }

        [Fact]
        public async Task A_player_error_or_another_conversation_ends_it()
        {
            await _vm.RunAsync("dm.open:300"); await _vm.RunAsync(Clip.PlayCommand);
            _player.Report("error", 0, 0);
            Assert.Null(_vm.PlayingMedia); Assert.False(Clip.IsPlaying); Assert.Equal(1, _player.Stops);

            await _vm.RunAsync(Clip.PlayCommand); Assert.True(Clip.IsPlaying);
            _web.Messages.Clear(); _web.Messages.Add(new MessageInfo { Id = "1600", Author = "friend", Text = "elsewhere" });
            await _vm.RunAsync("dm.open:301");
            Assert.Null(_vm.PlayingMedia); Assert.Equal(2, _player.Stops);
        }

        [Fact]
        public async Task A_voice_message_plays_as_audio_at_discords_speeds_and_takes_measured_bars()
        {
            _web.Messages.Add(new MessageInfo { Id = "1502", Author = "friend", Text = "", Attachments = { new AttachmentInfo { Type = "audio", Voice = true, Url = Ogg, Name = "voice-message.ogg", DurationSecs = 3 } } });
            await _vm.RunAsync("dm.open:300");
            Assert.Equal("media.play:1502|a0", Voice.PlayCommand);
            await _vm.RunAsync(Voice.PlayCommand);
            Assert.Equal("audio:" + Ogg, _player.Source); Assert.True(Voice.IsPlaying); Assert.Equal(Ogg, _player.PeaksOf);   // no waveform read: the player measures it
            await _vm.RunAsync("media.rate"); Assert.Equal(1.5, _player.Rate); Assert.Equal("1.5X", Voice.Playback.RateText);
            await _vm.RunAsync("media.rate:2"); Assert.Equal(2, _player.Rate);
            await _vm.RunAsync("media.rate:9"); Assert.StartsWith("usage", _vm.LastResult);
            _player.Raise(new MediaState { State = "peaks", Src = Ogg.Replace("ex=1", "ex=2"), Peaks = "AP8=" });                // same file, another signature
            Assert.Equal("AP8=", Voice.Waveform); Assert.True(Voice.IsPlaying);
            await _vm.RunAsync("media.stop"); await _vm.RunAsync(Clip.PlayCommand); Assert.Equal(Video, _player.Source);
            await _vm.RunAsync(Voice.PlayCommand); Assert.Equal(2, _player.Rate);                                              // the speed carries to the next voice message
        }

        [Fact]
        public async Task A_recorded_voice_message_goes_out_as_an_audio_file_and_another_conversation_discards_it()
        {
            Assert.False(_vm.CanRecordVoice);                                                                                  // nothing open
            await _vm.RunAsync("dm.open:300"); Assert.True(_vm.CanRecordVoice);
            await _vm.RunAsync("msg.sendvoice"); Assert.Equal("refused", _vm.LastResult);
            await _vm.RunAsync("voicemsg.record"); Assert.True(_vm.RecordingVoice); Assert.False(_vm.CanRecordVoice); Assert.Equal(1, _player.Records);
            _player.Raise(new MediaState { State = "recording", Time = 2.4, Level = 0.3 });
            Assert.Equal("0:02", _vm.RecordingTime); Assert.Equal(0.6, _vm.RecordingBars.Last(), 3);
            _player.Clip = new MediaState { State = "recorded", Data = System.Convert.ToBase64String(new byte[] { 1, 2, 3 }), Mime = "audio/mp4;codecs=mp4a.40.2", Duration = 2.5 };
            _vm.ComposeText = "draft stays";
            await _vm.RunAsync("msg.send");                                                                                    // Enter while recording
            Assert.Contains("files:|voice-message.m4a", _web.Calls); Assert.Equal("ok", _vm.LastResult);
            Assert.False(_vm.RecordingVoice); Assert.Equal("draft stays", _vm.ComposeText);

            await _vm.RunAsync("voicemsg.record");
            _web.Messages.Clear(); _web.Messages.Add(new MessageInfo { Id = "1600", Author = "friend", Text = "elsewhere" });
            await _vm.RunAsync("dm.open:301");
            Assert.False(_vm.RecordingVoice); Assert.Equal(1, _player.Cancels);
            await _vm.RunAsync("voicemsg.record"); await _vm.RunAsync("voicemsg.cancel"); Assert.Equal(2, _player.Cancels); Assert.False(_vm.RecordingVoice);

            await _vm.RunAsync("voicemsg.record"); await _vm.RunAsync("voicemsg.done");                                       // Done: the clip joins the tray, text alongside
            Assert.False(_vm.RecordingVoice); Assert.Equal("voice-message.m4a", _vm.ComposeAttachments.Single().Name);
            _vm.ComposeText = "listen to this"; await _vm.RunAsync("msg.send");
            Assert.Contains("files:listen to this|voice-message.m4a", _web.Calls); Assert.Empty(_vm.ComposeAttachments);

            _player.MicWorks = false; await _vm.RunAsync("voicemsg.record");
            Assert.Equal("failed", _vm.LastResult); Assert.False(_vm.RecordingVoice);
        }

        [Fact]
        public void A_clip_is_saved_as_discords_audio_file_by_its_type()
        {
            var m4a = BridgeViewModel.Save(new MediaState { Data = "AQID", Mime = "audio/mp4;codecs=mp4a.40.2" });
            var webm = BridgeViewModel.Save(new MediaState { Data = "AQID", Mime = "audio/webm;codecs=opus" });
            try { Assert.Equal("voice-message.m4a", Path.GetFileName(m4a)); Assert.Equal(new byte[] { 1, 2, 3 }, File.ReadAllBytes(m4a)); Assert.Equal("voice-message.webm", Path.GetFileName(webm)); }
            finally { Directory.Delete(Path.GetDirectoryName(m4a), true); Directory.Delete(Path.GetDirectoryName(webm), true); }
            Assert.Null(BridgeViewModel.Save(new MediaState { Data = "" })); Assert.Null(BridgeViewModel.Save(null));
        }

        [Fact]
        public async Task Nothing_plays_without_a_player_or_a_video()
        {
            await _vm.RunAsync("dm.open:300");
            await _vm.RunAsync("media.play:1000|a0"); Assert.Equal("not-found", _vm.LastResult);
            await _vm.RunAsync("media.pause"); Assert.Equal("nothing-playing", _vm.LastResult);
            _vm.Player = null; await _vm.RunAsync(Clip.PlayCommand); Assert.Equal("no-player", _vm.LastResult); Assert.False(Clip.IsPlaying);
        }

        private sealed class FakePlayer : IMediaPlayer
        {
            public string Source, Last; public int Stops, Volume; public bool Muted;
            public LiveTarget Live { get; private set; }
            public event Action<MediaState> Changed;
            public Task<bool> PlayAsync(string source, double start, int volume, bool muted) { Source = source; Volume = volume; Muted = muted; Last = "play"; return Task.FromResult(true); }
            public void Pause() => Last = "pause";
            public void Resume() => Last = "resume";
            public void Seek(double s) => Last = "seek " + s;
            public void SetVolume(int v) { Volume = v; Last = "volume " + v; }
            public void SetMuted(bool m) { Muted = m; Last = "mute " + m; }
            public void SetRate(double r) { Rate = r; Last = "rate " + r.ToString(System.Globalization.CultureInfo.InvariantCulture); }
            public double Rate = 1;
            public string PeaksOf;
            public void Peaks(string url, int count) => PeaksOf = url;
            public bool MicWorks = true; public int Records, Cancels; public MediaState Clip;
            public Task<bool> RecordAsync() { Records++; return Task.FromResult(MicWorks); }
            public Task<MediaState> StopRecordingAsync() => Task.FromResult(Clip);
            public void CancelRecording() => Cancels++;
            public void Stop() { Stops++; Last = "stop"; Live = null; }
            public string Size;
            public void Resize(int w, int h) => Size = w + "x" + h;
            public void Dispose() { }
            public void Raise(MediaState st) => Changed?.Invoke(st);
            public void Report(string state, double time, double duration)
            {
                Live = new LiveTarget { Handle = new IntPtr(1), Width = 640, Height = 360 };
                Changed?.Invoke(new MediaState { State = state, Time = time, Duration = duration, W = 640, H = 360 });
            }
        }
    }
}

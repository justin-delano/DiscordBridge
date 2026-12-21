using System;
using System.Collections.Generic;
using System.Linq;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using Xunit;

namespace DiscordBridge.Tests
{
    public class VoiceMessageTests
    {
        private const string Ogg = "https://cdn.discordapp.com/attachments/1567190704617426955/1567297985635950812/voice-message.ogg?ex=6aebab7e&is=6aea59fe&hm=00";

        [Fact]
        public void A_cached_voice_message_carries_its_flag_length_and_waveform()
        {
            var at = JObject.Parse(@"{""id"":""1"",""filename"":""voice-message.ogg"",""size"":20480,""url"":""" + Ogg + @""",""content_type"":""audio/ogg"",""duration_secs"":3.06,""waveform"":""AAAAgP8=""}");
            var a = ChromiumCache.AttachmentOf(at, voice: true);
            Assert.Equal("audio", a.Type); Assert.True(a.Voice); Assert.Equal(MediaKind.Audio, a.MediaKind);
            Assert.Equal(3.06, a.DurationSecs); Assert.Equal("0:03", a.DurationText); Assert.Equal("AAAAgP8=", a.Waveform);
            Assert.False(a.MediaMissing); Assert.False(a.IsFile);

            var mp3 = ChromiumCache.AttachmentOf(JObject.Parse(@"{""filename"":""focusmove.mp3"",""url"":""https://cdn.discordapp.com/attachments/1/2/focusmove.mp3"",""content_type"":""audio/mpeg"",""size"":8161}"), voice: false);
            Assert.Equal("audio", mp3.Type); Assert.False(mp3.Voice); Assert.Equal("7.97 KB", mp3.Size);
            Assert.Equal("file", ChromiumCache.AttachmentOf(JObject.Parse(@"{""filename"":""a.zip"",""url"":""https://cdn.discordapp.com/attachments/1/2/a.zip"",""content_type"":""application/zip""}"), voice: false).Type);
        }

        [Fact]
        public void Audio_links_read_as_audio_by_extension()
        {
            Assert.Equal("audio", MediaUrls.TypeOf(Ogg));
            Assert.Equal("audio", MediaUrls.TypeOf("https://cdn.discordapp.com/attachments/1/2/song.MP3"));
            Assert.Equal("video", MediaUrls.TypeOf("https://cdn.discordapp.com/attachments/1/2/clip.webm"));
            Assert.Equal("file", MediaUrls.TypeOf("https://cdn.discordapp.com/attachments/1/2/notes.txt"));
        }

        [Fact]
        public void Bars_take_each_shares_loudest_sample_and_stay_flat_while_unknown()
        {
            var bars = Waveforms.Bars(Convert.ToBase64String(new byte[] { 0, 255, 0, 0, 51, 0, 0, 0 }), 4);
            Assert.Equal(new[] { 1.0, Waveforms.Floor, 0.2, Waveforms.Floor }, bars.Select(b => Math.Round(b, 3)).ToArray());
            Assert.All(Waveforms.Bars(null, 5), b => Assert.Equal(Waveforms.Floor, b));
            Assert.All(Waveforms.Bars("not base64!", 3), b => Assert.Equal(Waveforms.Floor, b));
            Assert.Equal(40, new AttachmentInfo { Type = "audio" }.Bars.Count);
            // fewer samples than bars: each sample spans several bars
            Assert.Equal(new[] { 1.0, 1.0, 0.2, 0.2 }, Waveforms.Bars(Convert.ToBase64String(new byte[] { 255, 51 }), 4).Select(b => Math.Round(b, 3)).ToArray());
        }

        [Theory]
        [InlineData("0:03", 3.0)]
        [InlineData("12:34", 754.0)]
        [InlineData("1:02:03", 3723.0)]
        [InlineData("-:--", null)]
        [InlineData("", null)]
        [InlineData("3", null)]
        public void Shown_lengths_parse_from_digits_alone(string shown, double? seconds) => Assert.Equal(seconds, Waveforms.Seconds(shown));

        [Fact]
        public void A_desktop_voice_slot_takes_the_caches_url_and_waveform_and_a_stored_file_card_becomes_audio()
        {
            var shown = new List<AttachmentInfo> { new AttachmentInfo { Type = "audio", Voice = true, Url = "", Name = "", DurationSecs = 3 } };
            var cached = new List<AttachmentInfo> { new AttachmentInfo { Type = "audio", Voice = true, Url = Ogg, Name = "voice-message.ogg", DurationSecs = 3.06, Waveform = "AAAA" } };
            Assert.True(AttachmentInfo.FillFrom(shown, cached));
            Assert.Equal(Ogg, shown[0].Url); Assert.Equal("AAAA", shown[0].Waveform); Assert.Equal(3, shown[0].DurationSecs);   // what the row showed stays

            var old = new List<AttachmentInfo> { new AttachmentInfo { Type = "file", Url = Ogg, Name = "voice-message.ogg" } };
            Assert.True(AttachmentInfo.FillFrom(old, cached));
            Assert.Equal("audio", old[0].Type); Assert.True(old[0].Voice);
            Assert.False(AttachmentInfo.FillFrom(old, cached));                                                                  // nothing left to add
        }

        [Fact]
        public void Voice_fields_survive_the_store_and_change_a_rows_key()
        {
            var a = new AttachmentInfo { Type = "audio", Voice = true, Url = Ogg, Name = "voice-message.ogg", DurationSecs = 3.06, Waveform = "AAAA" };
            var back = JsonConvert.DeserializeObject<AttachmentInfo>(JsonConvert.SerializeObject(a));
            Assert.True(back.Voice); Assert.Equal(3.06, back.DurationSecs); Assert.Equal("AAAA", back.Waveform); Assert.Equal(a.Key, back.Key);
            Assert.NotEqual(a.Key, new AttachmentInfo { Type = "audio", Voice = true, Url = Ogg, Name = "voice-message.ogg", DurationSecs = 3.06 }.Key);
            Assert.DoesNotContain("voice", JsonConvert.SerializeObject(new AttachmentInfo { Type = "image", Url = "x" }));
        }

        [Fact]
        public void Speeds_step_through_discords_voice_message_rates()
        {
            Assert.Equal(1.5, MediaPlayback.NextRate(1)); Assert.Equal(0.75, MediaPlayback.NextRate(2)); Assert.Equal(0.75, MediaPlayback.NextRate(1.25));
            var pb = new MediaPlayback { Rate = 1.5 }; Assert.Equal("1.5X", pb.RateText);
            pb.Duration = 4; pb.Position = 1; Assert.Equal(0.25, pb.Progress);
        }
    }
}

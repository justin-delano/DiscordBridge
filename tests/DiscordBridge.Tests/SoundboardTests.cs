using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Newtonsoft.Json.Linq;
using Xunit;

namespace DiscordBridge.Tests
{
    /// <summary>The soundboard: the VM over FakeBackends (list, play, volume, who played), the picker's paging rule, Discord's cached sounds.</summary>
    [Collection("ViewModel")]
    public class SoundboardTests : ViewModelTestBase
    {
        private async Task InVoice(Dictionary<string, string> effects = null)
        {
            _web.Voice = new VoiceState { Connected = true, Participants = { new VoiceUser { Name = "jdd2", AvatarUrl = "https://cdn.discordapp.com/avatars/42/a.png" }, new VoiceUser { Name = "me" } } };
            if (effects != null) _web.Voice.Effects = effects;
            await _vm.RefreshLightAsync();
        }

        [Fact]
        public async Task The_list_reads_the_picker_only_in_voice_and_at_most_every_SoundsMinutes()
        {
            await _vm.RunAsync("voice.sounds");
            Assert.DoesNotContain("sounds", _web.Calls);                                   // out of voice: Discord offers no soundboard
            await InVoice();
            await _vm.RunAsync("panel.soundboard"); Assert.True(_vm.SoundboardShown);
            await Until(() => _vm.Sounds.Count == 3, "the popout's load");
            Assert.Equal(new[] { "1", "2", "900000000000000001" }, _vm.Sounds.Select(s => s.Id));
            Assert.Equal("🦆 quack", _vm.Sounds[0].Text);
            await _vm.RunAsync("voice.sounds"); Assert.Single(_web.Calls, c => c == "sounds");   // again within SoundsMinutes: no picker read

            _vm.SoundSearch = "air"; _vm.Typed(); Assert.Equal("2", _vm.Sounds.Single().Id);
            _vm.SoundSearch = "discord"; _vm.Typed(); Assert.Equal(new[] { "1", "2" }, _vm.Sounds.Select(s => s.Id));   // by section
            _vm.SoundSearch = ""; Assert.Equal(3, _vm.Sounds.Count);
        }

        [Fact]
        public async Task A_play_sends_exactly_that_id_and_refuses_locked_sounds_and_no_call()
        {
            await _vm.RunAsync("voice.sound:1"); Assert.Equal("refused", _vm.LastResult); Assert.DoesNotContain(_web.Calls, c => c.StartsWith("sound:"));
            await InVoice(); await _vm.RunAsync("voice.sounds");
            await _vm.RunAsync("voice.sound:900000000000000001"); Assert.Equal("refused", _vm.LastResult); Assert.DoesNotContain(_web.Calls, c => c.StartsWith("sound:"));
            await _vm.RunAsync("voice.sound:2"); Assert.Equal("ok", _vm.LastResult); Assert.Contains("sound:2", _web.Calls);
            _web.SoundReply = "\"unconfirmed\"";
            await _vm.RunAsync("voice.sound:1"); Assert.Equal("failed", _vm.LastResult);
            Assert.Null(_vm.Sounds.Single(s => s.Id == "900000000000000001").Do["play"]);
            Assert.Equal("voice.sound:1", _vm.Sounds.Single(s => s.Id == "1").Do["play"]);
        }

        [Fact]
        public async Task Soundboard_volume_sets_steps_and_clamps()
        {
            await InVoice();
            await _vm.RunAsync("audio.soundboardvolume"); Assert.Equal(100, _vm.SoundboardVolume); Assert.Contains("soundvol", _web.Calls);
            await _vm.RunAsync("audio.soundboardvolume:40"); Assert.Equal(40, _vm.SoundboardVolume); Assert.Contains("soundvol=40", _web.Calls);
            await _vm.RunAsync("audio.soundboardvolume:-50"); Assert.Equal(0, _vm.SoundboardVolume); Assert.Contains("soundvol=0", _web.Calls);
            await _vm.RunAsync("audio.soundboardvolume:x"); Assert.Equal("failed", _vm.LastResult);
        }

        [Fact]
        public async Task A_voice_effect_marks_the_person_by_tile_username_and_goes_with_it()
        {
            await InVoice(new Dictionary<string, string> { ["jdd2"] = "🎺" });
            var jdd2 = _vm.VoiceUsers.Single(u => u.Name == "jdd2");
            Assert.True(jdd2.Effect); Assert.Equal("🎺", jdd2.EffectEmoji); Assert.True(jdd2.HasEffectEmoji);
            Assert.False(_vm.VoiceUsers.Single(u => u.Name == "me").Effect);
            await InVoice(new Dictionary<string, string> { ["jdd2"] = null });   // Discord Desktop: the mark without its emoji
            Assert.True(jdd2.Effect); Assert.False(jdd2.HasEffectEmoji);
            await InVoice();
            Assert.False(jdd2.Effect); Assert.Null(jdd2.EffectEmoji);
        }

        [Fact]
        public void A_page_joins_rows_rendered_above_its_first_header_only_when_new()
        {
            var list = new List<SoundInfo>(); var seen = new HashSet<string>(); string carry = null; var carryLocked = false;
            SoundInfo.AddPage(list, seen, new[] { new SoundInfo { Id = "1", Section = "Favorites" }, new SoundInfo { Id = "5", Section = "Server" } }, ref carry, ref carryLocked, "Server", false);
            // the next page starts with rows of "Server" whose header scrolled away: 5 was read already, 6 is new and belongs to it
            SoundInfo.AddPage(list, seen, new[] { new SoundInfo { Id = "5" }, new SoundInfo { Id = "6" }, new SoundInfo { Id = "1", Section = "Discord Sounds" } }, ref carry, ref carryLocked, "Discord Sounds", false);
            Assert.Equal(new[] { "Favorites|1", "Server|5", "Server|6", "Discord Sounds|1" }, list.Select(s => s.Key));
            Assert.Equal("Discord Sounds", carry);
        }

        [Fact]
        public void The_cell_label_gives_the_emoji_before_the_name()
        {
            Assert.Equal("🦆", DesktopDiscord.EmojiBefore("Play 🦆 quack", "quack"));
            Assert.Equal("🧽", DesktopDiscord.EmojiBefore("Play 🧽 erm, fail", "erm, fail"));
            Assert.Null(DesktopDiscord.EmojiBefore("Play BS", "BS"));          // no emoji: the word is no emoji
            Assert.Null(DesktopDiscord.EmojiBefore("Lire ba dum", "quack"));    // a name the label does not end with
        }

        [Fact]
        public void Discords_cached_sounds_give_ids_names_and_emojis()
        {
            var own = ChromiumCache.SoundsOf(JToken.Parse(@"[{""name"":""quack"",""sound_id"":""1"",""volume"":1.0,""emoji_id"":null,""emoji_name"":""🦆"",""guild_id"":""0"",""available"":true},
                {""name"":""x"",""sound_id"":""""}]"));
            Assert.Equal(("1", "quack", "🦆", (string)null, false), (own.Single().Id, own[0].Name, own[0].Emoji, own[0].ServerId, own[0].Locked));
            var server = ChromiumCache.SoundsOf(JToken.Parse(@"{""items"":[{""name"":""BS"",""sound_id"":""9"",""emoji_id"":""77"",""emoji_name"":""bs"",""guild_id"":""55"",""available"":false}]}"));
            Assert.Equal(("9", "<:bs:77>", "55", true), (server.Single().Id, server[0].Emoji, server[0].ServerId, server[0].Locked));
        }
    }
}

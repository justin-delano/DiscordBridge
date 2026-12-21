using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Xunit;

namespace DiscordBridge.Tests
{
    /// <summary>Voice occupants in the sidebar: their names by structure, and what a fresh read keeps.</summary>
    public class DesktopOccupantTests
    {
        private static string Base => AppDomain.CurrentDomain.BaseDirectory;
        private static IEnumerable<DesktopDiscord.Node> All(DesktopDiscord.Node n) { yield return n; foreach (var k in n.Raw) foreach (var d in All(k)) yield return d; }
        private static DesktopDiscord.Node Tree() => DesktopDiscord.LoadTree(File.ReadAllText(Path.Combine(Base, "fixtures", "desktop", "voice-channel.json")), out _);
        private static List<ChannelInfo> Channels(DesktopDiscord.Node root)
        {
            var d = new DesktopDiscord();
            d.LoadWords(Path.Combine(Base, "lang"), Selectors.LoadOrDefault(Path.Combine(Base, "selectors.json")), "en-US");
            return (List<ChannelInfo>)d.Replay("channels", root);
        }

        [Fact]
        public void A_per_person_mute_leaves_the_occupant_name_alone()
        {
            var plain = Channels(Tree()).Where(c => c.IsVoice).SelectMany(c => c.Users).ToList();
            Assert.NotEmpty(plain);
            var root = Tree();
            // a user's log: "Johan…Muted by you" after voice.usermute — a state word no pack carries
            var person = All(root).First(n => n.Has("voiceUser_"));
            var button = All(person).First(n => n.Type == FlaUI.Core.Definitions.ControlType.Button && n.Name.Length > 0);
            var name = button.Name;
            button.Name = name + ", Muted by you";

            var muted = Channels(root).Where(c => c.IsVoice).SelectMany(c => c.Users).ToList();
            Assert.Equal(plain.Select(u => u.Name), muted.Select(u => u.Name));
            Assert.Contains(muted, u => u.Label == name + ", Muted by you");
        }

        [Theory]
        [InlineData(0, false, false)]
        [InlineData(1, true, false)]    // the mic slot: "Muted" (or "Muted by you": DesktopBackend.Link, by Discord's own store)
        [InlineData(2, true, true)]     // mic slot + deafen slot
        public void Occupant_state_comes_from_its_state_groups_not_words(int slots, bool muted, bool deafened)
        {
            var root = Tree();
            var person = All(root).First(n => n.Has("voiceUser_") && n.Raw.Any(k => k.Type == FlaUI.Core.Definitions.ControlType.Button));
            var name = All(person).First(n => n.Type == FlaUI.Core.Definitions.ControlType.Button && n.Name.Length > 0).Name;
            for (var i = 0; i < slots; i++)   // Discord's screen-reader copies of the icons, words in any language
                person.Raw.Add(new DesktopDiscord.Node { Type = FlaUI.Core.Definitions.ControlType.Group, Class = "hiddenVisually_FX8kaC", Raw = { new DesktopDiscord.Node { Type = FlaUI.Core.Definitions.ControlType.Text, Name = "xxxxx" } } });
            var u = Channels(root).Where(c => c.IsVoice).SelectMany(c => c.Users).First(x => x.Name == name);
            Assert.Equal(muted, u.Muted); Assert.Equal(deafened, u.Deafened); Assert.Equal(slots, u.StateSlots);
        }

        [Fact]
        public void A_fresh_read_never_blanks_a_resolved_occupant()
        {
            var was = new List<VoiceUser> { new VoiceUser { Name = "Robert", AvatarUrl = "https://cdn.discordapp.com/avatars/1/a.png", UserId = "1" }, new VoiceUser { Name = "Ann" } };
            var now = new List<VoiceUser> { new VoiceUser { Name = "Robert", Muted = true }, new VoiceUser { Name = "Ann" } };
            BridgeViewModel.KeepOccupants(was, now);
            Assert.Equal("https://cdn.discordapp.com/avatars/1/a.png", now[0].AvatarUrl); Assert.Equal("1", now[0].UserId); Assert.True(now[0].Muted);
            Assert.Null(now[1].AvatarUrl);

            var twins = new List<VoiceUser> { new VoiceUser { Name = "Sam", AvatarUrl = "a" }, new VoiceUser { Name = "Sam", AvatarUrl = "b" } };
            var fresh = new List<VoiceUser> { new VoiceUser { Name = "Sam" } };
            BridgeViewModel.KeepOccupants(twins, fresh);
            Assert.Null(fresh[0].AvatarUrl);   // two shown under that name: nobody
        }

        [Fact]
        public void A_fresh_list_read_never_blanks_a_shown_picture()
        {
            var shown = new List<MemberInfo> { new MemberInfo { Id = "1", Name = "Ann", AvatarUrl = "https://cdn.discordapp.com/avatars/1/a.png" } };
            var read = new List<MemberInfo> { new MemberInfo { Id = "1", Name = "Ann" }, new MemberInfo { Id = "2", Name = "Bo" } };
            BridgeViewModel.KeepAvatars(shown, read, m => m.Id);
            Assert.Equal("https://cdn.discordapp.com/avatars/1/a.png", read[0].AvatarUrl);
            Assert.Null(read[1].AvatarUrl);
            var dms = new List<DmInfo> { new DmInfo { Id = "9", AvatarUrl = "x" } }; var dmRead = new List<DmInfo> { new DmInfo { Id = "9", AvatarUrl = "y" } };
            BridgeViewModel.KeepAvatars(dms, dmRead, d => d.Id);
            Assert.Equal("y", dmRead[0].AvatarUrl);   // a new picture wins
        }
    }
}

using System;
using System.Collections.Generic;
using System.IO;
using DiscordBridge;
using Xunit;

namespace DiscordBridge.Tests
{
    public class NameColorsTests
    {
        private const string Guild = "1512077170195828858", Channel = "1541006420408016906", User = "178187544431820800";
        private static string GuildOf(string ch) => ch == Channel ? Guild : null;
        private static MessageInfo Head(string author, string color, bool header = true, string channel = Channel) =>
            new MessageInfo { Id = Guid.NewGuid().ToString("N"), ChannelId = channel, AuthorId = author, AuthorColor = color, Header = header };

        [Fact]
        public void A_colored_header_with_a_known_author_in_a_server_teaches_its_color()
        {
            var c = new NameColors(null);
            Assert.True(c.Learn(new[] { Head(User, "#369876") }, GuildOf));
            Assert.Equal("#369876", c.Of(Guild, User));
            Assert.False(c.Learn(new[] { Head(User, "#369876") }, GuildOf));   // the same again: nothing to repaint
            Assert.True(c.Learn(new[] { Head(User, "#D4843D") }, GuildOf));    // the newest sighting wins
            Assert.Equal("#d4843d", c.Of(Guild, User));
        }

        [Fact]
        public void Nothing_is_learned_without_header_color_author_or_server()
        {
            var c = new NameColors(null);
            Assert.False(c.Learn(new[]
            {
                Head(User, "#369876", header: false),                     // grouped row: Discord draws no name
                Head(User, ""), Head(User, null), Head(User, "rgb(1,2,3)"), // no role color / not a hex value
                Head(null, "#369876"), Head("user:someone", "#369876"),     // author not known by id
                Head(User, "#369876", channel: "999"),                      // channel of no known server (a DM)
                new MessageInfo { Id = "1", ChannelId = Channel, AuthorId = User, AuthorColor = "#369876", Header = true, IsSystem = true },
            }, GuildOf));
            Assert.Null(c.Of(Guild, User));
            Assert.Null(c.Of(null, User));
        }

        [Fact]
        public void Members_and_voice_users_take_the_color_by_user_id_or_none()
        {
            var c = new NameColors(null);
            c.Learn(new[] { Head(User, "#369876") }, GuildOf);
            var byUsername = new MemberInfo { Id = "user:alrik", Name = "Alex" };
            var byAvatar = new MemberInfo { Id = "0", Name = "Lax", AvatarUrl = "https://cdn.discordapp.com/avatars/" + User + "/abc.webp" };
            var stranger = new MemberInfo { Id = "user:nobody", Name = "Nobody", NameColor = "#ffffff" };
            var header = new MemberInfo { Id = "category:Mods", Name = "Mods", Kind = "category" };
            c.Paint(new[] { byUsername, byAvatar, stranger, header }, Guild, u => u == "alrik" ? User : null);
            Assert.Equal("#369876", byUsername.NameColor);
            Assert.Equal("#369876", byAvatar.NameColor);
            Assert.Null(stranger.NameColor);                              // unknown now: the stale color goes
            Assert.Null(header.NameColor);
            c.Paint(new[] { byUsername }, null, u => User);                // a group DM's list: no server, no color
            Assert.Null(byUsername.NameColor);

            var occupant = new VoiceUser { Name = "V", AvatarUrl = "https://cdn.discordapp.com/guilds/" + Guild + "/users/" + User + "/avatars/x.png" };
            var defaultAvatar = new VoiceUser { Name = "W", AvatarUrl = "https://cdn.discordapp.com/embed/avatars/3.png" };
            c.Paint(new[] { new ChannelInfo { Id = "5", GuildId = Guild, Users = new List<VoiceUser> { occupant, defaultAvatar } } }, null);
            Assert.Equal("#369876", occupant.NameColor);
            Assert.Null(defaultAvatar.NameColor);
        }

        [Fact]
        public void Chat_rows_without_a_color_take_the_learned_one_and_a_live_color_still_wins()
        {
            var c = new NameColors(null);
            c.Learn(new[] { Head(User, "#369876") }, GuildOf);
            var blank = Head(User, null); var grouped = Head(User, "", header: false); var read = Head(User, "#d4843d");
            var dm = Head(User, null, channel: "999"); var stranger = Head("111111111111111111", null);
            var system = Head(User, null); system.IsSystem = true;
            c.Fill(new[] { blank, grouped, read, dm, stranger, system }, GuildOf);
            Assert.Equal("#369876", blank.AuthorColor);
            Assert.Equal("#369876", grouped.AuthorColor);
            Assert.Equal("#d4843d", read.AuthorColor);   // the row's own read is kept
            Assert.Null(dm.AuthorColor); Assert.Null(stranger.AuthorColor); Assert.Null(system.AuthorColor);

            var p = new MessagePager(); var shown = new MessageInfo { Id = "1001", ChannelId = Channel, AuthorId = User, Header = true, Text = "a" };
            p.Merge(new[] { shown }); c.Fill(p.All, GuildOf);
            p.Merge(new[] { new MessageInfo { Id = "1001", ChannelId = Channel, AuthorId = User, Header = true, Text = "a" } });
            Assert.Equal("#369876", p.All[0].AuthorColor);   // a read without a color keeps the filled one
            p.Merge(new[] { new MessageInfo { Id = "1001", ChannelId = Channel, AuthorId = User, Header = true, Text = "a", AuthorColor = "#d4843d" } });
            Assert.Equal("#d4843d", p.All[0].AuthorColor);   // Discord's color replaces it
        }

        [Fact]
        public void Stored_colors_seed_a_new_session_and_the_newest_wins()
        {
            var path = Path.Combine(Path.GetTempPath(), "DiscordBridge.Tests", Guid.NewGuid().ToString("N") + ".db");
            using (var s = new CacheStore(path))
            {
                s.PutNameColors(new[] { new CacheStore.NameColorRow { Guild = Guild, User = User, Color = "#369876", Seen = 20 } });
                s.PutNameColors(new[] { new CacheStore.NameColorRow { Guild = Guild, User = User, Color = "#000001", Seen = 10 } });   // older: ignored
                Assert.Equal("#369876", new NameColors(s).Of(Guild, User));
                s.Clear();
                Assert.Null(new NameColors(s).Of(Guild, User));
            }
        }
    }
}

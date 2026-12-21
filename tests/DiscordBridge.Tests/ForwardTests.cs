using System.Linq;
using System.Threading.Tasks;
using Xunit;

namespace DiscordBridge.Tests
{
    /// <summary>Forward: the modal's row picked only exactly (web by id, desktop by label), the plugin's picker building msg.forward.</summary>
    [Collection("ViewModel")]
    public class ForwardTests : ViewModelTestBase
    {
        [Fact]
        public void Rows_are_picked_by_id_else_by_exact_label_never_by_a_guess()
        {
            var labels = new[] { "V, samk", "DiscordBridge, V, jdd, Alex Rivers", "off-topic, Hollow Knight", "off-topic, Guitar" };
            var ids = new[] { "681873423143665665", "1564419386683424858", "283467363729408000", "178184607169118208" };
            Assert.Equal(2, Forward.Pick(labels, ids, new ForwardTarget { RowId = "283467363729408000", Label = "off-topic, Hollow Knight" }));
            Assert.Equal(Forward.None, Forward.Pick(labels, ids, new ForwardTarget { RowId = "999", Label = "off-topic, Hollow Knight" }));   // web: the id decides
            Assert.Equal(2, Forward.Pick(labels, null, new ForwardTarget { RowId = "283467363729408000", Label = "off-topic, Hollow Knight" }));   // desktop: no ids
            Assert.Equal(1, Forward.Pick(labels, null, new ForwardTarget { Group = "DiscordBridge" }));
            Assert.Equal(Forward.None, Forward.Pick(labels, null, new ForwardTarget { RowId = "681873423143665665" }));   // a person without username: nothing on desktop
            Assert.Equal(Forward.Ambiguous, Forward.Pick(labels.Concat(new[] { "off-topic, Guitar" }).ToList(), null, new ForwardTarget { Label = "off-topic, Guitar" }));
        }

        [Fact]
        public async Task The_popout_lists_where_to_and_forwards_the_message_with_its_text()
        {
            _web.Dms[0].AvatarUrl = "https://cdn.discordapp.com/avatars/555/abc.webp"; _web.Dms[0].Username = "friend_1";
            await _vm.RunAsync("guild.open:100"); await _vm.RunAsync("dms.list"); await _vm.RunAsync("dm.open:300");
            var m = _vm.Messages[0];
            Assert.Equal("compose.forward:" + m.Id, m.Do["forward"]); Assert.Contains("forward", _vm.ActionsFor(m).Select(a => a.Key));
            await _vm.RunAsync(m.ForwardCommand);
            Assert.True(_vm.Forwarding); Assert.True(_vm.ForwardShown); Assert.Same(m, _vm.ForwardMessage);
            Assert.Contains(_vm.ForwardDestinations, d => d.Key == "@me/300" && d.Where == "friend_1");     // listed at once, no typing: DMs ...
            Assert.Contains(_vm.ForwardDestinations, d => d.Key == "100/200" && d.Where == "Guild");        // ... and channels with their server
            Assert.Equal("@me/300", _vm.ForwardDestinations[0].Key);                                       // DMs first

            Assert.False(_vm.CanForwardSend); Assert.Equal("CanForwardSend", BridgeElements.GateOf("msg.forward"));   // Send greyed until a pick
            await _vm.RunAsync("msg.forward");                                                             // nowhere chosen: refused, nothing sent
            Assert.Equal("refused", _vm.LastResult); Assert.DoesNotContain(_web.Calls, c => c.StartsWith("forward:"));

            _vm.ForwardQuery = "crew";
            var crew = Assert.Single(_vm.ForwardDestinations);
            await _vm.RunAsync(crew.PickCommand);
            Assert.True(crew.Picked); Assert.Equal("@me/301", _vm.ForwardTo); Assert.DoesNotContain(_web.Calls, c => c.StartsWith("forward:"));   // a pick only chooses
            _vm.ForwardQuery = "zzz"; Assert.Same(crew, Assert.Single(_vm.ForwardDestinations));           // the chosen one stays while searching
            _vm.ForwardQuery = "";
            _vm.ForwardText = "look";
            await _vm.RunAsync("msg.forward");
            Assert.Equal("ok", _vm.LastResult); await _vm.RunAsync("refresh");
            Assert.Contains("forward:" + m.Id + "|301|look", _web.Calls);
            Assert.Equal(("301", "crew"), (_web.Forwarded.RowId, _web.Forwarded.Group));
            Assert.False(_vm.Forwarding); Assert.False(_vm.ForwardShown); Assert.Equal("", _vm.ForwardText); Assert.Null(_vm.ForwardTo);

            await _vm.RunAsync("msg.forward:" + m.Id + "|@me/300");                        // a person: the row id is their user id, the label carries the username
            Assert.Equal(("555", "friend, friend_1"), (_web.Forwarded.RowId, _web.Forwarded.Label));
            await _vm.RunAsync("guild.open:100");                                          // the server and its channels known
            await _vm.RunAsync("msg.forward:" + m.Id + "|100/200");
            Assert.Equal(("200", "general, Guild"), (_web.Forwarded.RowId, _web.Forwarded.Label));
            await _vm.RunAsync("msg.forward:" + m.Id + "|@me/999");                        // unknown: refused, nothing sent
            Assert.DoesNotContain(_web.Calls, c => c.StartsWith("forward:" + m.Id + "|999"));
        }

        /// <summary>Every stored channel carries its kind (a forum stored kind-less read "#" and was offered); a kind-less fact is never listed.</summary>
        [Fact]
        public async Task Destinations_carry_their_channel_kind_and_never_a_forum()
        {
            const string g = "365863063296933888", text = "699578268373876756", voice = "699578268373876757", forum = "1490052307788759120";
            _web.Servers.Add(new ServerInfo { Id = g, Name = "Playnite" });
            _web.Channels.Clear();
            _web.Channels.AddRange(new[] { new ChannelInfo { Id = text, GuildId = g, Name = "feedback" }, new ChannelInfo { Id = voice, GuildId = g, Name = "Lounge", IsVoice = true, Kind = "voice" },
                                           new ChannelInfo { Id = forum, GuildId = g, Name = "feedback-playnite11", Kind = "forum" } });
            await _vm.RunAsync("guild.open:" + g);
            await Until(() => _cache.Channels().Any(r => r.Id == forum), "the channels stored");
            Assert.Equal(("text", "voice", "forum"), (_cache.Channels().Single(r => r.Id == text).Kind, _cache.Channels().Single(r => r.Id == voice).Kind, _cache.Channels().Single(r => r.Id == forum).Kind));
            _cache.PutChannels(new[] { new CacheStore.ChannelRow { Id = "699578268373876758", Guild = g, Name = "kindless" } });   // a fact from Discord's HTTP cache: server only
            await _vm.RunAsync("dms.list"); await _vm.RunAsync("dm.open:300");
            await _vm.RunAsync(_vm.Messages[0].ForwardCommand);
            Assert.Equal(("text", "voice"), (_vm.ForwardDestinations.Single(d => d.Key == g + "/" + text).Kind, _vm.ForwardDestinations.Single(d => d.Key == g + "/" + voice).Kind));
            Assert.DoesNotContain(_vm.ForwardDestinations, d => d.Key == g + "/" + forum || d.Name == "kindless");
        }

        /// <summary>Closing the popout (Esc, a click outside, another popout) cancels the forward, as Discord's modal; choosing twice lets go.</summary>
        [Fact]
        public async Task Closing_the_popout_cancels_the_forward()
        {
            await _vm.RunAsync("dms.list"); await _vm.RunAsync("dm.open:300");
            await _vm.RunAsync(_vm.Messages[0].ForwardCommand);
            var d = _vm.ForwardDestinations[0];
            await _vm.RunAsync(d.PickCommand); await _vm.RunAsync(d.PickCommand);
            Assert.False(d.Picked); Assert.Null(_vm.ForwardTo);
            await _vm.RunAsync(d.PickCommand);
            await _vm.RunAsync("panel.forward:off");
            Assert.False(_vm.Forwarding); Assert.False(_vm.ForwardShown); Assert.False(d.Picked); Assert.Empty(_vm.ForwardDestinations);
            await _vm.RunAsync(_vm.Messages[0].ForwardCommand); Assert.True(_vm.ForwardShown);
            await _vm.RunAsync("compose.cancel");
            Assert.False(_vm.Forwarding); Assert.False(_vm.ForwardShown);
            await _vm.RunAsync(_vm.Messages[0].ForwardCommand);
            await _vm.RunAsync("panel.emoji:on");                                                          // one popout at a time
            Assert.False(_vm.Forwarding); Assert.False(_vm.ForwardShown);
        }

        /// <summary>A DM row with Discord's default avatar: its person = the one author of its stored rows who is not me, their username from the store.</summary>
        [Fact]
        public async Task A_dm_without_avatar_finds_its_person_through_the_rows()
        {
            await _vm.RunAsync("dms.list"); await _vm.RunAsync("dm.open:300");
            var m = _vm.Messages[0];
            await _vm.RunAsync("msg.forward:" + m.Id + "|@me/300");                         // nothing known: refused, never a guess
            Assert.DoesNotContain(_web.Calls, c => c.StartsWith("forward:"));
            _cache.PutUsers(new[] { new CacheStore.UserRow { Id = "11", Username = "fake", Seen = 1 }, new CacheStore.UserRow { Id = "22", Username = "friend_2", Seen = 1 } });
            _cache.Upsert("@me/300", new[] { new MessageInfo { Id = "900", ChannelId = "300", Author = "me", AuthorId = "11", Text = "a" }, new MessageInfo { Id = "901", ChannelId = "300", Author = "friend", AuthorId = "22", Text = "b" } });
            await _vm.RunAsync("msg.forward:" + m.Id + "|@me/300");
            Assert.Equal(("22", "friend, friend_2"), (_web.Forwarded.RowId, _web.Forwarded.Label));
        }
    }
}

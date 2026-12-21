using System;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Xunit;

namespace DiscordBridge.Tests
{
    /// <summary>The built-in view's panels and Home column: our state only, opened and closed where Discord does.</summary>
    public class PanelTests : IDisposable
    {
        private readonly FakeBackend _web = new FakeBackend { Name = "web" };
        private readonly FakeBackend _desktop = new FakeBackend { Name = "desktop", Caps = Caps.Read | Caps.Voice | Caps.Poll | Caps.Pins | Caps.Volume };
        private readonly string _db = Path.Combine(Path.GetTempPath(), "DiscordBridge.Tests", Guid.NewGuid().ToString("N") + ".db");
        private readonly CacheStore _cache;
        private readonly BridgeViewModel _vm;

        public PanelTests()
        {
            _cache = new CacheStore(_db);
            _vm = new BridgeViewModel(_web, _desktop, _cache, null) { Mode = BridgeViewModel.BackendMode.Web };
        }
        public void Dispose() { _cache.Dispose(); try { File.Delete(_db); } catch { } }

        [Fact]
        public async Task Popouts_show_one_at_a_time_and_reach_nothing_in_Discord()
        {
            var calls = _web.Calls.Count;
            await _vm.RunAsync("panel.pins"); Assert.True(_vm.PinsShown);
            await _vm.RunAsync("panel.search:on"); Assert.True(_vm.SearchShown); Assert.False(_vm.PinsShown);
            Assert.Equal(calls, _web.Calls.Count);
            await _vm.RunAsync("panel.friends:on"); Assert.True(_vm.FriendsShown); Assert.True(_vm.SearchShown);   // a page, not a popout
            Assert.True(await Wait.UntilAsync(() => Task.FromResult(_web.Calls.Contains("friends:all")), 5000, 10), "the Friends page's read");   // the page is Discord's: its button reads it
            await _vm.RunAsync("panel.search"); Assert.False(_vm.SearchShown);
            Assert.Equal("ok", _vm.LastResult);
            await _vm.RunAsync("panel.nonsense"); Assert.Equal("failed", _vm.LastResult);
        }

        [Fact]
        public async Task Opening_the_open_conversation_again_reads_it_afresh()
        {
            await _vm.RunAsync("refresh"); await _vm.RunAsync("dm.open:300");
            var switched = 0; _vm.PropertyChanged += (s, a) => { if (a.PropertyName == nameof(BridgeViewModel.OpenConversation)) switched++; };
            await _vm.RunAsync("panel.friends:on");
            _web.Messages.Add(new MessageInfo { Id = "1002", Author = "friend", Text = "new" });
            var calls = _web.Calls.Count;
            await _vm.RunAsync("dm.open:300");
            var asked = _web.Calls.Skip(calls).ToList();
            Assert.Contains("dm:300", asked); Assert.Contains("present", asked); Assert.Contains("messages", asked);
            Assert.False(_vm.FriendsShown);                      // the chat in front again
            Assert.True(switched > 0);                           // the list scrolls to its end
            Assert.Contains(_vm.Messages, m => m.Id == "1002");
        }

        [Fact]
        public async Task A_conversation_with_nothing_stored_never_shows_the_previous_ones_rows()
        {
            await _vm.RunAsync("refresh"); await _vm.RunAsync("dm.open:300");
            Assert.NotEmpty(_vm.Messages);
            _web.Slow = "dm:301";
            var open = _vm.RunAsync("dm.open:301");
            Assert.True(await Task.WhenAny(_web.Blocked.Task, Task.Delay(5000)) == _web.Blocked.Task, "the blocked open");
            Assert.Empty(_vm.Messages);                          // before Discord answered: the DM's own (none stored), not 300's
            _web.Release.SetResult(true); await open;
        }

        [Fact]
        public async Task Pressing_the_server_shown_again_refreshes_its_open_channel()
        {
            await _vm.RunAsync("refresh"); await _vm.RunAsync("ch.open:100/200");
            await _vm.RunAsync("panel.friends:on"); Assert.True(await Wait.UntilAsync(() => Task.FromResult(_web.Calls.Contains("friends:all")), 5000, 10), "the Friends page's read");
            _web.Path = "/channels/100/200";                     // the server still shown in Discord
            var calls = _web.Calls.Count;
            await _vm.RunAsync("guild.open:100");
            var asked = _web.Calls.Skip(calls).ToList();
            Assert.Equal("100/200", _vm.OpenConversation);
            Assert.Contains("present", asked); Assert.Contains("messages", asked);
            Assert.False(_vm.FriendsShown);
        }

        [Fact]
        public async Task Opening_the_open_forum_again_reads_its_cards_and_closes_the_friends_page()
        {
            await _vm.RunAsync("refresh"); await _vm.RunAsync("guild.open:100"); await _vm.RunAsync("ch.open:100/202");
            Assert.Equal("100/202", _vm.OpenForum);
            await _vm.RunAsync("panel.friends:on");
            _web.Posts.Add(new PostInfo { Id = "501", GuildId = "100", ChannelId = "202", Title = "newer" });
            await _vm.RunAsync("ch.open:100/202");
            Assert.False(_vm.FriendsShown);
            Assert.Contains(_vm.Posts, p => p.Id == "501");
        }

        [Fact]
        public async Task A_reaction_opens_the_emoji_picker_and_ends_with_it()
        {
            await _vm.RunAsync("refresh"); await _vm.RunAsync("dm.open:300");
            var id = _vm.Messages.First().Id;
            await _vm.RunAsync("compose.react:" + id); Assert.True(_vm.EmojiShown);
            await _vm.RunAsync("compose.cancel"); Assert.False(_vm.EmojiShown);
            await _vm.RunAsync("panel.emoji:on"); await _vm.RunAsync("emoji.pick:👍");   // outside a reaction the pick goes into the text: the picker stays
            Assert.True(_vm.EmojiShown);
        }

        [Fact]
        public async Task View_reactions_opens_who_reacted_but_the_lists_own_load_does_not()
        {
            await _vm.RunAsync("refresh"); await _vm.RunAsync("dm.open:300");
            var m = _vm.Messages.First(); _vm.SelectedMessage = m;
            await _vm.RunAsync("msg.reactors"); Assert.False(_vm.ReactorsShown);
            await _vm.RunAsync(m.ReactorsCommand); Assert.True(_vm.ReactorsShown);
        }

        [Fact]
        public async Task A_failed_who_reacted_read_is_not_repeated_by_the_popouts_load()
        {
            _web.Messages[0].Reactions.Add(new ReactionInfo { Emoji = "👍", Count = 3 });
            await _vm.RunAsync("refresh"); await _vm.RunAsync("dm.open:300");
            var m = _vm.Messages.First(x => x.Reactions.Count > 0); _vm.SelectedMessage = m; _web.ReactorsFail = true;
            await _vm.RunAsync(m.ReactorsCommand); Assert.True(_vm.ReactorsShown);
            var asked = _web.Calls.Count(c => c.StartsWith("reactors:"));
            await _vm.RunAsync("msg.reactors"); await _vm.RunAsync("reactors.more");   // the list's load and its scroll-to-end paging
            Assert.Equal(asked, _web.Calls.Count(c => c.StartsWith("reactors:")));
            _web.ReactorsFail = false; await _vm.RunAsync(m.ReactorsCommand);   // a press asks again
            Assert.Equal(asked + 1, _web.Calls.Count(c => c.StartsWith("reactors:"))); Assert.NotEmpty(_vm.Reactors);
        }

        [Fact]
        public async Task View_reactions_asks_Discord_once_though_the_popouts_load_follows()
        {
            // the press shows the popout, whose list then runs its load (`msg.reactors`) with the reaction the press resolved: one modal, not two
            _web.Messages[0].Reactions.Add(new ReactionInfo { Emoji = "👍", Count = 3 }); _web.Messages[0].Reactions.Add(new ReactionInfo { Emoji = "❤️", Count = 1 });
            await _vm.RunAsync("refresh"); await _vm.RunAsync("dm.open:300");
            var m = _vm.Messages.First(x => x.Reactions.Count > 0); _vm.SelectedMessage = m;
            await _vm.RunAsync(m.ReactorsCommand); await _vm.RunAsync("msg.reactors");
            Assert.Single(_web.Calls, c => c.StartsWith("reactors:"));
            _vm.SelectedMessage = _vm.Messages.Last(); await _vm.RunAsync("msg.reactors");   // a selection while it shows: the popout keeps its message
            Assert.Single(_web.Calls, c => c.StartsWith("reactors:")); Assert.Equal(m.Id, _vm.Reactors.Count > 0 ? "1000" : null);
            await _vm.RunAsync("dm.open:301"); await _vm.RunAsync("msg.reactors");   // the message scrolled away: what was read stays
            Assert.Single(_web.Calls, c => c.StartsWith("reactors:")); Assert.NotEmpty(_vm.Reactors);
        }

        [Fact]
        public async Task The_popouts_tabs_are_the_messages_reactions_and_switch_the_list()
        {
            _web.Messages[0].Reactions.Add(new ReactionInfo { Emoji = "👍", Count = 3 }); _web.Messages[0].Reactions.Add(new ReactionInfo { Emoji = "❤️", Count = 1 });
            await _vm.RunAsync("refresh"); await _vm.RunAsync("dm.open:300");
            await _vm.RunAsync("msg.reactors:1000");
            Assert.Equal(new[] { "👍", "❤️" }, _vm.ReactorsTabs.Select(t => t.Key)); Assert.Equal(new[] { 3, 1 }, _vm.ReactorsTabs.Select(t => t.Count ?? 0));
            Assert.Equal(new[] { true, false }, _vm.ReactorsTabs.Select(t => t.IsOpen));
            await _vm.RunAsync(_vm.ReactorsTabs[1].OpenCommand);
            Assert.Contains("reactors:1000|❤️", _web.Calls); Assert.Equal("c", _vm.Reactors.Single().Username);
            Assert.Equal(new[] { false, true }, _vm.ReactorsTabs.Select(t => t.IsOpen));
            var asked = _web.Calls.Count(c => c.StartsWith("reactors:"));
            await _vm.RunAsync(_vm.ReactorsTabs[1].OpenCommand); await _vm.RunAsync("msg.reactors");   // the open tab again, then the load: nothing new to ask
            Assert.Equal(asked, _web.Calls.Count(c => c.StartsWith("reactors:")));
            await _vm.RunAsync(_vm.ReactorsTabs[0].OpenCommand); Assert.Equal(asked + 1, _web.Calls.Count(c => c.StartsWith("reactors:")));
            Assert.True(_vm.ReactorsTabs[0].IsOpen);
        }

        [Fact]
        public async Task A_polls_voters_tabs_are_its_answers_and_the_load_reads_no_older_reactions()
        {
            _web.Messages[0].Reactions.Add(new ReactionInfo { Emoji = "👍", Count = 3 });
            _web.Messages.Add(new MessageInfo { Id = "1005", Author = "friend", Text = "", Poll = new PollInfo { Question = "q", Results = true, TotalVotes = 4,
                Answers = { new PollAnswer { Index = 1, Text = "a", Votes = 3 }, new PollAnswer { Index = 2, Text = "b", Votes = 1 } } } });
            foreach (var u in new[] { "u1", "u2", "u3" }) _web.VoterRows.Add(new ReactorInfo { Emoji = "a", EmojiCount = 3, Name = u.ToUpper(), Username = u });
            _web.VoterRows.Add(new ReactorInfo { Emoji = "b", EmojiCount = 1, Name = "U4", Username = "u4" });
            await _vm.RunAsync("refresh"); await _vm.RunAsync("dm.open:300");
            await _vm.RunAsync("msg.reactors:1000");
            // a click on the poll selects its row first: the popout's load (reloadOn SelectedMessage) runs before the press and asks nothing
            _vm.SelectedMessage = _vm.Messages.First(x => x.Id == "1005"); await _vm.RunAsync("msg.reactors"); await _vm.RunAsync("poll.voters:1005");
            Assert.Single(_web.Calls, c => c.StartsWith("reactors:")); Assert.Single(_web.Calls, c => c.StartsWith("voters:"));
            Assert.Equal(new[] { "#1", "#2" }, _vm.ReactorsTabs.Select(t => t.Key)); Assert.All(_vm.ReactorsTabs, t => Assert.True(t.IsAnswer));
            Assert.Equal(new[] { "a", "b" }, _vm.ReactorsTabs.Select(t => t.Label)); Assert.True(_vm.ReactorsTabs[0].IsOpen);
            await _vm.RunAsync("msg.reactors"); Assert.Single(_web.Calls, c => c.StartsWith("voters:"));   // the load after the press
            await _vm.RunAsync(_vm.ReactorsTabs[1].OpenCommand);
            Assert.Equal(new[] { "u4" }, _vm.Reactors.Select(r => r.Username)); Assert.True(_vm.ReactorsTabs[1].IsOpen); Assert.False(_vm.ReactorsTabs[0].IsOpen);
        }

        [Fact]
        public async Task A_custom_reactions_tab_is_its_id_and_takes_its_image_once_known()
        {
            _web.Messages[0].Reactions.Add(new ReactionInfo { Emoji = "lancerSpin", Count = 2 });   // the pill's image not read yet
            _web.Messages[0].Reactions.Add(new ReactionInfo { Emoji = "lancerSpin", Count = 1, ImageUrl = "https://cdn.discordapp.com/emojis/1540821022666661908.webp?size=40" });
            _web.ReactorRows.Add(new ReactorInfo { Emoji = "<:lancerSpin:1540821022666661908>", EmojiCount = 1, Name = "S", Username = "s" });
            await _vm.RunAsync("refresh"); await _vm.RunAsync("dm.open:300");
            await _vm.RunAsync(_vm.Messages.First().Reactions[1].ReactorsCommand);
            Assert.Equal(new[] { "lancerSpin", "<:lancerSpin:1540821022666661908>" }, _vm.ReactorsTabs.Select(t => t.Key));
            Assert.Contains("reactors:1000|<:lancerSpin:1540821022666661908>", _web.Calls);
            var first = _vm.ReactorsTabs[0]; Assert.Null(first.ImageUrl); Assert.Equal("lancerSpin", first.Label);   // no image: its name as text
            Assert.True(_vm.ReactorsOpenTab.ImageUrl.Contains("1540821022666661908") && _vm.ReactorsOpenTab.Label == null);
            var old = _web.Messages[0];   // the next read: a new row whose first pill's image is known
            _web.Messages[0] = new MessageInfo { Id = old.Id, Author = old.Author, Text = old.Text, Reactions = { new ReactionInfo { Emoji = "lancerSpin", Count = 2, ImageUrl = "https://cdn.discordapp.com/emojis/1541077983815663626.webp?size=40" },
                new ReactionInfo { Emoji = "lancerSpin", Count = 1, ImageUrl = "https://cdn.discordapp.com/emojis/1540821022666661908.webp?size=40" } } };
            await _vm.RefreshLightAsync();
            var now = _vm.ReactorsTabs.Single(t => t.Key == "<:lancerSpin:1541077983815663626>");
            Assert.Contains("1541077983815663626", now.ImageUrl); Assert.Null(now.Label);
            Assert.True(_vm.ReactorsTabs[1].IsOpen);
        }

        [Fact]
        public async Task Home_follows_the_Home_button_DMs_and_servers()
        {
            await _vm.RunAsync("refresh");
            await _vm.RunAsync("ch.open:100/200"); Assert.False(_vm.AtHome);
            await _vm.RunAsync("dms.list"); Assert.False(_vm.AtHome);                    // the DM list's own load leaves the column as it is
            await _vm.RunAsync("dms.list:home"); Assert.True(_vm.AtHome);
            await _vm.RunAsync("panel.friends:on"); await _vm.RunAsync("dm.open:300");
            Assert.True(_vm.AtHome); Assert.False(_vm.FriendsShown);                    // a conversation opened: the Friends page gives way
        }

        [Fact]
        public async Task The_message_box_placeholder_names_the_conversation()
        {
            await _vm.RunAsync("refresh"); await _vm.RunAsync("dm.open:300");
            Assert.Equal("Message @" + _vm.OpenTitle, _vm.ComposePlaceholder);
        }
    }
}

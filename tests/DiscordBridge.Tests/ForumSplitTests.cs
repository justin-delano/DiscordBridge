using System.Linq;
using System.Threading.Tasks;
using Xunit;

namespace DiscordBridge.Tests
{
    /// <summary>A forum post opens two ways, as in Discord: beside its forum (a card press, `post.side`) or in full view (`post.open`).</summary>
    [Collection("ViewModel")]
    public class ForumSplitTests : ViewModelTestBase
    {
        private async Task ForumAsync()
        {
            await _vm.RunAsync("guild.open:100"); await _vm.RunAsync("ch.open:100/202");
            Assert.Equal("100/202", _vm.OpenForum); Assert.Null(_vm.OpenConversation);
            _web.Messages = Rows("500", "500", "501");
        }

        [Fact]
        public async Task A_card_opens_its_post_beside_the_forum()
        {
            await ForumAsync();
            await _vm.RunAsync(_vm.Posts.Single().OpenCommand);
            Assert.Contains("postside:100/202/500", _web.Calls);
            Assert.True(_vm.PostBeside); Assert.Equal("100/202", _vm.OpenForum); Assert.Equal("100/500", _vm.OpenConversation);
            Assert.Single(_vm.Posts); Assert.Equal(2, _vm.Messages.Count);
            Assert.Equal("/channels/100/202/threads/500", _web.Path);
            await _vm.RefreshLightAsync();   // the poll reads Discord's split as the same view
            Assert.True(_vm.PostBeside); Assert.Equal("100/500", _vm.OpenConversation);
        }

        [Fact]
        public async Task A_card_known_by_title_is_filed_under_the_panels_post()
        {
            await ForumAsync();
            _web.Posts.Add(new PostInfo { Id = "label:Some post", GuildId = "100", ChannelId = "202", Title = "Some post" });
            _web.ThreadId = "555"; _web.Messages = Rows("555", "1000");
            await _vm.RunAsync("ch.open:100/202");
            await _vm.RunAsync("post.side:100/label:Some post");
            Assert.Equal("/channels/100/202/threads/555", _web.Path);
            Assert.True(_vm.PostBeside); Assert.Equal("100/555", _vm.OpenConversation); Assert.Single(_vm.Messages);
        }

        [Fact]
        public async Task A_panel_that_renders_late_fills_with_the_poll()
        {
            await ForumAsync();
            _web.Posts.Add(new PostInfo { Id = "label:Some post", GuildId = "100", ChannelId = "202", Title = "Some post" });
            await _vm.RunAsync("ch.open:100/202");
            _web.ThreadId = "555"; _web.Messages.Clear();   // the panel opens before its rows render (live, desktop)
            await _vm.RunAsync("post.side:100/label:Some post");
            Assert.Equal("100/555", _vm.OpenConversation);
            _web.Messages = Rows("555", "1000");
            await _vm.RefreshLightAsync();
            Assert.True(_vm.PostBeside); Assert.Single(_vm.Messages);
        }

        [Fact]
        public async Task Full_view_and_close_leave_the_side_panel()
        {
            await ForumAsync();
            await _vm.RunAsync("post.side:100/500");
            await _vm.RunAsync("post.full");
            Assert.Contains("post.full", _web.Calls); Assert.Equal("/channels/100/500", _web.Path);
            Assert.False(_vm.PostBeside); Assert.Null(_vm.OpenForum); Assert.Equal("100/500", _vm.OpenConversation); Assert.Equal(2, _vm.Messages.Count);

            await _vm.RunAsync("ch.open:100/202"); await _vm.RunAsync("post.side:100/500");
            await _vm.RunAsync("post.close");
            Assert.Contains("post.close", _web.Calls); Assert.Equal("/channels/100/202", _web.Path);
            Assert.False(_vm.PostBeside); Assert.Equal("100/202", _vm.OpenForum); Assert.Null(_vm.OpenConversation); Assert.Single(_vm.Posts);

            await _vm.RunAsync("post.close");   // nothing beside: refused, nothing pressed
            Assert.Equal("failed", _vm.LastResult); Assert.Equal(1, _web.Calls.Count(c => c == "post.close"));
        }

        [Fact]
        public async Task Post_open_is_full_view_and_ends_a_split()
        {
            await ForumAsync();
            await _vm.RunAsync("post.side:100/500");
            await _vm.RunAsync("post.open:100/500");   // the same post from the channel list or a search
            Assert.False(_vm.PostBeside); Assert.Null(_vm.OpenForum); Assert.Equal("100/500", _vm.OpenConversation);
            Assert.Equal(2, _vm.Messages.Count);

            await _vm.RunAsync("post.side:100/500");   // pressed beside its forum again (regress forum-split after forum): the split is back
            Assert.True(_vm.PostBeside); Assert.Equal("100/202", _vm.OpenForum); Assert.Equal("100/500", _vm.OpenConversation);
            await _vm.RunAsync("post.full");
            Assert.Equal("ok", _vm.LastResult); Assert.False(_vm.PostBeside);
        }

        [Fact]
        public async Task The_forum_pressed_again_closes_the_post_beside_it()
        {
            await ForumAsync();
            await _vm.RunAsync("post.side:100/500");
            await _vm.RunAsync("ch.open:100/202");
            Assert.False(_vm.PostBeside); Assert.Equal("100/202", _vm.OpenForum); Assert.Null(_vm.OpenConversation);
        }

        [Fact]
        public async Task The_poll_follows_Discords_split_full_view_and_close()
        {
            await ForumAsync();
            _web.Messages.Clear(); await _vm.RefreshLightAsync();               // Discord shows the forum: the open has landed

            _web.Path = "/channels/100/202/threads/500"; _web.Messages = Rows("500", "500", "501");   // a card pressed in Discord
            await _vm.RefreshLightAsync();
            Assert.True(_vm.PostBeside, "split: " + _vm.OpenForum + " | " + _vm.OpenConversation); Assert.Equal("100/500", _vm.OpenConversation); Assert.Single(_vm.Posts);

            _web.Path = "/channels/100/500";                                     // its panel title: full view
            await _vm.RefreshLightAsync();
            Assert.False(_vm.PostBeside); Assert.Null(_vm.OpenForum); Assert.Equal("100/500", _vm.OpenConversation);

            _web.Path = "/channels/100/202"; _web.Messages.Clear();              // the forum's link: the forum alone
            await _vm.RefreshLightAsync();
            Assert.Equal("100/202", _vm.OpenForum); Assert.Null(_vm.OpenConversation);

            _web.Path = "/channels/100/202/threads/500"; _web.Messages = Rows("500", "500", "501");
            await _vm.RefreshLightAsync(); Assert.True(_vm.PostBeside);
            _web.Path = "/channels/100/202";                                     // the panel's Close: Discord keeps the post's rows in the page (live)
            await _vm.RefreshLightAsync(); await _vm.RefreshLightAsync();
            Assert.False(_vm.PostBeside); Assert.Equal("100/202", _vm.OpenForum); Assert.Null(_vm.OpenConversation);
        }
    }
}

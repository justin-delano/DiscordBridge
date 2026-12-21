using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Xunit;

namespace DiscordBridge.Tests
{
    [Collection("ViewModel")]
    public class ListRemovalTests : ViewModelTestBase
    {
        private static List<FriendInfo> Friends(params string[] ids) => ids.Select(id => new FriendInfo { Id = id, Name = id, Username = id }).ToList();
        private static List<DmInfo> Dms(params string[] ids) => ids.Select(id => new DmInfo { Id = id, Name = id }).ToList();

        [Fact]
        public void Near_a_scroll_edge_does_not_prove_that_unrendered_rows_were_deleted()
        {
            Assert.True(DesktopDiscord.ScrollEdge(0, false)); Assert.True(DesktopDiscord.ScrollEdge(100, true));
            Assert.False(DesktopDiscord.ScrollEdge(0.4, false)); Assert.False(DesktopDiscord.ScrollEdge(99.6, true));
            Assert.False(DesktopDiscord.ScrollEdge(-1, false)); Assert.False(DesktopDiscord.ScrollEdge(double.NaN, true));
        }

        [Fact]
        public void Reordered_dms_at_the_bottom_keep_rows_that_may_have_moved_above_the_window()
        {
            Assert.Equal(new[] { "a", "d", "e", "c", "b" }, BridgeViewModel.Overlay(new[] { "a", "b", "c", "d", "e" }, new[] { "c", "b" }, x => x, false, true));
        }

        [Fact]
        public void Forum_posts_stay_under_their_own_forum_after_an_overlay_moves_rows()
        {
            const string OffTopic = "699576973944553492", Matchup = "1039864077192798298", Programming = "756142548380156034";
            ChannelInfo Ch(string id, string kind = "text") => new ChannelInfo { Id = id, Name = id, Kind = kind, CategoryId = "category:Other", CategoryName = "Other" };
            ChannelInfo Th(string name, string parent) => new ChannelInfo { Id = "label:" + name, Name = name, Kind = "thread", ParentId = parent, CategoryId = "category:Other", CategoryName = "Other" };
            var cat = new ChannelInfo { Id = "category:Other", Name = "Other", Kind = "category" };
            var known = new List<ChannelInfo> { cat, Ch(OffTopic), Th("Game Collections", OffTopic), Ch(Matchup, "forum"), Ch(Programming), Th("PlayGif", Programming) };
            // a window read scrolled elsewhere: the posts under the wrong rows, one of them without its parent (scrolled out when read)
            var scrambled = new List<ChannelInfo> { cat, Ch(OffTopic), Ch(Matchup, "forum"), Th("PlayGif", null), Th("Game Collections", OffTopic), Ch(Programming) };
            var fixedList = BridgeViewModel.ThreadsUnderParents(scrambled, known);
            Assert.Equal(new[] { "category:Other", OffTopic, "label:Game Collections", Matchup, Programming, "label:PlayGif" }, fixedList.Select(c => c.Id));
            Assert.Equal(Programming, fixedList.Last().ParentId);
            // threads whose parent is not in the list stay where they were; a list already in place is returned as is
            var orphan = new List<ChannelInfo> { Ch(OffTopic), Th("Elsewhere", "123456789012345678") };
            Assert.Equal(new[] { OffTopic, "label:Elsewhere" }, BridgeViewModel.ThreadsUnderParents(orphan, null).Select(c => c.Id));
        }

        [Fact]
        public void Partial_window_work_scales_with_the_loaded_list_and_page_size()
        {
            var list = Enumerable.Range(0, 10000).Select(i => i.ToString()).ToList();
            var page = list.Skip(5000).Take(30).Reverse().ToList(); var calls = 0;
            var result = BridgeViewModel.Overlay(list, page, x => { calls++; return x; });
            Assert.Equal(10000, result.Count); Assert.Equal(10000, result.Distinct().Count());
            Assert.InRange(calls, 1, 40000);
        }

        [Fact]
        public async Task A_short_live_list_removes_deleted_friends_from_disk_and_the_picker()
        {
            _web.FromTop = true;
            _web.Friends = Friends("1", "2", "3");
            await _vm.RunAsync("friends.list");
            await _vm.RunAsync("newdm.load");
            await _vm.RunAsync("newdm.tick:3");
            _web.Friends = Friends("1", "2");
            await _vm.RunAsync("newdm.load");
            Assert.Equal(new[] { "1", "2" }, _vm.NewDmFriends.Select(f => f.Id));
            Assert.Equal(0, _vm.NewDmPickCount);
            Assert.Equal(new[] { "1", "2" }, _cache.List<FriendInfo>("fake", "friends").Select(f => f.Id));
            await _vm.RunAsync("friends.list");
            Assert.Equal(new[] { "1", "2" }, _vm.Friends.Select(f => f.Id));
        }

        [Theory]
        [InlineData(false)]
        [InlineData(true)]
        public async Task Empty_reads_clear_saved_lists_only_when_both_edges_are_confirmed(bool confirmed)
        {
            await _vm.RunAsync("friends.list");
            await _vm.RunAsync("dms.list");
            _web.Friends.Clear(); _web.Dms.Clear();
            _web.FromTop = confirmed; _web.ToEnd = confirmed;
            await _vm.RunAsync("friends.list");
            await _vm.RunAsync("refresh");
            Assert.Equal(confirmed ? 0 : 1, _vm.Friends.Count);
            Assert.Equal(confirmed ? 0 : 2, _vm.Dms.Count);
            Assert.Equal(_vm.Friends.Count, _cache.List<FriendInfo>("fake", "friends").Count);
            Assert.Equal(_vm.Dms.Count, _cache.List<DmInfo>("fake", "dms").Count);
        }

        [Fact]
        public async Task Partial_later_pages_keep_rows_that_may_have_moved_elsewhere()
        {
            _web.Friends = Friends("1", "2", "3", "4", "5");
            _web.Dms = Dms("1", "2", "3", "4", "5");
            await _vm.RunAsync("friends.list");
            await _vm.RunAsync("dms.list");
            _web.ToEnd = true;
            _web.FriendsMore = Friends("3", "4");
            _web.DmsMore = Dms("3", "4");
            await _vm.RunAsync("friends.more");
            await _vm.RunAsync("dms.more");
            Assert.Equal(new[] { "1", "2", "5", "3", "4" }, _vm.Friends.Select(f => f.Id));
            Assert.Equal(new[] { "1", "2", "5", "3", "4" }, _vm.Dms.Select(f => f.Id));
            Assert.Contains(_cache.List<FriendInfo>("fake", "friends"), f => f.Id == "5");
            Assert.Contains(_cache.List<DmInfo>("fake", "dms"), d => d.Id == "5");
        }

        [Fact]
        public async Task A_partial_friend_refresh_keeps_the_rows_outside_its_window()
        {
            _web.Friends = Friends("1", "2", "3", "4", "5");
            await _vm.RunAsync("friends.list");
            _web.Friends = Friends("2", "4");                                     // Discord scrolled: a window, not the list
            await _vm.RunAsync("friends.list"); await _vm.CacheWrites;
            Assert.Equal(new[] { "1", "2", "4", "3", "5" }, _vm.Friends.Select(f => f.Id));
            Assert.Equal(new[] { "1", "2", "4", "3", "5" }, _cache.List<FriendInfo>("fake", "friends").Select(f => f.Id));
        }

        [Fact]
        public async Task A_top_to_bottom_pass_of_overlapping_pages_removes_what_it_never_saw()
        {
            _web.Friends = Friends("1", "2", "3", "4", "5"); _web.Dms = Dms("1", "2", "3", "4", "5");
            await _vm.RunAsync("friends.list"); await _vm.RunAsync("dms.list");
            _web.Friends = Friends("1", "2"); _web.FriendsMore = Friends("2", "3", "5");   // 4 removed in Discord
            _web.Dms = Dms("1", "2"); _web.DmsMore = Dms("2", "3", "5");
            _web.Edges.Enqueue((true, false)); _web.Edges.Enqueue((false, true));
            await _vm.RunAsync("friends.list"); await _vm.RunAsync("friends.more");
            _web.Edges.Enqueue((true, false)); _web.Edges.Enqueue((false, true));
            await _vm.RunAsync("dms.list"); await _vm.RunAsync("dms.more"); await _vm.CacheWrites;
            Assert.Equal(new[] { "1", "2", "3", "5" }, _vm.Friends.Select(f => f.Id));
            Assert.Equal(new[] { "1", "2", "3", "5" }, _vm.Dms.Select(d => d.Id));
            Assert.Equal(new[] { "1", "2", "3", "5" }, _cache.List<FriendInfo>("fake", "friends").Select(f => f.Id));
            Assert.Equal(new[] { "1", "2", "3", "5" }, _cache.List<DmInfo>("fake", "dms").Select(d => d.Id));
        }

        [Fact]
        public async Task A_page_that_shares_nothing_with_the_pass_proves_nothing()
        {
            _web.Friends = Friends("1", "2", "3", "4", "5");
            await _vm.RunAsync("friends.list");
            _web.Friends = Friends("1", "2"); _web.FriendsMore = Friends("5");    // a jump: 3 and 4 were never in view
            _web.Edges.Enqueue((true, false)); _web.Edges.Enqueue((false, true));
            await _vm.RunAsync("friends.list"); await _vm.RunAsync("friends.more");
            Assert.Equal(new[] { "1", "2", "3", "4", "5" }, _vm.Friends.Select(f => f.Id));
        }

        [Theory]
        [InlineData(false)]
        [InlineData(true)]
        public async Task Removals_made_in_Discord_reach_disk_on_a_passive_poll(bool empty)
        {
            _web.Friends = Friends("1", "2", "3"); _web.Dms = Dms("1", "2", "3");
            await _vm.RunAsync("friends.list");
            await _vm.RunAsync("dms.list");
            _web.PollFriends = Friends(empty ? new string[0] : new[] { "2" });
            _web.PollDmList = Dms(empty ? new string[0] : new[] { "2" });
            _web.PollListTop = _web.PollListEnd = true;
            _web.Calls.Clear();
            await _vm.RefreshLightAsync(); await _vm.CacheWrites;
            Assert.Equal(empty ? 0 : 1, _vm.Friends.Count);
            Assert.Equal(empty ? 0 : 1, _vm.Dms.Count);
            Assert.Equal(_vm.Friends.Select(f => f.Id), _cache.List<FriendInfo>("fake", "friends").Select(f => f.Id));
            Assert.Equal(_vm.Dms.Select(d => d.Id), _cache.List<DmInfo>("fake", "dms").Select(d => d.Id));
            Assert.DoesNotContain(_web.Calls, c => c == "home" || c.StartsWith("friends:") || c == "dms");
        }

        [Fact]
        public async Task The_first_live_poll_lays_its_window_over_the_stored_lists()
        {
            _cache.PutList("fake", "friends", Friends("1", "2", "3", "4", "5"), f => f.Id);
            _cache.PutList("fake", "dms", Dms("1", "2", "3", "4", "5"), d => d.Id);
            _web.PollFriends = Friends("2", "4"); _web.PollDmList = Dms("2", "4"); _web.NoPollPath = true;
            await _vm.RefreshLightAsync(); await _vm.CacheWrites;                    // before anything showed the stored rows
            Assert.Equal(new[] { "1", "2", "4", "3", "5" }, _vm.Friends.Select(f => f.Id));
            Assert.Equal(new[] { "1", "2", "4", "3", "5" }, _vm.Dms.Select(d => d.Id));
            Assert.Equal(new[] { "1", "2", "4", "3", "5" }, _cache.List<FriendInfo>("fake", "friends").Select(f => f.Id));
            Assert.Equal(new[] { "1", "2", "4", "3", "5" }, _cache.List<DmInfo>("fake", "dms").Select(d => d.Id));
        }

        [Fact]
        public async Task A_different_friend_tab_observed_in_Discord_updates_only_that_tabs_saved_list()
        {
            _cache.PutList("fake", "friends", Friends("1", "2"), f => f.Id);
            _cache.PutList("fake", "friends/blocked", Friends("3", "4"), f => f.Id);
            _web.PollFriendsTab = "blocked"; _web.PollFriends = Friends("4");
            _web.PollListTop = _web.PollListEnd = true; _web.NoPollPath = true;
            await _vm.RefreshLightAsync(); await _vm.CacheWrites;
            Assert.Equal("blocked", _vm.FriendsTab);
            Assert.Equal("4", _vm.Friends.Single().Id);
            Assert.Equal("blocked", _vm.Friends.Single().Relation);
            Assert.Equal(new[] { "4" }, _cache.List<FriendInfo>("fake", "friends/blocked").Select(f => f.Id));
            Assert.Equal(new[] { "1", "2" }, _cache.List<FriendInfo>("fake", "friends").Select(f => f.Id));
        }

        [Fact]
        public async Task A_poll_that_only_resolves_a_friends_id_removes_the_old_cache_key()
        {
            _web.Friends = new List<FriendInfo> { new FriendInfo { Id = "user:alice", Name = "Alice", Username = "alice" } };
            await _vm.RunAsync("friends.list");
            _web.PollFriends = new List<FriendInfo> { new FriendInfo { Id = "555000000000000001", Name = "Alice", Username = "alice" } };
            _web.PollListTop = _web.PollListEnd = true;
            await _vm.RefreshLightAsync(); await _vm.CacheWrites;
            Assert.Equal("555000000000000001", _vm.Friends.Single().Id);
            Assert.Equal("555000000000000001", _cache.List<FriendInfo>("fake", "friends").Single().Id);
        }

        [Fact]
        public async Task A_partial_dm_reorder_never_marks_the_moved_friend_deleted()
        {
            _web.Dms = Dms("a", "b", "c"); await _vm.RunAsync("dms.list");
            _web.PollDmList = Dms("b", "c"); _web.PollListTop = true;
            await _vm.RefreshLightAsync(); await _vm.CacheWrites;
            Assert.Equal(new[] { "b", "c", "a" }, _vm.Dms.Select(d => d.Id));
            Assert.Contains(_cache.List<DmInfo>("fake", "dms"), d => d.Id == "a");
            _web.Dms = Dms("b", "c"); await _vm.RunAsync("dms.list");
            Assert.Equal(new[] { "b", "c", "a" }, _vm.Dms.Select(d => d.Id));
            _web.DmsMore = Dms("c", "a"); _web.ToEnd = false;
            await _vm.RunAsync("dms.more");
            Assert.Equal(new[] { "b", "c", "a" }, _vm.Dms.Select(d => d.Id));
        }

        [Fact]
        public async Task The_picker_pages_the_live_All_list_and_drops_a_friend_once_a_pass_proves_it()
        {
            _cache.PutList("fake", "friends", Friends("old"), f => f.Id);
            _web.Friends = Friends("a"); _web.FriendsMore = Friends("a", "b");
            await _vm.RunAsync("newdm.load");
            Assert.Equal(new[] { "a", "old" }, _vm.NewDmFriends.Select(f => f.Id));   // a window: old may sit outside it
            await _vm.RunAsync("newdm.tick:a");
            _web.Edges.Enqueue((true, false)); _web.Edges.Enqueue((false, true));
            await _vm.RunAsync("newdm.load"); await _vm.RunAsync("friends.more");
            Assert.Equal(new[] { "a", "b" }, _vm.NewDmFriends.Select(f => f.Id));
            Assert.True(_vm.NewDmFriends[0].Picked);
        }

        [Fact]
        public async Task A_confirmed_empty_startup_poll_clears_disk_even_before_cached_rows_are_displayed()
        {
            _cache.PutList("fake", "friends", Friends("old"), f => f.Id);
            _cache.PutList("fake", "dms", Dms("old"), d => d.Id);
            _web.PollFriends = Friends(); _web.PollDmList = Dms();
            _web.PollListTop = _web.PollListEnd = true; _web.NoPollPath = true;
            await _vm.RefreshLightAsync(); await _vm.CacheWrites;
            Assert.Empty(_vm.Friends); Assert.Empty(_vm.Dms);
            Assert.Empty(_cache.List<FriendInfo>("fake", "friends"));
            Assert.Empty(_cache.List<DmInfo>("fake", "dms"));
        }

        [Fact]
        public async Task Stored_members_stay_until_a_read_sees_the_whole_list()
        {
            _cache.PutList("fake", "members/100/200", new[] { new MemberInfo { Id = "old", Name = "old" } }, m => m.Id);
            _web.Members = new List<MemberInfo> { new MemberInfo { Id = "current", Name = "current" } };
            await _vm.RunAsync("ch.open:100/200"); await _vm.RefreshLightAsync(); await _vm.CacheWrites;
            Assert.Equal(new[] { "old", "current" }, _vm.Members.Select(m => m.Id));
            _web.FromTop = true;                                                   // the member list fits: both edges
            await _vm.RunAsync("members.show"); await _vm.CacheWrites;
            Assert.Equal(new[] { "current" }, _vm.Members.Select(m => m.Id));
            Assert.Equal(new[] { "current" }, _cache.List<MemberInfo>("fake", "members/100/200").Select(m => m.Id));
        }

        [Fact]
        public async Task A_forum_read_keeps_stored_cards_until_a_pass_reaches_the_bottom()
        {
            _cache.PutList("fake", "channels/100", _web.Channels, c => c.Id);
            _cache.PutList("fake", "posts/100/202", new[] { new PostInfo { Id = "old", Title = "old" } }, p => p.Id);
            _web.Posts = new List<PostInfo> { new PostInfo { Id = "current", GuildId = "100", ChannelId = "202", Title = "current" } };
            _web.PostsMore = new List<PostInfo> { _web.Posts[0], new PostInfo { Id = "next", GuildId = "100", ChannelId = "202", Title = "next" } };
            await _vm.RunAsync("guild.open:100");
            _web.Edges.Enqueue((true, false)); _web.Edges.Enqueue((false, true));
            await _vm.RunAsync("ch.open:100/202");
            Assert.Equal(new[] { "current", "old" }, _vm.Posts.Select(p => p.Id));
            await _vm.RunAsync("posts.more"); await _vm.CacheWrites;              // the pass reached the bottom without old
            Assert.Equal(new[] { "current", "next" }, _vm.Posts.Select(p => p.Id));
            Assert.Equal(new[] { "current", "next" }, _cache.List<PostInfo>("fake", "posts/100/202").Select(p => p.Id));
        }

        [Fact]
        public async Task A_confirmed_empty_channel_list_replaces_its_saved_copy()
        {
            await _vm.RunAsync("guild.open:100");
            _web.FromTop = true; _web.Channels.Clear();
            await _vm.RunAsync("guild.open:100");
            Assert.Empty(_vm.Channels);
            Assert.Empty(_cache.List<ChannelInfo>("fake", "channels/100"));
        }
    }
}

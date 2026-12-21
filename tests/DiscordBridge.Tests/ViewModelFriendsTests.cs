using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Xunit;

namespace DiscordBridge.Tests
{
    /// <summary>The Friends page's tabs, Add Friend and the New DM popout against FakeBackend.</summary>
    [Collection("ViewModel")]
    public class ViewModelFriendsTests : ViewModelTestBase
    {
        [Fact]
        public async Task The_tab_shown_survives_the_lists_own_load_and_pages_itself()
        {
            await _vm.RunAsync("friends.list:pending");
            Assert.Equal("pending", _vm.FriendsTab); Assert.True(_vm.FriendsTabPending); Assert.False(_vm.FriendsTabAll);
            await _vm.RunAsync("friends.list");                       // the list shown again (its catalog load): the same tab, not All
            Assert.Equal(2, _web.Calls.Count(c => c == "friends:pending")); Assert.DoesNotContain("friends:all", _web.Calls);
            await _vm.RunAsync("friends.more");
            Assert.Contains("friends:pending+", _web.Calls);
            Assert.Equal("Pending — 1", _vm.FriendsCaption);
        }

        [Fact]
        public async Task Home_landing_on_the_friends_page_shows_it_and_a_dm_does_not()
        {
            await _vm.RunAsync("dms.list:home");                      // FakeBackend's Home lands on /channels/@me
            Assert.True(_vm.FriendsShown); Assert.True(_vm.AtHome);
            await _vm.RunAsync("panel.friends:off");
            await _vm.RunAsync("dms.list");                           // the list's own load moves nothing
            Assert.False(_vm.FriendsShown);
        }

        [Fact]
        public async Task A_lists_own_load_never_moves_the_app_and_the_buttons_do()
        {
            _vm.Mode = BridgeViewModel.BackendMode.Desktop; _desktop.Caps |= Caps.Friends;
            _desktop.Path = "/channels/100/200";                       // Discord shows a server channel
            await _vm.RunAsync("dms.list"); await _vm.RunAsync("friends.list"); await _vm.RunAsync("newdm.load");
            Assert.DoesNotContain("home", _desktop.Calls); Assert.DoesNotContain(_desktop.Calls, c => c.StartsWith("friends:"));
            Assert.Equal("/channels/100/200", _desktop.Path);
            await _vm.RunAsync("panel.friends:on"); await Until(() => _desktop.Calls.Contains("friends:all"), "the Friends button's read");
            _desktop.Path = "/channels/100/200"; _desktop.Calls.Clear();
            await _vm.RunAsync("panel.newdm:on"); await Until(() => _desktop.Calls.Contains("friends:all"), "the popout's read");
            _desktop.Path = "/channels/@me"; _desktop.Calls.Clear();
            await _vm.RunAsync("friends.list");                        // Discord already shows its Friends page: read there
            Assert.Contains("friends:all", _desktop.Calls);
        }

        [Fact]
        public async Task Add_friend_is_a_tab_without_a_read()
        {
            await _vm.RunAsync("friends.list:add");
            Assert.True(_vm.FriendsTabAdd); Assert.Equal("", _vm.FriendsCaption);
            Assert.DoesNotContain(_web.Calls, c => c.StartsWith("friends:"));
            await _vm.RunAsync("friends.more"); Assert.DoesNotContain(_web.Calls, c => c.StartsWith("friends:"));
        }

        [Fact]
        public async Task Pending_and_blocked_rows_are_view_only()
        {
            _web.Friends = new List<FriendInfo> { new FriendInfo { Id = "401", Name = "asker", Relation = "pending" }, new FriendInfo { Id = "402", Name = "gone", Relation = "blocked" } };
            await _vm.RunAsync("friends.list:pending");
            foreach (var f in _vm.Friends) { Assert.Null(f.Do["call"]); Assert.Null(f.Do["open"]); Assert.Empty(f.Actions); Assert.NotNull(f.Do["select"]); }
        }

        [Fact]
        public async Task A_more_page_overlapping_the_shown_rows_adds_each_friend_once()
        {
            _web.Friends = new List<FriendInfo> { new FriendInfo { Id = "1", Name = "a" }, new FriendInfo { Id = "2", Name = "b" }, new FriendInfo { Id = "3", Name = "c" } };
            _web.FriendsMore = new List<FriendInfo> { new FriendInfo { Id = "3", Name = "c", Status = "online" }, new FriendInfo { Id = "4", Name = "d" } };
            await _vm.RunAsync("friends.list:all"); await _vm.RunAsync("friends.more");
            Assert.Equal(new[] { "1", "2", "3", "4" }, _vm.Friends.Select(f => f.Id));
            Assert.Equal("online", _vm.Friends[2].Status);   // the fresh row wins
        }

        [Fact]
        public async Task A_desktop_row_keyed_by_username_meets_its_snowflake_row_as_one_person()
        {
            _web.Friends = new List<FriendInfo> { new FriendInfo { Id = "user:bob", Name = "Bob", Username = "bob" }, new FriendInfo { Id = "name:Cy", Name = "Cy" } };
            _web.FriendsMore = new List<FriendInfo> { new FriendInfo { Id = "555000000000000001", Name = "Bob", Username = "bob" }, new FriendInfo { Id = "556000000000000001", Name = "Cy", Username = "cy" } };
            await _vm.RunAsync("friends.list:all"); await _vm.RunAsync("friends.more");
            Assert.Equal(new[] { "555000000000000001", "556000000000000001", "name:Cy" }, _vm.Friends.Select(f => f.Id));   // a name: row carries no username: kept outside the observed window
        }

        [Fact]
        public async Task Add_friend_reports_sent_or_discords_refusal()
        {
            await _vm.RunAsync("friend.add"); Assert.Equal("refused", _vm.LastResult);   // nothing typed
            _vm.AddFriendName = "bob"; await _vm.RunAsync("friend.add");
            Assert.Contains("addfriend:bob", _web.Calls); Assert.False(_vm.AddFriendFailed); Assert.Contains("bob", _vm.AddFriendResult); Assert.Equal("", _vm.AddFriendName);
            _web.AddFriendReply = "\"error:Hm, didn't work.\"";
            await _vm.RunAsync("friend.add:nobody");
            Assert.True(_vm.AddFriendFailed); Assert.Equal("Hm, didn't work.", _vm.AddFriendResult); Assert.NotEqual("ok", _vm.LastResult);
        }

        [Fact]
        public async Task New_dm_ticks_friends_and_creates_a_dm_or_a_group()
        {
            _web.Friends = new List<FriendInfo>
            {
                new FriendInfo { Id = "411", Name = "Alma", Username = "alma" }, new FriendInfo { Id = "412", Name = "Bert", Username = "bert" },
                new FriendInfo { Id = "413", Name = "Cy", Username = "cy" },
            };
            await _vm.RunAsync("friends.list:all");                   // stored: the popout lists the stored All list
            await _vm.RunAsync("panel.newdm:on"); await _vm.RunAsync("newdm.load");
            Assert.True(_vm.NewdmShown); Assert.Equal(3, _vm.NewDmFriends.Count);
            _vm.NewDmQuery = "ber"; Assert.Equal("Bert", _vm.NewDmFriends.Single().Name);
            _vm.NewDmQuery = "";
            await _vm.RunAsync("newdm.create"); Assert.Equal("refused", _vm.LastResult);   // nobody ticked
            await _vm.RunAsync("newdm.tick:411");
            Assert.Equal(1, _vm.NewDmPickCount); Assert.Equal("Create DM", _vm.NewDmCreateLabel);
            await _vm.RunAsync("newdm.create");
            Assert.Contains("startdm:alma", _web.Calls); Assert.False(_vm.NewdmShown); Assert.Equal(0, _vm.NewDmPickCount);
            await _vm.RunAsync("panel.newdm:on"); await _vm.RunAsync("newdm.tick:411"); await _vm.RunAsync("newdm.tick:412");
            Assert.Equal("Create Group DM", _vm.NewDmCreateLabel);
            _vm.NewDmQuery = "cy"; Assert.Equal(3, _vm.NewDmFriends.Count);   // ticked people stay listed while filtering
            await _vm.RunAsync("newdm.create");
            Assert.Contains("group:alma,bert", _web.Calls); Assert.Equal("@me/777", _vm.OpenConversation);
        }
    }
}

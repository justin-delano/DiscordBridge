using System;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Xunit;

namespace DiscordBridge.Tests
{
    /// <summary>A DM's housekeeping: Close DM, Leave Group, Add Friends to DM (the Select Friends popout aimed at it), Remove From Group.</summary>
    public class DmManageTests : IDisposable
    {
        private readonly FakeBackend _web = new FakeBackend { Name = "web" };
        private readonly FakeBackend _desktop = new FakeBackend { Name = "desktop", Caps = Caps.Read | Caps.Voice | Caps.Poll | Caps.Pins | Caps.Volume };
        private readonly string _db = Path.Combine(Path.GetTempPath(), "DiscordBridge.Tests", Guid.NewGuid().ToString("N") + ".db");
        private readonly CacheStore _cache;
        private readonly BridgeViewModel _vm;

        public DmManageTests()
        {
            _cache = new CacheStore(_db);
            _vm = new BridgeViewModel(_web, _desktop, _cache, null) { Mode = BridgeViewModel.BackendMode.Web };
        }
        public void Dispose() { _cache.Dispose(); try { File.Delete(_db); } catch { } }
        private string Order => string.Join(",", _vm.Dms.Select(d => d.Id));
        private async Task<string> Stored() { await _vm.CacheWrites; return string.Join(",", _cache.List<DmInfo>(_vm.WebAccount, "dms").Select(d => d.Id)); }

        [Fact]
        public async Task Closing_a_dm_drops_it_from_the_list_and_the_store_and_a_group_is_left_instead()
        {
            await _vm.RunAsync("refresh");
            await _vm.RunAsync("dm.close:300");
            Assert.Equal("ok", _vm.LastResult); Assert.Equal("301", Order); Assert.Equal("301", await Stored());
            await _vm.RunAsync("dm.close:301");
            Assert.NotEqual("ok", _vm.LastResult); Assert.Equal("301", Order);   // a group has no Close DM
            await _vm.RunAsync("dm.leave:301");
            Assert.Equal("ok", _vm.LastResult); Assert.Equal("", Order); Assert.Equal("", await Stored());
        }

        [Fact]
        public async Task Closing_the_open_dm_goes_home_never_back_into_it()
        {
            await _vm.RunAsync("refresh");
            await _vm.RunAsync("dm.open:300");
            _web.Path = "/channels/@me/300";   // Discord Desktop stays on a DM it just closed
            await _vm.RunAsync("dm.close:300");
            Assert.Equal("ok", _vm.LastResult); Assert.DoesNotContain("still loading", _vm.Status);   // the closed DM was not read again
            Assert.Contains("home", _web.Calls); Assert.True(_vm.AtHome); Assert.True(_vm.FriendsShown);
        }

        [Fact]
        public async Task Leaving_the_open_group_goes_home()
        {
            await _vm.RunAsync("refresh");
            await _vm.RunAsync("dm.open:301");
            Assert.Equal("@me/301", _vm.OpenConversation);
            _web.Path = "/channels/@me";   // Discord shows the Friends page once the open group is left
            await _vm.RunAsync("dm.leave:301");
            Assert.True(_vm.AtHome); Assert.True(_vm.FriendsShown);
        }

        [Fact]
        public async Task Adding_to_a_dm_opens_the_new_group_and_a_group_stays_itself()
        {
            await _vm.RunAsync("refresh");
            _web.Dms.Add(new DmInfo { Id = "777", Name = "new", IsGroup = true });
            await _vm.RunAsync("dm.add:300|pal,buddy");
            Assert.Contains("add:300|pal,buddy", _web.Calls); Assert.Equal("@me/777", _vm.OpenConversation); Assert.Contains("777", Order);
            await _vm.RunAsync("dm.add:301|pal");
            Assert.Equal("ok", _vm.LastResult); Assert.Equal("@me/301", _vm.OpenConversation);
        }

        [Fact]
        public async Task Adding_without_names_aims_the_select_friends_popout_at_that_dm()
        {
            await _vm.RunAsync("refresh");
            await _vm.RunAsync("dm.add:301");
            Assert.True(_vm.NewdmShown); Assert.Equal("301", _vm.NewDmTarget);
            Assert.Equal("Add to Group DM", _vm.NewDmCreateLabel);
            await _vm.RunAsync("newdm.load"); await _vm.RunAsync("newdm.tick:400");
            await _vm.RunAsync("newdm.create");
            Assert.Contains("add:301|friend", _web.Calls); Assert.False(_vm.NewdmShown); Assert.Null(_vm.NewDmTarget);
            await _vm.RunAsync("dm.add:300"); await _vm.RunAsync("panel.newdm:off");
            Assert.Null(_vm.NewDmTarget);   // closed unused: the next popout starts a new DM
        }

        [Fact]
        public async Task Removing_names_the_member_by_username()
        {
            await _vm.RunAsync("dm.remove:301|@pal");
            Assert.Contains("remove:301|@pal", _web.Calls);
            await _vm.RunAsync("dm.remove:301|");
            Assert.DoesNotContain(_web.Calls, c => c == "remove:301|");
        }

        [Fact]
        public async Task A_removal_shrinks_the_group_so_the_next_add_counts_from_there()
        {
            _web.Dms.Find(d => d.Id == "301").MemberCount = 3;
            await _vm.RunAsync("refresh");
            await _vm.RunAsync("dm.remove:301|pal");
            Assert.Equal("ok", _vm.LastResult); Assert.Equal(2, _vm.Dms.First(d => d.Id == "301").MemberCount);
            _web.Dms.Find(d => d.Id == "301").MemberCount = 2;   // Discord's group without them
            await _vm.RunAsync("dm.add:301|pal");
            Assert.Equal("ok", _vm.LastResult);   // 2 + 1, not "3 of 4 people"
        }

        [Fact]
        public async Task A_dm_offers_close_or_leave_and_add_and_only_leave_asks_first()
        {
            await _vm.RunAsync("refresh");
            var one = _vm.ActionsFor(_vm.Dms.First(d => d.Id == "300")); var group = _vm.ActionsFor(_vm.Dms.First(d => d.Id == "301"));
            Assert.Contains(one, a => a.Key == "close" && a.Command == "dm.close:300" && !a.Confirm); Assert.DoesNotContain(one, a => a.Key == "leave");
            Assert.Contains(group, a => a.Key == "leave" && a.Command == "dm.leave:301" && a.Confirm); Assert.DoesNotContain(group, a => a.Key == "close");
            Assert.Contains(group, a => a.Key == "add" && a.Command == "dm.add:301");
            Assert.Equal("dm.leave:301", _vm.Dms.First(d => d.Id == "301").Do["leave"]); Assert.Null(_vm.Dms.First(d => d.Id == "300").Do["leave"]);
        }

        [Fact]
        public async Task A_group_left_in_discord_goes_once_an_open_finds_it_nowhere()
        {
            await _vm.RunAsync("refresh");
            _web.PollDms = new System.Collections.Generic.List<UnreadRow> { new UnreadRow { Id = "301", Unread = true, Mentions = 2 } };
            await _vm.RefreshLightAsync();
            _web.Dms.RemoveAll(d => d.Id == "301"); _web.GoneDms.Add("301"); _web.PollDms = null;
            await _vm.RunAsync("refresh");
            Assert.Contains("301", Order);                                   // a read without it proves nothing: Discord renders part of its list
            _web.Path = "/channels/@me/300";                                  // Discord stays where it was
            await _vm.RunAsync("dm.open:301");
            Assert.NotEqual("ok", _vm.LastResult); Assert.Equal("300", Order); Assert.Equal("300", await Stored());
        }

        [Fact]
        public async Task A_group_discord_made_short_of_people_says_so()
        {
            _web.Dms.Add(new DmInfo { Id = "777", Name = "new", IsGroup = true, MemberCount = 2 });
            await _vm.RunAsync("dm.creategroup:pal,stranger");
            Assert.Equal("partial", _vm.LastResult); Assert.Equal("@me/777", _vm.OpenConversation);
            _web.Dms.Find(d => d.Id == "777").MemberCount = 3;
            await _vm.RunAsync("dm.creategroup:pal,buddy");
            Assert.Equal("ok", _vm.LastResult);
            _web.AddsShort = true;
            await _vm.RunAsync("dm.add:777|stranger");   // a group of 3 + 1 that still reads 3
            Assert.Equal("partial", _vm.LastResult);
        }
    }
}

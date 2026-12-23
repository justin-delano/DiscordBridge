using System.Collections.Generic;
using System.ComponentModel;
using System.Linq;
using System.Threading.Tasks;
using Xunit;

namespace DiscordBridge.Tests
{
    /// <summary>A desktop sidebar thread is `label:&lt;name&gt;` until an open teaches its id (owner: its badge stayed, then it showed twice).</summary>
    [Collection("ViewModel")]
    public class ThreadLabelTests : ViewModelTestBase
    {
        private const string Thread = "1567190704617426955", Forum = "200", OtherForum = "201";
        private static ChannelInfo Th(string id, string parent, int mentions = 0) =>
            new ChannelInfo { Id = id, GuildId = "100", Name = "DiscordBridge", Kind = "thread", ParentId = parent, Mentions = mentions, Unread = mentions > 0 };

        [Fact]
        public void A_label_thread_takes_the_one_id_of_its_name_under_its_parent()
        {
            var shown = new List<ChannelInfo> { Th("label:DiscordBridge", Forum, 1) };
            BridgeViewModel.RekeyRooms(shown, new List<ChannelInfo> { Th(Thread, Forum) });
            Assert.Equal(Thread, shown[0].Id);
            Assert.Equal(new[] { Thread }, BridgeViewModel.Overlay(shown, new List<ChannelInfo> { Th(Thread, Forum) }, c => c.Id).Select(c => c.Id));   // one row

            var elsewhere = new List<ChannelInfo> { Th("label:DiscordBridge", Forum) };
            BridgeViewModel.RekeyRooms(elsewhere, new List<ChannelInfo> { Th(Thread, OtherForum) });
            Assert.Equal("label:DiscordBridge", elsewhere[0].Id);                      // another parent's thread of that name

            var two = new List<ChannelInfo> { Th("label:DiscordBridge", null) };
            BridgeViewModel.RekeyRooms(two, new List<ChannelInfo> { Th(Thread, Forum), Th("1567190704617426999", OtherForum) });
            Assert.Equal("label:DiscordBridge", two[0].Id);                            // two ids: nothing
        }

        [Fact]
        public async Task An_opened_label_thread_takes_the_polled_id_and_its_badge_clears()
        {
            _web.Channels.Add(Th("label:DiscordBridge", Forum, 1));
            await _vm.RunAsync("refresh"); await _vm.RunAsync("guild.open:100");
            Assert.Equal(1, _vm.Channels.Single(c => c.Name == "DiscordBridge").Mentions);
            _web.PollChannels = new List<UnreadRow> { new UnreadRow { Id = Thread, Name = "DiscordBridge" } };   // the open taught the id; read
            await _vm.RefreshLightAsync();
            var row = Assert.Single(_vm.Channels, c => c.Name == "DiscordBridge");
            Assert.Equal(Thread, row.Id); Assert.Equal(0, row.Mentions); Assert.False(row.Unread);
        }

        [Fact]
        public async Task A_label_thread_whose_title_holds_a_slash_opens_by_its_whole_title()
        {
            const string Title = "RecompNite: A Recomp/Decomp catalog";
            await _vm.RunAsync("refresh"); await _vm.RunAsync("guild.open:100");
            await _vm.RunAsync("post.open:100/label:" + Title);
            Assert.Contains("post:100/label:" + Title, _web.Calls);
        }

        [Fact]
        public async Task A_read_server_and_dm_badge_change_on_the_shown_row()
        {
            await _vm.RunAsync("refresh");
            var server = _vm.Servers.First(s => s.Id == "100"); var dm = _vm.Dms.First(d => d.Id == "300");
            var changed = new List<string>();
            ((INotifyPropertyChanged)server).PropertyChanged += (s, e) => changed.Add("s." + e.PropertyName);
            ((INotifyPropertyChanged)dm).PropertyChanged += (s, e) => changed.Add("d." + e.PropertyName);
            _web.PollServers = new List<UnreadRow> { new UnreadRow { Id = "100", Unread = true, Mentions = 1 } };
            _web.PollDms = new List<UnreadRow> { new UnreadRow { Id = "300", Unread = true, Mentions = 1 } };
            await _vm.RefreshLightAsync();
            _web.PollServers = new List<UnreadRow> { new UnreadRow { Id = "100" } };
            _web.PollDms = new List<UnreadRow> { new UnreadRow { Id = "300" } };
            await _vm.RefreshLightAsync();
            Assert.Same(server, _vm.Servers.First(s => s.Id == "100")); Assert.Equal(0, server.Mentions); Assert.False(server.Unread);
            Assert.Equal(0, dm.Mentions); Assert.False(dm.Unread);
            Assert.Contains("s.Mentions", changed); Assert.Contains("s.Unread", changed);
            Assert.Contains("d.Mentions", changed); Assert.Contains("d.Unread", changed);
        }
    }
}

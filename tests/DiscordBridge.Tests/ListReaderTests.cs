using System;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Newtonsoft.Json.Linq;
using Xunit;

namespace DiscordBridge.Tests
{
    [Collection("WebView2")]
    public class ListReaderTests
    {
        [Fact]
        public Task A_page_returns_current_rows_even_when_every_id_was_seen_before() => StaTest.Run(async () =>
        {
            if (DiscordHost.RuntimeVersion() == null) return;
            using (var host = new DiscordHost(Path.Combine(Path.GetTempPath(), "DiscordBridge.Tests", "list-pager-" + Guid.NewGuid().ToString("N"))))
            {
                host.AttachOffscreen(); await host.InitializeAsync(navigateHome: false);
                var reader = new DiscordReader(host) { StepsPerPage = 0 };
                var pager = new DiscordReader.ListPager<string>
                {
                    Name = "test", Key = x => x,
                    StepJs = _ => "({items:['a','b','c'],ready:true,top:0,max:100,step:50,found:true,anchor:'list'})"
                };
                Assert.Equal(new[] { "a", "b", "c" }, await reader.NextPageAsync(pager));
                Assert.True(pager.AtTop); Assert.False(pager.AtEnd); Assert.False(pager.Done);
                pager.StepJs = _ => "({items:['b'],ready:true,top:100,max:100,step:50,found:true,anchor:'list'})";
                Assert.Empty(await reader.NextPageAsync(pager));
                Assert.Equal(new[] { "b" }, pager.Window);
                Assert.False(pager.AtTop); Assert.True(pager.AtEnd); Assert.True(pager.Done);
                Assert.Equal(new[] { "a", "c", "b" }, BridgeViewModel.Overlay(pager.All, pager.Window, x => x, pager.AtTop, pager.AtEnd));
            }
        });

        [Fact]
        public Task Poll_and_pager_distinguish_an_empty_friend_list_from_missing_or_loading_content() => StaTest.Run(async () =>
        {
            if (DiscordHost.RuntimeVersion() == null) return;
            var dir = Path.Combine(Path.GetTempPath(), "DiscordBridge.Tests", "list-empty-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(dir);
            File.WriteAllText(Path.Combine(dir, "empty.html"), "<html><body><div class='privateChannels_test'><div class='privateChannelsHeaderContainer_test'></div></div>" +
                "<div role='tabpanel' id='all-tab'><div class='emptyStateContainer_test'></div></div></body></html>");
            using (var host = new DiscordHost(Path.Combine(dir, "webview2")))
            {
                host.AttachOffscreen(); await host.InitializeAsync(navigateHome: false);
                Assert.True(await host.LoadFixtureAsync(dir, "empty.html"));
                var reader = new DiscordReader(host); await reader.SyncSelectorsAsync();
                var pager = reader.NewFriendPager(); Assert.Empty(await reader.NextPageAsync(pager));
                Assert.True(pager.AtTop); Assert.True(pager.AtEnd);
                var poll = JObject.Parse(await host.EvalAsync(Scripts.PollSnapshot(null, null)));
                Assert.Empty((JArray)poll["friends"]); Assert.True((bool)poll["friendsTop"]); Assert.True((bool)poll["friendsEnd"]);
                Assert.Empty((JArray)poll["dmList"]); Assert.True((bool)poll["dmListTop"]); Assert.True((bool)poll["dmListEnd"]);

                await host.EvalAsync("document.querySelector('#all-tab').innerHTML=''; document.querySelector('.privateChannels_test').innerHTML=''; true");
                pager = reader.NewFriendPager(); Assert.Empty(await reader.NextPageAsync(pager));
                Assert.False(pager.AtTop); Assert.False(pager.AtEnd);
                poll = JObject.Parse(await host.EvalAsync(Scripts.PollSnapshot(null, null)));
                Assert.False((bool)poll["friendsTop"]); Assert.False((bool)poll["friendsEnd"]);
                Assert.False((bool)poll["dmListTop"]); Assert.False((bool)poll["dmListEnd"]);

                await host.EvalAsync("document.body.innerHTML=''; true");
                pager = reader.NewFriendPager(); Assert.Empty(await reader.NextPageAsync(pager));
                Assert.False(pager.AtTop); Assert.False(pager.AtEnd);
                poll = JObject.Parse(await host.EvalAsync(Scripts.PollSnapshot(null, null)));
                Assert.Equal(JTokenType.Null, poll["friends"].Type); Assert.Equal(JTokenType.Null, poll["dmList"].Type);
            }
        });

        [Fact]
        public Task The_poll_reads_the_visible_friends_and_dms_with_their_list_edges() => StaTest.Run(async () =>
        {
            if (DiscordHost.RuntimeVersion() == null) return;
            using (var host = new DiscordHost(Path.Combine(Path.GetTempPath(), "DiscordBridge.Tests", "list-poll-" + Guid.NewGuid().ToString("N"))))
            {
                host.AttachOffscreen(); await host.InitializeAsync(navigateHome: false);
                var reader = new DiscordReader(host); await reader.SyncSelectorsAsync();
                var dir = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "fixtures", "web");
                Assert.True(await host.LoadFixtureAsync(dir, "friends-all.html"));
                var poll = await reader.PollAsync(null, null);
                Assert.Equal("all", poll.FriendsTab);
                Assert.NotEmpty(poll.Friends); Assert.NotEmpty(poll.DmList);
                Assert.Equal((await reader.GetFriendsInViewAsync()).Select(f => f.Id), poll.Friends.Select(f => f.Id));
                Assert.True(poll.FriendsTop); Assert.False(poll.FriendsEnd);
                await host.EvalAsync(Scripts.FriendsStep(reader.Selectors, 1000000));
                poll = await reader.PollAsync(null, null);
                Assert.False(poll.FriendsTop); Assert.True(poll.FriendsEnd);
            }
        });
    }
}

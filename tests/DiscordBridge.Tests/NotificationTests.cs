using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Xunit;

namespace DiscordBridge.Tests
{
    /// <summary>The notification feed: badge rises (first sight seeds), the open conversation's rows, hub sources, de-duplication, calls.</summary>
    public class NotificationTests : IDisposable
    {
        private readonly FakeBackend _web = new FakeBackend { Name = "web" };
        private readonly FakeBackend _desktop = new FakeBackend { Name = "desktop", Caps = Caps.Read | Caps.Voice | Caps.Poll | Caps.Pins | Caps.Volume };
        private readonly string _db = Path.Combine(Path.GetTempPath(), "DiscordBridge.Tests", Guid.NewGuid().ToString("N") + ".db");
        private readonly CacheStore _cache;
        private readonly BridgeViewModel _vm;

        public NotificationTests()
        {
            _cache = new CacheStore(_db);
            _vm = new BridgeViewModel(_web, _desktop, _cache, null) { Mode = BridgeViewModel.BackendMode.Web };
        }
        public void Dispose() { _cache.Dispose(); try { File.Delete(_db); } catch { } }

        [Fact]
        public async Task A_dm_badge_rise_is_one_notification_and_old_badges_are_not()
        {
            await _vm.RunAsync("refresh");
            _web.PollDms = new List<UnreadRow> { new UnreadRow { Id = "300" }, new UnreadRow { Id = "301", Unread = true, Mentions = 2 } };
            await _vm.RefreshLightAsync();
            Assert.Empty(_vm.Notifications);                                           // first sight: recorded only
            _web.PollDms = new List<UnreadRow> { new UnreadRow { Id = "300", Unread = true, Mentions = 1 }, new UnreadRow { Id = "301", Unread = true, Mentions = 3 } };
            var seq = _vm.NotificationSeq;
            await _vm.RefreshLightAsync();
            var n = Assert.Single(_vm.Notifications);
            Assert.Equal("@me/301", n.Key); Assert.Equal("crew", n.Author); Assert.Equal(3, n.Count); Assert.Equal("dm.open:301", n.OpenCommand);   // 300 is open: its rows show it
            Assert.Equal(seq + 1, _vm.NotificationSeq); Assert.True(_vm.HasNewNotification); Assert.Same(n, _vm.LastNotification);
            await _vm.RefreshLightAsync();
            Assert.Single(_vm.Notifications);                                          // unchanged badge: nothing
            await _vm.RunAsync("notify.seen"); Assert.False(_vm.HasNewNotification);
        }

        [Fact]
        public async Task A_web_notification_without_a_conversation_opens_where_its_own_click_lands()
        {
            await _vm.RunAsync("refresh");
            _vm.Notify(new DiscordNotification { Kind = "message", Source = "web", Author = "someone", Text = "over here", Click = () => _web.Path = "/channels/100/200" });
            await _vm.RunAsync("notify.open");
            Assert.Equal("100/200", _vm.Notifications[0].Key); Assert.Equal("100/200", _vm.OpenConversation); Assert.Contains("ch:100/200", _web.Calls);
        }

        [Fact]
        public async Task A_click_that_moves_nothing_opens_nothing()
        {
            await _vm.RunAsync("refresh");
            _vm.ClickLandsMs = 200; var open = _vm.OpenConversation;
            _vm.Notify(new DiscordNotification { Kind = "message", Source = "web", Author = "someone", Text = "nowhere", Click = () => { } });
            await _vm.RunAsync("notify.open");
            Assert.Null(_vm.Notifications[0].Key); Assert.Equal(open, _vm.OpenConversation);
        }

        [Theory]
        [InlineData(false, true)]
        [InlineData(true, false)]
        public async Task A_server_mention_opens_its_one_mentioned_channel(bool two, bool opened)
        {
            _web.Channels.Add(new ChannelInfo { Id = "203", GuildId = "100", Name = "news", Mentions = 1 });
            if (two) _web.Channels[1].Mentions = 1;
            await _vm.RunAsync("refresh");
            _vm.Notify(new DiscordNotification { Kind = "mention", Source = "badge", Key = "100", ServerId = "100", Title = "Guild", Count = 1 });
            await _vm.RunAsync("notify.open");
            Assert.Contains("guild:100", _web.Calls); Assert.Equal(opened, _web.Calls.Contains("ch:100/203"));
        }

        [Fact]
        public async Task A_server_counts_mentions_and_its_plain_unread_only_when_asked()
        {
            await _vm.RunAsync("refresh");
            _web.PollServers = new List<UnreadRow> { new UnreadRow { Id = "100" } };
            await _vm.RefreshLightAsync();
            _web.PollServers = new List<UnreadRow> { new UnreadRow { Id = "100", Unread = true } };
            await _vm.RefreshLightAsync();
            Assert.Empty(_vm.Notifications);
            Assert.True(_vm.Servers.Single(s => s.Id == "100").Unread); Assert.Equal(1, _vm.UnreadServers);
            _web.PollServers = new List<UnreadRow> { new UnreadRow { Id = "100", Unread = true, Mentions = 1 } };
            await _vm.RefreshLightAsync();
            var n = Assert.Single(_vm.Notifications);
            Assert.Equal("mention", n.Kind); Assert.Equal("guild.open:100", n.OpenCommand); Assert.Equal("1 mention(s)", n.Summary);
        }

        [Fact]
        public async Task A_badge_then_its_text_is_one_entry_and_two_sources_of_one_text_are_one()
        {
            await _vm.RunAsync("refresh");
            _vm.Notify(new DiscordNotification { Kind = "message", Source = "badge", Key = "@me/300", Author = "friend", Count = 1 });
            _vm.Notify(new DiscordNotification { Kind = "message", Source = "web", Key = "@me/300", Author = "friend", Text = "hi there" });
            var n = Assert.Single(_vm.Notifications);
            Assert.Equal("hi there", n.Summary); Assert.Equal("web", n.Source); Assert.Equal(2, _vm.NotificationSeq);
            _vm.Notify(new DiscordNotification { Kind = "message", Source = "poll", Author = "friend", Text = "hi there" });
            _vm.Notify(new DiscordNotification { Kind = "message", Source = "badge", Key = "@me/300", Count = 1 });
            Assert.Single(_vm.Notifications);                                          // the toast and the late badge of the same message
            _vm.Notify(new DiscordNotification { Kind = "message", Source = "web", Key = "@me/300", Author = "friend", Text = "second", MessageId = "9" });
            _vm.Notify(new DiscordNotification { Kind = "message", Source = "poll", Key = "@me/300", Author = "friend", Text = "second", MessageId = "9" });
            Assert.Equal(2, _vm.Notifications.Count); Assert.Equal("second", _vm.Notifications[0].Text);
            await _vm.RunAsync("notify.dismiss:0"); Assert.Equal("hi there", Assert.Single(_vm.Notifications).Text);
            await _vm.RunAsync("notify.clear"); Assert.Empty(_vm.Notifications); Assert.Null(_vm.LastNotification);
        }

        [Fact]
        public async Task Desktop_dm_pills_map_by_name_and_a_pill_that_came_back_rises_again()
        {
            _vm.Mode = BridgeViewModel.BackendMode.Desktop;
            _desktop.PollDms = new List<UnreadRow> { new UnreadRow { Id = "name:crew", Unread = true, Mentions = 1 } };   // unread before we start
            await _vm.RunAsync("refresh"); await _vm.RunAsync("dms.list");
            await _vm.RefreshLightAsync();
            Assert.True(_vm.Notifications.Count == 0, string.Join(" / ", _vm.Notifications)); Assert.Equal(1, _vm.UnreadDms);   // there at the first read: recorded only
            _desktop.PollDms = new List<UnreadRow>();
            await _vm.RefreshLightAsync();                                                 // read in Discord: the pill went
            _desktop.PollDms = new List<UnreadRow> { new UnreadRow { Id = "name:crew", Unread = true, Mentions = 1 } };
            await _vm.RefreshLightAsync();
            var n = Assert.Single(_vm.Notifications); Assert.Equal("@me/301", n.Key); Assert.Equal("crew", n.Author);
            _desktop.PollDms = new List<UnreadRow> { new UnreadRow { Id = "name:nobody", Unread = true, Mentions = 5 } };
            await _vm.RefreshLightAsync();
            Assert.Single(_vm.Notifications);                                              // a name no DM carries: nothing
        }

        [Fact]
        public async Task A_channel_mention_rise_is_one_notification_and_its_plain_unread_only_when_asked()
        {
            await _vm.RunAsync("refresh"); await _vm.RunAsync("guild.open:100");
            await _vm.RunAsync("dm.open:300");                                         // the channel is not the open conversation
            _web.PollChannels = new List<UnreadRow> { new UnreadRow { Id = "200" } };
            await _vm.RefreshLightAsync();
            _web.PollChannels = new List<UnreadRow> { new UnreadRow { Id = "200", Unread = true } };
            await _vm.RefreshLightAsync();
            Assert.Empty(_vm.Notifications);                                           // plain unread: Discord's default notifies mentions
            _web.PollChannels = new List<UnreadRow> { new UnreadRow { Id = "200", Unread = true, Mentions = 1 } };
            await _vm.RefreshLightAsync();
            var n = Assert.Single(_vm.Notifications);
            Assert.Equal("mention", n.Kind); Assert.Equal("100/200", n.Key); Assert.Equal("#general", n.Title);
            await _vm.RefreshLightAsync();
            Assert.Single(_vm.Notifications);                                          // unchanged: nothing
        }

        [Fact]
        public async Task A_mention_raising_its_channel_and_its_server_is_one_notification()
        {
            await _vm.RunAsync("refresh"); await _vm.RunAsync("guild.open:100"); await _vm.RunAsync("dm.open:300");
            _web.PollServers = new List<UnreadRow> { new UnreadRow { Id = "100" } };
            _web.PollChannels = new List<UnreadRow> { new UnreadRow { Id = "200" } };
            await _vm.RefreshLightAsync();
            _web.PollServers = new List<UnreadRow> { new UnreadRow { Id = "100", Unread = true, Mentions = 1 } };
            _web.PollChannels = new List<UnreadRow> { new UnreadRow { Id = "200", Unread = true, Mentions = 1 } };
            await _vm.RefreshLightAsync();
            Assert.Equal("100/200", Assert.Single(_vm.Notifications).Key);              // the channel's, not the server's too
            _web.PollServers = new List<UnreadRow> { new UnreadRow { Id = "100", Unread = true, Mentions = 2 } };   // a channel not rendered
            await _vm.RefreshLightAsync();
            Assert.Equal(2, _vm.Notifications.Count); Assert.Equal("100", _vm.Notifications[0].Key);
        }

        [Fact]
        public async Task Pills_read_before_the_column_was_drawn_make_no_startup_burst()
        {
            _vm.Mode = BridgeViewModel.BackendMode.Desktop;
            _desktop.PillsRead = false; _desktop.PollDms = new List<UnreadRow>();        // Discord booting: no column, no pills yet
            await _vm.RunAsync("refresh"); await _vm.RunAsync("dms.list");               // the stored DMs; each command's tail poll
            await _vm.RefreshLightAsync();
            _desktop.PillsRead = true; _desktop.PollDms = new List<UnreadRow> { new UnreadRow { Id = "name:crew", Unread = true, Mentions = 4 } };   // unread before we started
            await _vm.RefreshLightAsync();
            Assert.Empty(_vm.Notifications);
            _desktop.PollDms = new List<UnreadRow>(); await _vm.RefreshLightAsync();    // read in Discord
            _desktop.PollDms = new List<UnreadRow> { new UnreadRow { Id = "name:crew", Unread = true, Mentions = 1 } };
            await _vm.RefreshLightAsync();
            Assert.Equal("@me/301", Assert.Single(_vm.Notifications).Key);              // a real message still rises
        }

        [Fact]
        public async Task A_pill_naming_two_dms_resets_neither()
        {
            _vm.Mode = BridgeViewModel.BackendMode.Desktop;
            _desktop.Dms.Add(new DmInfo { Id = "302", Name = "crew" });
            _desktop.PollDms = new List<UnreadRow> { new UnreadRow { Id = "name:crew", Unread = true, Mentions = 2 } };   // which crew: unknown
            await _vm.RunAsync("refresh"); await _vm.RunAsync("dms.list");
            await _vm.RefreshLightAsync(); await _vm.RefreshLightAsync();
            _vm.Dms.Single(d => d.Id == "302").Name = "other crew";                     // the list tells them apart now
            await _vm.RefreshLightAsync();
            Assert.Empty(_vm.Notifications);                                           // the same old unread: first sight
        }

        [Fact]
        public async Task Another_tier_reading_the_same_badges_is_no_rise()
        {
            _vm.Mode = BridgeViewModel.BackendMode.Web;
            await _vm.RunAsync("refresh");
            _web.PollDms = new List<UnreadRow> { new UnreadRow { Id = "301", Unread = true } };   // Home's row: no count
            await _vm.RefreshLightAsync();
            _desktop.PollDms = new List<UnreadRow> { new UnreadRow { Id = "name:crew", Unread = true, Mentions = 3 } };   // the app's pill counts
            _vm.Mode = BridgeViewModel.BackendMode.Desktop;
            await _vm.RunAsync("refresh"); await _vm.RunAsync("dms.list");
            await _vm.RefreshLightAsync();
            Assert.Empty(_vm.Notifications);
        }

        [Fact]
        public void A_badge_gaining_its_text_is_counted_once()
        {
            _vm.Notify(new DiscordNotification { Kind = "message", Source = "badge", Key = "@me/300", Author = "friend", Count = 1 });
            _vm.Notify(new DiscordNotification { Kind = "message", Source = "web", Key = "@me/300", Author = "friend", Text = "hi there" });
            Assert.Equal(1, _vm.UnseenNotifications); Assert.Equal(2, _vm.NotificationSeq); Assert.Equal("hi there", _vm.LastNotification.Summary);
            _vm.Notify(new DiscordNotification { Kind = "message", Source = "web", Key = "@me/300", Author = "friend", Text = "again", MessageId = "9" });
            Assert.Equal(2, _vm.UnseenNotifications);                                  // another message counts
        }

        [Fact]
        public async Task History_an_open_loads_is_no_notification_and_a_new_row_is()
        {
            _cache.PutUsers(new[] { new CacheStore.UserRow { Id = "11", Username = "fake", Seen = 1 }, new CacheStore.UserRow { Id = "22", Username = "friend", Seen = 1 } });
            await _vm.RunAsync("refresh"); await _vm.RunAsync("dm.open:300");
            string Flake(DateTime at) => (((ulong)new DateTimeOffset(at).ToUnixTimeMilliseconds() - 1420070400000UL) << 22).ToString();
            _web.Messages.Add(new MessageInfo { Id = Flake(DateTime.UtcNow.AddSeconds(-30)), ChannelId = _web.Messages[0].ChannelId, AuthorId = "22", Author = "friend", Text = "written before the open" });
            await _vm.RefreshLightAsync();
            Assert.Empty(_vm.Notifications);
            _web.Messages.Add(new MessageInfo { Id = Flake(DateTime.UtcNow), ChannelId = _web.Messages[0].ChannelId, AuthorId = "22", Author = "friend", Text = "new" });
            await _vm.RefreshLightAsync();
            Assert.Equal("new", Assert.Single(_vm.Notifications).Text);
        }

        [Fact]
        public async Task An_open_server_channel_notifies_mentions_only_unless_asked()
        {
            _cache.PutUsers(new[] { new CacheStore.UserRow { Id = "11", Username = "fake", Seen = 1 }, new CacheStore.UserRow { Id = "22", Username = "friend", Seen = 1 } });
            foreach (var x in _web.Messages) x.ChannelId = "200";
            await _vm.RunAsync("refresh"); await _vm.RunAsync("ch.open:100/200");
            string Flake(int s) => (((ulong)DateTimeOffset.UtcNow.AddSeconds(s).ToUnixTimeMilliseconds() - 1420070400000UL) << 22).ToString();
            async Task Row(int s, string text, bool mention = false)
            {
                _web.Messages.Add(new MessageInfo { Id = Flake(s), ChannelId = "200", AuthorId = "22", Author = "friend", Text = text, MentionsMe = mention });
                await _vm.RefreshLightAsync();
            }
            await Row(1, "plain");
            Assert.Empty(_vm.Notifications);                                           // mentions only by default
            await Row(2, "ping", mention: true);
            Assert.Equal("ping", Assert.Single(_vm.Notifications).Text);
            var ch = _vm.Channels.Single(c => c.Id == "200");
            ch.NotifyLevel = "all"; await Row(3, "all now");
            Assert.Equal("all now", _vm.Notifications[0].Text);
            ch.Muted = true; await Row(4, "muted plain");
            Assert.Equal("all now", _vm.Notifications[0].Text);
            ch.Muted = false; ch.NotifyLevel = "nothing"; await Row(5, "nothing ping", mention: true);
            Assert.Equal("all now", _vm.Notifications[0].Text);
            ch.NotifyLevel = null; _vm.NotifyServerUnread = true; await Row(6, "asked");
            Assert.Equal("asked", _vm.Notifications[0].Text);
        }

        [Fact]
        public async Task A_ring_is_one_call_notification_that_answers()
        {
            _vm.Mode = BridgeViewModel.BackendMode.Auto;
            await _vm.RunAsync("refresh");
            _desktop.Voice = new VoiceState { IncomingCall = true, Ringing = true, IncomingName = "friend" };
            await _vm.RefreshLightAsync(); await _vm.RefreshLightAsync();
            var n = Assert.Single(_vm.Notifications);
            Assert.Equal("call", n.Kind); Assert.True(n.IsCall); Assert.Equal("@me/300", n.Key); Assert.Equal("Incoming call", n.Summary);
            Assert.Contains(_vm.ActionsFor(n), a => a.Command == "voice.answer");
            await _vm.RunAsync("notify.open:0");
            Assert.Contains("answer", _desktop.Calls);
        }

        [Fact]
        public async Task A_call_that_only_goes_on_raises_no_call_notification()
        {
            _vm.Mode = BridgeViewModel.BackendMode.Auto;
            await _vm.RunAsync("refresh");
            _desktop.Voice = new VoiceState { IncomingCall = true, Incoming = "300" };   // left the call: the open DM's panel offers Join, nothing rings
            await _vm.RefreshLightAsync(); await _vm.RefreshLightAsync();
            Assert.True(_vm.HasIncomingCall); Assert.False(_vm.Ringing);
            Assert.DoesNotContain(_vm.Notifications, n => n.IsCall);
        }

        [Fact]
        public void A_call_and_its_badge_are_one_entry_and_a_video_ring_says_so()
        {
            _vm.Notify(new DiscordNotification { Kind = "message", Source = "badge", Key = "@me/300", Count = 1 });
            _vm.Notify(new DiscordNotification { Kind = "videocall", Source = "call", Key = "@me/300", Author = "friend" });
            _vm.Notify(new DiscordNotification { Kind = "message", Source = "badge", Key = "@me/300", Count = 2 });
            var n = Assert.Single(_vm.Notifications);
            Assert.Equal("videocall", n.Kind); Assert.Equal("Incoming video call", n.Summary);
        }
    }
}

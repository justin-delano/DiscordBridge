using System.Collections.Generic;
﻿using System.Linq;
using System.Threading.Tasks;
using Xunit;

namespace DiscordBridge.Tests
{
    /// <summary>The command queue: loads never make a command wait, newer commands cut older ones.</summary>
    [Collection("ViewModel")]
    public class ViewModelQueueTests : ViewModelTestBase
    {
        [Fact]
        public async Task A_list_filling_itself_never_makes_a_command_wait()
        {
            await _vm.RunAsync("dm.open:300");
            _vm.Pinned.Add(new MessageInfo { Id = "9", Text = "another conversation's pin" });
            _web.Slow = "pins";
            var show = _vm.RunAsync("pins.show");
            await Within(_vm.RunAsync("msg.send:x"), "msg.send behind a pins read");   // the user's command cuts the read
            await Within(show, "the cut pins.show");
            Assert.Contains("send:x", _web.Calls);
            Assert.Empty(_vm.Pinned);                                                  // nothing stored for this one: empty, never the last conversation's
        }

        [Fact]
        public async Task A_list_load_already_waiting_is_not_queued_again()
        {
            _web.Slow = "dm:";
            var open = _vm.RunAsync("dm.open:301");
            var first = _vm.RunAsync("pins.show"); var again = _vm.RunAsync("pins.show");   // an open that changed OpenConversation twice
            await Within(_web.Blocked.Task, "the blocked open"); await Within(again, "the duplicate load");
            Assert.True(again.IsCompleted); Assert.False(first.IsCompleted);
            _web.Release.SetResult(true); await Within(Task.WhenAll(open, first), "open + pins");
            Assert.Single(_web.Calls, c => c == "pins");
        }

        [Fact]
        public async Task A_newer_open_cuts_the_running_one()
        {
            _web.Slow = "ch:";
            var first = _vm.RunAsync("ch.open:100/200");
            await Within(_vm.RunAsync("dm.open:300"), "dm.open");
            await Within(first, "the cut ch.open");
            Assert.Equal("@me/300", _vm.OpenConversation);
            Assert.True(_web.Calls.IndexOf("ch:100/200") < _web.Calls.IndexOf("dm:300"));
        }

        [Fact]
        public async Task A_server_open_cut_by_nothing_but_a_page_of_the_list_still_lands()
        {
            await _vm.RunAsync("guild.open:100");
            _web.Slow = "guild:101";
            var open = _vm.RunAsync("guild.open:101");
            await Within(_web.Blocked.Task, "the blocked open");
            await Within(Task.WhenAny(_vm.RunAsync("channels.above"), Task.Delay(200)), "the scroll's page");   // the sidebar scrolled to its top meanwhile
            _web.Release.SetResult(true); await Within(open, "the open");
            Assert.Equal("101", _vm.OpenGuildId);                                     // the page never cuts the user's press
        }

        [Fact]
        public async Task A_server_open_that_fails_puts_back_the_server_Discord_shows()
        {
            await _vm.RunAsync("guild.open:100");
            _cache.PutList("fake", "channels/999", new List<ChannelInfo> { new ChannelInfo { Id = "900", GuildId = "999", Name = "elsewhere" } }, c => c.Id);
            await _vm.RunAsync("guild.open:999");                                      // painted from the store, then Discord never switched
            Assert.Equal("100", _vm.OpenGuildId);
            Assert.DoesNotContain(_vm.Channels, c => c.Id == "900");
            Assert.Contains(_vm.Channels, c => c.Id == "200");
        }

        [Fact]
        public async Task A_send_waits_for_the_open_before_it()
        {
            _web.Slow = "ch:";
            var open = _vm.RunAsync("ch.open:100/200");
            var send = _vm.RunAsync("msg.send:x");
            await Within(_web.Blocked.Task, "the blocked open");
            Assert.False(open.IsCompleted); Assert.DoesNotContain("send:x", _web.Calls);
            _web.Release.SetResult(true);
            await Within(Task.WhenAll(open, send), "open + send");
            Assert.Equal("100/200", _vm.OpenConversation);
            Assert.True(_web.Calls.IndexOf("ch:100/200") < _web.Calls.IndexOf("send:x"));
        }

        [Fact]
        public async Task A_queued_open_is_dropped_for_a_newer_one()
        {
            _web.Slow = "send:";
            var send = _vm.RunAsync("msg.send:x");                       // never cut
            var b = _vm.RunAsync("dm.open:300"); var c = _vm.RunAsync("dm.open:301");
            _web.Release.SetResult(true);
            await Within(Task.WhenAll(send, b, c), "send, b, c");
            Assert.DoesNotContain("dm:300", _web.Calls); Assert.Contains("dm:301", _web.Calls);
            Assert.Equal("@me/301", _vm.OpenConversation);
        }

        [Fact]
        public async Task A_device_pick_cuts_the_device_read()
        {
            _web.Slow = "devices:Input";
            var read = _vm.RunAsync("audio.devices");
            await Within(_vm.RunAsync("audio.output:Mic B"), "audio.output");
            await Within(read, "the cut audio.devices");
            Assert.Contains("devices:Output=Mic B", _web.Calls); Assert.DoesNotContain("devices:Output", _web.Calls);
            Assert.True(_vm.OutputDevices.Single(d => d.Name == "Mic B").Selected);
        }

        [Fact]
        public async Task A_completed_but_faulted_task_fails_the_wait_helper()
        {
            var failure = new System.InvalidOperationException("backend failed");
            Assert.Same(failure, await Assert.ThrowsAsync<System.InvalidOperationException>(() => Within(Task.FromException(failure), "faulted work")));
        }

        [Fact]
        public async Task A_first_run_whose_startup_read_found_no_servers_fills_them_once_the_poll_sees_some()
        {
            var servers = _web.Servers; _web.Servers = new System.Collections.Generic.List<ServerInfo>();
            await _vm.RunAsync("refresh");                                   // the column not rendered yet: nothing stored, nothing shown
            Assert.Empty(_vm.Servers);
            _web.Servers = servers; _web.PollServers.Add(new UnreadRow { Id = "100" });
            await _vm.RefreshLightAsync();
            Assert.NotNull(_vm.ServersRetry); await Within(_vm.ServersRetry, "the poll's refresh");
            Assert.Equal("100", Assert.Single(_vm.Servers).Id);
        }

        [Fact]
        public async Task A_filled_server_list_or_a_column_without_servers_queues_no_refresh()
        {
            await _vm.RefreshLightAsync();                                   // no servers in the column either
            Assert.Null(_vm.ServersRetry);
            await _vm.RunAsync("refresh"); _web.PollServers.Add(new UnreadRow { Id = "100" });
            await _vm.RefreshLightAsync();
            Assert.Null(_vm.ServersRetry);
        }
    }
}

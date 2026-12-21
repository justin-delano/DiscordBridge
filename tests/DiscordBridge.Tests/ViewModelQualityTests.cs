using System;
using System.Collections.Concurrent;
using System.Linq;
using System.Reflection;
using System.Threading.Tasks;
using System.Windows.Threading;
using Xunit;

namespace DiscordBridge.Tests
{
    [Collection("ViewModel")]
    public class ViewModelQualityTests : ViewModelTestBase
    {
        [Fact]
        public async Task Completion_logs_do_not_repeat_search_or_custom_status_text()
        {
            const string secret = "private-review-marker-93417";
            var lines = new ConcurrentQueue<string>();
            Action<string> capture = lines.Enqueue; BridgeLog.Instance.Line += capture;
            try { await _vm.RunAsync("status.custom:" + secret); await _vm.RunAsync("search:" + secret); await _vm.RunAsync("search:\"" + secret); }
            finally { BridgeLog.Instance.Line -= capture; }
            Assert.Contains(lines, s => s.Contains("status.custom:") && s.Contains("⇒ ok"));
            Assert.DoesNotContain(lines, s => s.Contains(secret));
        }

        [Fact]
        public async Task Channel_selection_and_poll_copies_preserve_notification_state()
        {
            await _vm.RunAsync("guild.open:100");
            var ch = _vm.Channels.Single(c => c.Id == "200");
            ch.Muted = true; ch.NotifyLevel = "mentions";
            await _vm.RunAsync("ch.open:100/200");
            Assert.True(_vm.Channels.Single(c => c.Id == "200").Muted);
            _web.PollChannels = new System.Collections.Generic.List<UnreadRow> { new UnreadRow { Id = "200", Unread = !ch.Unread } };
            await _vm.RefreshLightAsync();
            var copied = _vm.Channels.Single(c => c.Id == "200");
            Assert.True(copied.Muted); Assert.Equal("mentions", copied.NotifyLevel);
        }

        [Theory]
        [InlineData("msg.react:1000|👍", "react:")]
        [InlineData("msg.edit:1001|edited text", "edit:")]
        [InlineData("msg.pin:1000", "pin:")]
        public async Task Backend_exceptions_roll_back_optimistic_rows(string cmd, string refuses)
        {
            await _vm.RunAsync("dm.open:300");
            var before = _vm.Messages.ToDictionary(m => m.Id, m => m);
            var pins = _vm.Pinned.ToArray();
            _web.Refuses = refuses;
            await _vm.RunAsync(cmd);
            Assert.Equal("modifier-held", _vm.LastResult);
            foreach (var row in before) Assert.Same(row.Value, _vm.Messages.Single(m => m.Id == row.Key));
            Assert.Equal(pins, _vm.Pinned);
        }

        [Fact]
        public async Task Stop_cancels_running_and_queued_work_and_refuses_new_work()
        {
            _web.Slow = "dm:";
            var opening = _vm.RunAsync("dm.open:300");
            var sending = _vm.RunAsync("msg.send:never sent");
            await Within(_vm.StopAsync(), "shutdown");
            await Within(Task.WhenAll(opening, sending), "canceled commands");
            Assert.DoesNotContain("send:never sent", _web.Calls);
            var count = _web.Calls.Count;
            await _vm.RunAsync("refresh"); await _vm.RefreshLightAsync(); await _vm.HealthCheckAsync();
            _vm.PollingEnabled = true;
            Assert.False(_vm.PollingEnabled); Assert.Equal(count, _web.Calls.Count);
            await _vm.StopAsync();
        }

        [Fact]
        public void Disabling_polling_also_cancels_a_pending_settle_tick()
        {
            var settle = (DispatcherTimer)typeof(BridgeViewModel).GetField("_settle", BindingFlags.Instance | BindingFlags.NonPublic).GetValue(_vm);
            settle.Start(); _vm.PollingEnabled = false;
            Assert.False(settle.IsEnabled);
        }

        [Fact]
        public async Task Shutdown_also_cancels_a_running_poll()
        {
            _web.Slow = "poll";
            var poll = _vm.RefreshLightAsync();
            await Within(_vm.StopAsync(), "shutdown during a poll");
            await Within(poll, "the canceled poll");
        }

        [Fact]
        public async Task Health_failures_are_reported_without_escaping_to_the_timer()
        {
            _web.Refuses = "health";
            await _vm.HealthCheckAsync();
            Assert.False(_vm.Healthy); Assert.NotEmpty(_vm.HealthMessage);
            _web.Refuses = null; await _vm.HealthCheckAsync();
            Assert.True(_vm.Healthy);
        }

        [Theory]
        [InlineData("ok", true)]
        [InlineData("\"ok(reply)\"", true)]
        [InlineData("ok:300", true)]
        [InlineData("not-ok", false)]
        [InlineData("broken", false)]
        [InlineData("okay", false)]
        [InlineData(null, false)]
        public void Only_success_codes_commit_optimistic_changes(string code, bool success) => Assert.Equal(success, BridgeViewModel.Succeeded(code));
    }
}

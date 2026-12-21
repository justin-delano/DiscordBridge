using System.Linq;
using System.Threading.Tasks;
using Xunit;

namespace DiscordBridge.Tests
{
    /// <summary>Discord's Mute / Notification Settings on a channel, category, server or DM (mute.set / notifications.level, the rows' menus).</summary>
    [Collection("ViewModel")]
    public class ViewModelNotifyTests : ViewModelTestBase
    {
        private async Task<ChannelInfo> General()
        {
            _web.Notify["100/200"] = new NotifyState { Level = "default" };
            await _vm.RunAsync("refresh"); await _vm.RunAsync("guild.open:100");
            return _vm.Channels.Single(c => c.Id == "200");
        }

        [Fact]
        public async Task Mute_and_unmute_set_the_shown_row()
        {
            var ch = await General();
            await _vm.RunAsync("mute.set:100/200|1h");
            Assert.Equal("ok", _vm.LastResult); Assert.True(ch.Muted); Assert.Contains("notify:100/200 mute=1h", _web.Calls);
            await _vm.RunAsync("mute.set:100/200|off");
            Assert.False(ch.Muted);
            await _vm.RunAsync("mute.set:100/200|2h");                     // not one of Discord's times
            Assert.NotEqual("ok", _vm.LastResult); Assert.DoesNotContain(_web.Calls, c => c.Contains("mute=2h"));
        }

        [Fact]
        public async Task Level_is_read_set_and_kept_across_reads()
        {
            var ch = await General();
            Assert.Null(ch.NotifyLevel);
            await _vm.RunAsync("notifications.level:100/200"); Assert.Equal("default", ch.NotifyLevel);   // bare = read
            await _vm.RunAsync("notifications.level:100/200|mentions"); Assert.Equal("mentions", ch.NotifyLevel);
            Assert.Equal("mentions", _web.Notify["100/200"].Level);
            _web.Channels.Single(c => c.Id == "200").Unread = true;            // the next read swaps the row
            await _vm.RunAsync("guild.open:100");
            var acts = _vm.ActionsFor(_vm.Channels.Single(c => c.Id == "200"));
            var levels = acts.Single(a => a.Key == "notifications").Options;
            Assert.Equal(new[] { "default", "all", "mentions", "nothing" }, levels.Select(o => o.Value));
            Assert.Equal(true, levels.Single(o => o.Value == "mentions").Checked);
        }

        [Fact]
        public async Task Menus_offer_mute_or_unmute_levels_and_copies()
        {
            var ch = await General();
            var acts = _vm.ActionsFor(ch);
            Assert.Equal(new[] { "open", "mute", "notifications", "copylink", "copyid" }, acts.Select(a => a.Key));
            Assert.Equal(NotifyState.MuteTimes.Select(t => "mute.set:100/200|" + t), acts.Single(a => a.Key == "mute").Options.Select(o => o.Command));
            Assert.Equal("clip.copy:https://discord.com/channels/100/200", acts.Single(a => a.Key == "copylink").Command);
            ch.Muted = true;
            Assert.Equal("mute.set:100/200|off", _vm.ActionsFor(ch).Single(a => a.Key == "unmute").Command);

            var server = _vm.Servers.Single(s => s.Id == "100");
            Assert.DoesNotContain("default", _vm.ActionsFor(server).Single(a => a.Key == "notifications").Options.Select(o => o.Value));
            var dm = _vm.Dms.First();
            Assert.Equal(new[] { "open", "call", "mute", "add", "close", "copyid" }, _vm.ActionsFor(dm).Select(a => a.Key));   // a DM has no Notification Settings
        }

        [Fact]
        public async Task Server_check_items_flip_and_show_in_its_menu()
        {
            await General(); _web.Notify["100"] = new NotifyState { Level = "all" };
            var server = _vm.Servers.Single(s => s.Id == "100");
            var acts = _vm.ActionsFor(server);
            Assert.Equal(new[] { "open", "mute", "notifications", "flag-hide-muted", "copylink", "copyid" }, acts.Select(a => a.Key));
            Assert.Equal(new[] { "all", "mentions", "nothing", null, null, null, null, null }, acts.Single(a => a.Key == "notifications").Options.Select(o => o.Value));
            await _vm.RunAsync("notifications.flag:100|suppress-everyone");   // bare = flip
            Assert.Equal("ok", _vm.LastResult); Assert.True(server.NotifyFlags["suppress-everyone"]); Assert.Contains("notify:100 suppress-everyone=True", _web.Calls);
            Assert.Equal(true, _vm.ActionsFor(server).Single(a => a.Key == "notifications").Options.Single(o => o.Key == "flag-suppress-everyone").Checked);
            await _vm.RunAsync("notifications.flag:100|suppress-everyone|off"); Assert.False(server.NotifyFlags["suppress-everyone"]);
            await _vm.RunAsync("notifications.flag:100/200|hide-muted"); Assert.NotEqual("ok", _vm.LastResult);   // servers only
        }

        [Fact]
        public async Task A_dm_target_goes_home_first()
        {
            await General(); _web.Notify["@me/300"] = new NotifyState();
            _web.Calls.Clear(); await _vm.RunAsync("mute.set:@me/300|8h");
            Assert.Equal("ok", _vm.LastResult); Assert.True(_vm.Dms.Single(d => d.Id == "300").Muted);
            Assert.Equal(new[] { "home", "notify:@me/300 mute=8h" }, _web.Calls.Where(c => c == "home" || c.StartsWith("notify:")));
        }

        [Fact]
        public async Task Without_the_capability_no_items_and_a_missing_row_fails()
        {
            var ch = await General();
            await _vm.RunAsync("mute.set:100/999|1h");
            Assert.Equal("failed", _vm.LastResult);
            _web.Caps &= ~Caps.Notify;
            Assert.DoesNotContain(_vm.ActionsFor(ch), a => a.Key == "mute" || a.Key == "notifications");
        }
    }
}

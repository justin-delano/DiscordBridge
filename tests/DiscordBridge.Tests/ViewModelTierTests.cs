using System.Linq;
using System.Threading.Tasks;
using Xunit;

namespace DiscordBridge.Tests
{
    /// <summary>Which tier runs a command: Auto with one or two accounts, Desktop mode, the app typing itself.</summary>
    [Collection("ViewModel")]
    public class ViewModelTierTests : ViewModelTestBase
    {
        [Fact]
        public async Task Auto_reads_from_desktop_and_writes_through_web_on_the_same_conversation()
        {
            _vm.Mode = BridgeViewModel.BackendMode.Auto;
            await _vm.RunAsync("refresh");
            Assert.StartsWith("desktop:", _vm.Status);                        // desktop first, even though the web session is logged in
            await _vm.RunAsync("ch.open:100/200");
            Assert.Contains("ch:100/200", _desktop.Calls);
            _web.Calls.Clear();
            await _vm.RunAsync("msg.send:hi");
            Assert.Equal(new[] { "path", "ch:100/200", "path", "send:hi" }, _web.Calls.Where(c => c == "ch:100/200" || c == "path" || c.StartsWith("send")).ToArray());   // web mirrors the conversation, verifies, then sends
            Assert.DoesNotContain(_desktop.Calls, c => c.StartsWith("send"));
            _web.Calls.Clear();
            await _vm.RunAsync("msg.send:again");
            Assert.DoesNotContain("ch:100/200", _web.Calls);                   // already there: no re-open
            Assert.Contains("send:again", _web.Calls);
        }

        [Fact]
        public async Task Auto_never_writes_through_a_different_web_account()
        {
            _web.Account = "alice"; _desktop.Account = "bob";
            _vm.Mode = BridgeViewModel.BackendMode.Auto;
            await _vm.RunAsync("ch.open:100/200");
            Assert.True(_vm.AccountMismatch); Assert.False(_vm.CanType);
            _web.Calls.Clear();
            await _vm.RunAsync("msg.send:hi");
            Assert.Contains("alice", _vm.Status); Assert.Contains("bob", _vm.Status);
            Assert.DoesNotContain(_web.Calls, c => c.StartsWith("send") || c.StartsWith("ch:"));
            _vm.Mode = BridgeViewModel.BackendMode.Web;                 // explicit choice: the web account acts as itself
            await _vm.RunAsync("msg.send:hi");
            Assert.Contains("send:hi", _web.Calls);
        }

        [Fact]
        public async Task A_mode_flip_to_another_account_shows_its_stored_lists_at_once()
        {
            _web.Account = "alice"; _desktop.Account = "bob";
            _web.Servers = new System.Collections.Generic.List<ServerInfo> { new ServerInfo { Id = "900", Name = "Alices" } };
            _vm.Mode = BridgeViewModel.BackendMode.Web; await _vm.RunAsync("refresh");          // alice's lists stored
            _vm.Mode = BridgeViewModel.BackendMode.Desktop; await _vm.RunAsync("refresh");
            Assert.Equal(new[] { "100" }, _vm.Servers.Select(s => s.Id));
            _vm.Mode = BridgeViewModel.BackendMode.Web;
            await _vm.RefreshLightAsync();                                                      // the poll alone: no refresh, no command
            Assert.Equal(new[] { "900" }, _vm.Servers.Select(s => s.Id));
        }

        [Fact]
        public async Task An_account_change_shows_that_account_s_stored_friends_without_a_read()
        {
            _web.Account = "alice"; _desktop.Account = "bob";
            _vm.Mode = BridgeViewModel.BackendMode.Web; await _vm.RunAsync("friends.list:all");  // alice's friends stored
            Assert.Equal(new[] { "400" }, _vm.Friends.Select(f => f.Id));
            _vm.Mode = BridgeViewModel.BackendMode.Desktop; await _vm.RefreshLightAsync();      // bob: none stored
            Assert.Empty(_vm.Friends);
            _web.Calls.Clear();
            _vm.Mode = BridgeViewModel.BackendMode.Web; await _vm.RefreshLightAsync();          // back: the poll alone, no Friends page
            Assert.Equal(new[] { "400" }, _vm.Friends.Select(f => f.Id));
            Assert.DoesNotContain(_web.Calls, c => c.StartsWith("friends:"));
        }

        [Fact]
        public async Task Desktop_tier_refuses_login_features_gracefully()
        {
            _vm.Mode = BridgeViewModel.BackendMode.Desktop;
            await _vm.RunAsync("refresh");
            Assert.StartsWith("desktop:", _vm.Status);
            await _vm.RunAsync("msg.send:hi");
            Assert.Contains("requires login", _vm.Status);
            Assert.DoesNotContain(_desktop.Calls, c => c.StartsWith("send"));
        }

        [Fact]
        public async Task The_app_types_itself_when_it_can_even_beside_a_web_session()
        {
            _desktop.Caps |= Caps.Send | Caps.Reply | Caps.Edit | Caps.Delete | Caps.NewReaction;
            _web.Account = "alice"; _desktop.Account = "bob";            // another account on the web: irrelevant, nothing goes there
            _vm.Mode = BridgeViewModel.BackendMode.Auto;
            await _vm.RunAsync("ch.open:100/200");
            Assert.True(_vm.CanType);
            await _vm.RunAsync("msg.send:hi"); await _vm.RunAsync("msg.reply:1000|re"); await _vm.RunAsync("msg.react:1000|🎉");
            Assert.Contains("send:hi", _desktop.Calls); Assert.Contains("reply:1000|re", _desktop.Calls); Assert.Contains("react:1000|🎉", _desktop.Calls);
            Assert.DoesNotContain(_web.Calls, c => c.StartsWith("send") || c.StartsWith("reply") || c.StartsWith("react"));
            _vm.Mode = BridgeViewModel.BackendMode.Desktop;              // no login at all: still typed by the app
            await _vm.RunAsync("msg.send:again");
            Assert.Contains("send:again", _desktop.Calls);
        }

        [Fact]
        public async Task Auto_with_one_account_acts_in_the_web_session_and_reads_in_the_app()
        {
            _desktop.Caps |= Caps.Send | Caps.Reply | Caps.Edit | Caps.Delete | Caps.NewReaction;
            _web.Account = "alice"; _desktop.Account = "Alice";
            _vm.Mode = BridgeViewModel.BackendMode.Auto;
            await _vm.RunAsync("ch.open:100/200");
            Assert.Contains("ch:100/200", _desktop.Calls);                          // navigation and reading: the app
            await _vm.RunAsync("msg.send:hi"); await _vm.RunAsync("msg.react:1000|🎉");
            Assert.Contains("ch:100/200", _web.Calls);                               // the web session shows the same conversation first
            Assert.Contains("send:hi", _web.Calls); Assert.Contains("react:1000|🎉", _web.Calls);
            Assert.DoesNotContain(_desktop.Calls, c => c.StartsWith("send") || c.StartsWith("react"));
            _vm.Mode = BridgeViewModel.BackendMode.Desktop;                          // the app only
            await _vm.RunAsync("msg.send:again");
            Assert.Contains("send:again", _desktop.Calls);
        }

        [Fact]
        public async Task Auto_with_one_account_mirrors_the_conversation_and_fills_blanks_from_the_web_rows()
        {
            _vm.Mode = BridgeViewModel.BackendMode.Auto;
            _desktop.Messages = Rows("200", "1000", "1001"); _desktop.Messages[1].AvatarUrl = "https://cdn.discordapp.com/avatars/7/app.png";
            _web.Messages = Rows("200", "1000", "1001");
            _web.Messages[0].AuthorId = "5"; _web.Messages[0].AvatarUrl = "https://cdn.discordapp.com/avatars/5/a.png";
            _web.Messages[1].AvatarUrl = "https://cdn.discordapp.com/avatars/7/web.png";
            await _vm.RunAsync("ch.open:100/200");
            await _vm.RunAsync("health");                                              // queued behind the background mirror (never cuts it)
            Assert.Contains("ch:100/200", _web.Calls);
            Assert.Equal("5", _vm.Messages.First(m => m.Id == "1000").AuthorId);
            Assert.Equal("https://cdn.discordapp.com/avatars/5/a.png", _vm.Messages.First(m => m.Id == "1000").AvatarUrl);
            Assert.Equal("https://cdn.discordapp.com/avatars/7/app.png", _vm.Messages.First(m => m.Id == "1001").AvatarUrl);   // the app's value stays
            Assert.NotEqual("web.mirror", _vm.LastCommand);
        }

        [Fact]
        public async Task A_conversation_opened_while_the_mirror_was_off_is_mirrored_once_it_can_be()
        {
            _vm.Mode = BridgeViewModel.BackendMode.Auto;
            _desktop.Messages = Rows("200", "1000"); _web.Messages = Rows("200", "1000");
            _web.Messages[0].AuthorId = "5"; _web.Messages[0].AvatarUrl = "https://cdn.discordapp.com/avatars/5/a.png";
            _vm.PlayniteInFront = false;
            await _vm.RunAsync("ch.open:100/200");
            await _vm.RunAsync("health");
            Assert.DoesNotContain("ch:100/200", _web.Calls);
            _vm.PlayniteInFront = true;
            await _vm.RunAsync("refresh"); await _vm.RunAsync("health");
            Assert.DoesNotContain("ch:100/200", _web.Calls);                           // just come to the front: not while the user still switches windows
            _vm.FrontHoldMs = 0;
            await _vm.RunAsync("refresh");                                             // its poll finds the open conversation unmirrored
            await _vm.RunAsync("health");
            Assert.Contains("ch:100/200", _web.Calls);
            Assert.Equal("5", _vm.Messages.First(m => m.Id == "1000").AuthorId);
        }

        [Fact]
        public async Task The_web_session_runs_under_the_low_memory_target_only_while_nobody_looks_and_it_carries_no_voice()
        {
            _vm.Mode = BridgeViewModel.BackendMode.Auto;
            await _vm.RefreshLightAsync(); Assert.False(_web.LowMemory);               // Playnite in front
            _vm.PlayniteInFront = false;
            await _vm.RefreshLightAsync(); Assert.False(_web.LowMemory);               // just left the front: not on every alt-tab
            _vm.UnseenHoldMs = 0;
            await _vm.RefreshLightAsync(); Assert.True(_web.LowMemory);
            _web.PageInVoice = true;                                                   // a room joined in the web window: its audio never waits on a page fault
            await _vm.RefreshLightAsync(); Assert.False(_web.LowMemory);
            _web.PageInVoice = false; _vm.WebWindowShown = true;                       // the user looks at the page itself
            await _vm.RefreshLightAsync(); Assert.False(_web.LowMemory);
            _vm.WebWindowShown = false;
            await _vm.RefreshLightAsync(); Assert.True(_web.LowMemory);
            _vm.PlayniteInFront = true;
            await _vm.RefreshLightAsync(); Assert.False(_web.LowMemory);
        }

        [Fact]
        public async Task The_web_session_never_follows_into_a_voice_room()
        {
            _vm.Mode = BridgeViewModel.BackendMode.Auto;
            await _vm.RunAsync("refresh");
            await _vm.RunAsync("ch.open:100/201");                                     // listed as voice: on the web an open is a join
            await _vm.RunAsync("health");
            Assert.DoesNotContain("ch:100/201", _web.Calls);
            await _vm.RunAsync("msg.send:hi");                                         // its chat: the app types, the web session is not brought there
            Assert.DoesNotContain("ch:100/201", _web.Calls);
            Assert.DoesNotContain(_web.Calls, c => c.StartsWith("send"));
        }

        [Fact]
        public async Task The_room_the_app_is_in_is_never_mirrored_whatever_its_listed_kind()
        {
            _vm.Mode = BridgeViewModel.BackendMode.Auto;
            _desktop.Voice = new VoiceState { Connected = true, ChannelPath = "/channels/100/200" };
            await _vm.RunAsync("refresh");
            await _vm.RunAsync("ch.open:100/200");
            await _vm.RunAsync("health");
            Assert.DoesNotContain("ch:100/200", _web.Calls);
        }
    }
}

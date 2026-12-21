using System.Threading.Tasks;
using Xunit;

namespace DiscordBridge.Tests
{
    /// <summary>A dialog of Discord's over the web session's page: when the view-model calls the page blocked, and when it stops.</summary>
    [Collection("ViewModel")]
    public class WebBlockedTests : ViewModelTestBase
    {
        private static WebCover Modal => new WebCover { Kind = "modal", What = "scrim" };

        [Fact]
        public async Task A_dialog_there_on_two_reads_in_a_row_blocks_until_it_is_gone()
        {
            _vm.CoverHoldMs = 0; _web.Cover = Modal;
            bool? asked = null; _vm.OpenDiscordRequested += show => asked = show;
            await _vm.RefreshLightAsync(); Assert.False(_vm.WebBlocked);               // once: a dialog a command of ours is closing
            await _vm.RefreshLightAsync(); Assert.True(_vm.WebBlocked);
            _vm.OpenBlocked(); Assert.True(asked);                                     // the notification's click: the web window
            _web.Cover = null;
            await _vm.RefreshLightAsync(); Assert.False(_vm.WebBlocked);
        }

        [Fact]
        public async Task A_dialog_gone_between_two_reads_never_blocks()
        {
            _vm.CoverHoldMs = 0;
            _web.Cover = Modal; await _vm.RefreshLightAsync();
            _web.Cover = null; await _vm.RefreshLightAsync();
            _web.Cover = Modal; await _vm.RefreshLightAsync();
            Assert.False(_vm.WebBlocked);
        }

        [Fact]
        public async Task The_page_is_read_once_per_hold_and_every_poll_while_blocked()
        {
            _web.Cover = Modal;
            await _vm.RefreshLightAsync(); await _vm.RefreshLightAsync(); await _vm.RefreshLightAsync();
            Assert.Equal(1, _web.CoverReads); Assert.False(_vm.WebBlocked);
            _vm.CoverHoldMs = 0;
            await _vm.RefreshLightAsync(); Assert.True(_vm.WebBlocked);
            _vm.CoverHoldMs = 60000; var reads = _web.CoverReads;
            await _vm.RefreshLightAsync(); await _vm.RefreshLightAsync();
            Assert.Equal(reads + 2, _web.CoverReads);                                  // so the warning ends with the dialog
        }

        [Fact]
        public async Task Nothing_is_raised_while_the_web_window_is_shown()
        {
            _vm.CoverHoldMs = 0; _web.Cover = Modal; _vm.WebWindowShown = true;        // the user is in the page (its settings, a login)
            await _vm.RefreshLightAsync(); await _vm.RefreshLightAsync(); await _vm.RefreshLightAsync();
            Assert.False(_vm.WebBlocked);
            _vm.WebWindowShown = false;                                                // closed with the dialog still open
            await _vm.RefreshLightAsync(); Assert.False(_vm.WebBlocked);
            await _vm.RefreshLightAsync(); Assert.True(_vm.WebBlocked);
            _vm.WebWindowShown = true;                                                 // opened from the warning: it stays until the dialog is closed
            await _vm.RefreshLightAsync(); Assert.True(_vm.WebBlocked);
            _web.Cover = null;
            await _vm.RefreshLightAsync(); Assert.False(_vm.WebBlocked);
        }

        [Fact]
        public async Task A_web_session_the_plugin_does_not_use_is_not_read()
        {
            _vm.CoverHoldMs = 0; _web.Cover = Modal;
            await _vm.RefreshLightAsync(); await _vm.RefreshLightAsync(); Assert.True(_vm.WebBlocked);
            _vm.Mode = BridgeViewModel.BackendMode.Desktop; var reads = _web.CoverReads;
            await _vm.RefreshLightAsync(); await _vm.RefreshLightAsync();
            Assert.False(_vm.WebBlocked); Assert.Equal(reads, _web.CoverReads);
        }

        [Fact]
        public async Task Auto_with_another_account_in_the_app_ignores_the_web_page()
        {
            _web.Account = "alice"; _desktop.Account = "bob";                          // Auto with two accounts = the app alone
            _vm.Mode = BridgeViewModel.BackendMode.Auto; _vm.CoverHoldMs = 0; _web.Cover = Modal;
            await _vm.RunAsync("refresh");
            for (var i = 0; i < 4; i++) await _vm.RefreshLightAsync();
            Assert.True(_vm.AccountMismatch); Assert.False(_vm.WebBlocked);
        }
    }
}

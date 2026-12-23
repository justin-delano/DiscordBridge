using System.Threading.Tasks;
using Xunit;

namespace DiscordBridge.Tests
{
    /// <summary>A refused channel open falls back to a post search only for ids the channel list does not show as a channel.</summary>
    [Collection("ViewModel")]
    public class ChannelOpenFallbackTests : ViewModelTestBase
    {
        [Fact]
        public async Task A_listed_channel_refused_is_not_searched_as_a_post()
        {
            await _vm.RunAsync("guild.open:100");
            _web.OpenChannelFails = true; _web.Calls.Clear();
            await _vm.RunAsync("ch.open:100/200");
            Assert.Contains("ch:100/200", _web.Calls);
            Assert.DoesNotContain(_web.Calls, c => c.StartsWith("post:"));
        }

        [Fact]
        public async Task An_id_the_list_lacks_is_still_tried_as_a_post()
        {
            await _vm.RunAsync("guild.open:100");
            _web.OpenChannelFails = true; _web.Calls.Clear();
            await _vm.RunAsync("ch.open:100/1567243799158194417");
            Assert.Contains("post:100/1567243799158194417", _web.Calls);
        }
    }
}

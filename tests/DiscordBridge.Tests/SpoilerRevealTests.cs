using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Xunit;

namespace DiscordBridge.Tests
{
    /// <summary>A spoiler read without text (Discord Desktop exposes none while hidden): a click reveals it in Discord, the next read carries it.</summary>
    [Collection("ViewModel")]
    public class SpoilerRevealTests : ViewModelTestBase
    {
        [Fact]
        public async Task A_spoiler_without_text_is_revealed_in_discord_once()
        {
            _web.Messages.Add(new MessageInfo { Id = "1006", Author = "friend", Text = "say  now", Formats = new List<FormatSpan> { new FormatSpan { At = 4, Length = 0, Kind = "spoiler" } } });
            await _vm.RunAsync("dm.open:300");
            await _vm.RunAsync("msg.spoiler:1006|0");
            Assert.Equal("ok(spoiler)", _vm.Status);
            Assert.Equal("say boo now", _vm.Messages.Single(x => x.Id == "1006").Text);
            await _vm.RunAsync("msg.spoiler:1006|0");   // its text is known now: nothing pressed again
            Assert.Single(_web.Calls, c => c == "spoiler:1006|0");
            await _vm.RunAsync("msg.spoiler:1006|1");
            Assert.NotEqual("ok(spoiler)", _vm.Status);
        }
    }
}

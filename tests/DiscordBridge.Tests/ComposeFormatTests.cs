using System.Threading.Tasks;
using Xunit;

namespace DiscordBridge.Tests
{
    /// <summary>Discord's formatting toolbar over ComposeText: wrap the selection, a second press unwraps, the formatted text stays selected.</summary>
    [Collection("ViewModel")]
    public class ComposeFormatTests : ViewModelTestBase
    {
        [Theory]
        [InlineData("say hi now", 4, 2, "bold", "say **hi** now", 6, 2)]
        [InlineData("say **hi** now", 6, 2, "bold", "say hi now", 4, 2)]
        [InlineData("say **hi** now", 4, 6, "bold", "say hi now", 4, 2)]
        [InlineData("say **hi** now", 6, 2, "italic", "say ***hi*** now", 7, 2)]
        [InlineData("say ***hi*** now", 7, 2, "italic", "say **hi** now", 6, 2)]
        [InlineData("say ***hi*** now", 7, 2, "bold", "say *hi* now", 5, 2)]
        [InlineData("say *hi* now", 5, 2, "italic", "say hi now", 4, 2)]
        [InlineData("a b", 2, 1, "underline", "a __b__", 4, 1)]
        [InlineData("a b", 2, 1, "strike", "a ~~b~~", 4, 1)]
        [InlineData("a b", 2, 1, "spoiler", "a ||b||", 4, 1)]
        [InlineData("a ||b||", 4, 1, "spoiler", "a b", 2, 1)]
        [InlineData("x=1", 0, 3, "code", "`x=1`", 1, 3)]
        [InlineData("a\nb", 0, 3, "code", "```\na\nb\n```", 4, 3)]
        [InlineData("one\ntwo", 1, 4, "quote", "> one\n> two", 3, 6)]
        [InlineData("> one\n> two", 3, 6, "quote", "one\ntwo", 1, 4)]
        [InlineData("ab", 1, 0, "bold", "a****b", 3, 0)]
        public void Format_wraps_or_unwraps(string text, int at, int len, string kind, string expected, int newAt, int newLen)
        {
            var r = BridgeViewModel.Format(text, at, len, kind);
            Assert.Equal((expected, newAt, newLen), r);
        }

        [Fact]
        public async Task Compose_format_acts_on_the_selection_and_keeps_it()
        {
            await _vm.RunAsync("dm.open:300");
            _vm.ComposeText = "make this loud"; _vm.ComposeCaret = 10; _vm.ComposeSelection = 4;
            Assert.True(_vm.HasComposeSelection);
            await _vm.RunAsync("compose.format:bold");
            Assert.Equal("ok", _vm.LastResult);
            Assert.Equal("make this **loud**", _vm.ComposeText); Assert.Equal((12, 4), (_vm.ComposeCaret, _vm.ComposeSelection));
            await _vm.RunAsync("compose.format:bold");
            Assert.Equal("make this loud", _vm.ComposeText);
            await _vm.RunAsync("compose.format:sparkle");
            Assert.Equal("make this loud", _vm.ComposeText);
        }

        /// <summary>Edit fills the box with the message as Markdown (Discord's edit box holds the raw text): its formatting written back; a raw pin as it is.</summary>
        [Fact]
        public async Task Edit_fills_the_box_with_markdown()
        {
            _web.Messages[1].Text = "hello world\nquoted"; _web.Messages[1].Formats = new System.Collections.Generic.List<FormatSpan>
                { new FormatSpan { At = 6, Length = 5, Kind = "b" }, new FormatSpan { At = 12, Length = 6, Kind = "quote" } };
            await _vm.RunAsync("dm.open:300");
            await _vm.RunAsync("compose.edit:1001");
            Assert.Equal("hello **world**\n> quoted", _vm.EditText);
            await _vm.RunAsync("compose.format:italic"); Assert.Equal("hello **world**\n> quoted**", _vm.EditText); Assert.Equal(25, _vm.EditCaret);   // the formatting goes into the box in use, the caret between its markers
        }
    }
}

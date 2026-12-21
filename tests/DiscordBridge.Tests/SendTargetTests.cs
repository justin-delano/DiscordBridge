using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Xunit;

namespace DiscordBridge.Tests
{
    /// <summary>A send goes to the conversation shown when it was pressed, or nowhere with its text kept; each conversation has its own draft.</summary>
    [Collection("ViewModel")]
    public class SendTargetTests : ViewModelTestBase
    {
        [Fact]
        public async Task A_send_pressed_before_a_queued_open_ran_is_refused_and_keeps_its_text()
        {
            await _vm.RunAsync("dm.open:300");
            _web.Slow = "send:first";
            var first = _vm.RunAsync("msg.send:first");
            await Within(_web.Blocked.Task, "the blocked send");
            var open = _vm.RunAsync("dm.open:301");                     // waits: 300 is still on screen
            _vm.ComposeText = "for 300";
            var send = _vm.RunAsync("msg.send");                        // Enter under 300's header
            _web.Release.SetResult(true);
            await Within(Task.WhenAll(first, open, send), "send, open, send");
            Assert.Equal("@me/301", _vm.OpenConversation);
            Assert.DoesNotContain(_web.Calls, c => c.StartsWith("send:for 300"));
            Assert.Equal("refused", _vm.LastResult);
            Assert.Equal("", _vm.ComposeText);                          // 301's own draft
            Assert.DoesNotContain(_vm.Messages, m => m.Text == "for 300");
            await _vm.RunAsync("dm.open:300");
            Assert.Equal("for 300", _vm.ComposeText);
        }

        [Fact]
        public async Task A_send_pressed_once_the_open_painted_goes_to_the_new_conversation()
        {
            await _vm.RunAsync("dm.open:300");
            _web.Slow = "dm:301";
            var open = _vm.RunAsync("dm.open:301");
            await Within(_web.Blocked.Task, "the blocked open");
            Assert.Equal("@me/301", _vm.OpenConversation);
            var send = _vm.RunAsync("msg.send:x");
            _web.Release.SetResult(true);
            await Within(Task.WhenAll(open, send), "open + send");
            Assert.Contains("send:x", _web.Calls);
            Assert.Equal("301", _web.Expected);
        }

        [Fact]
        public async Task A_send_behind_an_open_that_came_back_to_the_same_conversation_still_goes()
        {
            await _vm.RunAsync("dm.open:300");
            _web.Slow = "send:first";
            var first = _vm.RunAsync("msg.send:first");
            await Within(_web.Blocked.Task, "the blocked send");
            var again = _vm.RunAsync("dm.open:300");
            var send = _vm.RunAsync("msg.send:second");
            _web.Release.SetResult(true);
            await Within(Task.WhenAll(first, again, send), "send, open, send");
            Assert.Contains("send:second", _web.Calls);
        }

        [Fact]
        public async Task Discord_showing_another_conversation_sends_nothing_and_leaves_no_failed_row()
        {
            await _vm.RunAsync("dm.open:300");
            _web.SendReply = "\"conversation-changed\"";
            _vm.ComposeText = "x";
            await _vm.RunAsync("msg.send");
            Assert.Equal("refused", _vm.LastResult);
            Assert.Equal("x", _vm.ComposeText);
            Assert.DoesNotContain(_vm.Messages, m => m.Pending || m.SendFailed);
            Assert.DoesNotContain("conversation-", _vm.Status);
            Assert.Equal("300", _web.Expected);
        }

        [Fact]
        public async Task Each_conversation_keeps_its_own_draft_and_staged_files()
        {
            var file = Path.Combine(Path.GetTempPath(), "DiscordBridge.Tests", "draft-" + Path.GetRandomFileName() + ".txt");
            Directory.CreateDirectory(Path.GetDirectoryName(file)); File.WriteAllText(file, "x");
            try
            {
                await _vm.RunAsync("dm.open:300");
                _vm.ComposeText = "typed in 300"; await _vm.RunAsync("attach.add:" + file);
                await _vm.RunAsync("dm.open:301");
                Assert.Equal("", _vm.ComposeText); Assert.Empty(_vm.ComposeAttachments);
                _vm.ComposeText = "typed in 301";
                await _vm.RunAsync("dm.open:300");
                Assert.Equal("typed in 300", _vm.ComposeText); Assert.Single(_vm.ComposeAttachments);
                await _vm.RunAsync("dm.open:301");
                Assert.Equal("typed in 301", _vm.ComposeText); Assert.Empty(_vm.ComposeAttachments);
            }
            finally { File.Delete(file); }
        }

        [Theory]
        [InlineData("/channels/@me/300", "@me/300", "300")]
        [InlineData("/channels/100/200", "100/200", "200")]
        [InlineData("/channels/100/200/1234567", "100/200", "200")]              // a message link
        [InlineData("/channels/100/200/threads/400", "100/200", "400")]          // a post or thread beside its parent: the panel's box
        [InlineData("/channels/@me", null, null)]
        [InlineData("/login", null, null)]
        [InlineData(null, null, null)]
        public void A_page_path_names_its_conversation_and_the_channel_of_its_message_box(string path, string key, string box)
        {
            Assert.Equal(key, PagePath.KeyOf(path));
            Assert.Equal(box, PagePath.BoxOf(path));
        }
    }
}

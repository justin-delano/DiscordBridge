using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Xunit;

namespace DiscordBridge.Tests
{
    /// <summary>Files staged in ComposeAttachments and sent with the text (msg.send / msg.sendfiles).</summary>
    [Collection("ViewModel")]
    public class UploadTests : ViewModelTestBase
    {
        private static string File_(string name, int bytes)
        {
            var dir = Path.Combine(Path.GetTempPath(), "DiscordBridge.Tests", "uploads"); Directory.CreateDirectory(dir);
            var p = Path.Combine(dir, name); File.WriteAllBytes(p, new byte[bytes]); return p;
        }

        [Fact]
        public async Task Staged_files_go_with_the_text_and_stay_when_the_send_fails()
        {
            string a = File_("a.txt", 3), b = File_("b.png", 5);
            await _vm.RunAsync("dm.open:300");
            await _vm.RunAsync("attach.add:" + a + "|" + b);
            Assert.Equal(new[] { "a.txt", "b.png" }, _vm.ComposeAttachments.Select(f => f.Name)); Assert.True(_vm.HasComposeAttachments);
            Assert.False(_vm.ComposeAttachments[0].IsImage); Assert.True(_vm.ComposeAttachments[1].IsImage); Assert.Equal("5 bytes", _vm.ComposeAttachments[1].Size);
            Assert.Equal("attach.remove:1", _vm.ComposeAttachments[1].Do["remove"]);
            await _vm.RunAsync("attach.remove:0");
            Assert.Equal("b.png", _vm.ComposeAttachments.Single().Name); Assert.Equal("attach.remove:0", _vm.ComposeAttachments[0].RemoveCommand);
            await _vm.RunAsync("attach.add:" + a);
            await _vm.RunAsync("attach.add:" + Path.Combine(Path.GetDirectoryName(a), "missing.bin"));
            Assert.Equal("failed", _vm.LastResult); Assert.Equal(2, _vm.ComposeAttachments.Count);

            _web.FilesReply = "\"upload-refused\""; _vm.ComposeText = "look";
            await _vm.RunAsync("msg.send");
            Assert.Contains("files:look|b.png,a.txt", _web.Calls); Assert.Equal("failed", _vm.LastResult);
            Assert.Equal(2, _vm.ComposeAttachments.Count); Assert.Equal("look", _vm.ComposeText);
            _web.FilesReply = "\"ok(files)\"";
            await _vm.RunAsync("msg.send");
            Assert.Equal("ok", _vm.LastResult); Assert.Empty(_vm.ComposeAttachments); Assert.False(_vm.HasComposeAttachments); Assert.Equal("", _vm.ComposeText);

            await _vm.RunAsync("attach.add:" + a); await _vm.RunAsync("msg.send");   // files only
            Assert.Contains("files:|a.txt", _web.Calls); Assert.Empty(_vm.ComposeAttachments);
            _vm.ComposeText = "hi"; await _vm.RunAsync("msg.send");   // nothing staged: a plain message
            Assert.Contains("send:hi", _web.Calls);
        }

        [Fact]
        public async Task Staging_stops_at_discords_limit_and_clear_empties_it()
        {
            var a = File_("c.txt", 1);
            await _vm.RunAsync("attach.add:" + string.Join("|", Enumerable.Repeat(a, 12)));
            Assert.Equal(BridgeViewModel.MaxUploads, _vm.ComposeAttachments.Count); Assert.Equal("refused", _vm.LastResult);
            Assert.Equal(Enumerable.Range(0, 10), _vm.ComposeAttachments.Select(f => f.Index));
            await _vm.RunAsync("attach.clear"); Assert.Empty(_vm.ComposeAttachments);
            await _vm.RunAsync("msg.sendfiles"); Assert.Equal("refused", _vm.LastResult); Assert.DoesNotContain(_web.Calls, c => c.StartsWith("files:"));
        }

        [Fact]
        public async Task Desktop_mode_without_the_capability_refuses_and_keeps_the_files()
        {
            var a = File_("d.txt", 1);
            _vm.Mode = BridgeViewModel.BackendMode.Desktop;
            await _vm.RunAsync("dm.open:300");
            await _vm.RunAsync("attach.add:" + a); Assert.False(_vm.CanAttach);
            await _vm.RunAsync("msg.send");
            Assert.Equal("refused", _vm.LastResult); Assert.Single(_vm.ComposeAttachments);
            Assert.DoesNotContain(_web.Calls, c => c.StartsWith("files:")); Assert.DoesNotContain(_desktop.Calls, c => c.StartsWith("files:"));
        }
    }
}

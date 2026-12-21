using Xunit;

namespace DiscordBridge.Tests
{
    /// <summary>The log users send for support carries ids and timings, never what they wrote.</summary>
    public class LogTests
    {
        [Theory]
        [InlineData("msg.send:secret words", "secret")]
        [InlineData("msg.edit:123|secret words", "secret")]
        [InlineData("msg.reply:123|secret words", "secret")]
        [InlineData("status.custom:secret", "secret")]
        [InlineData("find.dms:secret", "secret")]
        [InlineData("clip.copy:secret", "secret")]
        [InlineData("search:secret", "secret")]
        [InlineData("msg.sendfiles:secret", "secret")]
        [InlineData("msg.forward:123|@me/300|secret", "secret")]
        [InlineData("attach.add:C:\\private\\secret.png", "secret")]
        public void Free_text_never_reaches_the_log(string cmd, string words) => Assert.DoesNotContain(words, BridgeLog.Command(cmd));

        [Theory]
        [InlineData("dm.open:300")]
        [InlineData("msg.react:123|👍")]
        [InlineData("find.dms.pick:2")]
        [InlineData("friend.add:someuser")]
        [InlineData("refresh")]
        public void Ids_and_other_commands_stay(string cmd) => Assert.Equal(cmd, BridgeLog.Command(cmd));

        [Fact]
        public void Edits_keep_their_message_id_and_equal_texts_hash_alike()
        {
            Assert.StartsWith("msg.edit:123|<12 chars #", BridgeLog.Command("msg.edit:123|secret words"));
            Assert.Equal(BridgeLog.Text("same"), BridgeLog.Text("same"));
            Assert.NotEqual(BridgeLog.Text("same"), BridgeLog.Text("other"));
        }

        [Fact]
        public async System.Threading.Tasks.Task Diagnostics_save_a_zip_with_a_report_and_without_what_was_written()
        {
            var web = new FakeBackend { Name = "web" };
            var vm = new BridgeViewModel(web, null, null, null) { Mode = BridgeViewModel.BackendMode.Web };
            await vm.RunAsync("refresh"); await vm.RunAsync("msg.send:a secret note");
            await vm.RunAsync("diagnostics.save");
            Assert.Equal("ok", vm.LastResult);
            Assert.True(System.IO.File.Exists(vm.DiagnosticsPath));
            using (var z = System.IO.Compression.ZipFile.OpenRead(vm.DiagnosticsPath))
            {
                var report = z.GetEntry("report.txt"); Assert.NotNull(report);
                string text; using (var r = new System.IO.StreamReader(report.Open())) text = r.ReadToEnd();
                Assert.Contains("mode: Web", text); Assert.Contains("caps web:", text); Assert.Contains("web audio: page muted=False", text);
                Assert.DoesNotContain("secret", text);
            }
            System.IO.File.Delete(vm.DiagnosticsPath);
        }

        [Fact]
        public void Attachment_links_lose_their_file_name_and_token()
        {
            Assert.Equal("https://cdn.discordapp.com/attachments/1/2/*.png", BridgeLog.Url("https://cdn.discordapp.com/attachments/1/2/my%20holiday.png?ex=1&hm=abc"));
            Assert.Equal("https://cdn.discordapp.com/avatars/1/abc.webp", BridgeLog.Url("https://cdn.discordapp.com/avatars/1/abc.webp?size=64"));
        }

        [Fact]
        public void Presence_logs_keep_state_without_custom_text()
        {
            var p = new Presence { Status = "online", Text = "secret status", EmojiName = "secret emoji", Version = 4 };
            Assert.DoesNotContain("secret", p.LogSummary);
            Assert.Contains("online", p.LogSummary);
            Assert.Contains("version=4", p.LogSummary);
        }

        [Fact]
        public void Exception_details_hash_messages_but_keep_the_error_type_and_hresult()
        {
            var text = BridgeLog.Failure(new System.InvalidOperationException("secret query", new System.Exception("secret body")));
            Assert.DoesNotContain("secret", text);
            Assert.Contains("System.InvalidOperationException", text);
            Assert.Contains("0x", text);
        }
    }
}

using System;
using System.IO;
using System.Threading.Tasks;
using Newtonsoft.Json.Linq;
using Xunit;

namespace DiscordBridge.Tests
{
    [Collection("WebView2")]
    public class CallChatScriptTests
    {
        [Fact]
        public Task The_chat_toggle_is_the_tray_button_with_the_arrow_never_a_server_rooms_tray_button() => StaTest.Run(async () =>
        {
            if (DiscordHost.RuntimeVersion() == null) return;
            var dir = Path.Combine(Path.GetTempPath(), "DiscordBridge.Tests", "call-chat-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(dir);
            const string tray = "<button class='leftTrayIcon_a button_b lookBlank_b' style='width:28px;height:28px'>x</button>";
            File.WriteAllText(Path.Combine(dir, "room.html"), "<html><body><div class='wrapper_a noChat_a video_a'>" + tray + "</div></body></html>");
            File.WriteAllText(Path.Combine(dir, "dm.html"), "<html><body><div class='wrapper_a normal_a video_a verticalSplit_a'>" + tray +
                "<button class='leftTrayIcon_a arrow_c up_c button_b' style='width:28px;height:28px'>x</button></div></body></html>");
            using (var host = new DiscordHost(Path.Combine(dir, "webview2")))
            {
                host.AttachOffscreen(); await host.InitializeAsync(navigateHome: false);
                var reader = new DiscordReader(host); await reader.SyncSelectorsAsync();
                Assert.True(await host.LoadFixtureAsync(dir, "room.html"));
                Assert.False(JObject.Parse(await host.EvalAsync(Scripts.CallChatToggle())).Value<bool>("ok"));
                Assert.True(await host.LoadFixtureAsync(dir, "dm.html"));
                var dm = JObject.Parse(await host.EvalAsync(Scripts.CallChatToggle()));
                Assert.True(dm.Value<bool>("ok")); Assert.True(dm.Value<bool>("hidden"));

                Assert.True(await host.LoadFixtureAsync(Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "fixtures", "web"), "dm-call-stream.html"));
                Assert.False(JObject.Parse(await host.EvalAsync(Scripts.CallChatToggle())).Value<bool?>("hidden") ?? true);   // the recorded DM call: its toggle, chat shown
                Assert.True(await host.LoadFixtureAsync(Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "fixtures", "web"), "voice-stream.html"));
                Assert.False(JObject.Parse(await host.EvalAsync(Scripts.CallChatToggle())).Value<bool>("ok"));
            }
        });
    }
}

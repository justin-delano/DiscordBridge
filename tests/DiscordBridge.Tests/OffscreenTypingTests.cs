using System;
using System.IO;
using System.Threading.Tasks;
using Xunit;

namespace DiscordBridge.Tests
{
    [Collection("WebView2")]
    public class OffscreenTypingTests
    {
        // the off-screen host never becomes Playnite's active window (WS_EX_NOACTIVATE): DevTools input still reaches the page there
        [Fact]
        public Task A_click_and_typed_text_land_in_the_off_screen_page() => StaTest.Run(async () =>
        {
            if (DiscordHost.RuntimeVersion() == null) return;
            var dir = Path.Combine(Path.GetTempPath(), "DiscordBridge.Tests", "offscreen-typing-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(dir);
            File.WriteAllText(Path.Combine(dir, "box.html"), "<!doctype html><body><input id=\"a\" style=\"position:fixed;left:20px;top:20px;width:200px;height:30px\"><div id=\"b\" contenteditable=\"true\" style=\"position:fixed;left:20px;top:80px;width:200px;height:30px\"></div></body>");
            using (var host = new DiscordHost(Path.Combine(dir, "webview2")))
            {
                host.AttachOffscreen(); await host.InitializeAsync(navigateHome: false);
                Assert.True(await host.LoadFixtureAsync(dir, "box.html"));
                await host.ClickAtAsync(60, 35); await host.InsertTextAsync("typed");
                Assert.Equal("\"typed\"", await host.EvalAsync("document.getElementById('a').value"));
                await host.ClickAtAsync(60, 95); await host.InsertTextAsync("edited");
                await host.PressKeyAsync("Enter", "Enter", 13);
                Assert.Equal("\"edited\"", await host.EvalAsync("document.getElementById('b').innerText.trim()"));
                Assert.Equal("true", await host.EvalAsync("document.hasFocus()"));
            }
        });
    }
}

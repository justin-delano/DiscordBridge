using System;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Newtonsoft.Json.Linq;
using Xunit;
using Xunit.Abstractions;

namespace DiscordBridge.Tests
{
    /// <summary>The page's own voice state and the facts logged for a web call (`Scripts.VoicePanelShown`, `Scripts.AudioFacts`) over captured pages.</summary>
    [Collection("WebView2")]
    public class WebAudioFactsTests
    {
        private readonly ITestOutputHelper _out;
        public WebAudioFactsTests(ITestOutputHelper output) { _out = output; }
        private static string Dir => Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "fixtures", "web");

        [Theory, InlineData("voice-stream", true), InlineData("dm-call", true), InlineData("dm", false)]
        public Task The_voice_panel_s_state_is_read_from_its_class_tokens(string name, bool inVoice) => StaTest.Run(async () =>
        {
            if (DiscordHost.RuntimeVersion() == null) { _out.WriteLine("skipped: no WebView2 runtime"); return; }
            if (!File.Exists(Path.Combine(Dir, name + ".html"))) { _out.WriteLine("skipped: no fixture"); return; }
            using (var host = new DiscordHost(Path.Combine(Path.GetTempPath(), "DiscordBridge.Tests", "webview2-audio-" + Guid.NewGuid().ToString("N"))))
            {
                host.AttachOffscreen();
                await host.InitializeAsync(navigateHome: false);
                var reader = new DiscordReader(host, Selectors.LoadOrDefault(Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "selectors.json")));
                await reader.SyncSelectorsAsync();
                Assert.True(await host.LoadFixtureAsync(Dir, name + ".html"), "fixture did not load");
                Assert.Equal(inVoice ? "true" : "false", await host.EvalAsync(Scripts.VoicePanelShown()));
                var f = JObject.Parse(await host.EvalAwaitAsync(Scripts.AudioFacts()));
                _out.WriteLine(f.ToString(Newtonsoft.Json.Formatting.None));
                Assert.Equal(inVoice, (bool)f["panel"]);
                Assert.Equal(inVoice ? new[] { "Connected" } : new string[0], f["rtc"].Select(t => (string)t));
                Assert.Contains((string)f["mute"], new[] { "true", "false" }); Assert.Equal("false", (string)f["deafen"]);
                Assert.NotNull((string)f["mic"]);
            }
        });
    }
}

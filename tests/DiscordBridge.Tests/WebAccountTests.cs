using System;
using System.IO;
using System.Threading.Tasks;
using Xunit;
using Xunit.Abstractions;

namespace DiscordBridge.Tests
{
    /// <summary>The web session's account handle (`Scripts.MeHandle`) over captured pages: the same account in and out of voice.</summary>
    [Collection("WebView2")]
    public class WebAccountTests
    {
        private readonly ITestOutputHelper _out;
        public WebAccountTests(ITestOutputHelper output) { _out = output; }
        private static string Dir => Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "fixtures", "web");

        // every fixture named here was captured as the one web test account; in voice the user panel holds the connection's texts above the account's
        [Theory, InlineData("voice-channel"), InlineData("voice-stream"), InlineData("voice-live"), InlineData("dm-call"), InlineData("server-text")]
        public Task The_handle_is_the_account_box_s_in_and_out_of_voice(string name) => StaTest.Run(async () =>
        {
            if (DiscordHost.RuntimeVersion() == null) { _out.WriteLine("skipped: no WebView2 runtime"); return; }
            if (!File.Exists(Path.Combine(Dir, name + ".html")) || !File.Exists(Path.Combine(Dir, "dm.html"))) { _out.WriteLine("skipped: no fixture"); return; }
            using (var host = new DiscordHost(Path.Combine(Path.GetTempPath(), "DiscordBridge.Tests", "webview2-account-" + Guid.NewGuid().ToString("N"))))
            {
                host.AttachOffscreen();
                await host.InitializeAsync(navigateHome: false);
                var reader = new DiscordReader(host, Selectors.LoadOrDefault(Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "selectors.json")));
                await reader.SyncSelectorsAsync();
                Assert.True(await host.LoadFixtureAsync(Dir, "dm.html"), "fixture did not load");
                var plain = await host.EvalAsync(Scripts.MeHandle());
                Assert.True(await host.LoadFixtureAsync(Dir, name + ".html"), "fixture did not load");
                var there = await host.EvalAsync(Scripts.MeHandle());
                Assert.NotEqual("\"\"", plain);
                Assert.Equal(plain, there);
            }
        });
    }
}

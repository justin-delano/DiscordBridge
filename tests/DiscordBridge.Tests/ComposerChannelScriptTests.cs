using System;
using System.IO;
using System.Threading.Tasks;
using Newtonsoft.Json.Linq;
using Xunit;

namespace DiscordBridge.Tests
{
    [Collection("WebView2")]
    public class ComposerChannelScriptTests
    {
        [Fact]
        public Task The_message_box_names_the_channel_of_its_own_chat() => StaTest.Run(async () =>
        {
            if (DiscordHost.RuntimeVersion() == null) return;
            var fixtures = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "fixtures", "web");
            var dir = Path.Combine(Path.GetTempPath(), "DiscordBridge.Tests", "composer-channel-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(dir);
            using (var host = new DiscordHost(Path.Combine(dir, "webview2")))
            {
                host.AttachOffscreen(); await host.InitializeAsync(navigateHome: false);
                var reader = new DiscordReader(host); await reader.SyncSelectorsAsync();
                async Task<string> Rows(string fixture)
                {
                    Assert.True(await host.LoadFixtureAsync(fixtures, fixture + ".html"));
                    return JObject.Parse(await host.EvalAsync(Scripts.ComposerChannel())).Value<string>("rows");
                }
                Assert.Equal("1564407124858114148", await Rows("dm"));
                Assert.Equal("1567243729037693020", await Rows("server-text"));
                Assert.Equal("1567323833592061982", await Rows("forum-split"));   // the post beside its forum: the panel's box and rows
                Assert.Null(await Rows("forum"));                                 // no box, no rows: the path decides
            }
        });
    }
}

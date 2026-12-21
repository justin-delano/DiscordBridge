using System;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Newtonsoft.Json.Linq;
using Xunit;

namespace DiscordBridge.Tests
{
    /// <summary>
    /// The GIF site's read over Tenor's saved pages (fixtures/gifsite, scripts and styles removed): `search` = the GIFs tab the plugin loads
    /// (49 GIFs + an upload card), `combined` = the default tab (14 GIFs, 27 memes, 8 stickers + the card): GIF cells only, nothing else.
    /// </summary>
    [Collection("WebView2")]
    public class GifSiteScriptTests
    {
        [Theory]
        [InlineData("search", 49, "7523542997650649169")]
        [InlineData("combined", 14, "7523542997650649169")]
        public Task The_read_takes_every_gif_cell_and_nothing_else(string page, int gifs, string first) => StaTest.Run(async () =>
        {
            var dir = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "fixtures", "gifsite");
            if (DiscordHost.RuntimeVersion() == null || !File.Exists(Path.Combine(dir, page + ".html"))) return;
            var data = Path.Combine(Path.GetTempPath(), "DiscordBridge.Tests", "gifsite-" + Guid.NewGuid().ToString("N"));
            using (var host = new DiscordHost(data))
            {
                host.AttachOffscreen(); await host.InitializeAsync(navigateHome: false);
                host.View.CoreWebView2.SetVirtualHostNameToFolderMapping(DiscordHost.FixtureHost, dir, Microsoft.Web.WebView2.Core.CoreWebView2HostResourceAccessKind.Allow);
                Assert.True(await host.NavigateAndWaitAsync("https://" + DiscordHost.FixtureHost + "/" + page + ".html"));
                var read = JObject.Parse(await host.EvalAsync(GifSite.Script.Read));
                Assert.True((bool)read["grid"]);
                var cells = read["cells"].ToList();
                Assert.Equal(gifs, cells.Count);
                Assert.Equal(gifs, cells.Select(c => (string)c["id"]).Distinct().Count());
                Assert.All(cells, c =>
                {
                    Assert.Matches(@"^\d+$", (string)c["id"]);
                    Assert.StartsWith("https://tenor.com/view/", (string)c["page"]);
                    Assert.EndsWith("-" + (string)c["id"], (string)c["page"]);
                    Assert.StartsWith("https://media.tenor.com/", (string)c["url"]);
                    Assert.EndsWith(".gif", (string)c["url"]);
                    Assert.True((int)c["w"] > 0 && (int)c["h"] > 0);
                });
                Assert.Equal(first, (string)cells[0]["id"]);
            }
        });

        /// <summary>
        /// Klipy's read over a hand-made page of its structure (fixtures/gifsite/klipy.html): GIF cells whose picture loaded (slug, klipy.com page,
        /// either media host), not a cell still showing its blurred preview, not stickers or the bare /gifs link; the button right below the grid
        /// appends the next cells, and a button far below (the footer) is no next page.
        /// </summary>
        [Fact]
        public Task Klipy_read_takes_loaded_gif_cells_and_its_button_appends_the_next() => StaTest.Run(async () =>
        {
            var dir = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "fixtures", "gifsite");
            if (DiscordHost.RuntimeVersion() == null || !File.Exists(Path.Combine(dir, "klipy.html"))) return;
            var data = Path.Combine(Path.GetTempPath(), "DiscordBridge.Tests", "gifsite-" + Guid.NewGuid().ToString("N"));
            using (var host = new DiscordHost(data))
            {
                host.AttachOffscreen(); await host.InitializeAsync(navigateHome: false);
                host.View.CoreWebView2.SetVirtualHostNameToFolderMapping(DiscordHost.FixtureHost, dir, Microsoft.Web.WebView2.Core.CoreWebView2HostResourceAccessKind.Allow);
                Assert.True(await host.NavigateAndWaitAsync("https://" + DiscordHost.FixtureHost + "/klipy.html"));
                var read = JObject.Parse(await host.EvalAsync(GifSite.Script.KlipyRead));
                Assert.True((bool)read["grid"]);
                Assert.Equal(new[] { "first-gif-1", "second-gif" }, read["cells"].Select(c => (string)c["id"]));
                Assert.Equal("https://klipy.com/gifs/second-gif", (string)read["cells"][1]["page"]);
                Assert.Equal("https://static2.klipy.com/ii/bbbb/33/44/two.webp", (string)read["cells"][1]["url"]);
                Assert.All(read["cells"], c => Assert.True((int)c["w"] > 0 && (int)c["h"] > 0));
                Assert.Equal("true", await host.EvalAsync(GifSite.Script.KlipyMore));
                read = JObject.Parse(await host.EvalAsync(GifSite.Script.KlipyRead));
                Assert.Equal(new[] { "first-gif-1", "second-gif", "third-gif", "fourth-gif" }, read["cells"].Select(c => (string)c["id"]));
                Assert.Equal("false", await host.EvalAsync(GifSite.Script.KlipyMore));
            }
        });

        [Fact]
        public void Klipy_search_pages_join_words_with_dashes_and_empty_is_trending()
        {
            Assert.Equal("https://klipy.com/gifs", GifSite.KlipyUrlOf(" "));
            Assert.Equal("https://klipy.com/search/happy-birthday", GifSite.KlipyUrlOf("Happy  Birthday"));
            Assert.Equal("https://klipy.com/search/%C3%BCber-a-b", GifSite.KlipyUrlOf("Über a/b"));
            Assert.Equal("first-gif-1", BridgeViewModel.GifId("https://klipy.com/gifs/first-gif-1"));
            Assert.True(AnimatedImage.Klipy("https://static2.klipy.com/ii/x/y.webp")); Assert.False(AnimatedImage.Klipy("https://klipy.com/gifs/x"));
        }

        /// <summary>A search fetched from the page shown (`Script.Fetch`) reads the same cells as the page itself; a page that fails answers no grid.</summary>
        [Fact]
        public Task A_fetched_page_reads_the_same_cells_and_a_missing_one_its_status() => StaTest.Run(async () =>
        {
            var dir = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "fixtures", "gifsite");
            if (DiscordHost.RuntimeVersion() == null || !File.Exists(Path.Combine(dir, "search.html"))) return;
            var data = Path.Combine(Path.GetTempPath(), "DiscordBridge.Tests", "gifsite-" + Guid.NewGuid().ToString("N"));
            using (var host = new DiscordHost(data))
            {
                host.AttachOffscreen(); await host.InitializeAsync(navigateHome: false);
                host.View.CoreWebView2.SetVirtualHostNameToFolderMapping(DiscordHost.FixtureHost, dir, Microsoft.Web.WebView2.Core.CoreWebView2HostResourceAccessKind.Allow);
                var root = "https://" + DiscordHost.FixtureHost + "/";
                Assert.True(await host.NavigateAndWaitAsync(root + "combined.html"));
                var shown = JObject.Parse(await host.EvalAsync(GifSite.Script.Read));
                var fetched = JObject.Parse(await host.EvalAwaitAsync(GifSite.Script.Fetch(root + "search.html")));
                Assert.True((bool)fetched["grid"]); Assert.Equal(200, (int)fetched["status"]);
                Assert.Equal(49, fetched["cells"].Count());
                Assert.Equal(14, shown["cells"].Count());
                var self = JObject.Parse(await host.EvalAwaitAsync(GifSite.Script.Fetch(root + "combined.html")));
                Assert.Equal(shown["cells"].Select(c => (string)c["id"]), self["cells"].Select(c => (string)c["id"]));
                var missing = JObject.Parse(await host.EvalAwaitAsync(GifSite.Script.Fetch(root + "missing.html")));
                Assert.False((bool)missing["grid"]); Assert.Empty(missing["cells"]);
            }
        });
    }
}

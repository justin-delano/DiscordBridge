using System;
using System.IO;
using System.Threading.Tasks;
using Newtonsoft.Json;
using Xunit;

namespace DiscordBridge.Tests
{
    [Collection("WebView2")]
    public class WebCoverScriptTests
    {
        /// <summary>The recorded pages: a dialog beside a scrim is a modal, a dialog in another layer a popout, a menu or a picker without a dialog nothing.</summary>
        [Fact]
        public Task A_dialog_in_one_of_Discords_layers_covers_the_page() => StaTest.Run(async () =>
        {
            if (DiscordHost.RuntimeVersion() == null) return;
            var fixtures = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "fixtures", "web");
            var dir = Path.Combine(Path.GetTempPath(), "DiscordBridge.Tests", "web-cover-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(dir);
            // the base layer's own dialog (a thread panel) and a hidden layer are the page
            File.WriteAllText(Path.Combine(dir, "base.html"), "<html><body><div class='layer_a baseLayer_a'><div role='dialog'>x</div></div>"
                + "<div class='layerContainer_b'><div class='scrim_c' style='display:none'></div><div class='layer_c' style='display:none'><div role='dialog' aria-modal='true'>x</div></div></div></body></html>");
            File.WriteAllText(Path.Combine(dir, "terms.html"), "<html><body><div class='layer_a baseLayer_a'>x</div><div class='layerContainer_b'></div>"
                + "<div class='layerContainer_b'><div role='none' class='scrim__40128'></div><div class='layer_bc663c'><div role='dialog' aria-modal='true'><div class='root_AbC-_1 theme-dark'><button class='primary_x1y2z3'>x</button></div></div></div></div></body></html>");
            using (var host = new DiscordHost(Path.Combine(dir, "webview2")))
            {
                host.AttachOffscreen(); await host.InitializeAsync(navigateHome: false);
                var reader = new DiscordReader(host); await reader.SyncSelectorsAsync();
                async Task<WebCover> Read(string folder, string page)
                {
                    Assert.True(await host.LoadFixtureAsync(folder, page), page);
                    return JsonConvert.DeserializeObject<WebCover>(await host.EvalAsync(Scripts.Cover()));
                }
                Assert.False((await Read(dir, "base.html")).Any);
                var terms = await Read(dir, "terms.html");
                Assert.Equal("modal", terms.Kind); Assert.Equal("layer > div >> root primary", terms.What);   // class names without hashes, never text

                foreach (var name in new[] { "settings", "switcher", "dm-reactors", "dm-forward" })
                    if (File.Exists(Path.Combine(fixtures, name + ".html"))) Assert.True("modal" == (await Read(fixtures, name + ".html")).Kind, name);
                foreach (var name in new[] { "dm-pins", "status", "soundboard-picker" })
                    if (File.Exists(Path.Combine(fixtures, name + ".html"))) Assert.True("popout" == (await Read(fixtures, name + ".html")).Kind, name);
                foreach (var name in new[] { "dm", "home", "server-text", "dm-menu", "emoji-picker", "dm-ring", "dm-call-stream" })
                    if (File.Exists(Path.Combine(fixtures, name + ".html"))) Assert.False((await Read(fixtures, name + ".html")).Any, name);
            }
        });
    }
}

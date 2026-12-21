using System;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Microsoft.Web.WebView2.Core;
using Newtonsoft.Json;

namespace DiscordBridge.Dashboard
{
    /// <summary>
    /// Memory spikes on the web session: `webmem` (process counters, heap, DOM), `webgc`, `webmemlevel low|normal`, `webblock cdp|sub|off`
    /// (image / media / font requests refused by URL in the browser, or answered here with a 1×1 image), `webscale &lt;factor&gt;|off` (raster scale,
    /// same CSS viewport), `webheight &lt;px&gt;`. Dev-only: nothing here ships.
    /// </summary>
    public partial class MainWindow
    {
        private static readonly string[] BlockedUrls =
        {
            "*://media.discordapp.net/*", "*://images-ext-*.discordapp.net/*", "*://i.ytimg.com/*",
            "*://cdn.discordapp.com/avatars/*", "*://cdn.discordapp.com/icons/*", "*://cdn.discordapp.com/emojis/*", "*://cdn.discordapp.com/stickers/*",
            "*://cdn.discordapp.com/banners/*", "*://cdn.discordapp.com/role-icons/*", "*://cdn.discordapp.com/avatar-decoration-presets/*",
            "*://cdn.discordapp.com/guilds/*", "*://cdn.discordapp.com/embed/avatars/*", "*://cdn.discordapp.com/channel-icons/*",
            "*://cdn.discordapp.com/clan-badges/*", "*://cdn.discordapp.com/splashes/*", "*://cdn.discordapp.com/app-icons/*",
            "*://discord.com/assets/*.woff2", "*://discord.com/assets/*.png", "*://discord.com/assets/*.webp", "*://discord.com/assets/*.svg",
            "*://discord.com/assets/*.jpg", "*://discord.com/assets/*.gif", "*://discord.com/assets/*.mp4", "*://discord.com/assets/*.webm",
        };
        private static readonly byte[] OnePixel = Convert.FromBase64String("iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAYAAAAfFcSJAAAADUlEQVR42mNkYPhfDwAChwGA60e6kgAAAABJRU5ErkJggg==");
        private EventHandler<CoreWebView2WebResourceRequestedEventArgs> _blockHandler;
        private int _blocked; private string _blockMode = "off";

        private async Task<string> MemVerb(string verb, string arg)
        {
            var cw = _host.View.CoreWebView2; if (cw == null) return "{\"error\":\"no web session\"}";
            switch (verb)
            {
                case "webgc": await _host.CdpAsync("HeapProfiler.collectGarbage", "{}"); goto case "webmem";
                case "webmem":
                    {
                        var m = await _host.MemoryAsync();
                        var page = await _host.EvalAsync("JSON.stringify({ path: location.pathname, imgs: document.images.length, loaded: [...document.images].filter(i => i.complete && i.naturalWidth > 1).length, videos: document.querySelectorAll('video').length, rows: document.querySelectorAll('li[id^=\"chat-messages-\"]').length, w: innerWidth, h: innerHeight, dpr: devicePixelRatio })");
                        return JsonConvert.SerializeObject(new { memory = m, line = m?.ToString(), page = JsonConvert.DeserializeObject<string>(page), block = _blockMode, blocked = _blocked, parked = _host.IsParkedOffscreen });
                    }
                case "webmemlevel": _host.LowMemory = arg == "low"; return JsonConvert.SerializeObject(new { low = _host.LowMemory, level = cw.MemoryUsageTargetLevel.ToString() });
                case "webheight": { _host.SetOffscreenHeight(int.Parse(arg)); await _host.RenderedAsync(); return await _host.EvalAsync("JSON.stringify({ w: innerWidth, h: innerHeight })"); }
                case "webscale":
                    {
                        if (arg == "off") { await _host.CdpAsync("Emulation.clearDeviceMetricsOverride", "{}"); }
                        else
                        {
                            var size = Newtonsoft.Json.Linq.JObject.Parse(JsonConvert.DeserializeObject<string>(await _host.EvalAsync("JSON.stringify({ w: innerWidth, h: innerHeight })")));
                            await _host.CdpAsync("Emulation.setDeviceMetricsOverride", "{\"width\":" + (int)size["w"] + ",\"height\":" + (int)size["h"] + ",\"deviceScaleFactor\":" + double.Parse(arg, System.Globalization.CultureInfo.InvariantCulture).ToString(System.Globalization.CultureInfo.InvariantCulture) + ",\"mobile\":false}");
                        }
                        await _host.RenderedAsync();
                        return await _host.EvalAsync("JSON.stringify({ w: innerWidth, h: innerHeight, dpr: devicePixelRatio })");
                    }
                case "webblock":
                    {
                        // off first: one mechanism at a time
                        if (_blockHandler != null)
                        {
                            cw.WebResourceRequested -= _blockHandler; _blockHandler = null;
                            foreach (var c in new[] { CoreWebView2WebResourceContext.Image, CoreWebView2WebResourceContext.Media, CoreWebView2WebResourceContext.Font }) cw.RemoveWebResourceRequestedFilter("*", c);
                        }
                        if (_blockMode == "cdp") { await _host.CdpAsync("Network.setBlockedURLs", "{\"urls\":[]}"); await _host.CdpAsync("Network.disable", "{}"); }
                        _blockMode = "off"; _blocked = 0;
                        if (arg == "cdp")
                        {
                            await _host.CdpAsync("Network.enable", "{\"maxTotalBufferSize\":0,\"maxResourceBufferSize\":0}");
                            await _host.CdpAsync("Network.setBlockedURLs", "{\"urls\":" + JsonConvert.SerializeObject(BlockedUrls) + "}");
                            _blockMode = "cdp";
                        }
                        else if (arg == "sub")
                        {
                            foreach (var c in new[] { CoreWebView2WebResourceContext.Image, CoreWebView2WebResourceContext.Media, CoreWebView2WebResourceContext.Font }) cw.AddWebResourceRequestedFilter("*", c);
                            _blockHandler = (s, e) =>
                            {
                                if (!e.Request.Uri.StartsWith("http", StringComparison.OrdinalIgnoreCase)) return;
                                _blocked++;
                                e.Response = e.ResourceContext == CoreWebView2WebResourceContext.Image
                                    ? cw.Environment.CreateWebResourceResponse(new MemoryStream(OnePixel), 200, "OK", "Content-Type: image/png\r\nAccess-Control-Allow-Origin: *")
                                    : cw.Environment.CreateWebResourceResponse(null, 403, "Blocked", "");
                            };
                            cw.WebResourceRequested += _blockHandler;
                            _blockMode = "sub";
                        }
                        return JsonConvert.SerializeObject(new { block = _blockMode, patterns = _blockMode == "cdp" ? BlockedUrls.Length : 0 });
                    }
            }
            return "{\"error\":\"webmem|webgc|webmemlevel low|normal|webblock cdp|sub|off|webscale <f>|off|webheight <px>\"}";
        }
    }
}

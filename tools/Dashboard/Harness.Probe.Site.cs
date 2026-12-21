using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.Wpf;
using Newtonsoft.Json;

namespace DiscordBridge.Dashboard
{
    /// <summary>
    /// Spike verbs for a public site in its own off-screen WebView2 (own profile, muted, not Discord): `sitenav &lt;url&gt;` navigates and waits,
    /// `sitejs &lt;file&gt;` runs a script (awaited), `sitereq [filter]` lists the fetch/XHR responses seen since the last navigation.
    /// </summary>
    public partial class MainWindow
    {
        private Window _siteWindow; private WebView2 _siteView;
        private readonly List<string> _siteRequests = new List<string>();

        private async Task<CoreWebView2> SiteAsync()
        {
            if (_siteView?.CoreWebView2 != null) return _siteView.CoreWebView2;
            _siteView = new WebView2();
            _siteWindow = new Window { Title = "DiscordBridge (site spike)", Width = 480, Height = 1200, WindowStyle = WindowStyle.None, ShowInTaskbar = false, ShowActivated = false, Left = -32000, Top = -32000, Content = _siteView };
            Closed += (s, e) => _siteWindow?.Close();   // WPF exits with its last window: this one kept the dashboard alive
            _siteWindow.Show();
            var env = await CoreWebView2Environment.CreateAsync(null, Path.Combine(Path.GetDirectoryName(_dataDir), "sitespike"));
            await _siteView.EnsureCoreWebView2Async(env);
            var cw = _siteView.CoreWebView2; cw.IsMuted = true;
            cw.WebResourceResponseReceived += (s, e) =>
            {
                var ctx = e.Request.Headers.Contains("Accept") ? e.Request.Headers.GetHeader("Accept") : "";
                string type = ""; try { type = e.Response.Headers.Contains("Content-Type") ? e.Response.Headers.GetHeader("Content-Type") : ""; } catch { }
                lock (_siteRequests) _siteRequests.Add($"{e.Response.StatusCode} {e.Request.Method} {type} {e.Request.Uri}");
            };
            return cw;
        }

        private async Task<string> SiteVerb(string verb, string arg)
        {
            var cw = await SiteAsync();
            switch (verb)
            {
                case "sitenav":
                    {
                        lock (_siteRequests) _siteRequests.Clear();
                        var done = new TaskCompletionSource<bool>();
                        void Completed(object s, CoreWebView2NavigationCompletedEventArgs e) => done.TrySetResult(e.IsSuccess);
                        cw.NavigationCompleted += Completed;
                        try { cw.Navigate(arg); var ok = await Task.WhenAny(done.Task, Task.Delay(15000)) == done.Task && done.Task.Result; return JsonConvert.SerializeObject(new { ok, url = cw.Source }); }
                        finally { cw.NavigationCompleted -= Completed; }
                    }
                case "sitejs":
                    {
                        var js = File.ReadAllText(arg);
                        var r = await cw.CallDevToolsProtocolMethodAsync("Runtime.evaluate", "{\"expression\":" + JsonConvert.SerializeObject(js) + ",\"awaitPromise\":true,\"returnByValue\":true}");
                        return r;
                    }
                case "sitereq":
                    lock (_siteRequests) return JsonConvert.SerializeObject(_siteRequests.Where(x => arg == "" || x.IndexOf(arg, StringComparison.OrdinalIgnoreCase) >= 0).Take(200));
                default: return "{\"error\":\"sitenav|sitejs|sitereq\"}";
            }
        }
    }
}

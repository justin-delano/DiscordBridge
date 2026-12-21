using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using Xunit;
using Xunit.Abstractions;

namespace DiscordBridge.Tests
{
    /// <summary>
    /// Every web reader (`WebReplay.Readers`) over every captured page (fixtures/web/*.html) against the outputs recorded with it
    /// (fixtures/expected/&lt;name&gt;.web.json); DISCORDBRIDGE_BLESS=1 rewrites them in the repo. Passes with a note without WebView2.
    /// </summary>
    [Collection("WebView2")]
    public class WebReplayTests
    {
        private readonly ITestOutputHelper _out;
        public WebReplayTests(ITestOutputHelper output) { _out = output; }
        private static string Base => AppDomain.CurrentDomain.BaseDirectory;
        private static string Dir => Path.Combine(Base, "fixtures", "web");

        public static IEnumerable<object[]> Fixtures()
        {
            var names = Directory.Exists(Dir) ? Directory.GetFiles(Dir, "*.html").Select(Path.GetFileNameWithoutExtension).OrderBy(n => n).ToList() : new List<string>();
            return names.Count == 0 ? new[] { new object[] { "" } } : names.Select(n => new object[] { n });
        }

        private static Task Ui(Func<Task> body) => StaTest.Run(body);

        [Theory, MemberData(nameof(Fixtures))]
        public Task Web_fixture_replays_as_recorded(string name) => Ui(async () =>
        {
            if (name == "") { _out.WriteLine("skipped: no web fixtures"); return; }
            if (DiscordHost.RuntimeVersion() == null) { _out.WriteLine("skipped: no WebView2 runtime"); return; }
            using (var host = new DiscordHost(Path.Combine(Path.GetTempPath(), "DiscordBridge.Tests", "webview2-replay-" + Guid.NewGuid().ToString("N"))))
            {
                host.AttachOffscreen();
                await host.InitializeAsync(navigateHome: false);
                var reader = new DiscordReader(host, Selectors.LoadOrDefault(Path.Combine(Base, "selectors.json")));
                await reader.SyncSelectorsAsync();
                Assert.True(await host.LoadFixtureAsync(Dir, name + ".html"), "fixture did not load");
                var actual = new JObject();
                foreach (var r in WebReplay.Readers)
                {
                    try { actual[r] = await WebReplay.ReadAsync(r, host, reader); }
                    catch (Exception ex) { actual[r] = "error: " + ex.GetType().Name; }
                }
                if (Environment.GetEnvironmentVariable("DISCORDBRIDGE_BLESS") == "1")
                {
                    File.WriteAllText(Path.Combine(RepoRoot(), "fixtures", "expected", name + ".web.json"), actual.ToString(Formatting.Indented));
                    _out.WriteLine("blessed " + name); return;
                }
                var file = Path.Combine(Base, "fixtures", "expected", name + ".web.json");
                Assert.True(File.Exists(file), "no expected outputs for " + name + " (run with DISCORDBRIDGE_BLESS=1)");
                var expected = JsonDiff.Parse(File.ReadAllText(file));
                var diffs = expected.Properties().Select(p => p.Name).Union(actual.Properties().Select(p => p.Name))
                    .Select(r => JsonDiff.First(expected[r], actual[r], r)).Where(d => d != null).ToList();
                foreach (var d in diffs) _out.WriteLine(d);
                Assert.True(diffs.Count == 0, name + ": " + string.Join(" | ", diffs));
            }
        });

        private static string RepoRoot()
        {
            for (var dir = new DirectoryInfo(Base); dir != null; dir = dir.Parent)
                if (File.Exists(Path.Combine(dir.FullName, "DiscordBridge.sln"))) return dir.FullName;
            throw new DirectoryNotFoundException("repo root");
        }
    }
}

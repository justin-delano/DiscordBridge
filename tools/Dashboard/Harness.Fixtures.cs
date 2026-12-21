using System.IO;
using System.Linq;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace DiscordBridge.Dashboard
{
    /// <summary>
    /// Desktop fixtures over the pipe:
    ///   desk capture &lt;name&gt;   the window tree, anonymized → fixtures/desktop/&lt;name&gt;.json, each reader's replay → fixtures/expected/&lt;name&gt;.desktop.json
    ///   desk replaycheck       the tree (not anonymized) and every live read back to back: replay must equal live (the locate steps are right)
    /// </summary>
    public partial class MainWindow
    {
        private string DeskCapture(DesktopDiscord d, string name)
        {
            if (string.IsNullOrEmpty(name) || name.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0) return JsonConvert.SerializeObject(new { error = "desk capture <name>" });
            var root = d.SnapWindow(); if (root == null) return JsonConvert.SerializeObject(new { error = "not attached" });
            var json = d.FixtureJson(root, true);
            var dir = Path.Combine(FixturesDir, "desktop"); Directory.CreateDirectory(dir);
            var file = Path.Combine(dir, name + ".json"); File.WriteAllText(file, json);
            // the expected outputs come from the anonymized tree as a test will load it
            var anon = DesktopDiscord.LoadTree(json, out var meta);
            // a fresh reader (nothing learned this run), as a test replays it
            var fresh = new DesktopDiscord(); fresh.LoadWords(Path.Combine(PluginDir, "lang"), _selectors, d.Locale);
            var expected = new JObject(DesktopDiscord.Readers.Select(r => new JProperty(r, DesktopDiscord.Shape(fresh.Replay(r, anon)))));
            var exp = Path.Combine(FixturesDir, "expected"); Directory.CreateDirectory(exp);
            File.WriteAllText(Path.Combine(exp, name + ".desktop.json"), expected.ToString(Formatting.Indented));
            return JsonConvert.SerializeObject(new { file, bytes = json.Length, meta, counts = expected.Properties().ToDictionary(p => p.Name, p => (p.Value as JArray)?.Count ?? -1) });
        }

        private string DeskReplayCheck(DesktopDiscord d)
        {
            var root = d.SnapWindow(); if (root == null) return JsonConvert.SerializeObject(new { error = "not attached" });
            var results = DesktopDiscord.Readers.Select(r =>
            {
                var live = DesktopDiscord.Shape(d.Live(r)); var replay = DesktopDiscord.Shape(d.Replay(r, root));
                return new { reader = r, same = JToken.DeepEquals(live, replay), live = (live as JArray)?.Count ?? -1, replay = (replay as JArray)?.Count ?? -1,
                             firstDiff = JToken.DeepEquals(live, replay) ? null : JsonDiff.First(live, replay) };
            }).ToList();
            return JsonConvert.SerializeObject(new { path = DesktopDiscord.PathIn(root), results });
        }
    }
}

using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using Newtonsoft.Json.Linq;

namespace DiscordBridge.Dashboard
{
    public partial class MainWindow
    {
        /// <summary>
        /// The hook census: every structural token the code names (CSS module classes `name_`, ids and id prefixes `message-content-`) counted in
        /// each capture, against the same scenario's baseline (the last green run's capture, else the committed fixture). A token the baseline had
        /// and this capture lacks is a hook Discord removed or renamed, listed with the files that use it; class modules new at the same time are
        /// the rename candidates.
        /// </summary>
        internal sealed partial class RegressRun
        {
            private readonly JArray _census = new JArray();

            private static readonly Regex Literal = new Regex(@"@""(?:[^""]|"""")*""|""(?:[^""\\]|\\.)*""", RegexOptions.Compiled);
            private static readonly Regex ClassToken = new Regex(@"(?<![A-Za-z0-9_\-])([A-Za-z][A-Za-z0-9]*__?)(?![A-Za-z0-9_])", RegexOptions.Compiled);
            private static readonly Regex IdToken = new Regex(@"(?<![\w\-])([a-z]+(?:-[a-z0-9]+)+-?)(?![\w\-])", RegexOptions.Compiled);
            private static readonly string[] NotHooks = { "aria-", "data-", "background", "font-", "text-", "border", "box-", "margin", "padding", "pointer-", "user-", "max-", "min-", "z-", "line-", "white-", "word-", "overflow", "flex-", "align-", "justify-", "transition", "will-", "get-", "set-", "en-", "x-", "is-" };
            private static readonly Regex ModuleClass = new Regex(@"(?<=[\s""])([A-Za-z][A-Za-z0-9]*__?)[A-Za-z0-9\-]{4,}(?=[\s""])", RegexOptions.Compiled);

            /// <summary>Token → the source files naming it (plugin code under Discord/ and the shipped selectors).</summary>
            private static Dictionary<string, SortedSet<string>> CodeTokens()
            {
                var map = new Dictionary<string, SortedSet<string>>();
                var root = Path.Combine(RepoRoot, "DiscordBridge");
                var files = Directory.GetFiles(Path.Combine(root, "Discord"), "*.cs", SearchOption.AllDirectories).Concat(new[] { Path.Combine(root, "selectors.json") });
                foreach (var f in files.Where(File.Exists))
                {
                    var rel = f.Substring(RepoRoot.Length).TrimStart('\\', '/');
                    foreach (Match lit in Literal.Matches(File.ReadAllText(f)))
                    {
                        foreach (Match m in ClassToken.Matches(lit.Value)) Add(m.Groups[1].Value, rel);
                        foreach (Match m in IdToken.Matches(lit.Value)) if (!NotHooks.Any(n => m.Groups[1].Value.StartsWith(n))) Add(m.Groups[1].Value, rel);
                    }
                }
                foreach (var k in map.Keys.Where(k => k.StartsWith("LOC") || k.StartsWith("DiscordBridge_") || k.Length < 4).ToList()) map.Remove(k);
                return map;
                void Add(string token, string file) { if (!map.TryGetValue(token, out var s)) map[token] = s = new SortedSet<string>(); s.Add(file); }
            }

            /// <remarks>A `name__` hook counts `name_` + any 6-character hash: the old `name__&lt;5 hex&gt;` and Discord's newer `name_&lt;6 of [A-Za-z0-9_-]&gt;`
            /// alike, as `DesktopDiscord.HasClass` matches them (every such hook read "vanished" after the format change).</remarks>
            private static int Count(string text, string token) => token.EndsWith("__")
                ? Regex.Matches(text, @"(?<![A-Za-z0-9_\-])" + Regex.Escape(token.Substring(0, token.Length - 1)) + @"[A-Za-z0-9_\-]{6}(?![A-Za-z0-9_\-])").Count
                : Regex.Matches(text, @"(?<![A-Za-z0-9_\-])" + Regex.Escape(token)).Count;

            private void Census()
            {
                var tokens = CodeTokens();
                foreach (var tier in Tiers)
                {
                    var dir = Path.Combine(Dir, "captures", tier); if (!Directory.Exists(dir)) continue;
                    foreach (var file in Directory.GetFiles(dir, tier == "web" ? "*.html" : "*.json").Where(f => !f.EndsWith(".selectors.json")))
                    {
                        var scenario = Path.GetFileNameWithoutExtension(file);
                        var basePath = BaselineCapture(tier, scenario, Path.GetExtension(file));
                        if (basePath == null) continue;
                        string now = File.ReadAllText(file), was = File.ReadAllText(basePath);
                        var vanished = tokens.Where(t => Count(was, t.Key) > 0 && Count(now, t.Key) == 0)
                            .Select(t => new JObject { ["token"] = t.Key, ["before"] = Count(was, t.Key), ["usedBy"] = new JArray(t.Value) }).ToList();
                        var before = new HashSet<string>(ModuleClass.Matches(was).Cast<Match>().Select(m => m.Groups[1].Value));
                        var appeared = ModuleClass.Matches(now).Cast<Match>().Select(m => m.Groups[1].Value).Where(t => !before.Contains(t)).Distinct().Take(40).ToList();
                        var entry = new JObject { ["scenario"] = scenario, ["tier"] = tier, ["baseline"] = basePath, ["vanished"] = new JArray(vanished), ["appeared"] = new JArray(appeared) };
                        if (tier == "web") entry["selectors"] = VanishedSelectors(file, basePath);
                        _census.Add(entry);
                        var lost = vanished.Count + ((entry["selectors"] as JArray)?.Count ?? 0);
                        // a capture shows what the scenario's content holds: a token gone while every read, parity and action of that tier passed
                        // is a content or state difference to look at (warn); beside a failure it names the likely cause (fail)
                        var broke = _results.Any(r => (string)r["scenario"] == scenario && ((string)r["tier"] == tier || (string)r["tier"] == "parity") && (string)r["result"] == "fail");
                        Result(scenario, tier, "hooks", lost == 0 ? "pass" : broke ? "fail" : "warn",lost == 0 ? null : "vanished: " + string.Join(", ", vanished.Select(v => (string)v["token"]).Concat((entry["selectors"] as JArray ?? new JArray()).Values<string>())));
                    }
                }
            }

            /// <summary>Selectors (selectors.json keys) that matched in the baseline capture and match nothing now; needs the baseline's own count file.</summary>
            private static JArray VanishedSelectors(string file, string basePath)
            {
                var nowFile = Path.ChangeExtension(file, ".selectors.json"); var wasFile = Path.ChangeExtension(basePath, ".selectors.json");
                if (!File.Exists(nowFile) || !File.Exists(wasFile)) return new JArray();
                var now = JObject.Parse(File.ReadAllText(nowFile)); var was = JObject.Parse(File.ReadAllText(wasFile));
                return new JArray(was.Properties().Where(p => (int)p.Value > 0 && ((int?)now[p.Name] ?? 0) <= 0).Select(p => p.Name));
            }

            /// <summary>The last green run's capture of this scenario, else the committed fixture.</summary>
            private static string BaselineCapture(string tier, string scenario, string ext)
            {
                var marker = Path.Combine(RegressHome, "baseline.txt");
                if (File.Exists(marker))
                {
                    var f = Path.Combine(File.ReadAllText(marker).Trim(), "captures", tier, scenario + ext);
                    if (File.Exists(f)) return f;
                }
                var committed = Path.Combine(RepoRoot, "fixtures", tier, scenario + ext);
                return File.Exists(committed) ? committed : null;
            }
        }
    }
}

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using Newtonsoft.Json.Linq;
using Xunit;

namespace DiscordBridge.Tests
{
    /// <summary>
    /// tools/regress/scenarios.json stays comprehensive: every DSL verb runs in some scenario or is excluded with a reason, every capability is
    /// covered, every read names a reader one tier knows. A new verb or Caps flag fails here until the manifest says how it is tested.
    /// </summary>
    public class RegressionManifestTests
    {
        private static readonly string Repo = RepoRoot();
        private static readonly JObject Manifest = JObject.Parse(File.ReadAllText(Path.Combine(Repo, "tools", "regress", "scenarios.json")));
        private static IEnumerable<JObject> Scenarios => Manifest["scenarios"].OfType<JObject>();

        private static string RepoRoot()
        {
            for (var dir = new DirectoryInfo(AppDomain.CurrentDomain.BaseDirectory); dir != null; dir = dir.Parent)
                if (File.Exists(Path.Combine(dir.FullName, "DiscordBridge.sln"))) return dir.FullName;
            throw new DirectoryNotFoundException("repo root");
        }

        /// <summary>The verbs of the DSL comment block in BridgeViewModel.cs (the documented surface).</summary>
        internal static HashSet<string> DslVerbs()
        {
            var src = File.ReadAllLines(Path.Combine(Repo, "DiscordBridge", "Plugin", "BridgeViewModel.cs"));
            var block = src.SkipWhile(l => !l.Contains("// ---------- DSL ----------")).Skip(1).TakeWhile(l => l.TrimStart().StartsWith("//"));
            var verbs = new HashSet<string> { "refresh", "health", "search" };
            foreach (var l in block)
                foreach (Match m in Regex.Matches(l, @"(?<![\w.<])([a-z]+(?:\.[a-z]+)+)(?![\w/<])"))
                    verbs.Add(m.Groups[1].Value);
            verbs.RemoveWhere(v => v.Contains(".<") || v.EndsWith(".com"));
            return verbs;
        }

        private static IEnumerable<string> Commands(JObject s) =>
            (s["setup"] ?? new JArray()).Values<string>()
                .Concat((s["actions"] ?? new JArray()).OfType<JObject>().SelectMany(a => new[] { (string)a["do"], (string)a["then"], (string)a["cleanup"] }))
                .Concat(Teardown(s))
                .Where(c => !string.IsNullOrEmpty(c) && !c.StartsWith("@"));
        /// <summary>Teardown steps: commands, or {"do", "tiers"}.</summary>
        private static IEnumerable<string> Teardown(JObject s) => (s["teardown"] ?? new JArray()).Select(t => t is JObject o ? (string)o["do"] : (string)t);

        private static string VerbOf(string cmd) { var i = cmd.IndexOf(':'); return i < 0 ? cmd : cmd.Substring(0, i); }

        [Fact]
        public void Every_dsl_verb_runs_in_a_scenario_or_is_excluded()
        {
            var used = new HashSet<string>(Scenarios.SelectMany(Commands).Concat(Manifest["windowStates"]["steps"].Values<string>()).Select(VerbOf));
            var excluded = Manifest["excluded"].OfType<JObject>().ToList();
            bool Excluded(string v) => excluded.Any(x => (string)x["verb"] == v || x["prefix"] != null && v.StartsWith((string)x["prefix"]));
            var missing = DslVerbs().Where(v => !used.Contains(v) && !Excluded(v)).OrderBy(v => v).ToList();
            Assert.True(missing.Count == 0, "verbs no scenario runs: " + string.Join(", ", missing));
            Assert.All(excluded, x => Assert.False(string.IsNullOrWhiteSpace((string)x["reason"]), "an exclusion needs its reason"));
        }

        [Fact]
        public void Every_scenario_verb_is_a_dsl_verb()
        {
            var known = DslVerbs();
            var unknown = Scenarios.SelectMany(Commands).Select(VerbOf).Where(v => !known.Contains(v)).Distinct().ToList();
            Assert.True(unknown.Count == 0, "scenario verbs the DSL does not document: " + string.Join(", ", unknown));
        }

        [Fact]
        public void Every_capability_is_covered()
        {
            var covered = new HashSet<string>(Scenarios.SelectMany(s => (s["covers"]?["caps"] ?? new JArray()).Values<string>()));
            var names = Enum.GetNames(typeof(Caps)).Where(n => n != nameof(Caps.None));
            var missing = names.Where(n => !covered.Contains(n)).ToList();
            Assert.True(missing.Count == 0, "capabilities no scenario covers: " + string.Join(", ", missing));
            Assert.All(covered, c => Assert.True(Enum.TryParse<Caps>(c, out _), "not a capability: " + c));
        }

        [Fact]
        public void Every_read_names_a_known_reader()
        {
            var readers = new HashSet<string>(WebReplay.Readers.Concat(DesktopDiscord.Readers));
            var named = Scenarios.SelectMany(s => ((JObject)s["reads"] ?? new JObject()).Properties().Select(p => p.Name)
                .Concat(((JObject)s["parity"] ?? new JObject()).Properties().Select(p => p.Name))).Distinct();
            var unknown = named.Where(n => !readers.Contains(n)).ToList();
            Assert.True(unknown.Count == 0, "reads no tier implements: " + string.Join(", ", unknown));
        }

        [Fact]
        public void Every_predicate_parses()
        {
            var bad = Scenarios.SelectMany(s => ((JObject)s["reads"] ?? new JObject()).Properties().SelectMany(p => p.Value.Values<string>()))
                .Where(p => !Predicate.TryParse(p, out _)).ToList();
            Assert.True(bad.Count == 0, "predicates that do not parse: " + string.Join(", ", bad));
        }

        [Fact]
        public void Every_read_back_parses()
        {
            var bad = Scenarios.SelectMany(s => (s["actions"] ?? new JArray()).OfType<JObject>()).Select(a => (string)a["readback"]).Where(r => r != null)
                .Where(r => !ReadBack.TryParse(r, null, out _)).ToList();
            Assert.True(bad.Count == 0, "read-backs that do not parse: " + string.Join(", ", bad));
        }

        [Fact]
        public void Known_differences_name_a_compared_field_and_a_reason()
        {
            foreach (var s in Scenarios)
                foreach (var p in ((JObject)s["parity"] ?? new JObject()).Properties())
                    foreach (var k in (p.Value["known"] ?? new JArray()).OfType<JObject>())
                    {
                        Assert.False(string.IsNullOrWhiteSpace((string)k["reason"]), $"{s["name"]} {p.Name}: a known difference needs its reason");
                        Assert.Contains((string)k["field"], p.Value["fields"].Values<string>());
                    }
        }

        [Fact]
        public void Every_setup_step_is_one_the_runner_knows()
        {
            var known = new[] { "@hover", "@escape", "@peer", "@menu", "@forward", "@switcher", "@stage", "@accountPopout", "@settings", "@webtype", "@pins", "@reactors", "@fakemedia", "@ringing", "@absent" };
            var steps = Scenarios.SelectMany(s => (s["setup"] ?? new JArray()).Values<string>().Concat(Teardown(s))
                .Concat((s["actions"] ?? new JArray()).OfType<JObject>().Select(a => (string)a["do"]))).Where(c => c != null && c.StartsWith("@"));
            var unknown = steps.Select(VerbOf).Where(v => !known.Contains(v)).Distinct().ToList();
            Assert.True(unknown.Count == 0, "setup steps the runner does not know: " + string.Join(", ", unknown));
        }

        [Fact]
        public void Scenario_names_are_unique_and_file_safe()
        {
            var names = Scenarios.Select(s => (string)s["name"]).ToList();
            Assert.Equal(names.Count, names.Distinct().Count());
            Assert.All(names, n => Assert.Matches("^[a-z0-9-]+$", n));
        }
    }
}

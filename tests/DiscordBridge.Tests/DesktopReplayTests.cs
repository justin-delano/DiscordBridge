using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using Xunit;
using Xunit.Abstractions;

namespace DiscordBridge.Tests
{
    /// <summary>
    /// Recorded Discord Desktop trees (fixtures/desktop/*.json, `harness desk capture`) through the desktop readers' parse steps, against the
    /// outputs recorded with them (fixtures/expected/&lt;name&gt;.desktop.json). DISCORDBRIDGE_BLESS=1 rewrites the expected files (the copies in
    /// the repo, next to the fixtures) — review their diff: after a Discord update it is exactly what the readers now see differently.
    /// </summary>
    public class DesktopReplayTests
    {
        private readonly ITestOutputHelper _out;
        public DesktopReplayTests(ITestOutputHelper output) { _out = output; }
        private static string Base => AppDomain.CurrentDomain.BaseDirectory;

        public static IEnumerable<object[]> Fixtures()
        {
            var dir = Path.Combine(Base, "fixtures", "desktop");
            var names = Directory.Exists(dir) ? Directory.GetFiles(dir, "*.json").Select(Path.GetFileNameWithoutExtension).OrderBy(n => n).ToList() : new List<string>();
            return names.Count == 0 ? new[] { new object[] { "" } } : names.Select(n => new object[] { n });
        }

        [Theory, MemberData(nameof(Fixtures))]
        public void Desktop_fixture_replays_as_recorded(string name)
        {
            if (name == "") { _out.WriteLine("skipped: no desktop fixtures"); return; }
            var root = DesktopDiscord.LoadTree(File.ReadAllText(Path.Combine(Base, "fixtures", "desktop", name + ".json")), out var meta);
            var d = new DesktopDiscord();
            d.LoadWords(Path.Combine(Base, "lang"), Selectors.LoadOrDefault(Path.Combine(Base, "selectors.json")), (string)meta["locale"] ?? "en-US");
            var actual = new JObject(DesktopDiscord.Readers.Select(r => new JProperty(r, DesktopDiscord.Shape(d.Replay(r, root)))));
            var file = Path.Combine(Base, "fixtures", "expected", name + ".desktop.json");
            if (Environment.GetEnvironmentVariable("DISCORDBRIDGE_BLESS") == "1")
            {
                File.WriteAllText(RepoFile(name), actual.ToString(Formatting.Indented));
                _out.WriteLine("blessed " + name); return;
            }
            Assert.True(File.Exists(file), "no expected outputs for " + name + " (run with DISCORDBRIDGE_BLESS=1)");
            var expected = JsonDiff.Parse(File.ReadAllText(file));
            var diffs = expected.Properties().Select(p => p.Name).Union(actual.Properties().Select(p => p.Name))
                .Select(r => (r, diff: JsonDiff.First(expected[r], actual[r], r))).Where(x => x.diff != null).ToList();
            foreach (var x in diffs) _out.WriteLine(x.diff);
            Assert.True(diffs.Count == 0, name + ": " + string.Join(" | ", diffs.Select(x => x.diff)));
        }

        /// <summary>The expected file in the repo (the output folder holds a copy).</summary>
        private static string RepoFile(string name)
        {
            for (var dir = new DirectoryInfo(Base); dir != null; dir = dir.Parent)
                if (Directory.Exists(Path.Combine(dir.FullName, "fixtures", "expected")) && File.Exists(Path.Combine(dir.FullName, "DiscordBridge.sln")))
                    return Path.Combine(dir.FullName, "fixtures", "expected", name + ".desktop.json");
            throw new DirectoryNotFoundException("repo root with fixtures/expected");
        }

        [Fact]
        public void Anonymizer_keeps_pack_phrases_ids_and_shape()
        {
            var a = new TreeAnonymizer(new[] { "voice channel", "Muted", "Online" });
            Assert.Equal("Xxxxx (voice channel), Xxxx3, Muted", a.Text("Lobby (voice channel), Anna3, Muted"));
            Assert.Equal("Xxxxxxxx (xxxx), Online", a.Text("Mutedabc (text), Online"));
            Assert.Equal("https://discord.com/channels/1/2", a.Text("https://discord.com/channels/1/2"));
            Assert.Equal("https://cdn.discordapp.com/avatars/42/anon.png", a.Text("https://cdn.discordapp.com/avatars/42/abc123.png?size=80"));
            Assert.Equal("https://example.invalid/anon", a.Text("https://youtube.com/watch?v=x"));
        }

        [Fact]
        public void A_tree_survives_its_json()
        {
            var json = "{\"appVersion\":\"1\",\"locale\":\"en-US\",\"tree\":{\"t\":\"Window\",\"k\":[{\"t\":\"Group\",\"c\":\"a_1 b_2\",\"raw\":true,\"k\":[{\"t\":\"Button\",\"n\":\"x\",\"tg\":true,\"ex\":\"Collapsed\",\"r\":[1,2,3,4]}]}]}}";
            var root = DesktopDiscord.LoadTree(json, out var meta);
            Assert.Equal("1", (string)meta["appVersion"]);
            var b = root.Kids.Single();   // the raw Group is lifted out of the control view
            Assert.Equal(FlaUI.Core.Definitions.ControlType.Button, b.Type);
            Assert.True(b.Toggle); Assert.Equal(FlaUI.Core.Definitions.ExpandCollapseState.Collapsed, b.Expand); Assert.Equal(3, b.Rect.Width);
            Assert.Equal(JObject.Parse(json)["tree"].ToString(Formatting.None), DesktopDiscord.ToJson(root, null).ToString(Formatting.None));
        }
    }
}

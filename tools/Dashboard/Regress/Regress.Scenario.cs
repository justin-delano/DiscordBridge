using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Newtonsoft.Json.Linq;

namespace DiscordBridge.Dashboard
{
    public partial class MainWindow
    {
        /// <summary>One scenario: both tiers set up in turn (each leaves its view there), capture, reads with invariants, parity, then actions per tier.</summary>
        internal sealed partial class RegressRun
        {
            private readonly Dictionary<string, Dictionary<string, JToken>> _reads = new Dictionary<string, Dictionary<string, JToken>>();

            private IEnumerable<string> TiersOf(JObject s) => (s["tiers"] ?? new JArray(Tiers)).Values<string>();

            private async Task ScenarioAsync(JObject s)
            {
                var name = (string)s["name"];
                var tiers = TiersOf(s).ToList();
                // "sequential": one tier whole (setup, capture, reads, actions, teardown) before the next — a call: the first tier's call would
                // still ring the other account while the second sets up its own. No parity (the tiers never share a moment)
                if ((bool?)s["sequential"] == true)
                {
                    foreach (var tier in tiers)
                    {
                        if (Cancel.IsCancellationRequested) return;
                        if (!await SetupTierAsync(name, tier, s)) { await TeardownAsync(s, new List<string> { tier }); continue; }
                        if ((s["capture"] ?? new JArray()).Values<string>().Contains(tier)) await CaptureAsync(name, tier);
                        if (_kind != "capture")
                        {
                            _reads[name + "/" + tier] = new Dictionary<string, JToken>();
                            foreach (var p in ((JObject)s["reads"] ?? new JObject()).Properties()) await ReadCheckAsync(name, tier, p.Name, p.Value.Values<string>(), s["needs"] as JObject);
                            await UnstageAsync(tier, all: true);
                            foreach (var b in (s["actions"] ?? new JArray()).OfType<JObject>().Where(a => a["bind"] != null).Select(a => ((string)a["bind"]).Split('=')[0])) _vars.Remove(b);
                            foreach (var a in (s["actions"] ?? new JArray()).OfType<JObject>().Where(a => a["tiers"] == null || a["tiers"].Values<string>().Contains(tier)))
                            { if (Cancel.IsCancellationRequested) break; await ActAsync(name, tier, s, a); }
                        }
                        await TeardownAsync(s, new List<string> { tier });
                    }
                    return;
                }
                var ready = new List<string>();
                foreach (var tier in tiers)
                    if (await SetupTierAsync(name, tier, s)) ready.Add(tier);
                foreach (var tier in ready)
                {
                    if ((s["capture"] ?? new JArray()).Values<string>().Contains(tier)) await CaptureAsync(name, tier);
                    if (_kind == "capture") continue;
                    _reads[name + "/" + tier] = new Dictionary<string, JToken>();
                    foreach (var p in ((JObject)s["reads"] ?? new JObject()).Properties()) await ReadCheckAsync(name, tier, p.Name, p.Value.Values<string>(), s["needs"] as JObject);
                }
                if (_kind == "capture") { await TeardownAsync(s, ready); return; }
                if (ready.Count == 2) foreach (var p in ((JObject)s["parity"] ?? new JObject()).Properties()) Parity(name, p.Name, (JObject)p.Value);
                foreach (var tier in ready) await UnstageAsync(tier, all: true);   // the captured layers close before any action runs
                foreach (var tier in ready)
                {
                    // the other tier watches the same conversation for read-backs: set it up again after this tier's actions moved it
                    var actions = (s["actions"] ?? new JArray()).OfType<JObject>().Where(a => a["tiers"] == null || a["tiers"].Values<string>().Contains(tier)).ToList();
                    if (actions.Count == 0) continue;
                    await SetupTierAsync(name, tier, s, quiet: true);
                    foreach (var b in actions.Where(a => a["bind"] != null).Select(a => ((string)a["bind"]).Split('=')[0])) _vars.Remove(b);   // never the other tier's ids
                    foreach (var a in actions) { if (Cancel.IsCancellationRequested) return; await ActAsync(name, tier, s, a); }
                }
                await TeardownAsync(s, ready);
            }

            private async Task<bool> SetupTierAsync(string scenario, string tier, JObject s, bool quiet = false)
            {
                await ModeAsync(tier);
                foreach (var raw in (s["setup"] ?? new JArray()).Values<string>())
                {
                    var cmd = Fill(raw);
                    if (Unfilled(cmd) is string u) { Result(scenario, tier, "setup " + raw, "blocked", "unknown " + u); return false; }
                    if (quiet && Stages(cmd)) continue;   // re-setup before actions: the conversation, not the layer captured
                    if (cmd.StartsWith("@"))
                    {
                        var sp = await WatchedAsync(() => SpecialAsync(tier, cmd));
                        if (sp.focus != null) Result(scenario, tier, "setup " + raw, "fail", "foreground moved: " + sp.focus, sp.ms);
                        if (sp.value != null) { Result(scenario, tier, "setup " + raw, "blocked", sp.value); return false; }
                        if (!quiet) Result(scenario, tier, "setup " + raw, "pass", null, sp.ms);
                        continue;
                    }
                    var r = await DslAsync(cmd);
                    var bad = Succeeded(r.status) ? null : "status '" + r.status + "'";
                    if (r.focus != null) Result(scenario, tier, "setup " + cmd, "fail", "foreground moved: " + r.focus, r.ms);
                    if (bad != null) { Result(scenario, tier, "setup " + cmd, s["optional"] != null ? "blocked" : "fail", bad + (s["optional"] != null ? " (" + s["optional"] + ")" : ""), r.ms); return false; }
                    if (!quiet) Result(scenario, tier, "setup " + cmd, "pass", null, r.ms);
                }
                return true;
            }

            private async Task TeardownAsync(JObject s, List<string> tiers)
            {
                foreach (var tier in tiers)
                {
                    await ModeAsync(tier);
                    // a step is a command, or {"do", "tiers"} for one tier's teardown only
                    foreach (var step in s["teardown"] ?? new JArray())
                    {
                        if (step is JObject o && o["tiers"] != null && !o["tiers"].Values<string>().Contains(tier)) continue;
                        var raw = step is JObject so ? (string)so["do"] : (string)step;
                        var cmd = Fill(raw);
                        string focus, why = null;
                        if (cmd.StartsWith("@")) { var sp = await WatchedAsync(() => SpecialAsync(tier, cmd)); focus = sp.focus; why = sp.value; }
                        else { var r = await DslAsync(cmd); focus = r.focus; if (!Succeeded(r.status)) why = "status '" + r.status + "'"; }
                        if (focus != null) Result((string)s["name"], tier, "teardown " + raw, "fail", "foreground moved: " + focus);
                        // "gate": the steps after it are needed only when it holds (@absent: re-add the peer only once it left — a capture run never leaves)
                        else if (why != null && step is JObject gate && (bool?)gate["gate"] == true) break;
                        // "report": a teardown that restores shared state (the test group's members): its failure leaves the next run short
                        else if (why != null && step is JObject rep && (bool?)rep["report"] == true) Result((string)s["name"], tier, "teardown " + raw, "fail", why);
                    }
                    await UnstageAsync(tier, all: true);   // nothing staged outlives its scenario, teardown or not
                }
            }

            private async Task CaptureAsync(string scenario, string tier)
            {
                var dir = Path.Combine(Dir, "captures", tier); Directory.CreateDirectory(dir);
                try
                {
                    if (tier == "web")
                    {
                        var html = await Ui(() => _w._host.EvalAsync(Scripts.DumpPage(true)));
                        var page = Newtonsoft.Json.JsonConvert.DeserializeObject<string>(html);
                        File.WriteAllText(Path.Combine(dir, scenario + ".html"), page);
                        var counts = await Ui(() => WebReplay.SelectorCountsAsync(_w._host, _w._reader));
                        File.WriteAllText(Path.Combine(dir, scenario + ".selectors.json"), counts.ToString());
                    }
                    else
                    {
                        var d = _w.Desk();
                        var json = await Task.Run(() => { var root = d.SnapWindow(); return root == null ? null : d.FixtureJson(root, true); });
                        if (json == null) { Result(scenario, tier, "capture", "fail", "Discord Desktop not attached"); return; }
                        File.WriteAllText(Path.Combine(dir, scenario + ".json"), json);
                        // replay of the tree just read must equal a live read now: the locate steps still find what the live reads find
                        await ReplayCheckAsync(scenario, d);
                    }
                    Result(scenario, tier, "capture", "pass", null);
                }
                catch (Exception ex) { Result(scenario, tier, "capture", "fail", ex.Message); }
            }

            private async Task ReplayCheckAsync(string scenario, DesktopDiscord d)
            {
                var diffs = await Task.Run(() =>
                {
                    var root = d.SnapWindow(); var list = new List<string>();
                    foreach (var r in DesktopDiscord.Readers)
                    {
                        // a UIA call can time out on a busy window (0x80131505), and Discord can change between the snapshot and the live read (a ring
                        // turning into an ongoing call): once more on a fresh snapshot before it counts
                        for (var attempt = 0; attempt < 2; attempt++)
                        {
                            if (attempt == 1) root = d.SnapWindow();
                            try
                            {
                                var diff = JsonDiff.First(LiveOnly(r, JsonDiff.Shape(d.Live(r))), LiveOnly(r, JsonDiff.Shape(d.Replay(r, root))), r);
                                if (diff == null) break;
                                if (attempt == 1) list.Add(diff);
                            }
                            catch (Exception ex) { if (attempt == 1) list.Add(r + ": " + ex.Message); }
                        }
                    }
                    return list;
                });
                Result(scenario, "desktop", "replay = live", diffs.Count == 0 ? "pass" : "fail", string.Join(" | ", diffs));
            }

            /// <summary>Fields a reader takes from the running app, not the tree (window state, plugin state): left out of replay = live.</summary>
            private static readonly Dictionary<string, string[]> NotInTree = new Dictionary<string, string[]>
            {
                { "voice", new[] { "shown", "sharing", "speaking" } }, { "audiomenu", new[] { "level" } }, { "uservoice", new[] { "volume" } },
                { "composer", new[] { "typing", "typingAny" } },   // Discord's typing line comes and goes within the read's moment (the typing scenario reads it itself)
            };
            private static JToken LiveOnly(string reader, JToken t)
            {
                // server folders come from Local Storage, never the tree: their rows and each server's folder are live-only
                if ((reader == "servers" || reader == "serverbadges") && t is JArray rows)
                    return new JArray(rows.OfType<JObject>().Where(r => !((string)r["id"] ?? "").StartsWith("folder:")).Select(r => { var c = (JObject)r.DeepClone(); c.Remove("folder"); c.Remove("InFolder"); return c; }));
                if (!NotInTree.TryGetValue(reader, out var fields) || !(t is JObject o)) return t;
                o = (JObject)o.DeepClone();
                foreach (var p in o.Properties().Where(p => fields.Any(f => string.Equals(p.Name, f, StringComparison.OrdinalIgnoreCase))).ToList()) p.Remove();
                return o;
            }

            private async Task ReadCheckAsync(string scenario, string tier, string reader, IEnumerable<string> predicates, JObject needs = null)
            {
                if (!Knows(tier, reader)) { Result(scenario, tier, "read " + reader, "blocked", "no " + tier + " reader " + reader); return; }
                JToken output; var sw = System.Diagnostics.Stopwatch.StartNew();
                try { output = await ReadAsync(tier, reader); }
                catch (Exception ex) { Result(scenario, tier, "read " + reader, "fail", ex.Message); return; }
                _reads[scenario + "/" + tier][reader] = output;
                // "needs": {"<reader> <predicate>": "<var>"} — a check on hand-made content (a poll, a thread) whose var setup never found is blocked, not failed
                var failed = new List<string>(); var waiting = new List<string>();
                foreach (var text in predicates)
                {
                    if (!Predicate.TryParse(text, out var p)) { failed.Add("bad predicate " + text); continue; }
                    var why = p.Check(output, Fill); if (why == null) continue;
                    var need = (string)needs?[reader + " " + text];
                    if (need != null && (!_vars.TryGetValue(need, out var v) || v == null)) waiting.Add(text + ": needs {" + need + "}"); else failed.Add(text + ": " + why);
                }
                var res = failed.Count > 0 ? "fail" : waiting.Count > 0 ? "blocked" : "pass";
                Result(scenario, tier, "read " + reader, res, string.Join("; ", failed.Concat(waiting)), sw.ElapsedMilliseconds,
                       new JObject { ["count"] = (output as JArray)?.Count ?? (output == null || output.Type == JTokenType.Null ? 0 : 1) });
            }

            /// <summary>The two tiers' outputs of one reader, keyed (by id, username…), compared field by field; both see the same Discord.</summary>
            private void Parity(string scenario, string reader, JObject rule)
            {
                if (!_reads.TryGetValue(scenario + "/desktop", out var dr) || !_reads.TryGetValue(scenario + "/web", out var wr) || !dr.TryGetValue(reader, out var d) || !wr.TryGetValue(reader, out var w))
                { Result(scenario, "parity", reader, "blocked", "a tier did not read " + reader); return; }
                var key = (string)rule["key"]; var fields = (rule["fields"] ?? new JArray()).Values<string>().ToList();
                var diffs = new List<string>(); var known = new List<string>();
                // "known": [{field, key?, reason}] — a documented tier difference (optionally for one row) is reported apart, not failed
                var rules = (rule["known"] ?? new JArray()).OfType<JObject>().ToList();
                void Diff(string field, string row, string text)
                {
                    var k = rules.FirstOrDefault(x => (string)x["field"] == field && (x["key"] == null || Fill((string)x["key"]) == row));
                    if (k == null) diffs.Add(text); else known.Add(text + " (" + k["reason"] + ")");
                }
                if (key == null)
                {
                    foreach (var f in fields) { var a = Predicate.At(d, f); var b = Predicate.At(w, f); if (!JToken.DeepEquals(a, b)) Diff(f, null, $"{f}: desktop {Show(a)} ≠ web {Show(b)}"); }
                }
                else
                {
                    // "skip": "system=true" — rows each account words its own way (a call row: "You missed a call" / "started a call")
                    var skip = ((string)rule["skip"] ?? "").Split('=');
                    bool Kept(JObject x) => skip.Length != 2 || !string.Equals(Predicate.At(x, skip[0])?.ToString() ?? "false", skip[1], StringComparison.OrdinalIgnoreCase);
                    d = new JArray((d as JArray ?? new JArray()).OfType<JObject>().Where(Kept)); w = new JArray((w as JArray ?? new JArray()).OfType<JObject>().Where(Kept));
                    var da = (d as JArray ?? new JArray()).OfType<JObject>().Where(x => Predicate.At(x, key) != null).GroupBy(x => (string)Predicate.At(x, key)).ToDictionary(g => g.Key, g => g.First());
                    var wa = (w as JArray ?? new JArray()).OfType<JObject>().Where(x => Predicate.At(x, key) != null).GroupBy(x => (string)Predicate.At(x, key)).ToDictionary(g => g.Key, g => g.First());
                    var shared = da.Keys.Intersect(wa.Keys).ToList();
                    if (shared.Count == 0 && (da.Count > 0 || wa.Count > 0)) diffs.Add($"no {key} in common (desktop {da.Count}, web {wa.Count})");
                    foreach (var k in shared)
                        foreach (var f in fields)
                        {
                            var a = Predicate.At(da[k], f); var b = Predicate.At(wa[k], f);
                            if (!Same(a, b)) Diff(f, k, $"{key} {k} {f}: desktop {Show(a)} ≠ web {Show(b)}");
                        }
                }
                string List(List<string> l) => string.Join("; ", l.Take(12)) + (l.Count > 12 ? $" (+{l.Count - 12})" : "");
                var extra = known.Count == 0 ? null : new JObject { ["known"] = new JArray(known) };
                Result(scenario, "parity", reader, diffs.Count > 0 ? "fail" : known.Count > 0 ? "known" : "pass", diffs.Count > 0 ? List(diffs) : List(known), extra: extra);
            }
            private static bool Same(JToken a, JToken b) => JToken.DeepEquals(Empty(a) ? null : a, Empty(b) ? null : b);
            private static bool Empty(JToken t) => t == null || t.Type == JTokenType.Null || t is JArray x && x.Count == 0 || t.Type == JTokenType.String && (string)t == "" || t.Type == JTokenType.Boolean && !(bool)t;
            private static string Show(JToken t) { var s = t == null ? "(none)" : t.ToString(Newtonsoft.Json.Formatting.None); return s.Length > 80 ? s.Substring(0, 80) + "…" : s; }
        }
    }
}

using System;
using System.IO;
using System.Linq;
using System.Net;
using System.Text;
using Newtonsoft.Json.Linq;

namespace DiscordBridge.Dashboard
{
    public partial class MainWindow
    {
        /// <summary>report.json (everything) and report.html (the scenario × tier matrix, then each failure with its reason and the hooks that went).</summary>
        internal sealed partial class RegressRun
        {
            private void WriteReport()
            {
                var baseline = LoadBaseline();
                foreach (var r in _results.Where(r => (string)r["result"] == "pass" && r["ms"] != null))
                {
                    var b = baseline?.FirstOrDefault(x => (string)x["scenario"] == (string)r["scenario"] && (string)x["tier"] == (string)r["tier"] && (string)x["step"] == (string)r["step"]);
                    long ms = (long)r["ms"], was = (long?)b?["ms"] ?? -1;
                    if (was > 0 && ms > 2 * was && ms - was > 500) { r["slower"] = $"{ms} ms, baseline {was} ms"; }
                }
                var report = new JObject
                {
                    ["kind"] = _kind, ["started"] = Path.GetFileName(Dir), ["env"] = _env, ["vars"] = JObject.FromObject(_vars),
                    ["results"] = new JArray(_results), ["census"] = _census, ["log"] = new JArray(_log),
                };
                File.WriteAllText(Path.Combine(Dir, "report.json"), report.ToString());
                File.WriteAllText(Path.Combine(Dir, "report.html"), Html(report));
                var green = _kind == "run" && _only.Count == 0 && !Cancel.IsCancellationRequested && _results.All(r => (string)r["result"] != "fail");
                if (green) File.WriteAllText(Path.Combine(RegressHome, "baseline.txt"), Dir);
                Note($"report: {Path.Combine(Dir, "report.html")}{(green ? " (new baseline)" : "")}");
            }

            private static JArray LoadBaseline()
            {
                try { var dir = File.ReadAllText(Path.Combine(RegressHome, "baseline.txt")).Trim(); return (JArray)JObject.Parse(File.ReadAllText(Path.Combine(dir, "report.json")))["results"]; }
                catch { return null; }
            }

            private static string H(string s) => WebUtility.HtmlEncode(s ?? "");

            private string Html(JObject report)
            {
                var results = _results;
                var sb = new StringBuilder();
                int pass = results.Count(r => (string)r["result"] == "pass"), fail = results.Count(r => (string)r["result"] == "fail"), blocked = results.Count(r => (string)r["result"] == "blocked"), known = results.Count(r => (string)r["result"] == "known"), warn = results.Count(r => (string)r["result"] == "warn");
                sb.Append("<!doctype html><html><head><meta charset=\"utf-8\"><meta name=\"viewport\" content=\"width=device-width,initial-scale=1\"><title>DiscordBridge regression</title><style>")
                  .Append(":root{--bg:#fff;--fg:#1d1d1f;--mute:#6e6e73;--line:#e3e3e8;--pass:#1f8a4c;--fail:#c4302b;--blocked:#a86b00;--known:#3b6fb6;--warn:#8a5a00;--chip:#f3f3f6}")
                  .Append("@media (prefers-color-scheme:dark){:root{--bg:#18181b;--fg:#ececf1;--mute:#9a9aa3;--line:#2e2e35;--pass:#4cc38a;--fail:#ff6b61;--blocked:#e6a23c;--known:#7aa7e8;--warn:#e0b050;--chip:#26262c}}")
                  .Append("body{background:var(--bg);color:var(--fg);font:14px/1.45 system-ui,Segoe UI,sans-serif;margin:0;padding:24px 16px;max-width:1200px;margin:auto}")
                  .Append("h1{font-size:20px;margin:0 0 4px}h2{font-size:16px;margin:28px 0 8px}.mute{color:var(--mute)}table{border-collapse:collapse;width:100%}")
                  .Append("td,th{border-bottom:1px solid var(--line);padding:6px 8px;text-align:left;vertical-align:top}th{font-weight:600;color:var(--mute)}")
                  .Append(".pass{color:var(--pass)}.fail{color:var(--fail);font-weight:600}.blocked{color:var(--blocked)}.known{color:var(--known)}.warn{color:var(--warn)}code{background:var(--chip);padding:1px 4px;border-radius:4px;font-size:12px}")
                  .Append(".wrap{overflow-x:auto}.why{font-family:ui-monospace,Consolas,monospace;font-size:12px;white-space:pre-wrap;word-break:break-word}</style></head><body>");
                sb.Append("<h1>DiscordBridge regression</h1><p class=\"mute\">").Append(H((string)report["started"])).Append(" · app ").Append(H((string)_env["appVersion"]))
                  .Append(" · web build <code>").Append(H((string)_env["webBuild"])).Append("</code> · desktop ").Append(H((string)_env["desktopAccount"])).Append(" · web ").Append(H((string)_env["webAccount"])).Append("</p>");
                sb.Append($"<p><span class=\"pass\">{pass} passed</span> · <span class=\"fail\">{fail} failed</span> · <span class=\"blocked\">{blocked} blocked</span> · <span class=\"known\">{known} known differences</span> · <span class=\"warn\">{warn} hook warnings</span></p>");

                // matrix: one row per scenario + step, a column per tier and parity
                sb.Append("<h2>Matrix</h2><div class=\"wrap\"><table><tr><th>Scenario</th><th>Step</th><th>Desktop</th><th>Web</th><th>Parity</th></tr>");
                foreach (var g in results.GroupBy(r => (string)r["scenario"] + "\u0001" + StepKey(r)))
                {
                    var first = g.First();
                    sb.Append("<tr><td>").Append(H((string)first["scenario"])).Append("</td><td>").Append(H(StepKey(first))).Append("</td>");
                    foreach (var tier in new[] { "desktop", "web", "parity" })
                    {
                        var c = g.FirstOrDefault(r => (string)r["tier"] == tier) ?? (tier != "parity" ? g.FirstOrDefault(r => (string)r["tier"] == "-") : null);
                        sb.Append("<td>").Append(c == null ? "" : Cell(c)).Append("</td>");
                    }
                    sb.Append("</tr>");
                }
                sb.Append("</table></div>");

                var problems = results.Where(r => (string)r["result"] != "pass" && (string)r["result"] != "known" || r["slower"] != null).ToList();
                if (problems.Count > 0)
                {
                    sb.Append("<h2>What did not work</h2><div class=\"wrap\"><table><tr><th>Scenario</th><th>Tier</th><th>Step</th><th>Result</th><th>Why</th></tr>");
                    foreach (var r in problems)
                        sb.Append("<tr><td>").Append(H((string)r["scenario"])).Append("</td><td>").Append(H((string)r["tier"])).Append("</td><td>").Append(H((string)r["step"]))
                          .Append("</td><td>").Append(Cell(r)).Append("</td><td class=\"why\">").Append(H(((string)r["why"] ?? "") + (r["slower"] != null ? " slower: " + r["slower"] : "") + (r["status"] != null ? "\nstatus: " + r["status"] : ""))).Append("</td></tr>");
                    sb.Append("</table></div>");
                }
                var knownRows = results.Where(r => r["known"] is JArray).ToList();
                if (knownRows.Count > 0)
                {
                    sb.Append("<h2>Known differences</h2><p class=\"mute\">Tier differences the manifest documents (parity <code>known</code>): reported, not failed.</p><div class=\"wrap\"><table><tr><th>Scenario</th><th>Reader</th><th>Difference (reason)</th></tr>");
                    foreach (var r in knownRows)
                        sb.Append("<tr><td>").Append(H((string)r["scenario"])).Append("</td><td>").Append(H((string)r["step"])).Append("</td><td class=\"why\">")
                          .Append(H(string.Join("\n", ((JArray)r["known"]).Values<string>()))).Append("</td></tr>");
                    sb.Append("</table></div>");
                }
                var hooks = _census.OfType<JObject>().Where(c => ((JArray)c["vanished"]).Count > 0 || ((c["selectors"] as JArray)?.Count ?? 0) > 0).ToList();
                if (hooks.Count > 0)
                {
                    sb.Append("<h2>Hooks that vanished</h2><p class=\"mute\">Present in the baseline capture of the same scenario, absent now. New class modules are rename candidates.</p><div class=\"wrap\"><table><tr><th>Scenario</th><th>Tier</th><th>Vanished</th><th>Used by</th><th>New modules</th></tr>");
                    foreach (var c in hooks)
                        sb.Append("<tr><td>").Append(H((string)c["scenario"])).Append("</td><td>").Append(H((string)c["tier"])).Append("</td><td class=\"why\">")
                          .Append(H(string.Join("\n", ((JArray)c["vanished"]).Select(v => (string)v["token"] + " (" + v["before"] + "×)").Concat((c["selectors"] as JArray ?? new JArray()).Values<string>().Select(s => "selector " + s)))))
                          .Append("</td><td class=\"why\">").Append(H(string.Join("\n", ((JArray)c["vanished"]).SelectMany(v => v["usedBy"].Values<string>()).Distinct())))
                          .Append("</td><td class=\"why\">").Append(H(string.Join(" ", ((JArray)c["appeared"]).Values<string>()))).Append("</td></tr>");
                    sb.Append("</table></div>");
                }
                sb.Append("<h2>Log</h2><div class=\"why\">").Append(H(string.Join("\n", _log))).Append("</div></body></html>");
                return sb.ToString();
            }

            private static string StepKey(JToken r) => Regex_Tag.Replace((string)r["step"] ?? "", "{tag}");
            private static readonly System.Text.RegularExpressions.Regex Regex_Tag = new System.Text.RegularExpressions.Regex(@"regress-\d+-\d+");
            private static string Cell(JToken r)
            {
                var res = (string)r["result"];
                var label = res == "pass" ? (r["slower"] != null ? "pass, slower" : "pass") : res;
                var title = H(((string)r["why"] ?? "") + (r["ms"] != null ? $" ({r["ms"]} ms)" : ""));
                return $"<span class=\"{res}\" title=\"{title}\">{H(label)}</span>";
            }
        }
    }
}

using System;
using System.Collections.Generic;
using System.Linq;
using Accessibility;
using FlaUI.Core.AutomationElements;
using FlaUI.Core.Definitions;
using Newtonsoft.Json;

namespace DiscordBridge.Dashboard
{
    /// <summary>
    /// Text color spike on Discord Desktop (reads only, no showing):
    ///   color mid &lt;message id&gt;     the row's raw elements down to 8 levels: class, name, UIA ForegroundColor (document TextPattern
    ///                              RangeFromChild), IA2 IAccessibleText attributes of the node hit-tested at its center and its parents
    ///   color class &lt;token&gt; [n]    the same for the n-th raw element whose class holds token (member_, voiceUser_ …)
    /// </summary>
    public partial class MainWindow
    {
        private string ColorVerb(string arg)
        {
            var p = arg.Split(' '); var d = Desk(); d.Servers(); var win = d.Root; if (win == null) return "{\"error\":\"Discord Desktop not attached\"}";
            var auto = win.Automation; var raw = auto.TreeWalkerFactory.GetRawViewWalker(); var sw = System.Diagnostics.Stopwatch.StartNew();
            IEnumerable<(AutomationElement e, int depth)> Walk(AutomationElement from, int max, int depth = 0)
            {
                yield return (from, depth); if (depth >= max) yield break;
                for (var k = raw.GetFirstChild(from); k != null; k = raw.GetNextSibling(k)) foreach (var x in Walk(k, max, depth + 1)) yield return x;
            }
            string Cls(AutomationElement e) { try { return e.ClassName ?? ""; } catch { return ""; } }
            AutomationElement target = null;
            if (p[0] == "ia2" && p.Length > 1)
            {   // color ia2 <class token>: the first 12 IA2 nodes whose class holds it, with their text attributes (whole-tree walk)
                var r = d.Ia2Root(); var hits = new List<string>();
                Ia2.Walk(r, (a, at) => hits.Count < 12, (a, at) => { if (hits.Count < 12 && Ia2.HasClass(at, p[1])) { var t = Clock(); var ta = Ia2.TextAttributes(a); hits.Add($"r{Ia2.Role(a)} '{Short(Ia2.Name(a))}' {t.ElapsedTicks * 1000.0 / System.Diagnostics.Stopwatch.Frequency:0.00} ms [{ta}]"); } }, 100000);
                return JsonConvert.SerializeObject(new { ms = sw.ElapsedMilliseconds, hits });
            }
            if (p[0] == "time" && p.Length > 1)
            {   // color time <mid>: the shipped-path costs: row by id, its name element (raw walk), the document's TextPattern, one attribute read
                var t = Clock(); var ch = d.CurrentPath()?.Split('/'); var row = win.FindFirstDescendant(d.Cf.ByAutomationId("chat-messages-" + ch?.LastOrDefault() + "-" + p[1])); var tRow = t.ElapsedMilliseconds;
                if (row == null) return JsonConvert.SerializeObject(new { error = "row not found", tRow });
                t.Restart(); var nm = Walk(row, 6).Select(x => x.e).FirstOrDefault(e => Cls(e).Split(' ').Any(k => k.StartsWith("usernameColorOnName_"))); var tName = t.ElapsedMilliseconds;
                t.Restart(); var dc = win.FindFirstDescendant(d.Cf.ByControlType(ControlType.Document)); var tp = dc?.Patterns.Text.PatternOrDefault; var tDoc = t.ElapsedMilliseconds;
                t.Restart(); var v = nm == null || tp == null ? null : tp.RangeFromChild(nm).GetAttributeValue(auto.TextAttributeLibrary.ForegroundColor); var tRead = t.ElapsedMilliseconds;
                return JsonConvert.SerializeObject(new { tRow, tName, tDoc, tRead, value = v is int i ? "0x" + i.ToString("x6") : v?.ToString() });
            }
            if (p[0] == "mid" && p.Length > 1) target = win.FindAllDescendants(d.Cf.ByControlType(ControlType.ListItem)).FirstOrDefault(x => Aid(x).StartsWith("chat-messages-") && Aid(x).EndsWith("-" + p[1]));
            else if (p[0] == "class" && p.Length > 1)
            {
                var n = p.Length > 2 && int.TryParse(p[2], out var v) ? v : 0;
                target = Walk(win, 60).Select(x => x.e).Where(e => Cls(e).Split(' ').Any(t => t.StartsWith(p[1]))).Skip(n).FirstOrDefault();
            }
            else return "{\"error\":\"color mid <id> | color class <token> [n]\"}";
            if (target == null) return JsonConvert.SerializeObject(new { error = "not found", ms = sw.ElapsedMilliseconds });
            var findMs = sw.ElapsedMilliseconds;
            var doc = win.FindAllDescendants(d.Cf.ByControlType(ControlType.Document)).FirstOrDefault(x => x.Patterns.Text.IsSupported);
            var fg = auto.TextAttributeLibrary.ForegroundColor; var ia = d.Ia2Root();
            string Uia(AutomationElement e)
            {
                try
                {
                    if (doc == null) return "no document TextPattern";
                    var r = doc.Patterns.Text.Pattern.RangeFromChild(e); var v = r.GetAttributeValue(fg);
                    return $"{v?.GetType().Name}:{(v is int i ? "0x" + i.ToString("x6") : v)} '{Short(r.GetText(40))}'";
                }
                catch (Exception x) { return "err " + x.GetType().Name + " " + x.Message; }
            }
            string Ia(AutomationElement e)
            {
                if (ia == null) return "no IA2 root";
                try
                {
                    var b = e.BoundingRectangle; if (b.Width <= 0) return "no rect";
                    var hit = Ia2.HitTest(ia, b.X + b.Width / 2, b.Y + b.Height / 2); var chain = new List<string>();
                    for (var a = hit; a != null && chain.Count < 4; a = Ia2.Parent(a))
                    {
                        var at = Ia2.Attributes(a); at.TryGetValue("class", out var c);
                        chain.Add($"r{Ia2.Role(a)} '{Short(Ia2.Name(a))}' .{Short(c)} text=[{Ia2.TextAttributes(a)}]");
                    }
                    return string.Join(" <- ", chain);
                }
                catch (Exception x) { return "err " + x.Message; }
            }
            var lines = new List<string>();
            foreach (var (e, depth) in Walk(target, 8))
            {
                if (lines.Count >= 60) break;
                var c = Cls(e); string name; try { name = e.Name; } catch { name = "?"; }
                if (string.IsNullOrEmpty(name) && !c.Contains("ColorOnName") && !c.Contains("name")) continue;
                lines.Add(new string(' ', depth * 2) + $"{SafeType(e)} '{Short(name)}' .{Short(c)} | uia {Uia(e)} | ia2 {Ia(e)}");
            }
            return JsonConvert.SerializeObject(new { findMs, ms = sw.ElapsedMilliseconds, document = doc != null, lines });
        }

        private static System.Diagnostics.Stopwatch Clock() => System.Diagnostics.Stopwatch.StartNew();
        private static string Short(string s) => s == null ? null : s.Length > 60 ? s.Substring(0, 60) : s;
        private static string SafeType(AutomationElement e) { try { return e.ControlType.ToString(); } catch { return "?"; } }
    }
}

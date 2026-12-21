using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using FlaUI.Core.AutomationElements;
using FlaUI.Core.Definitions;

namespace DiscordBridge.Dashboard
{
    public partial class MainWindow
    {
        /// <summary>The emoji picker spikes (`probe emoji <step>...`, `probe serveremojis`). Null for any other probe.</summary>
        private object RunEmoji(DesktopDiscord d, IntPtr h, bool ghost, string what, string rest)
        {
            var cf = d.Cf; var root = d.Root;
            switch (what)
            {
                case "emoji":   // probe emoji <step>...: opens the status picker, runs each step, reports the grid after each, closes every layer
                    {
                        var log = new List<string>(); var raw = root.Automation.TreeWalkerFactory.GetRawViewWalker();
                        int RowOf(string id) => int.TryParse(id.Substring(id.LastIndexOf('-') + 1), out var r) ? r : -1;
                        string State()
                        {
                            try
                            {
                                var g = d.EmojiGrid(); if (g == null) return "no grid";
                                var all = g.FindAllDescendants();
                                var rows = all.Select(Aid).Where(x => x.StartsWith("emoji-picker-grid-")).Select(RowOf).Where(x => x >= 0).ToList();
                                var heads = all.Where(e => e.ControlType == ControlType.Button && DesktopDiscord.ClassOf(e).Contains("header_")).Select(e => e.Name);
                                string pct = "?"; try { pct = g.Patterns.Scroll.IsSupported ? g.Patterns.Scroll.Pattern.VerticalScrollPercent.Value.ToString("0.00") : "noscroll"; } catch { }
                                string foc = "?"; try { var f = root.FindAllDescendants().FirstOrDefault(x => x.Properties.HasKeyboardFocus.ValueOrDefault); foc = f == null ? "none" : $"[{f.ControlType}] '{f.Name}' <{DesktopDiscord.ClassOf(f)}> #{Aid(f)}"; } catch { }
                                try { var pr = root.FindAllDescendants().FirstOrDefault(x => DesktopDiscord.ClassOf(x).Contains("titlePrimary_")); foc += " | inspected '" + (pr?.FindFirstDescendant()?.Name ?? pr?.Name) + "'"; } catch { }
                                try { var sc = g.FindAllDescendants().FirstOrDefault(x => DesktopDiscord.ClassOf(x).Contains("scroller_")); foc += " | scroller " + (sc == null ? "-" : sc.BoundingRectangle.ToString()) + " last " + all.Where(x => DesktopDiscord.ClassOf(x).Contains("emojiListRow_")).Select(x => x.BoundingRectangle.ToString()).LastOrDefault(); } catch { }
                                return $"rows {(rows.Count == 0 ? "-" : rows.Min() + ".." + rows.Max())} ({rows.Distinct().Count()}) pct {pct} heads [{string.Join(", ", heads)}] focus {foc}";
                            }
                            catch (Exception e) { return "state " + e.Message; }
                        }
                        var sw0 = System.Diagnostics.Stopwatch.StartNew();
                        if (!d.OpenEmojiPicker(h)) log.Add("picker did not open");
                        else
                        {
                            log.Add("open " + sw0.ElapsedMilliseconds + " ms: " + State());
                            var legacy = DesktopDiscord.Children(h).FirstOrDefault(c => c.Item2 == "Chrome_RenderWidgetHostHWND")?.Item1 ?? IntPtr.Zero;
                            foreach (var step in rest.Split(' ').Where(t => t.Length > 0))
                            {
                                var kv = step.Split(':'); var k = kv[0]; var n = kv.Length > 1 && int.TryParse(kv[1], out var nn) ? nn : 1; var arg = kv.Length > 1 ? kv[1].Replace('_', ' ') : "";
                                try
                                {
                                    var g = d.EmojiGrid();
                                    switch (k)
                                    {
                                        case "key": { var vk = n; var cnt = kv.Length > 2 ? int.Parse(kv[2]) : 1; for (var i = 0; i < cnt; i++) DesktopDiscord.PostKey(h, vk); break; }
                                        case "lkey": { var vk = n; var cnt = kv.Length > 2 ? int.Parse(kv[2]) : 1; for (var i = 0; i < cnt; i++) DesktopDiscord.PostKey(legacy, vk); break; }
                                        case "wheel": case "lwheel":
                                            {
                                                var r = g.BoundingRectangle; int x = (int)(r.X + r.Width / 2), y = (int)(r.Y + r.Height / 2);
                                                PostMessage(k == "wheel" ? h : legacy, 0x020A, (IntPtr)((-120 * n) << 16), (IntPtr)((y << 16) | (x & 0xFFFF))); break;
                                            }
                                        case "search": { var e = root.FindAllDescendants().FirstOrDefault(x => (x.ControlType == ControlType.ComboBox || x.ControlType == ControlType.Edit) && x.BoundingRectangle.Width > 0 && IsIn(x, "emoji-picker")); log.Add("search " + (e == null ? "none" : e.ControlType + " " + d.Post(h, e, "probe search"))); break; }
                                        case "cat": { var e = root.FindAllDescendants().FirstOrDefault(x => DesktopDiscord.ClassOf(x).Contains("categoryItemGuildCategory_") && x.Name == arg); log.Add("cat " + (e == null ? "none" : d.Post(h, e, "probe cat").ToString())); break; }
                                        case "silast": { var rows = g.FindAllDescendants().Where(x => DesktopDiscord.ClassOf(x).Contains("emojiListRow_")).ToList(); d.ScrollInto(rows.LastOrDefault(), "probe si"); break; }
                                        case "sicell": { var c = g.FindAllDescendants().Where(x => Aid(x).StartsWith("emoji-picker-grid-")).OrderBy(x => RowOf(Aid(x))).LastOrDefault(); d.ScrollInto(c, "probe sicell"); break; }
                                        case "rawlast": { var c = raw.GetLastChild(g); for (var i = 0; i < n && c != null; i++) c = raw.GetLastChild(c) ?? c; log.Add($"rawlast [{c?.ControlType}] <{DesktopDiscord.ClassOf(c)}> {c?.BoundingRectangle} si={(c != null && c.Patterns.ScrollItem.IsSupported)}"); if (c != null) d.ScrollInto(c, "probe rawlast"); break; }
                                        case "raw":
                                            {
                                                void W(AutomationElement e, int depth) { if (depth > n || log.Count > 400) return; log.Add(new string(' ', depth * 2) + $"[{e.ControlType}] '{e.Properties.Name.ValueOrDefault}' <{DesktopDiscord.ClassOf(e)}> #{Aid(e)} {e.BoundingRectangle}"); for (var c = raw.GetFirstChild(e); c != null; c = raw.GetNextSibling(c)) W(c, depth + 1); }
                                                var top = g; for (var i = 0; i < 3; i++) top = raw.GetParent(top) ?? top; W(top, 0); break;
                                            }
                                        case "sweep":   // sweep:N — Down, wait for the focused cell to change, N times; headers (name + classes) and cells seen
                                            {
                                                var hk = root.Automation.PropertyLibrary.Element.HasKeyboardFocus;
                                                string Foc() { try { return Aid(d.EmojiGrid()?.FindFirstDescendant(new FlaUI.Core.Conditions.PropertyCondition(hk, true))); } catch { return ""; } }
                                                var heads = new Dictionary<string, string>(); var cellIds = new HashSet<string>(); var sw = System.Diagnostics.Stopwatch.StartNew(); var stalls = 0; var steps = 0;
                                                for (var i = 0; i < n; i++)
                                                {
                                                    var before = Foc(); DesktopDiscord.PostKey(h, 40); steps++;
                                                    var t = System.Diagnostics.Stopwatch.StartNew(); string now = before;
                                                    while (t.ElapsedMilliseconds < 1500 && (now = Foc()) == before) Thread.Sleep(15);
                                                    if (now == before) { stalls++; if (stalls > 2) break; continue; }
                                                    try
                                                    {
                                                        foreach (var e in d.EmojiGrid().FindAllDescendants())
                                                        {
                                                            if (e.ControlType == ControlType.Button && DesktopDiscord.ClassOf(e).Contains("header_")) { if (!heads.ContainsKey(e.Name)) heads[e.Name] = "@" + now + " " + DesktopDiscord.ClassOf(e) + " / parent " + DesktopDiscord.ClassOf(raw.GetParent(e)); }
                                                            else if (Aid(e).StartsWith("emoji-picker-grid-")) cellIds.Add(Aid(e));
                                                        }
                                                    }
                                                    catch { }
                                                    if (heads.Keys.Any(x => x == "People")) break;
                                                }
                                                log.Add($"sweep {steps} steps {sw.ElapsedMilliseconds} ms stalls {stalls} cells {cellIds.Count} last {Foc()}");
                                                foreach (var kvp in heads) log.Add("  head '" + kvp.Key + "' " + kvp.Value);
                                                break;
                                            }
                                        case "heads":
                                            {
                                                void W(AutomationElement e, int depth) { if (depth > 5 || log.Count > 400) return; string pats; try { pats = string.Join(",", e.GetSupportedPatterns().Select(x => x.Name)); } catch { pats = "?"; } log.Add(new string(' ', depth * 2) + $"[{e.ControlType}] '{e.Properties.Name.ValueOrDefault}' <{DesktopDiscord.ClassOf(e)}> #{Aid(e)} {{{pats}}}"); for (var c = raw.GetFirstChild(e); c != null; c = raw.GetNextSibling(c)) W(c, depth + 1); }
                                                foreach (var e in d.EmojiGrid().FindAllDescendants().Where(x => x.ControlType == ControlType.Button && DesktopDiscord.ClassOf(x).Contains("header_"))) W(raw.GetParent(e), 0);
                                                break;
                                            }
                                        case "lastcells":   // each rendered row's last cell, raw subtree
                                            {
                                                void W(AutomationElement e, int depth) { if (depth > 4 || log.Count > 400) return; string pats; try { pats = string.Join(",", e.GetSupportedPatterns().Select(x => x.Name)); } catch { pats = "?"; } log.Add(new string(' ', depth * 2) + $"[{e.ControlType}] '{e.Properties.Name.ValueOrDefault}' <{DesktopDiscord.ClassOf(e)}> #{Aid(e)} {{{pats}}}"); for (var c = raw.GetFirstChild(e); c != null; c = raw.GetNextSibling(c)) W(c, depth + 1); }
                                                foreach (var r in d.EmojiGrid().FindAllDescendants().Where(x => DesktopDiscord.ClassOf(x).Contains("emojiListRow_"))) { var c = raw.GetLastChild(r); log.Add("row children " + r.FindAllChildren().Length); if (c != null) W(c, 1); }
                                                break;
                                            }
                                        case "gclick":   // gclick:<exact name with _ for spaces>: posted click on the grid button so named
                                            {
                                                var e = arg == "noimg" ? g.FindAllDescendants().Where(x => x.ControlType == ControlType.Button && Aid(raw.GetParent(x)).StartsWith("emoji-picker-grid-") && raw.GetFirstChild(x) == null).LastOrDefault() : g.FindAllDescendants().FirstOrDefault(x => x.ControlType == ControlType.Button && x.Name == arg); log.Add("target '" + e?.Name + "'"); log.Add("gclick " + (e == null ? "none" : d.Post(h, e, "probe gclick").ToString()));
                                                Thread.Sleep(800); var lines = new List<string>(); foreach (var w in root.FindAllDescendants(cf.ByControlType(ControlType.Window))) log.Add($"window '{w.Name}' <{DesktopDiscord.ClassOf(w)}> #{Aid(w)}");
                                                break;
                                            }
                                        case "props":   // props:N — every non-empty UIA property (ids 30000–30200, current values) of the first N custom-emoji cells, their Button and its raw descendants
                                            {
                                                void P(AutomationElement e, string tag)
                                                {
                                                    var ne = ((FlaUI.UIA3.UIA3FrameworkAutomationElement)e.FrameworkAutomationElement).NativeElement;
                                                    log.Add(tag + $" [{e.ControlType}] <{DesktopDiscord.ClassOf(e)}>");
                                                    for (var id = 30000; id <= 30200; id++)
                                                    {
                                                        object v; try { v = ne.GetCurrentPropertyValue(id); } catch (Exception) { continue; }
                                                        if (v == null || v is System.Reflection.Missing) continue;
                                                        string s = v is Array a ? "[" + string.Join(",", a.Cast<object>()) + "]" : v.ToString();
                                                        if (s.Length == 0 || s == "0" || s == "False" || s == "[]") continue;
                                                        var name = FlaUI.Core.Identifiers.PropertyId.Find(FlaUI.Core.AutomationType.UIA3, id)?.Name ?? id.ToString();
                                                        if (name.EndsWith("IsAvailable") || name.StartsWith("Is") && name.EndsWith("PatternAvailable")) continue;
                                                        log.Add($"    {name} = {(s.Length > 200 ? s.Substring(0, 200) : s)}");
                                                    }
                                                }
                                                var cells = g.FindAllDescendants().Where(x => Aid(x).StartsWith("emoji-picker-grid-")).ToList();
                                                var done = 0;
                                                foreach (var c in cells)
                                                {
                                                    var b = raw.GetFirstChild(c); if (b == null || (b.Properties.Name.ValueOrDefault ?? "").IndexOf(" from ", StringComparison.Ordinal) < 0) continue;
                                                    P(c, "cell #" + Aid(c)); P(b, " button '" + b.Name + "'");
                                                    void D(AutomationElement e, int depth) { for (var x = raw.GetFirstChild(e); x != null; x = raw.GetNextSibling(x)) { P(x, new string(' ', depth * 2) + " child"); if (depth < 3) D(x, depth + 1); } }
                                                    D(b, 1);
                                                    if (++done >= n) break;
                                                }
                                                log.Add("props cells " + done + " of " + cells.Count);
                                                break;
                                            }
                                        case "ia2":   // ia2:N — IA2 attributes (src) of the first N rendered emoji images whose src is a cdn emoji, with the parent's name
                                            {
                                                var sw = System.Diagnostics.Stopwatch.StartNew();
                                                var imgs = new List<string>();
                                                Ia2.Walk(Ia2.Root(legacy), (a, at) => true, (a, at) => { var src = Ia2.Src(at); if (src != null && src.Contains("/emojis/")) imgs.Add($"  '{Ia2.Name(a)}' {src}"); }, 60000);
                                                log.Add($"ia2 {imgs.Count} cdn emoji images in {sw.ElapsedMilliseconds} ms"); log.AddRange(imgs.Take(n));
                                                break;
                                            }
                                        case "ia2grid":   // ia2grid:N — the IA2 grid node by hit test at the UIA grid's center (then up to id:emoji-picker-grid), its subtree to depth N
                                            {
                                                var sw = System.Diagnostics.Stopwatch.StartNew(); var r = g.BoundingRectangle; var root2 = Ia2.Root(legacy);
                                                var at = Ia2.HitTest(root2, (int)(r.X + r.Width / 2), (int)(r.Y + r.Height / 2)); var hops = 0;
                                                while (at != null && hops++ < 30) { var a = Ia2.Attributes(at); if (a.TryGetValue("id", out var gid) && gid == "emoji-picker-grid") break; at = Ia2.Parent(at); }
                                                log.Add($"ia2 grid {(at == null ? "not found" : "found")} in {sw.ElapsedMilliseconds} ms, {hops} hops");
                                                var cnt = 0;
                                                void Go(Accessibility.IAccessible a, int dp) { if (cnt++ > 250) return; var at2 = Ia2.Attributes(a); var loc = Ia2.Location(a); log.Add(new string(' ', dp * 2) + $"r{Ia2.Role(a)} '{Ia2.Name(a)}' [{(loc == null ? "-" : string.Join(",", loc))}] " + string.Join(";", at2.Where(x => x.Key != "display" && x.Key != "explicit-name").Select(x => x.Key + ":" + x.Value))); if (dp < n) foreach (var k in Ia2.Children(a)) Go(k, dp + 1); }
                                                sw.Restart(); if (at != null) Go(at, 0); log.Add($"dump {cnt} nodes {sw.ElapsedMilliseconds} ms");
                                                break;
                                            }
                                        case "wait": Thread.Sleep(n); break;
                                    }
                                }
                                catch (Exception e) { log.Add(step + " error " + e.Message); }
                                Thread.Sleep(k == "wait" ? 0 : 700);
                                log.Add(step + ": " + State());
                            }
                        }
                        foreach (var open in new Func<bool>[] { () => d.EmojiGrid() != null, () => d.EmojiStatusInput() != null, () => d.EmojiAccountPopout() != null })
                            for (var i = 0; i < 10 && open(); i++) { if (i % 5 == 0) DesktopDiscord.PostKey(h, 27); Thread.Sleep(100); }
                        log.Add("closed: grid " + (d.EmojiGrid() != null) + " dialog " + (d.EmojiStatusInput() != null) + " popout " + (d.EmojiAccountPopout() != null));
                        return new { ghost, log };
                    }
                case "serveremojis":   // probe serveremojis: the shipped read inside the probe's showing (foreground sampled every 5 ms)
                    {
                        var sw = System.Diagnostics.Stopwatch.StartNew(); var list = d.ServerEmojis();
                        return new { ghost, ms = sw.ElapsedMilliseconds, count = list?.Count, servers = list?.GroupBy(e => e.Server).Select(g => g.Key + " " + g.Count(e => e.Id != null) + "/" + g.Count()), missing = list?.Where(e => e.Id == null).Select(e => e.Server + "/" + e.Name).Take(40), sample = list?.Where(e => e.Id != null).Take(400).Select(e => e.Server + "|" + e.Name + "|" + e.Id + (e.Animated ? "|a" : "")) };
                    }
                default: return null;
            }
        }

        private static bool IsIn(AutomationElement e, string idPart)
        {
            var w = e.Automation.TreeWalkerFactory.GetRawViewWalker();
            for (var (p, i) = (w.GetParent(e), 0); p != null && i < 15; p = w.GetParent(p), i++) if (Aid(p).Contains(idPart) || DesktopDiscord.ClassOf(p).Contains("emojiPicker")) return true;
            return false;
        }
    }
}

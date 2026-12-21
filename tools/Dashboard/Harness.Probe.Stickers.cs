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
        /// <summary>
        /// `probe sendsticker <id>`: the shipped send. `probe stickers [down:N] [type:text] [dump:N]`: the message box's sticker picker in one showing — opens it (posted click on `stickerButton_`), posts
        /// N Down keys, dumps the grid's UIA descendants (type, name, id, classes) and each cell's IA2 hit-test chain, Escapes. Null for any other probe.
        /// </summary>
        private object RunStickers(DesktopDiscord d, IntPtr h, bool ghost, string what, string rest)
        {
            if (what == "sendsticker")
            {   // probe sendsticker <id>: the shipped desktop send inside the probe's showing (foreground sampled every 5 ms); name/description from the cache's packs
                var st = ChromiumCache.Shared.Stickers().FirstOrDefault(x => x.Id == rest.Trim()) ?? ChromiumCache.Shared.Store?.Sticker(rest.Trim());
                if (st == null) return new { error = "sticker neither in the HTTP cache nor the store: " + rest };
                var sw0 = System.Diagnostics.Stopwatch.StartNew(); var r = d.SendSticker(st);
                return new { ghost, ms = sw0.ElapsedMilliseconds, result = r, sticker = st.Name + " / " + st.Pack };
            }
            if (what != "stickers") return null;
            var cf = d.Cf; var root = d.Root; var log = new List<string>(); var sw = System.Diagnostics.Stopwatch.StartNew();
            AutomationElement Grid() => root.FindFirstDescendant(cf.ByAutomationId("sticker-picker-grid"));
            var button = root.FindAllDescendants(cf.ByControlType(ControlType.Button)).FirstOrDefault(b => DesktopDiscord.ClassOf(b).Contains("stickerButton_"));
            if (button == null) return new { error = "no sticker button" };
            if (!d.Post(h, button, "probe sticker button")) return new { error = "click refused" };
            while (sw.ElapsedMilliseconds < 2500 && Grid() == null) Thread.Sleep(50);
            log.Add("open " + sw.ElapsedMilliseconds + " ms grid " + (Grid() != null));
            var dump = 80;
            foreach (var step in rest.Split(' ').Where(t => t.Length > 0))
            {
                var kv = step.Split(':'); var n = kv.Length > 1 && int.TryParse(kv[1], out var nn) ? nn : 1;
                if (kv[0] == "down") for (var i = 0; i < n; i++) { DesktopDiscord.PostKey(h, 0x28); Thread.Sleep(60); }
                if (kv[0] == "dump") dump = n;
                if (kv[0] == "wait") Thread.Sleep(n);
                if (kv[0] == "ia2panel")
                {   // ia2panel:N — the IA2 node of `#sticker-picker-tab-panel` (hit test at the grid's center, then up), its subtree to depth N
                    var g0 = Grid(); var ia = d.Ia2Root();
                    if (g0 == null || ia == null) { log.Add("ia2panel: no grid / IA2"); continue; }
                    var gr = g0.BoundingRectangle; var at = Ia2.HitTest(ia, (int)(gr.X + gr.Width / 2), (int)(gr.Y + gr.Height / 2)); var hops = 0;
                    while (at != null && hops++ < 40) { var a = Ia2.Attributes(at); if (a.TryGetValue("id", out var pid) && pid == "sticker-picker-tab-panel") break; at = Ia2.Parent(at); }
                    log.Add($"ia2 panel {(at == null ? "not found" : "found")} {hops} hops");
                    var cnt = 0;
                    void Go(Accessibility.IAccessible a, int dp) { if (cnt++ > 400) return; var at2 = Ia2.Attributes(a); log.Add(new string(' ', dp * 2) + $"r{Ia2.Role(a)} '{Ia2.Name(a)}' " + string.Join(";", at2.Where(x => x.Key != "display" && x.Key != "explicit-name" && x.Key != "text-align").Select(x => x.Key + ":" + x.Value))); if (dp < n) foreach (var k in Ia2.Children(a)) Go(k, dp + 1); }
                    if (at != null) Go(at, 0);
                }
                if (kv[0] == "type")
                {   // type:<text with _ for spaces>: posted click on the panel's search box, posted characters
                    var raw = root.Automation.TreeWalkerFactory.GetRawViewWalker();
                    foreach (var x in root.FindAllDescendants(cf.ByControlType(ControlType.ComboBox).Or(cf.ByControlType(ControlType.Edit))))
                    { var pp = raw.GetParent(x); var pp2 = pp == null ? null : raw.GetParent(pp); log.Add($"input [{x.ControlType}] '{x.Name}' #{Aid(x)} <{DesktopDiscord.ClassOf(x)}> parent <{DesktopDiscord.ClassOf(pp)}> <{DesktopDiscord.ClassOf(pp2)}> focus {x.Properties.HasKeyboardFocus.ValueOrDefault}"); }
                    var box = root.FindAllDescendants(cf.ByControlType(ControlType.Edit)).FirstOrDefault(x => IsIn(x, "sticker-picker-tab-panel"));
                    log.Add("search box " + (box == null ? "none" : $"[{box.ControlType}] '{box.Name}' <{DesktopDiscord.ClassOf(box)}>"));
                    if (box != null) { d.Post(h, box, "probe sticker search"); Thread.Sleep(150); DesktopDiscord.PostChars(h, kv[1].Replace('_', ' ')); Thread.Sleep(600); }
                }
            }
            Thread.Sleep(300);
            try
            {
                var g = Grid();
                if (g != null)
                {
                    var ia2 = d.Ia2Root(); var k = 0;
                    foreach (var e in g.FindAllDescendants())
                    {
                        if (k++ >= dump) break;
                        var r = e.BoundingRectangle; var line = $"[{e.ControlType}] '{e.Name}' #{Aid(e)} <{DesktopDiscord.ClassOf(e)}> {r}";
                        if (Aid(e).StartsWith("sticker-picker-grid-") && ia2 != null && r.Width > 0)
                        {
                            var at = Ia2.HitTest(ia2, (int)(r.X + r.Width / 2), (int)(r.Y + r.Height / 2));
                            var chain = new List<string>();
                            foreach (var gr in Ia2.Graphics(at, 3).Take(2)) chain.Add($"gfx '{Ia2.Name(gr)}' {string.Join(";", Ia2.Attributes(gr).Where(x => x.Key != "display").Select(x => x.Key + ":" + x.Value))}");
                            if (at != null) chain.Add($"hit '{Ia2.Name(at)}' {string.Join(";", Ia2.Attributes(at).Where(x => x.Key != "display").Select(x => x.Key + ":" + x.Value))}");
                            line += " IA2: " + string.Join(" | ", chain);
                        }
                        log.Add(line);
                    }
                }
            }
            catch (Exception e) { log.Add("dump " + e.Message); }
            for (var i = 0; i < 10 && Grid() != null; i++) { if (i % 5 == 0) DesktopDiscord.PostKey(h, 27); Thread.Sleep(100); }
            log.Add("closed " + (Grid() == null));
            return new { ghost, log };
        }
    }
}

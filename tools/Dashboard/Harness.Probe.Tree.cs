using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using FlaUI.Core.AutomationElements;
using FlaUI.Core.Definitions;
using Newtonsoft.Json;

namespace DiscordBridge.Dashboard
{
    public partial class MainWindow
    {
        /// <summary>Read-only tree dumps around an element (toolbar, around, rawaround, find). Null for any other probe.</summary>
        private object RunTree(DesktopDiscord d, bool ghost, string what, string rest)
        {
            var cf = d.Cf; var root = d.Root;
            switch (what)
            {
                case "toolbar":   // the conversation header's toolbar (pins, call, members…): types, classes, ids
                    {
                        var tb = root.FindAllDescendants().FirstOrDefault(e => DesktopDiscord.ClassOf(e).Split(' ').Any(c => c.StartsWith("toolbar_")));
                        var lines = new List<string>(); if (tb != null) Dump(tb, 0, lines, root.Automation.TreeWalkerFactory.GetControlViewWalker());
                        return lines;
                    }
                case "rawaround":   // probe rawaround <levels> <exact name>: like around, raw view, with ids and patterns (what the control view hides)
                    {
                        var sp = rest.IndexOf(' '); int up; if (sp < 0 || !int.TryParse(rest.Substring(0, sp), out up)) return new { error = "probe rawaround <levels> <name>" };
                        var el = root.FindFirstDescendant(cf.ByName(rest.Substring(sp + 1))); if (el == null) return new { error = "nothing named " + rest.Substring(sp + 1) };
                        var raw = root.Automation.TreeWalkerFactory.GetRawViewWalker(); var top = el;
                        for (var i = 0; i < up; i++) { var p = raw.GetParent(top); if (p == null) break; top = p; }
                        var lines = new List<string>();
                        void Walk(AutomationElement e, int depth)
                        {
                            if (depth > 8 || lines.Count > 200) return;
                            string pats; try { pats = string.Join(",", e.GetSupportedPatterns().Select(x => x.Name)); } catch { pats = "?"; }
                            string role, level; try { role = e.Properties.AriaRole.ValueOrDefault; } catch { role = "?"; } try { level = e.Properties.HeadingLevel.ValueOrDefault.ToString(); } catch { level = "?"; }
                            lines.Add(new string(' ', depth * 2) + $"[{e.ControlType}] '{e.Properties.Name.ValueOrDefault}' <{DesktopDiscord.ClassOf(e)}> #{Aid(e)} {{{pats}}} role:{role} h:{level} ctl:{e.Properties.IsControlElement.ValueOrDefault}");
                            for (var c = raw.GetFirstChild(e); c != null; c = raw.GetNextSibling(c)) Walk(c, depth + 1);
                        }
                        Walk(top, 0);
                        return new { ghost, subtree = lines };
                    }
                case "rawrow":   // probe rawrow <message id>: the row's raw subtree (as rawaround), its ListItem found by id
                    {
                        var el = root.FindAllDescendants(cf.ByControlType(FlaUI.Core.Definitions.ControlType.ListItem)).FirstOrDefault(x => Aid(x).EndsWith("-" + rest.Trim())); if (el == null) return new { error = "no row " + rest };
                        var raw = root.Automation.TreeWalkerFactory.GetRawViewWalker(); var lines = new List<string>();
                        void Walk(AutomationElement e, int depth)
                        {
                            if (depth > 12 || lines.Count > 200) return;
                            string role, level; try { role = e.Properties.AriaRole.ValueOrDefault; } catch { role = "?"; } try { level = e.Properties.HeadingLevel.ValueOrDefault.ToString(); } catch { level = "?"; }
                            lines.Add(new string(' ', depth * 2) + $"[{e.ControlType}] '{e.Properties.Name.ValueOrDefault}' <{DesktopDiscord.ClassOf(e)}> #{Aid(e)} role:{role} h:{level} ctl:{e.Properties.IsControlElement.ValueOrDefault}");
                            for (var c = raw.GetFirstChild(e); c != null; c = raw.GetNextSibling(c)) Walk(c, depth + 1);
                        }
                        Walk(el, 0);
                        return new { ghost, subtree = lines };
                    }
                case "around":   // probe around <levels> <exact name>: the element so named, its ancestors' classes, the subtree `levels` up
                    {
                        var sp = rest.IndexOf(' '); int up; if (sp < 0 || !int.TryParse(rest.Substring(0, sp), out up)) return new { error = "probe around <levels> <name>" };
                        var el = root.FindFirstDescendant(cf.ByName(rest.Substring(sp + 1))); if (el == null) return new { error = "nothing named " + rest.Substring(sp + 1) };
                        var raw = root.Automation.TreeWalkerFactory.GetRawViewWalker(); var chain = new List<string>(); var top = el;
                        for (var i = 0; i < up; i++) { var p = raw.GetParent(top); if (p == null) break; top = p; chain.Add($"[{top.ControlType}] <{DesktopDiscord.ClassOf(top)}>"); }
                        var lines = new List<string>(); Dump(top, 0, lines, root.Automation.TreeWalkerFactory.GetControlViewWalker());
                        return new { ghost, chain, subtree = lines };
                    }
                case "find":   // probe find <class or id substring>: matching elements (type, name, class, id), first one's subtree
                    {
                        var hits = root.FindAllDescendants().Where(e => DesktopDiscord.ClassOf(e).IndexOf(rest, StringComparison.OrdinalIgnoreCase) >= 0 || Aid(e).IndexOf(rest, StringComparison.OrdinalIgnoreCase) >= 0).Take(12).ToList();
                        var lines = new List<string>(); foreach (var e in hits.Take(1)) Dump(e, 0, lines, root.Automation.TreeWalkerFactory.GetControlViewWalker());
                        return new { ghost, hits = hits.Select(e => $"[{e.ControlType}] '{e.Name}' <{DesktopDiscord.ClassOf(e)}> #{Aid(e)}"), first = lines.Take(80) };
                    }
                default: return null;
            }
        }

        private static void Dump(AutomationElement e, int depth, List<string> lines, FlaUI.Core.ITreeWalker walker)
        {
            if (depth > 8 || lines.Count > 250) return;
            string n = "", cls = "", id = "", type = "?"; try { type = e.ControlType.ToString(); n = e.Name ?? ""; cls = e.ClassName ?? ""; id = e.AutomationId ?? ""; } catch { lines.Add(new string(' ', depth * 2) + "(gone)"); return; }
            lines.Add($"{new string(' ', depth * 2)}[{type}] '{(n.Length > 60 ? n.Substring(0, 60) + "…" : n)}' <{(cls.Length > 60 ? cls.Substring(0, 60) : cls)}>{(id.Length > 0 ? " #" + id : "")}");
            for (var c = walker.GetFirstChild(e); c != null; c = walker.GetNextSibling(c)) Dump(c, depth + 1, lines, walker);
        }

        /// <summary>uiaevents &lt;ms&gt;: Discord's UIA events (structure, layout invalidated, bounding rectangle) with timestamps — what Chromium raises when
        /// it starts drawing again (a readable "un-occluded" sign for the ghost instead of a fixed wait).</summary>
        private string UiaEvents(string arg)
        {
            var d = Desk(); if (d.Root == null) return "{\"error\":\"Discord Desktop not attached\"}";
            var ms = int.TryParse(arg, out var n) ? n : 1500; var sw = System.Diagnostics.Stopwatch.StartNew(); var ev = new System.Collections.Concurrent.ConcurrentQueue<string>();
            void Add(string s) { if (ev.Count < 400) ev.Enqueue(sw.ElapsedMilliseconds + " ms " + s); }
            string K(AutomationElement e) { try { return $"{e.ControlType} #{Aid(e)}"; } catch { return "?"; } }
            var lib = d.Root.Automation.EventLibrary; var props = d.Root.Automation.PropertyLibrary;
            var hs = new List<IDisposable>();
            try
            {
                hs.Add(d.Root.RegisterStructureChangedEvent(TreeScope.Subtree, (e, t, ids) => Add("structure " + t + " " + K(e))));
                hs.Add(d.Root.RegisterAutomationEvent(lib.Element.LayoutInvalidatedEvent, TreeScope.Subtree, (e, id) => Add("layout " + K(e))));
                hs.Add(d.Root.RegisterPropertyChangedEvent(TreeScope.Subtree, (e, p, v) => Add("rect " + K(e) + " " + v), props.Element.BoundingRectangle));
                Thread.Sleep(ms);
            }
            catch (Exception e) { Add("error " + e.Message); }
            finally { foreach (var x in hs) try { x.Dispose(); } catch { } }
            return JsonConvert.SerializeObject(new { count = ev.Count, events = ev.Take(80) });
        }
    }
}

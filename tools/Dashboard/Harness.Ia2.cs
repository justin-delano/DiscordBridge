using System.Collections.Generic;
using System.Linq;
using Accessibility;
using Newtonsoft.Json;

namespace DiscordBridge.Dashboard
{
    /// <summary>
    /// IA2 reads on Discord Desktop's render widget (no showing, no input):
    ///   ia2 find &lt;substr&gt; [cap]          every node whose raw attributes contain substr (whole tree)
    ///   ia2 tree &lt;substr&gt; [depth] [cap]  the first such node's subtree
    ///   ia2 hit &lt;x&gt; &lt;y&gt;                the hit-test chain at a screen point
    ///   ia2 stats                       nodes and time of a full walk
    /// </summary>
    public partial class MainWindow
    {
        private string Ia2Verb(string arg)
        {
            var p = arg.Split(' '); var d = Desk(); d.Servers(); var root = d.Ia2Root(); if (root == null) return "{\"error\":\"no IA2 root\"}";
            var sw = System.Diagnostics.Stopwatch.StartNew(); var lines = new List<string>();
            string Line(IAccessible a, Dictionary<string, string> at, int depth)
            {
                var loc = Ia2.Location(a); var raw = string.Join(";", at.Where(x => x.Key != "display" && x.Key != "explicit-name" && x.Key != "text-align").Select(x => x.Key + ":" + x.Value));
                return new string(' ', depth * 2) + $"r{Ia2.Role(a)} '{Ia2.Name(a)}' [{(loc == null ? "-" : string.Join(",", loc))}] {(raw.Length > 400 ? raw.Substring(0, 400) : raw)}";
            }
            int Int(int i, int def) => p.Length > i && int.TryParse(p[i], out var v) ? v : def;
            switch (p[0])
            {
                case "stats": { var n = Ia2.Walk(root, null, null, 100000); n = Ia2.Walk(root, (a, at) => true, null, 100000); return JsonConvert.SerializeObject(new { nodes = n, ms = sw.ElapsedMilliseconds }); }
                case "lists":   // the message row lists by structure (`Ia2.ChatLists`, the image read's path when no row hit-tests): rows per list
                    {
                        var reads = 0;
                        var found = Ia2.ChatLists(root, a => { reads++; return Ia2.Children(a); }, Ia2.Attributes, () => false);
                        var ms = sw.ElapsedMilliseconds;
                        return JsonConvert.SerializeObject(new { ms, parents = reads, lists = found.Select(l => new
                        {
                            list = Line(l, Ia2.Attributes(l), 0),
                            rows = Ia2.Children(l).Select(k => Ia2.Attributes(k).TryGetValue("id", out var id) ? id : null).Where(id => id != null && id.StartsWith("chat-messages-")).ToList()
                        }) });
                    }
                case "find":
                    {
                        var s = p.Length > 1 ? p[1] : ""; var n = Ia2.Walk(root, (a, at) => true, (a, at) => { if (lines.Count < 300 && string.Join(";", at.Select(x => x.Key + ":" + x.Value)).Contains(s)) lines.Add(Line(a, at, 0)); }, Int(2, 100000));
                        return JsonConvert.SerializeObject(new { nodes = n, ms = sw.ElapsedMilliseconds, hits = lines });
                    }
                case "tree":
                    {
                        var s = p[1]; var depth = Int(2, 6); IAccessible found = null;
                        Ia2.Walk(root, (a, at) => found == null, (a, at) => { if (found == null && string.Join(";", at.Select(x => x.Key + ":" + x.Value)).Contains(s)) found = a; }, 100000);
                        var t1 = sw.ElapsedMilliseconds; if (found == null) return JsonConvert.SerializeObject(new { error = "not found", ms = t1 });
                        var depthOf = new Dictionary<IAccessible, int> { [found] = 0 }; var cap = Int(3, 600);
                        void Go(IAccessible a, int dp) { if (lines.Count >= cap) return; lines.Add(Line(a, Ia2.Attributes(a), dp)); if (dp < depth) foreach (var k in Ia2.Children(a)) Go(k, dp + 1); }
                        Go(found, 0);
                        return JsonConvert.SerializeObject(new { findMs = t1, ms = sw.ElapsedMilliseconds, lines });
                    }
                case "textattrs":   // ia2 textattrs <attribute substring> [n]: the node found, its IAccessibleText attributes at offsets 0..n, and each child's at 0
                    {
                        var s = p[1]; IAccessible found = null;
                        Ia2.Walk(root, (a, at) => found == null, (a, at) => { if (found == null && string.Join(";", at.Select(x => x.Key + ":" + x.Value)).Contains(s)) found = a; }, 100000);
                        if (found == null) return "{\"error\":\"not found\"}";
                        for (var o = 0; o <= Int(2, 12); o++) lines.Add("@" + o + " " + Ia2.TextAttributes(found, o));
                        foreach (var k in Ia2.Children(found)) lines.Add($"child r{Ia2.Role(k)} '{Ia2.Name(k)}' {(Ia2.Attributes(k).TryGetValue("tag", out var tg) ? tg : "")} [{Ia2.TextAttributes(k)}]");
                        return JsonConvert.SerializeObject(new { ms = sw.ElapsedMilliseconds, lines });
                    }
                case "hit":
                    {
                        int x = Int(1, 0), y = Int(2, 0); var at = root;
                        for (var i = 0; i < 40; i++) { var h = at.accHitTest(x, y) as IAccessible; lines.Add(Line(at, Ia2.Attributes(at), 0)); if (h == null || ReferenceEquals(h, at)) break; at = h; }
                        return JsonConvert.SerializeObject(new { ms = sw.ElapsedMilliseconds, chain = lines });
                    }
                default: return "{\"error\":\"ia2 find|tree|hit|stats\"}";
            }
        }
    }
}

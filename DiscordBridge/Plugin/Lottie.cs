using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Media;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace DiscordBridge
{
    /// <summary>
    /// Discord's Lottie stickers (`discord.com/stickers/&lt;id&gt;.json`, bodymovin 5.x, 320×320 at 60 fps, 1.5–3 s) drawn with WPF. What the cached
    /// sticker files use: shape (4), null (3) and precomp (0) layers with parenting, `st`/`sr` time offset and stretch, `ip`/`op`; transforms with
    /// eased and spatial keyframes; `gr`/`tr`, `sh` (animated paths), `el`, `rc`, `fl`, `st` (dashes, caps, joins), `gf`/`gs`, `tm` (trim, individually);
    /// add masks; alpha mattes. Skipped as lottie-web's canvas/svg renderers (Discord's) skip them: merge paths (`mm`), layer effects (rig
    /// controllers), blend modes. Expressions: only the path copy `thisComp.layer('X').content('G').content('P').path`; others keep `k`.
    /// Inverted alpha mattes draw unmatted; repeaters and stars are not drawn.
    /// </summary>
    internal static partial class Lottie
    {
        internal sealed class Anim
        {
            public double Fr, Ip, Op, W, H;
            public List<Layer> Layers;
            public Dictionary<string, Comp> Assets = new Dictionary<string, Comp>();
            public HashSet<string> Skipped = new HashSet<string>();
        }
        internal sealed class Comp { public List<Layer> Layers; }
        internal sealed class Layer
        {
            public int Ind, Ty; public int? Parent; public string Name, RefId;
            public double Ip, Op, St, Sr = 1, W, H;
            public Transform Ks; public List<Item> Shapes; public List<Mask> Masks;
            public int Tt; public bool Td, Hidden;
            public Prop Color; public double SolidW, SolidH;   // solid layers (1)
            public Layer ParentLayer;
        }
        internal sealed class Transform
        {
            public Prop A, P, Px, Py, S, R, O, Sk, Sa;
            public Transform(JToken j)
            {
                A = new Prop(j?["a"], 0, 0); S = new Prop(j?["s"], 100, 100); R = new Prop(j?["r"] ?? j?["rz"], 0); O = new Prop(j?["o"], 100);
                Sk = new Prop(j?["sk"], 0); Sa = new Prop(j?["sa"], 0);
                var p = j?["p"];
                if ((bool?)p?["s"] == true) { Px = new Prop(p["x"], 0); Py = new Prop(p["y"], 0); } else P = new Prop(p, 0, 0);
            }
            /// <summary>Anchor → scale → skew → rotation → position, as After Effects composes them (row vectors: p' = p · M).</summary>
            public Matrix At(double t)
            {
                var a = A.At2(t); var s = S.At2(t); var r = R.At1(t);
                var p = P != null ? P.At2(t) : new Point(Px.At1(t), Py.At1(t));
                var m = Matrix.Identity;
                m.Translate(-a.X, -a.Y);
                m.Scale(s.X / 100, s.Y / 100);
                var sk = Sk.At1(t);
                if (sk != 0)
                {   // skew along the axis at `sa` degrees
                    var sa = Sa.At1(t);
                    m.Rotate(-sa); m.Append(new Matrix(1, 0, -Math.Tan(sk * Math.PI / 180), 1, 0, 0)); m.Rotate(sa);
                }
                m.Rotate(r);
                m.Translate(p.X, p.Y);
                return m;
            }
            public double Opacity(double t) => O.At1(t) / 100;
        }
        internal sealed class Mask { public string Mode; public bool Inv; public PathProp Pt; public Prop O; }

        /// <summary>A shape item; `Ty` is Lottie's: gr, tr, sh, el, rc, fl, st, gf, gs, tm (others are kept as skipped items).</summary>
        internal sealed class Item
        {
            public string Ty, Name; public List<Item> Items; public Transform Tr;
            public PathProp Path; public Prop P, S, R, C, O, W, E, Off, Hl, Ha; public int Rule = 1, Lc = 2, Lj = 2, GradType = 1, Stops; public double Ml = 4;
            public Prop G; public List<(string n, Prop v)> Dash;
            public bool Reversed;   // `d` = 3: drawn counter-clockwise (matters to trim only)
            public string Expr;     // a path's expression, resolved once the comp's layers exist
        }

        /// <summary>A Lottie file's bytes (a JSON object; Discord serves no other JSON as sticker media).</summary>
        internal static bool IsJson(byte[] b)
        {
            if (b == null) return false;
            foreach (var x in b) { if (x <= 32 || x == 0xEF || x == 0xBB || x == 0xBF) continue; return x == (byte)0x7B; }   // whitespace, a UTF-8 BOM, then {
            return false;
        }
        /// <summary>A Lottie sticker's address (`discord.com/stickers/&lt;id&gt;.json`).</summary>
        internal static bool IsUrl(string url) => url != null && Regex.IsMatch(url, @"/stickers/\d+\.json(\?|$)", RegexOptions.IgnoreCase);

        internal static Anim Parse(byte[] json)
        {
            JObject root;
            using (var r = new JsonTextReader(new System.IO.StreamReader(new System.IO.MemoryStream(json), Encoding.UTF8)) { DateParseHandling = DateParseHandling.None })
                root = JObject.Load(r);
            var a = new Anim { Fr = (double?)root["fr"] ?? 60, Ip = (double?)root["ip"] ?? 0, Op = (double?)root["op"] ?? 60, W = (double?)root["w"] ?? 512, H = (double?)root["h"] ?? 512 };
            foreach (var asset in root["assets"] as JArray ?? new JArray())
                if (asset["layers"] is JArray ls) a.Assets[(string)asset["id"] ?? ""] = new Comp { Layers = Layers(a, ls) };
                else a.Skipped.Add("image asset");
            a.Layers = Layers(a, root["layers"] as JArray ?? new JArray());
            Expressions(a, a.Layers); foreach (var c in a.Assets.Values) Expressions(a, c.Layers);
            return a;
        }

        private static List<Layer> Layers(Anim a, JArray arr)
        {
            var list = new List<Layer>();
            foreach (JObject j in arr.OfType<JObject>())
            {
                var l = new Layer
                {
                    Ind = (int?)j["ind"] ?? 0, Ty = (int?)j["ty"] ?? -1, Parent = (int?)j["parent"], Name = (string)j["nm"] ?? "", RefId = (string)j["refId"],
                    Ip = (double?)j["ip"] ?? 0, Op = (double?)j["op"] ?? 0, St = (double?)j["st"] ?? 0, Sr = (double?)j["sr"] ?? 1,
                    W = (double?)j["w"] ?? 0, H = (double?)j["h"] ?? 0, Ks = new Transform(j["ks"]), Tt = (int?)j["tt"] ?? 0, Td = ((int?)j["td"] ?? 0) != 0, Hidden = (bool?)j["hd"] == true,
                };
                if (l.Sr == 0) l.Sr = 1;
                if (l.Ty == 4) l.Shapes = Items(a, j["shapes"] as JArray);
                if (l.Ty == 1) { l.Color = SolidColor((string)j["sc"]); l.SolidW = (double?)j["sw"] ?? 0; l.SolidH = (double?)j["sh"] ?? 0; }
                if (l.Ty != 0 && l.Ty != 1 && l.Ty != 3 && l.Ty != 4) a.Skipped.Add("layer type " + l.Ty);
                if (j["tm"] != null) a.Skipped.Add("time remap");
                if ((int?)j["bm"] is int bm && bm != 0) a.Skipped.Add("blend mode " + bm);
                if (l.Tt == 2 || l.Tt > 2) a.Skipped.Add("matte type " + l.Tt);
                if ((bool?)j["hasMask"] == true)
                    l.Masks = (j["masksProperties"] as JArray ?? new JArray()).OfType<JObject>()
                        .Select(m => new Mask { Mode = (string)m["mode"] ?? "a", Inv = (bool?)m["inv"] == true, Pt = new PathProp(m["pt"]), O = new Prop(m["o"], 100) }).ToList();
                list.Add(l);
            }
            foreach (var l in list) if (l.Parent is int p) l.ParentLayer = list.FirstOrDefault(x => x.Ind == p && x != l);
            return list;
        }

        private static Prop SolidColor(string hex)
        {
            var c = hex != null && Regex.IsMatch(hex, "^#[0-9a-fA-F]{6}$") ? (Color)ColorConverter.ConvertFromString(hex) : Colors.Black;
            return new Prop(null, c.R / 255.0, c.G / 255.0, c.B / 255.0, 1);
        }

        private static List<Item> Items(Anim a, JArray arr)
        {
            var list = new List<Item>();
            foreach (JObject j in (arr ?? new JArray()).OfType<JObject>())
            {
                if ((bool?)j["hd"] == true) continue;
                var it = new Item { Ty = (string)j["ty"] ?? "", Name = (string)j["nm"] ?? "" };
                switch (it.Ty)
                {
                    case "gr": it.Items = Items(a, j["it"] as JArray); it.Tr = it.Items.Where(x => x.Ty == "tr").Select(x => x.Tr).LastOrDefault(); it.Items.RemoveAll(x => x.Ty == "tr"); break;
                    case "tr": it.Tr = new Transform(j); break;
                    case "sh": it.Path = new PathProp(j["ks"]); it.Reversed = (int?)j["d"] == 3; it.Expr = (j["ks"]?["x"] as JValue)?.Value as string; break;
                    case "el": it.P = new Prop(j["p"], 0, 0); it.S = new Prop(j["s"], 0, 0); it.Reversed = (int?)j["d"] == 3; break;
                    case "rc": it.P = new Prop(j["p"], 0, 0); it.S = new Prop(j["s"], 0, 0); it.R = new Prop(j["r"], 0); it.Reversed = (int?)j["d"] == 3; break;
                    case "fl": it.C = new Prop(j["c"], 0, 0, 0, 1); it.O = new Prop(j["o"], 100); it.Rule = (int?)j["r"] ?? 1; break;
                    case "st":
                        it.C = new Prop(j["c"], 0, 0, 0, 1); it.O = new Prop(j["o"], 100); it.W = new Prop(j["w"], 1);
                        it.Lc = (int?)j["lc"] ?? 2; it.Lj = (int?)j["lj"] ?? 2; it.Ml = (double?)j["ml"] ?? 4; it.Dash = Dashes(j["d"]); break;
                    case "gf": case "gs":
                        it.O = new Prop(j["o"], 100); it.S = new Prop(j["s"], 0, 0); it.E = new Prop(j["e"], 0, 0); it.GradType = (int?)j["t"] ?? 1;
                        it.Hl = new Prop(j["h"], 0); it.Ha = new Prop(j["a"], 0); it.Stops = (int?)j["g"]?["p"] ?? 0; it.G = new Prop(j["g"]?["k"]); it.Rule = (int?)j["r"] ?? 1;
                        if (it.Ty == "gs") { it.W = new Prop(j["w"], 1); it.Lc = (int?)j["lc"] ?? 2; it.Lj = (int?)j["lj"] ?? 2; it.Ml = (double?)j["ml"] ?? 4; it.Dash = Dashes(j["d"]); }
                        break;
                    case "tm": it.S = new Prop(j["s"], 0); it.E = new Prop(j["e"], 100); it.Off = new Prop(j["o"], 0); if ((int?)j["m"] == 2) a.Skipped.Add("trim together"); break;
                    case "mm": continue;   // lottie-web draws merge paths as if absent
                    default: a.Skipped.Add("shape " + it.Ty); continue;
                }
                list.Add(it);
            }
            return list;
        }

        private static List<(string, Prop)> Dashes(JToken d) =>
            (d as JArray)?.OfType<JObject>().Select(x => ((string)x["n"] ?? "d", new Prop(x["v"], 0))).ToList();

        // ---------- the one expression the stickers use: a path copied from another layer's shape ----------
        private static readonly Regex PathCopy = new Regex(@"thisComp\.layer\('([^']*)'\)((?:\.content\('[^']*'\))+)\.path\s*;?\s*$");
        private static void Expressions(Anim a, List<Layer> layers)
        {
            foreach (var l in layers.Where(l => l.Shapes != null))
                foreach (var it in Walk(l.Shapes).Where(i => i.Expr != null))
                {
                    var m = PathCopy.Match(it.Expr);
                    var from = m.Success ? layers.FirstOrDefault(o => o.Name == m.Groups[1].Value && o.Shapes != null) : null;
                    if (from == null) { a.Skipped.Add("expression"); continue; }
                    IEnumerable<Item> level = from.Shapes; Item found = null;
                    foreach (Match c in Regex.Matches(m.Groups[2].Value, @"\('([^']*)'\)"))
                    {
                        found = level?.FirstOrDefault(o => o.Name == c.Groups[1].Value);
                        level = found?.Items;
                    }
                    if (found?.Path != null) it.Path = found.Path; else a.Skipped.Add("expression");
                }
        }
        private static IEnumerable<Item> Walk(IEnumerable<Item> items)
        {
            foreach (var i in items) { yield return i; if (i.Items != null) foreach (var c in Walk(i.Items)) yield return c; }
        }
    }
}

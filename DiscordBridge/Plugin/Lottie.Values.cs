using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using Newtonsoft.Json.Linq;

namespace DiscordBridge
{
    internal static partial class Lottie
    {
        /// <summary>
        /// An animatable number list (`{"a":0,"k":v}` or `{"a":1,"k":[keyframes]}`). A keyframe holds `t`, `s` (start), `e` (end, older files; else
        /// the next keyframe's `s`), easing `o`/`i` (x/y scalars or one per dimension), `h` = hold, spatial `to`/`ti` (position: a curved path).
        /// </summary>
        internal sealed class Prop
        {
            private readonly double[] _static;
            private readonly Key[] _keys;
            private sealed class Key
            {
                public double T; public double[] S, E; public bool Hold;
                public double[] Ox, Oy, Ix, Iy;   // per dimension (one value = all)
                public Point? To, Ti; public double[] Lengths;   // spatial: arc-length table of the curve
            }
            public bool Animated => _keys != null;

            public Prop(JToken j, params double[] fallback)
            {
                var k = j?["k"];
                if (k is JArray arr && arr.Count > 0 && arr[0] is JObject)
                {
                    var keys = new List<Key>();
                    foreach (JObject o in arr)
                    {
                        var key = new Key { T = (double?)o["t"] ?? 0, S = Nums(o["s"]), E = Nums(o["e"]), Hold = (int?)o["h"] == 1 };
                        key.Ox = Nums(o["o"]?["x"]); key.Oy = Nums(o["o"]?["y"]); key.Ix = Nums(o["i"]?["x"]); key.Iy = Nums(o["i"]?["y"]);
                        var to = Nums(o["to"]); var ti = Nums(o["ti"]);
                        if (to != null && ti != null && to.Length >= 2 && (to[0] != 0 || to[1] != 0 || ti[0] != 0 || ti[1] != 0)) { key.To = new Point(to[0], to[1]); key.Ti = new Point(ti[0], ti[1]); }
                        keys.Add(key);
                    }
                    for (var i = 0; i < keys.Count; i++) if (keys[i].E == null) keys[i].E = i + 1 < keys.Count ? keys[i + 1].S : keys[i].S;
                    keys.RemoveAll(x => x.S == null);
                    if (keys.Count > 0) { _keys = keys.ToArray(); foreach (var x in _keys) if (x.To != null) x.Lengths = Table(x); return; }
                }
                _static = Nums(k) ?? fallback;
            }

            public double At1(double t) { var v = At(t); return v.Length > 0 ? v[0] : 0; }
            public Point At2(double t) { var v = At(t); return new Point(v.Length > 0 ? v[0] : 0, v.Length > 1 ? v[1] : v.Length > 0 ? v[0] : 0); }

            public double[] At(double t)
            {
                if (_keys == null) return _static;
                if (t <= _keys[0].T || _keys.Length == 1) return _keys[0].S;
                var i = 0; while (i + 1 < _keys.Length && t >= _keys[i + 1].T) i++;
                var k = _keys[i];
                if (i == _keys.Length - 1) return k.S;   // past the last keyframe: its value
                if (k.Hold) return k.S;
                var span = _keys[i + 1].T - k.T; var p = span <= 0 ? 1 : (t - k.T) / span;
                var n = Math.Min(k.S.Length, k.E.Length); var r = new double[n];
                if (k.To != null && n >= 2)
                {   // one easing for the whole point, the point along the curve by arc length
                    var e = Ease(k, 0, p); var pt = AlongCurve(k, e);
                    r[0] = pt.X; r[1] = pt.Y; for (var d = 2; d < n; d++) r[d] = k.S[d] + (k.E[d] - k.S[d]) * e;
                    return r;
                }
                for (var d = 0; d < n; d++) r[d] = k.S[d] + (k.E[d] - k.S[d]) * Ease(k, d, p);
                return r;
            }

            private static double Ease(Key k, int d, double p)
            {
                if (k.Ox == null || k.Ix == null) return p;
                double Pick(double[] a) => a.Length > d ? a[d] : a[0];
                return Bezier(Pick(k.Ox), Pick(k.Oy ?? k.Ox), Pick(k.Ix), Pick(k.Iy ?? k.Ix), p);
            }

            private const int Steps = 24;
            private static Point Curve(Key k, double u)
            {
                Point a = new Point(k.S[0], k.S[1]), d = new Point(k.E[0], k.E[1]);
                Point b = new Point(a.X + k.To.Value.X, a.Y + k.To.Value.Y), c = new Point(d.X + k.Ti.Value.X, d.Y + k.Ti.Value.Y);
                return Cubic(a, b, c, d, u);
            }
            private static double[] Table(Key k)
            {
                var l = new double[Steps + 1]; var prev = Curve(k, 0);
                for (var s = 1; s <= Steps; s++) { var p = Curve(k, s / (double)Steps); l[s] = l[s - 1] + (p - prev).Length; prev = p; }
                return l;
            }
            private static Point AlongCurve(Key k, double e)
            {
                var total = k.Lengths[Steps]; if (total <= 0) return Curve(k, e);
                var want = Math.Max(0, Math.Min(1, e)) * total; var s = 1; while (s < Steps && k.Lengths[s] < want) s++;
                var seg = k.Lengths[s] - k.Lengths[s - 1]; var f = seg <= 0 ? 0 : (want - k.Lengths[s - 1]) / seg;
                return Curve(k, (s - 1 + f) / Steps);
            }
        }

        /// <summary>CSS-style cubic-bezier easing (0,0)-(x1,y1)-(x2,y2)-(1,1): the y at x = `p`.</summary>
        internal static double Bezier(double x1, double y1, double x2, double y2, double p)
        {
            if (p <= 0) return 0; if (p >= 1) return 1;
            if (x1 == y1 && x2 == y2) return p;
            double X(double u) => ((1 - 3 * x2 + 3 * x1) * u + (3 * x2 - 6 * x1)) * u * u + 3 * x1 * u;
            double Y(double u) => ((1 - 3 * y2 + 3 * y1) * u + (3 * y2 - 6 * y1)) * u * u + 3 * y1 * u;
            double lo = 0, hi = 1, t = p;
            for (var i = 0; i < 30; i++) { var x = X(t); if (Math.Abs(x - p) < 1e-5) break; if (x < p) lo = t; else hi = t; t = (lo + hi) / 2; }
            return Y(t);
        }

        internal static Point Cubic(Point a, Point b, Point c, Point d, double u)
        {
            double v = 1 - u, w0 = v * v * v, w1 = 3 * v * v * u, w2 = 3 * v * u * u, w3 = u * u * u;
            return new Point(w0 * a.X + w1 * b.X + w2 * c.X + w3 * d.X, w0 * a.Y + w1 * b.Y + w2 * c.Y + w3 * d.Y);
        }

        internal static double[] Nums(JToken j)
        {
            if (j == null || j.Type == JTokenType.Null) return null;
            if (j is JArray a) { if (a.Count > 0 && a[0] is JArray) return null; return a.Select(x => x.Type == JTokenType.Float || x.Type == JTokenType.Integer ? (double)x : 0).ToArray(); }
            if (j.Type == JTokenType.Float || j.Type == JTokenType.Integer) return new[] { (double)j };
            return null;
        }

        /// <summary>A bezier path: vertices with in/out tangents relative to them (`v`, `i`, `o`), closed or open.</summary>
        internal sealed class PathData
        {
            public Point[] V, I, O; public bool Closed;
            public static PathData From(JToken j)
            {
                if (!(j is JObject o)) return null;
                Point[] Pts(JToken t) => (t as JArray)?.Select(p => { var n = Nums(p); return n != null && n.Length >= 2 ? new Point(n[0], n[1]) : new Point(); }).ToArray() ?? new Point[0];
                var d = new PathData { V = Pts(o["v"]), I = Pts(o["i"]), O = Pts(o["o"]), Closed = (bool?)o["c"] ?? false };
                if (d.I.Length != d.V.Length) d.I = new Point[d.V.Length];
                if (d.O.Length != d.V.Length) d.O = new Point[d.V.Length];
                return d;
            }
            public static PathData Lerp(PathData a, PathData b, double e)
            {
                if (b == null || a.V.Length != b.V.Length) return a;
                Point[] L(Point[] x, Point[] y) { var r = new Point[x.Length]; for (var i = 0; i < x.Length; i++) r[i] = new Point(x[i].X + (y[i].X - x[i].X) * e, x[i].Y + (y[i].Y - x[i].Y) * e); return r; }
                return new PathData { V = L(a.V, b.V), I = L(a.I, b.I), O = L(a.O, b.O), Closed = a.Closed };
            }
        }

        /// <summary>An animatable path (`sh`'s `ks`): keyframes interpolate vertex by vertex with the keyframe's easing.</summary>
        internal sealed class PathProp
        {
            private readonly PathData _static;
            private readonly (double t, PathData s, PathData e, bool hold, double ox, double oy, double ix, double iy, bool eased)[] _keys;
            public PathProp(JToken j)
            {
                var k = j?["k"];
                if (k is JArray arr && arr.Count > 0 && arr[0] is JObject first && first["t"] != null)
                {
                    PathData One(JToken s) => PathData.From(s is JArray a && a.Count > 0 ? a[0] : s);
                    var keys = arr.OfType<JObject>().Select(o => (t: (double?)o["t"] ?? 0, s: One(o["s"]), e: One(o["e"]), hold: (int?)o["h"] == 1,
                        ox: First(o["o"]?["x"]), oy: First(o["o"]?["y"]), ix: First(o["i"]?["x"]), iy: First(o["i"]?["y"]), eased: o["o"] != null && o["i"] != null)).ToList();
                    for (var i = 0; i < keys.Count; i++) if (keys[i].e == null) { var x = keys[i]; x.e = i + 1 < keys.Count ? keys[i + 1].s : x.s; keys[i] = x; }
                    keys.RemoveAll(x => x.s == null);
                    if (keys.Count > 0) { _keys = keys.ToArray(); return; }
                }
                _static = PathData.From(k);
            }
            private static double First(JToken t) { var n = Nums(t); return n != null && n.Length > 0 ? n[0] : 0; }
            public PathData At(double t)
            {
                if (_keys == null) return _static;
                if (t <= _keys[0].t || _keys.Length == 1) return _keys[0].s;
                var i = 0; while (i + 1 < _keys.Length && t >= _keys[i + 1].t) i++;
                var k = _keys[i];
                if (i == _keys.Length - 1 || k.hold) return k.s;
                var span = _keys[i + 1].t - k.t; var p = span <= 0 ? 1 : (t - k.t) / span;
                return PathData.Lerp(k.s, k.e, k.eased ? Bezier(k.ox, k.oy, k.ix, k.iy, p) : p);
            }
        }
    }
}

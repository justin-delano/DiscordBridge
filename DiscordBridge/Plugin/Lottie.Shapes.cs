using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Media;

namespace DiscordBridge
{
    internal static partial class Lottie
    {
        /// <summary>One subpath as cubic segments (a, b, c, d).</summary>
        internal sealed class Contour
        {
            public List<Point[]> Segs = new List<Point[]>(); public bool Closed;
            public Point Start;   // a lone vertex keeps its place
            public Contour Mapped(Matrix m)
            {
                if (m.IsIdentity) return this;
                return new Contour { Closed = Closed, Start = m.Transform(Start), Segs = Segs.Select(s => new[] { m.Transform(s[0]), m.Transform(s[1]), m.Transform(s[2]), m.Transform(s[3]) }).ToList() };
            }
        }

        private const double Kappa = 0.5519150244935105;

        /// <summary>The item's subpath at layer time `t` (sh, el, rc), in its group's coordinates; null for anything else.</summary>
        private static Contour Build(Item it, double t)
        {
            switch (it.Ty)
            {
                case "sh": return FromPath(it.Path.At(t));
                case "el":
                {   // as lottie-web: from the top, clockwise unless `d` = 3
                    var p = it.P.At2(t); var s = it.S.At2(t); double rx = s.X / 2, ry = s.Y / 2, kx = rx * Kappa, ky = ry * Kappa; var cw = !it.Reversed;
                    var v = new[] { new Point(p.X, p.Y - ry), new Point(cw ? p.X + rx : p.X - rx, p.Y), new Point(p.X, p.Y + ry), new Point(cw ? p.X - rx : p.X + rx, p.Y) };
                    var dx = cw ? 1 : -1;
                    var o = new[] { new Vector(kx * dx, 0), new Vector(0, ky), new Vector(-kx * dx, 0), new Vector(0, -ky) };
                    var c = new Contour { Closed = true, Start = v[0] };
                    for (var k = 0; k < 4; k++) { var n = (k + 1) % 4; c.Segs.Add(new[] { v[k], v[k] + o[k], v[n] - o[n], v[n] }); }
                    return c;
                }
                case "rc":
                {
                    var p = it.P.At2(t); var s = it.S.At2(t); double w = s.X / 2, h = s.Y / 2, r = Math.Max(0, Math.Min(it.R.At1(t), Math.Min(w, h))), k = r * (1 - Kappa);
                    // clockwise from the top right corner's lower end: right side, bottom, left, top
                    var pts = new List<Point[]>();
                    Point P(double x, double y) => new Point(p.X + x, p.Y + y);
                    void Line(Point a, Point b) { if ((b - a).Length > 1e-9) pts.Add(new[] { a, a + (b - a) / 3, a + (b - a) * 2 / 3, b }); }
                    void Arc(Point a, Point c1, Point c2, Point b) { if (r > 0) pts.Add(new[] { a, c1, c2, b }); }
                    Line(P(w, -h + r), P(w, h - r)); Arc(P(w, h - r), P(w, h - k), P(w - k, h), P(w - r, h));
                    Line(P(w - r, h), P(-w + r, h)); Arc(P(-w + r, h), P(-w + k, h), P(-w, h - k), P(-w, h - r));
                    Line(P(-w, h - r), P(-w, -h + r)); Arc(P(-w, -h + r), P(-w, -h + k), P(-w + k, -h), P(-w + r, -h));
                    Line(P(-w + r, -h), P(w - r, -h)); Arc(P(w - r, -h), P(w - k, -h), P(w, -h + k), P(w, -h + r));
                    var c = new Contour { Closed = true, Segs = pts, Start = P(w, -h + r) };
                    if (it.Reversed) c = Reverse(c);
                    return c;
                }
            }
            return null;
        }

        private static Contour FromPath(PathData d)
        {
            if (d == null || d.V.Length == 0) return null;
            var c = new Contour { Closed = d.Closed, Start = d.V[0] }; var n = d.V.Length;
            for (var k = 0; k + 1 < n; k++) c.Segs.Add(new[] { d.V[k], d.V[k] + (Vector)d.O[k], d.V[k + 1] + (Vector)d.I[k + 1], d.V[k + 1] });
            if (d.Closed && n > 1) c.Segs.Add(new[] { d.V[n - 1], d.V[n - 1] + (Vector)d.O[n - 1], d.V[0] + (Vector)d.I[0], d.V[0] });
            return c;
        }

        private static Contour Reverse(Contour c)
        {
            var r = new Contour { Closed = c.Closed, Start = c.Segs.Count > 0 ? c.Segs[c.Segs.Count - 1][3] : c.Start };
            for (var i = c.Segs.Count - 1; i >= 0; i--) { var s = c.Segs[i]; r.Segs.Add(new[] { s[3], s[2], s[1], s[0] }); }
            return r;
        }

        // ---------- trim paths ("simultaneously": every subpath cut at the same fractions) ----------
        private static Contour Trim(Contour c, double s, double e, double o)
        {
            if (c == null || c.Segs.Count == 0) return c;
            if (s > e) { var x = s; s = e; e = x; }
            if (e - s >= 1 - 1e-9) return c;
            if (e - s <= 1e-9) return null;
            s += o; e += o; var f = Math.Floor(s); s -= f; e -= f;
            var lengths = c.Segs.Select(Length).ToArray(); var total = lengths.Sum(); if (total <= 0) return null;
            var r = new Contour { Closed = false };
            if (e <= 1) Take(c, lengths, total, s, e, r);
            else { Take(c, lengths, total, s, 1, r); Take(c, lengths, total, 0, e - 1, r); }
            if (r.Segs.Count == 0) return null;
            r.Start = r.Segs[0][0];
            return r;
        }

        private static void Take(Contour c, double[] lengths, double total, double from, double to, Contour into)
        {
            double a = from * total, b = to * total, at = 0;
            for (var i = 0; i < c.Segs.Count; i++)
            {
                double l = lengths[i], s0 = at, s1 = at + l; at = s1;
                if (s1 <= a || s0 >= b || l <= 0) continue;
                double t0 = TAt(c.Segs[i], Math.Max(0, (a - s0) / l)), t1 = TAt(c.Segs[i], Math.Min(1, (b - s0) / l));
                into.Segs.Add(Sub(c.Segs[i], t0, t1));
            }
        }

        private const int Samples = 12;
        private static double Length(Point[] s)
        {
            double l = 0; var prev = s[0];
            for (var k = 1; k <= Samples; k++) { var p = Cubic(s[0], s[1], s[2], s[3], k / (double)Samples); l += (p - prev).Length; prev = p; }
            return l;
        }
        /// <summary>The curve parameter at a fraction of the segment's length (sampled).</summary>
        private static double TAt(Point[] s, double fraction)
        {
            if (fraction <= 0) return 0; if (fraction >= 1) return 1;
            var acc = new double[Samples + 1]; var prev = s[0];
            for (var k = 1; k <= Samples; k++) { var p = Cubic(s[0], s[1], s[2], s[3], k / (double)Samples); acc[k] = acc[k - 1] + (p - prev).Length; prev = p; }
            var want = fraction * acc[Samples]; var j = 1; while (j < Samples && acc[j] < want) j++;
            var seg = acc[j] - acc[j - 1]; return (j - 1 + (seg <= 0 ? 0 : (want - acc[j - 1]) / seg)) / Samples;
        }
        private static Point[] Sub(Point[] s, double t0, double t1)
        {
            var right = Split(s, t0).Item2;
            return t0 >= 1 ? right : Split(right, (t1 - t0) / (1 - t0)).Item1;
        }
        private static Tuple<Point[], Point[]> Split(Point[] s, double t)
        {
            Point L(Point a, Point b) => new Point(a.X + (b.X - a.X) * t, a.Y + (b.Y - a.Y) * t);
            var ab = L(s[0], s[1]); var bc = L(s[1], s[2]); var cd = L(s[2], s[3]); var abc = L(ab, bc); var bcd = L(bc, cd); var m = L(abc, bcd);
            return Tuple.Create(new[] { s[0], ab, abc, m }, new[] { m, bcd, cd, s[3] });
        }

        internal static StreamGeometry Geometry(IEnumerable<Contour> contours, FillRule rule)
        {
            var g = new StreamGeometry { FillRule = rule };
            using (var ctx = g.Open())
                foreach (var c in contours)
                {
                    if (c.Segs.Count == 0) continue;
                    ctx.BeginFigure(c.Segs[0][0], true, c.Closed);
                    foreach (var s in c.Segs) ctx.BezierTo(s[1], s[2], s[3], true, true);
                }
            g.Freeze();
            return g;
        }
    }
}

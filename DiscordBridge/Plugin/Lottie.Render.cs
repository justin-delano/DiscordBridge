using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;

namespace DiscordBridge
{
    internal static partial class Lottie
    {
        /// <summary>Frames per second drawn at most: a 60 fps sticker takes every second frame (memory: a 2 s sticker at 160 px = 6 MB).</summary>
        internal const double MaxFps = 30;
        internal const int DefaultWidth = 160;

        /// <summary>The whole animation as a clip `width` px wide, looping like Discord's player; null when it draws nothing.</summary>
        internal static AnimatedImage.Clip Clip(Anim a, int width)
        {
            var step = Math.Max(1, Math.Round(a.Fr / MaxFps)); var frames = new List<double>();
            for (var f = a.Ip; f < a.Op && frames.Count < AnimatedImage.MaxFrames; f += step) frames.Add(f);
            if (frames.Count == 0) return null;
            int w = Size(a, width).Item1, h = Size(a, width).Item2;
            var clip = new AnimatedImage.Clip { Frames = new BitmapSource[frames.Count], Delays = new TimeSpan[frames.Count], Bytes = (long)w * h * 4 * frames.Count };
            if (clip.Bytes > AnimatedImage.MaxBytes) return null;
            // in ticks: TimeSpan.FromSeconds rounds to whole milliseconds on .NET Framework (60 × 33 ms ≠ 2 s)
            TimeSpan At(int i) => TimeSpan.FromTicks((long)Math.Round(i * step / a.Fr * TimeSpan.TicksPerSecond));
            for (var i = 0; i < frames.Count; i++) { clip.Frames[i] = Frame(a, frames[i], w, h); clip.Delays[i] = At(i + 1) - At(i); }
            return AnimatedImage.Finish(clip);
        }

        /// <summary>The first frame, as Discord's picker shows a sticker that is not hovered.</summary>
        internal static BitmapSource Still(Anim a, int width) { var s = Size(a, width); return Frame(a, a.Ip, s.Item1, s.Item2); }

        private static Tuple<int, int> Size(Anim a, int width)
        {
            // no width asked: Discord's chat size (its files are 320 px: 25 MB a clip)
            var w = width > 0 ? width : (int)Math.Min(a.W, DefaultWidth); return Tuple.Create(Math.Max(1, w), Math.Max(1, (int)Math.Round(w * a.H / Math.Max(1, a.W))));
        }

        private static BitmapSource Frame(Anim a, double frame, int w, int h)
        {
            var dv = new DrawingVisual();
            using (var dc = dv.RenderOpen())
            {
                var px = Matrix.Identity; px.Scale(w / a.W, h / a.H);
                dc.PushClip(new RectangleGeometry(new Rect(0, 0, w, h)));
                DrawComp(dc, a, a.Layers, frame, px, 1);
                dc.Pop();
            }
            var bmp = new RenderTargetBitmap(w, h, 96, 96, PixelFormats.Pbgra32); bmp.Render(dv); bmp.Freeze();
            return bmp;
        }

        // ---------- layers ----------
        private static void DrawComp(DrawingContext dc, Anim a, List<Layer> layers, double frame, Matrix toPx, double opacity)
        {
            for (var i = layers.Count - 1; i >= 0; i--)
            {
                var l = layers[i];
                if (l.Td || l.Hidden || frame < l.Ip || frame >= l.Op) continue;   // a matte source draws only as its neighbor's matte
                var matte = l.Tt == 1 && i > 0 && layers[i - 1].Td ? layers[i - 1] : null;
                if (matte != null)
                {
                    var g = new DrawingGroup();
                    using (var mdc = g.Open()) if (frame >= matte.Ip && frame < matte.Op) DrawLayer(mdc, a, matte, frame, toPx, 1);
                    // the matte's alpha in the same pixel space as the layer (absolute viewbox = no stretch)
                    var mask = new DrawingBrush(g) { ViewboxUnits = BrushMappingMode.Absolute, ViewportUnits = BrushMappingMode.Absolute, Stretch = Stretch.None, AlignmentX = AlignmentX.Left, AlignmentY = AlignmentY.Top };
                    var b = g.Bounds; if (b.IsEmpty) continue;
                    mask.Viewbox = b; mask.Viewport = b;
                    dc.PushOpacityMask(mask); DrawLayer(dc, a, l, frame, toPx, opacity); dc.Pop();
                    continue;
                }
                DrawLayer(dc, a, l, frame, toPx, opacity);
            }
        }

        private static double LayerTime(Layer l, double frame) => (frame - l.St) / l.Sr;

        /// <summary>The layer's own transform composed with its parents' (each at its own layer time; a parent's opacity is not inherited).</summary>
        private static Matrix World(Layer l, double frame, Matrix toPx)
        {
            var m = l.Ks.At(LayerTime(l, frame));
            var depth = 0;   // a parent cycle in a broken file ends here
            for (var p = l.ParentLayer; p != null && depth++ < 32; p = p.ParentLayer) m.Append(p.Ks.At(LayerTime(p, frame)));
            m.Append(toPx);
            return m;
        }

        private static void DrawLayer(DrawingContext dc, Anim a, Layer l, double frame, Matrix toPx, double opacity)
        {
            var t = LayerTime(l, frame); var world = World(l, frame, toPx);
            opacity *= l.Ks.Opacity(t); if (opacity <= 0 || l.Ty == 3) return;
            var clipped = Masks(dc, l, t, world);
            switch (l.Ty)
            {
                case 4: Paint(dc, l.Shapes, world, opacity, t, new List<Item>()); break;
                case 0:
                    if (l.RefId != null && a.Assets.TryGetValue(l.RefId, out var comp))
                    {
                        var box = new RectangleGeometry(new Rect(0, 0, l.W, l.H)) { Transform = new MatrixTransform(world) };
                        dc.PushClip(box); DrawComp(dc, a, comp.Layers, t, world, opacity); dc.Pop();
                    }
                    break;
                case 1:
                    dc.PushTransform(new MatrixTransform(world));
                    dc.DrawRectangle(Brush(l.Color.At(t), opacity), null, new Rect(0, 0, l.SolidW, l.SolidH));
                    dc.Pop(); break;
            }
            if (clipped) dc.Pop();
        }

        /// <summary>Masks as a clip (add / subtract / intersect in order; the stickers use add only).</summary>
        private static bool Masks(DrawingContext dc, Layer l, double t, Matrix world)
        {
            if (l.Masks == null || l.Masks.Count == 0) return false;
            Geometry clip = null;
            foreach (var m in l.Masks)
            {
                if (m.Mode == "n") continue;
                var c = FromPath(m.Pt.At(t)); if (c == null) continue; c.Closed = true;
                Geometry g = Geometry(new[] { c }, FillRule.Nonzero);
                if (m.Inv) g = new CombinedGeometry(GeometryCombineMode.Exclude, new RectangleGeometry(new Rect(-1e5, -1e5, 2e5, 2e5)), g);
                if (clip == null) clip = m.Mode == "s" ? new CombinedGeometry(GeometryCombineMode.Exclude, new RectangleGeometry(new Rect(-1e5, -1e5, 2e5, 2e5)), g) : g;
                else clip = new CombinedGeometry(m.Mode == "s" ? GeometryCombineMode.Exclude : m.Mode == "i" ? GeometryCombineMode.Intersect : GeometryCombineMode.Union, clip, g);
            }
            if (clip == null) return false;
            clip = clip.Clone(); clip.Transform = new MatrixTransform(world);
            dc.PushClip(clip); return true;
        }

        // ---------- shapes ----------
        /// <summary>
        /// A group's items bottom-up (the list's first item is on top): a style draws every subpath above it in its group and in the groups above
        /// it, cut by every trim below those subpaths; a group draws its own styles at its place in the order.
        /// </summary>
        private static void Paint(DrawingContext dc, List<Item> items, Matrix toPx, double opacity, double t, List<Item> trims)
        {
            for (var i = items.Count - 1; i >= 0; i--)
            {
                var it = items[i];
                switch (it.Ty)
                {
                    case "gr":
                    {
                        var m = it.Tr?.At(t) ?? Matrix.Identity; m.Append(toPx);
                        Paint(dc, it.Items, m, opacity * (it.Tr?.Opacity(t) ?? 1), t, trims.Concat(TrimsBelow(items, i)).ToList());
                        break;
                    }
                    case "fl": case "st": case "gf": case "gs":
                    {
                        var contours = new List<Contour>(); Collect(items, i, Matrix.Identity, t, trims, contours);
                        if (contours.Count > 0) Draw(dc, it, contours, toPx, opacity, t);
                        break;
                    }
                }
            }
        }

        private static IEnumerable<Item> TrimsBelow(List<Item> items, int i) { for (var j = i + 1; j < items.Count; j++) if (items[j].Ty == "tm") yield return items[j]; }

        private static void Collect(List<Item> items, int upTo, Matrix toStyle, double t, List<Item> trims, List<Contour> into)
        {
            for (var j = 0; j < upTo; j++)
            {
                var it = items[j];
                if (it.Ty == "gr")
                {
                    var m = it.Tr?.At(t) ?? Matrix.Identity; m.Append(toStyle);
                    Collect(it.Items, it.Items.Count, m, t, trims.Concat(TrimsBelow(items, j)).ToList(), into);
                    continue;
                }
                var c = Build(it, t); if (c == null) continue;
                foreach (var tm in trims.Concat(TrimsBelow(items, j)))
                {
                    c = Trim(c, tm.S.At1(t) / 100, tm.E.At1(t) / 100, tm.Off.At1(t) / 360); if (c == null) break;
                }
                if (c != null) into.Add(c.Mapped(toStyle));
            }
        }

        private static void Draw(DrawingContext dc, Item st, List<Contour> contours, Matrix toPx, double opacity, double t)
        {
            var alpha = opacity * st.O.At1(t) / 100; if (alpha <= 0) return;
            var stroke = st.Ty == "st" || st.Ty == "gs";
            var geometry = Geometry(contours, st.Rule == 2 ? FillRule.EvenOdd : FillRule.Nonzero);
            var brush = st.Ty == "fl" || st.Ty == "st" ? Brush(st.C.At(t), alpha) : Gradient(st, t, alpha);
            if (brush == null) return;
            dc.PushTransform(new MatrixTransform(toPx));
            if (!stroke) dc.DrawGeometry(brush, null, geometry);
            else
            {
                var w = st.W.At1(t);
                if (w > 0)
                {
                    var pen = new Pen(brush, w)
                    {
                        StartLineCap = Cap(st.Lc), EndLineCap = Cap(st.Lc), DashCap = Cap(st.Lc),
                        LineJoin = st.Lj == 1 ? PenLineJoin.Miter : st.Lj == 3 ? PenLineJoin.Bevel : PenLineJoin.Round, MiterLimit = st.Ml,
                    };
                    if (st.Dash != null && st.Dash.Count > 0)
                    {   // WPF dash lengths are in stroke widths
                        var dashes = st.Dash.Where(d => d.n != "o").Select(d => Math.Max(0, d.v.At1(t)) / w).ToList();
                        if (dashes.Count % 2 == 1) dashes.AddRange(dashes.ToList());
                        var off = st.Dash.Where(d => d.n == "o").Select(d => d.v.At1(t) / w).FirstOrDefault();
                        if (dashes.Sum() > 0) pen.DashStyle = new DashStyle(dashes, off);
                    }
                    dc.DrawGeometry(null, pen, geometry);
                }
            }
            dc.Pop();
        }

        private static PenLineCap Cap(int lc) => lc == 1 ? PenLineCap.Flat : lc == 3 ? PenLineCap.Square : PenLineCap.Round;

        private static Color ColorOf(double[] c, double alpha)
        {
            double V(int i, double d) => c != null && c.Length > i ? c[i] : d;
            // bodymovin 5 writes 0–1; older files 0–255
            var max = c == null ? 1 : c.Take(3).DefaultIfEmpty(0).Max(); var k = max > 1 ? 1 / 255.0 : 1;
            byte B(double v) => (byte)Math.Max(0, Math.Min(255, Math.Round(v * 255)));
            return Color.FromArgb(B(alpha * Math.Min(1, V(3, 1) * k)), B(V(0, 0) * k), B(V(1, 0) * k), B(V(2, 0) * k));
        }
        private static Brush Brush(double[] c, double alpha) { var b = new SolidColorBrush(ColorOf(c, alpha)); b.Freeze(); return b; }

        /// <summary>`g.k`: `p` color stops [offset, r, g, b] then optional alpha stops [offset, a].</summary>
        private static Brush Gradient(Item st, double t, double alpha)
        {
            var g = st.G.At(t); var n = st.Stops; if (g == null || n <= 0 || g.Length < n * 4) return null;
            var stops = new GradientStopCollection();
            var alphas = g.Length >= n * 4 + 2 ? Enumerable.Range(0, (g.Length - n * 4) / 2).Select(i => (o: g[n * 4 + i * 2], a: g[n * 4 + i * 2 + 1])).ToList() : null;
            double AlphaAt(double o)
            {
                if (alphas == null || alphas.Count == 0) return 1;
                if (o <= alphas[0].o) return alphas[0].a;
                for (var i = 1; i < alphas.Count; i++)
                    if (o <= alphas[i].o) { var span = alphas[i].o - alphas[i - 1].o; return span <= 0 ? alphas[i].a : alphas[i - 1].a + (alphas[i].a - alphas[i - 1].a) * (o - alphas[i - 1].o) / span; }
                return alphas[alphas.Count - 1].a;
            }
            for (var i = 0; i < n; i++)
            {
                var o = g[i * 4];
                stops.Add(new GradientStop(ColorOf(new[] { g[i * 4 + 1], g[i * 4 + 2], g[i * 4 + 3] }, alpha * AlphaAt(o)), o));
            }
            var s = st.S.At2(t); var e = st.E.At2(t);
            GradientBrush b;
            if (st.GradType == 2)
            {
                var r = (e - s).Length;
                b = new RadialGradientBrush(stops) { MappingMode = BrushMappingMode.Absolute, Center = s, GradientOrigin = s, RadiusX = r, RadiusY = r };
            }
            else b = new LinearGradientBrush(stops, s, e) { MappingMode = BrushMappingMode.Absolute };
            b.Freeze();
            return b;
        }

        // ---------- one STA thread draws (WPF visuals need one) ----------
        private static Dispatcher _sta;
        private static readonly object StaLock = new object();
        /// <summary>Runs `f` on the drawing thread and waits for it.</summary>
        internal static T OnSta<T>(Func<T> f)
        {
            lock (StaLock)
                if (_sta == null)
                {
                    var ready = new ManualResetEventSlim();
                    var th = new Thread(() => { _sta = Dispatcher.CurrentDispatcher; ready.Set(); Dispatcher.Run(); }) { IsBackground = true, Name = "DiscordBridge lottie" };
                    th.SetApartmentState(ApartmentState.STA); th.Start(); ready.Wait();
                }
            return _sta.Invoke(f);
        }
    }
}

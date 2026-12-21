using System;
using System.Windows;
using System.Windows.Controls;

namespace DiscordBridge
{
    /// <summary>
    /// The call's videos as Discord lays them out: 16:9 cells, the column count that makes them largest in the room given, rows centered
    /// (a short last row too). A UniformGrid split the room into equal rectangles whatever their shape: tiles sat narrow at the top of tall cells.
    /// </summary>
    public sealed class VideoGrid : Panel
    {
        private const double Aspect = 16.0 / 9.0;

        protected override Size MeasureOverride(Size available)
        {
            var n = InternalChildren.Count;
            var room = new Size(double.IsInfinity(available.Width) ? 640 : available.Width, double.IsInfinity(available.Height) ? double.PositiveInfinity : available.Height);
            var (cols, w) = Fit(n, room);
            foreach (UIElement c in InternalChildren) c.Measure(new Size(w, w / Aspect));
            if (n == 0) return new Size(0, 0);
            var rows = (n + cols - 1) / cols;
            return new Size(double.IsInfinity(available.Width) ? cols * w : available.Width, double.IsInfinity(available.Height) ? rows * w / Aspect : available.Height);
        }

        protected override Size ArrangeOverride(Size final)
        {
            var n = InternalChildren.Count; if (n == 0) return final;
            var (cols, w) = Fit(n, final); var h = w / Aspect;
            var rows = (n + cols - 1) / cols;
            var top = Math.Max(0, (final.Height - rows * h) / 2);
            for (var i = 0; i < n; i++)
            {
                var row = i / cols; var inRow = Math.Min(cols, n - row * cols);
                var left = Math.Max(0, (final.Width - inRow * w) / 2);
                InternalChildren[i].Arrange(new Rect(left + (i % cols) * w, top + row * h, w, h));
            }
            return final;
        }

        /// <summary>The column count whose 16:9 cells are widest inside `room`, and that width.</summary>
        private static (int cols, double width) Fit(int n, Size room)
        {
            var best = (cols: 1, width: 0.0);
            for (var cols = 1; cols <= Math.Max(1, n); cols++)
            {
                var rows = (Math.Max(1, n) + cols - 1) / cols;
                var w = Math.Min(room.Width / cols, double.IsInfinity(room.Height) ? double.PositiveInfinity : room.Height / rows * Aspect);
                if (w > best.width + 0.5) best = (cols, w);
            }
            return (best.cols, Math.Max(0, best.width));
        }
    }
}

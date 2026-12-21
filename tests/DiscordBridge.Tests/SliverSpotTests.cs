using System;
using System.Collections.Generic;
using System.Linq;
using Xunit;

namespace DiscordBridge.Tests
{
    /// <summary>The parked sliver's spots (no occlusion switch): one frame column or row on a monitor edge, the rest off every monitor.</summary>
    public class SliverSpotTests
    {
        private static DesktopDiscord.RECT R(int l, int t, int r, int b) => new DesktopDiscord.RECT { L = l, T = t, R = r, B = b };
        // a 1000×800 window whose visible frame starts 7 px inside left, right and bottom (Windows 10/11's invisible resize border)
        private static readonly DesktopDiscord.RECT Win = R(0, 0, 1000, 800), Frame = R(7, 0, 993, 793);

        public static IEnumerable<object[]> Layouts()
        {
            yield return new object[] { "one", new[] { new[] {0, 0, 1920, 1080 } } };
            yield return new object[] { "side by side", new[] { new[] {0, 0, 1920, 1080}, new[] {1920, 0, 3840, 1080 } } };
            yield return new object[] { "left of primary, lower", new[] { new[] {0, 0, 2880, 1920}, new[] {-1080, 300, 0, 2220 } } };
            yield return new object[] { "stacked", new[] { new[] {0, 0, 2560, 1440}, new[] {320, 1440, 2240, 2520 } } };
            yield return new object[] { "three wide", new[] { new[] {-1920, 0, 0, 1080}, new[] {0, 0, 2560, 1440}, new[] {2560, 200, 4480, 1280 } } };
        }

        [Theory, MemberData(nameof(Layouts))]
        public void Every_spot_leaves_one_frame_line_on_a_monitor_and_nothing_over_another(string layout, int[][] monitors)
        {
            var ms = monitors.Select(m => R(m[0], m[1], m[2], m[3])).ToList();
            var spots = DesktopDiscord.SliverSpots(Win, Frame, ms);
            Assert.True(spots.Count > 0, layout);
            int fw = Frame.R - Frame.L, fh = Frame.B - Frame.T, fl = Frame.L - Win.L, ft = Frame.T - Win.T;
            foreach (var (x, y) in spots)
            {
                var f = R(x + fl, y + ft, x + fl + fw, y + ft + fh);   // the frame where the window is moved
                long on = ms.Sum(m => (long)Math.Max(0, Math.Min(f.R, m.R) - Math.Max(f.L, m.L)) * Math.Max(0, Math.Min(f.B, m.B) - Math.Max(f.T, m.T)));
                Assert.True(on > 0, $"{layout}: ({x},{y}) leaves nothing on a monitor");
                Assert.True(on <= Math.Max(fw, fh), $"{layout}: ({x},{y}) puts {on} px² on monitors (a game there would sit under it)");
            }
        }

        [Fact]
        public void The_rightmost_monitors_right_edge_comes_first()
        {
            var spots = DesktopDiscord.SliverSpots(Win, Frame, new List<DesktopDiscord.RECT> { R(-1920, 0, 0, 1080), R(0, 0, 2560, 1440) });
            Assert.Equal((2560 - 1 - 7, 0), spots[0]);
            Assert.DoesNotContain(spots, s => s.x == -1 - 7);   // the left monitor's right edge has the primary beyond it
        }
    }
}

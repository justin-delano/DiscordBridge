using System.Collections.Generic;
using Newtonsoft.Json.Linq;
using Xunit;

namespace DiscordBridge.Tests
{
    /// <summary>Discord's saved window place after a park: never off every monitor.</summary>
    public class WindowBoundsTests
    {
        private static DesktopDiscord.RECT R(int l, int t, int r, int b) => new DesktopDiscord.RECT { L = l, T = t, R = r, B = b };
        private static readonly List<DesktopDiscord.RECT> TwoMonitors = new List<DesktopDiscord.RECT> { R(0, 0, 1920, 1080), R(-1080, 300, 0, 2220) };

        private static JObject Settings(int x, int y, int w, int h) => JObject.Parse($"{{\"WINDOW_BOUNDS\":{{\"x\":{x},\"y\":{y},\"width\":{w},\"height\":{h}}},\"IS_MAXIMIZED\":false}}");

        [Fact]
        public void The_sliver_saved_by_a_parked_discord_moves_onto_the_nearest_monitor()
        {
            var j = Settings(1912, 0, 1296, 786);   // a user's park: one column on the rightmost monitor, the rest off its right edge
            Assert.True(new DesktopDiscord().OnScreenBounds(j, TwoMonitors));
            var b = (JObject)j["WINDOW_BOUNDS"];
            Assert.Equal(312, b.Value<int>("x")); Assert.Equal(147, b.Value<int>("y"));
            Assert.Equal(1296, b.Value<int>("width")); Assert.Equal(786, b.Value<int>("height"));
        }

        [Fact]
        public void A_window_on_a_monitor_stays_where_it_is()
        {
            var j = Settings(-1079, 729, 1078, 935);   // the left monitor, as Discord saved it
            Assert.False(new DesktopDiscord().OnScreenBounds(j, TwoMonitors));
            Assert.Equal(-1079, j["WINDOW_BOUNDS"].Value<int>("x"));
            Assert.False(new DesktopDiscord().OnScreenBounds(JObject.Parse("{\"IS_MAXIMIZED\":true}"), TwoMonitors));
        }

        [Fact]
        public void A_window_larger_than_its_new_monitor_shrinks_to_it()
        {
            var r = DesktopDiscord.OnAMonitor(R(5000, 0, 8000, 2000), TwoMonitors);
            Assert.Equal(R(0, 0, 1920, 1080), r);
        }
    }
}

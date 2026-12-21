using DiscordBridge;
using Xunit;

namespace DiscordBridge.Tests
{
    public class DesktopColorTests
    {
        [Fact]
        public void Uia_foreground_color_is_a_colorref_read_as_rgb_hex()
        {
            // live Oct 31: UIA 0x769836 on a `usernameColorOnName_` name, IA2 `color:rgb(54\,152\,118)` on the same node
            Assert.Equal("#369876", DesktopDiscord.ColorRefHex(0x769836));
            Assert.Equal("#d4843d", DesktopDiscord.ColorRefHex(0x3d84d4));
            Assert.Equal("#000000", DesktopDiscord.ColorRefHex(0));
            Assert.Null(DesktopDiscord.ColorRefHex(unchecked((int)0xFF000000)));   // not a COLORREF
            Assert.Null(DesktopDiscord.ColorRefHex(new object()));                  // UIA's mixed / not-supported sentinels
            Assert.Null(DesktopDiscord.ColorRefHex(null));
        }

        [Fact]
        public void Ia2_text_attributes_unescape_the_color()
        {
            var at = Ia2.Parse(@"background-color:rgb(50\,51\,57);color:rgb(54\,152\,118);font-family:gg sans;font-size:12pt;writing-mode:lr;");
            Assert.Equal("rgb(54,152,118)", at["color"]);
        }
    }
}

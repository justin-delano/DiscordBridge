using System;
using System.Drawing;
using System.Linq;
using FlaUI.Core.Definitions;
using Xunit;
using Node = DiscordBridge.DesktopDiscord.Node;

namespace DiscordBridge.Tests
{
    /// <summary>
    /// The speaking ring of a DM call tile, drawn like Discord Desktop drew it (Nov 3, 175 % scale: a 155 px avatar, rgb(61,158,96) at depths
    /// 1–3 px, black at ~4–5 px, the avatar's own color inside; a fade frame read 368757 / 172b33).
    /// </summary>
    public class SpeakingRingTests
    {
        private static readonly Color Blurple = Color.FromArgb(0x58, 0x65, 0xf2), DiscordGreen = Color.FromArgb(61, 158, 96), DefaultGreenAvatar = Color.FromArgb(59, 165, 92);

        /// <summary>A size×size BGRA crop of the avatar circle; `ring` = the shadow's opacity (0 = silent); `art` paints over the avatar.</summary>
        private static byte[] Draw(int size, double css, Color avatar, double ring, Color? outside = null, Func<double, double, Color?> art = null)
        {
            var px = new byte[size * size * 4]; double r = size / 2.0; var bg = outside ?? Color.Black;
            for (var y = 0; y < size; y++)
                for (var x = 0; x < size; x++)
                {
                    double dx = x + 0.5 - r, dy = y + 0.5 - r, depth = r - Math.Sqrt(dx * dx + dy * dy);
                    var c = depth < 0 ? bg : art?.Invoke(dx, dy) ?? avatar;
                    if (depth >= 0 && ring > 0) c = depth < 2 * css ? Mix(c, DiscordGreen, ring) : depth < 3 * css ? Mix(c, Color.Black, ring) : c;
                    var o = (y * size + x) * 4; px[o] = c.B; px[o + 1] = c.G; px[o + 2] = c.R; px[o + 3] = 255;
                }
            return px;
        }
        private static Color Mix(Color under, Color over, double a) => Color.FromArgb((int)(under.R + (over.R - under.R) * a), (int)(under.G + (over.G - under.G) * a), (int)(under.B + (over.B - under.B) * a));

        [Theory]
        [InlineData(155, 1.75)]
        [InlineData(80, 1.0)]
        [InlineData(240, 2.5)]
        public void A_lit_ring_reads_speaking_at_any_scale(int size, double css) => Assert.True(SpeakingRings.Lit(Draw(size, css, Blurple, 1), size, size, css));

        [Theory]
        [InlineData(1.0, true)]
        [InlineData(0.85, true)]
        [InlineData(0.6, false)]   // mid-fade: the black inset is too light to count (either answer is right for ~0.1 s; the rule says unlit)
        [InlineData(0.25, false)]
        [InlineData(0.0, false)]
        public void The_fade_counts_only_near_full_opacity(double alpha, bool lit) => Assert.Equal(lit, SpeakingRings.Lit(Draw(155, 1.75, Blurple, alpha), 155, 155, 1.75));

        [Fact]
        public void A_green_avatar_is_not_speaking_until_its_ring_shows()
        {
            Assert.False(SpeakingRings.Lit(Draw(155, 1.75, DefaultGreenAvatar, 0), 155, 155, 1.75));
            Assert.True(SpeakingRings.Lit(Draw(155, 1.75, DefaultGreenAvatar, 1), 155, 155, 1.75));
        }

        [Fact]
        public void A_dark_avatar_is_not_speaking_until_its_ring_shows()
        {
            Assert.False(SpeakingRings.Lit(Draw(155, 1.75, Color.FromArgb(10, 10, 12), 0), 155, 155, 1.75));
            Assert.True(SpeakingRings.Lit(Draw(155, 1.75, Color.FromArgb(10, 10, 12), 1), 155, 155, 1.75));
        }

        [Fact]
        public void Green_and_black_art_inside_the_circle_is_no_ring()
        {
            // a green-on-black emblem in the middle and a thin green-over-black circle 10 px in: neither touches the edge band
            Color? Art(double dx, double dy)
            {
                var d = Math.Sqrt(dx * dx + dy * dy);
                if (d < 30) return d < 20 ? DiscordGreen : Color.Black;
                if (d > 77.5 - 14 && d < 77.5 - 10) return DiscordGreen;
                if (d >= 77.5 - 17 && d <= 77.5 - 14) return Color.Black;
                return null;
            }
            Assert.False(SpeakingRings.Lit(Draw(155, 1.75, Blurple, 0, art: Art), 155, 155, 1.75));
            Assert.True(SpeakingRings.Lit(Draw(155, 1.75, Blurple, 1, art: Art), 155, 155, 1.75));
        }

        [Fact]
        public void A_light_tile_background_changes_nothing() => Assert.True(SpeakingRings.Lit(Draw(155, 1.75, Blurple, 1, Color.White), 155, 155, 1.75));

        [Fact]
        public void A_clipped_or_missing_crop_reads_unlit()
        {
            var full = Draw(155, 1.75, Blurple, 1);
            var top = new byte[155 * 90 * 4]; Array.Copy(full, top, top.Length);   // the window cut the circle: not the whole avatar
            Assert.False(SpeakingRings.Lit(top, 155, 90, 1.75));
            Assert.False(SpeakingRings.Lit(null, 155, 155, 1.75));
            Assert.False(SpeakingRings.Lit(new byte[16], 155, 155, 1.75));
        }

        [Fact]
        public void The_ring_box_is_the_border_inside_the_avatar_mask_container()
        {
            Node G(string cls, Rectangle rect, params Node[] kids) => new Node { Type = ControlType.Group, Class = cls, Control = false, Rect = rect, Raw = kids.ToList() };
            var circle = new Rectangle(1363, 304, 155, 155);
            var tile = new Node
            {
                Type = ControlType.ListItem, Class = "transition_c8dbe9 participant_c8dbe9",
                Raw =
                {
                    G("spriteWrapper_c8dbe9 horizontal_abf706", new Rectangle(1200, 200, 480, 360), G("sprite_c8dbe9 base_e42a84", new Rectangle(1200, 200, 480, 360))),
                    new Node
                    {
                        Type = ControlType.Group, Rect = new Rectangle(1200, 200, 480, 360),
                        Raw =
                        {
                            new Node { Type = ControlType.Button, Name = "jdd2_42011", Class = "focusTarget__54e4b" },
                            G("wrapper_f910d0", circle, G("callAvatarMaskContainer_f910d0", circle,
                                new Node { Type = ControlType.Image, Class = "svg__2338f callAvatarMask_f910d0", Rect = circle },
                                G("border_f910d0", circle))),
                        },
                    },
                },
            };
            Assert.Equal(circle, DesktopDiscord.RingOf(tile));
            tile.Raw[1].Raw[1].Raw[0].Raw.RemoveAt(1);   // muted: Discord drops the border_
            Assert.Equal(Rectangle.Empty, DesktopDiscord.RingOf(tile));
        }
    }
}

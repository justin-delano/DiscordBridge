using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using Xunit;

namespace DiscordBridge.Tests
{
    /// <summary>Posted typing reaches a Unicode window (Chromium's) as the UTF-16 units typed. A message-only window of the test's own; no Discord.</summary>
    public class DesktopPostedCharsTests
    {
        [StructLayout(LayoutKind.Sequential)] private struct MSG { public IntPtr hwnd; public uint message; public IntPtr wParam, lParam; public uint time; public int x, y; }
        [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern IntPtr CreateWindowExW(int ex, string cls, string name, int style, int x, int y, int w, int h, IntPtr parent, IntPtr menu, IntPtr inst, IntPtr param);
        [DllImport("user32.dll")] private static extern bool PeekMessageW(out MSG m, IntPtr h, uint min, uint max, uint remove);
        [DllImport("user32.dll")] private static extern bool DestroyWindow(IntPtr h);

        [Theory]
        [InlineData("ok")]
        [InlineData("\U0001F44D")]      // a user's log: 👍 typed, the box held "=M" (each surrogate cut to its low byte by the ANSI entry point)
        [InlineData("cœur € ’")]   // outside Latin-1: cut the same way
        [InlineData("été")]   // Latin-1: went through the system's ANSI code page (another letter outside Western Europe)
        public void Posted_characters_arrive_as_typed(string text)
        {
            var h = CreateWindowExW(0, "STATIC", "", 0, 0, 0, 0, 0, (IntPtr)(-3) /*HWND_MESSAGE*/, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero);
            Assert.NotEqual(IntPtr.Zero, h);
            try
            {
                DesktopDiscord.PostChars(h, text);
                var got = new List<char>();
                while (PeekMessageW(out var m, h, 0x0102, 0x0102, 1 /*PM_REMOVE*/)) got.Add((char)(long)m.wParam);
                Assert.Equal(text, new string(got.ToArray()));
            }
            finally { DestroyWindow(h); }
        }

        private static string U(int cp) => char.ConvertFromUtf32(cp);
        private static readonly string F = U(0xFEFF), Thumb = U(0x1F44D), Tada = U(0x1F389), Tone = U(0x1F3FD), E = U(0xE9);
        // live (app 1.0.9268): the thumbs-up posted alone, the box's Value unit by unit
        private static readonly string ThumbBox = F + "\n\n:thumbsup:\n" + F + "\n" + F + "\n";

        [Fact]
        public void The_box_holds_a_typed_emoji_as_its_shortcode_node()
        {
            Assert.Equal(18, ThumbBox.Length);
            Assert.True(DesktopDiscord.Holds(ThumbBox, Thumb));
            Assert.True(DesktopDiscord.Holds(F + "\n\n:+1:\n" + F + "\n" + F + "\n", Thumb));           // another of its shortcodes
            Assert.True(DesktopDiscord.Holds(Thumb + "\n", Thumb));                                     // left as its characters
            Assert.False(DesktopDiscord.Holds(F + "\n\n:thumbsdown:\n" + F + "\n" + F + "\n", Thumb));   // another emoji
            Assert.False(DesktopDiscord.Holds(F + "\n\n:no_such_code:\n" + F + "\n", Thumb));
            Assert.False(DesktopDiscord.Holds("=M\n", Thumb));                                          // the user's log, before PostMessageW
            Assert.False(DesktopDiscord.Holds(ThumbBox, Thumb + Thumb));
            Assert.False(DesktopDiscord.Holds(ThumbBox, "ok"));
        }

        [Fact]
        public void Text_around_an_emoji_node_stays_exact()
        {
            var typed = E + "t" + E + " " + Tada + " ok";
            var box = E + "t" + E + " \n\n:tada:\n ok\n" + F;   // assumed from the thumbs-up sample (18 units, as logged); the breaks never count
            Assert.Equal(18, box.Length);
            Assert.True(DesktopDiscord.Holds(box, typed));
            Assert.False(DesktopDiscord.Holds(box, E + "t" + E + " " + Tada + " ko"));
            Assert.False(DesktopDiscord.Holds(box, E + "t" + E + " " + Thumb + " ok"));
            Assert.False(DesktopDiscord.Holds(E + "t" + E + " \n\n:tada:\n" + F, typed));               // the tail not typed yet
            Assert.True(DesktopDiscord.Holds("a\n\n:heart:\n\n\n:flag_fr:\nb\n", "a" + U(0x2764) + U(0xFE0F) + U(0x1F1EB) + U(0x1F1F7) + "b"));   // U+FE0F form, a flag pair, two nodes in a row
            Assert.True(DesktopDiscord.Holds("\n:family_mwg:\n", U(0x1F468) + U(0x200D) + U(0x1F469) + U(0x200D) + U(0x1F467)));   // a ZWJ sequence the catalog has
            Assert.True(DesktopDiscord.Holds("l1\n\n:tada:\n\nl2\n", "l1" + Tada + "\nl2"));            // pasted lines with a node
            Assert.True(DesktopDiscord.Holds("\n:tada:\n @jdd2\n", Tada + " <@1564405507823767724>"));  // beside Discord's own markup
            Assert.True(DesktopDiscord.Holds(Thumb + Tone + "\n", Thumb + Tone));
        }

        // live: typed one WM_CHAR at a time a flag read `:regional_indicator_f:` `:regional_indicator_r:` and a toned thumbs-up `:thumbsup:` + the
        // raw modifier; pasted, `:flag_fr:`, `:thumbsup_tone3:`, `:family_mwg:`
        private static readonly string Flag = U(0x1F1EB) + U(0x1F1F7), Family = U(0x1F468) + U(0x200D) + U(0x1F469) + U(0x200D) + U(0x1F467), Heart = U(0x2764) + U(0xFE0F);

        [Fact]
        public void An_emoji_of_several_characters_is_pasted()
        {
            Assert.True(DesktopDiscord.Pastes(Flag));
            Assert.True(DesktopDiscord.Pastes("ok " + Thumb + Tone));
            Assert.True(DesktopDiscord.Pastes(Family + " ok"));
            Assert.False(DesktopDiscord.Pastes(Thumb));
            Assert.False(DesktopDiscord.Pastes(E + "t" + E + " " + Tada + " ok"));
            Assert.False(DesktopDiscord.Pastes(Heart));   // typed: read `:heart:` live
            Assert.True(DesktopDiscord.Pastes("l1\nl2"));
        }

        [Fact]
        public void The_box_holds_pasted_flags_tones_and_joined_emoji()
        {
            Assert.True(DesktopDiscord.Holds("\n:flag_fr:\n", Flag));
            Assert.False(DesktopDiscord.Holds("\n:regional_indicator_f:\n\n:regional_indicator_r:\n", Flag));
            Assert.True(DesktopDiscord.Holds("\n:thumbsup_tone3:\n", Thumb + Tone));
            Assert.True(DesktopDiscord.Holds("\n:+1_tone3:\n", Thumb + Tone));
            Assert.False(DesktopDiscord.Holds("\n:thumbsup_tone2:\n", Thumb + Tone));
            Assert.False(DesktopDiscord.Holds("\n:thumbsup:\n", Thumb + Tone));
            Assert.False(DesktopDiscord.Holds("\n:thumbsup:\n" + Tone, Thumb + Tone));    // typed: the modifier left raw
            Assert.False(DesktopDiscord.Holds("\n:thumbsup_tone3:\n", Thumb));
            Assert.False(DesktopDiscord.Holds("\n:tada_tone3:\n", Thumb + Tone));
            for (var n = 1; n <= 5; n++) Assert.True(DesktopDiscord.Holds("\n:thumbsup_tone" + n + ":\n", Thumb + U(0x1F3FA + n)));
            Assert.True(DesktopDiscord.Holds("\n:family_mwg:\n", Family));
            Assert.True(DesktopDiscord.Holds("a \n:heart:\n \n:flag_fr:\n b\n", "a " + Heart + " " + Flag + " b"));
        }

        [Fact]
        public void A_sent_row_read_as_shortcode_or_characters_is_the_typed_text()
        {
            var typed = E + "t" + E + " " + Tada + " ok";
            Assert.True(DesktopDiscord.Holds(E + "t" + E + " :tada: ok", typed));
            Assert.True(DesktopDiscord.Holds(typed, typed));
        }
    }
}

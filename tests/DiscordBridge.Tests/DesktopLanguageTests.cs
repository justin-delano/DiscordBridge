using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using Xunit;

namespace DiscordBridge.Tests
{
    /// <summary>The desktop tier reads structure, not words: a sidebar labeled in another language lists the same rows; the pack locale comes from Discord's stored settings.</summary>
    public class DesktopLanguageTests
    {
        private static string Base => AppDomain.CurrentDomain.BaseDirectory;

        private static List<ChannelInfo> ChannelsOf(string fixture, Func<string, string> relabel)
        {
            var json = File.ReadAllText(Path.Combine(Base, "fixtures", "desktop", fixture + ".json"));
            var root = DesktopDiscord.LoadTree(relabel(json), out _);
            var d = new DesktopDiscord();
            d.LoadWords(Path.Combine(Base, "lang"), Selectors.LoadOrDefault(Path.Combine(Base, "selectors.json")), "en-US");   // English words only
            return (List<ChannelInfo>)d.Replay("channels", root);
        }
        /// <summary>The fixture as Discord in French labels it, read with the English words loaded (settings.json names no locale: every user got English).</summary>
        private static string French(string json) => json.Replace("(voice channel)", "(salon vocal)").Replace("(text channel)", "(salon textuel)").Replace("(forum channel)", "(salon forum)");

        [Theory]
        [InlineData("٣ reactions", "3 reactions")]
        [InlineData("١٢٣٤", "1234")]
        [InlineData("۷", "7")]
        [InlineData("12", "12")]
        [InlineData(null, "")]
        public void Arabic_Indic_digits_read_as_ascii(string s, string expected) => Assert.Equal(expected, DesktopDiscord.AsciiDigits(s));

        [Theory]
        [InlineData("voice-channel")]
        [InlineData("server-text")]
        [InlineData("forum")]
        public void Voice_rows_are_listed_whatever_language_the_labels_are_in(string fixture)
        {
            var english = ChannelsOf(fixture, j => j); var french = ChannelsOf(fixture, French);
            Assert.NotEmpty(english.Where(c => c.IsVoice));
            Assert.Equal(english.Count, french.Count);
            Assert.Equal(english.Select(c => c.Id), french.Select(c => c.Id));                               // ids = label:<name>, names unchanged
            Assert.Equal(english.Select(c => c.IsVoice), french.Select(c => c.IsVoice));
            Assert.Equal(english.Select(c => c.Kind == "thread"), french.Select(c => c.Kind == "thread"));
            Assert.Equal(english.Where(c => c.IsVoice).Select(c => c.Users.Count), french.Where(c => c.IsVoice).Select(c => c.Users.Count));
            Assert.All(french.Where(c => c.IsVoice), c => Assert.Equal("voice", c.Kind));                  // no word: voice, never dropped
        }

        [Fact]
        public void The_room_we_are_in_is_a_voice_row_without_a_word()
        {
            var rows = ChannelsOf("voice-channel", French);
            Assert.Contains(rows, c => c.IsVoice && c.Users.Count > 0);   // the connected room: a `link_` Hyperlink without href, occupants beside it
        }

        [Theory]
        [InlineData("dm-call")]
        [InlineData("voice-channel")]
        [InlineData("server-text")]
        [InlineData("dm")]
        public void Voice_connection_and_switches_survive_untranslated_panel_labels(string fixture)
        {
            var root = DesktopDiscord.LoadTree(File.ReadAllText(Path.Combine(Base, "fixtures", "desktop", fixture + ".json")), out _);
            var d = new DesktopDiscord();
            d.LoadWords(Path.Combine(Base, "lang"), Selectors.LoadOrDefault(Path.Combine(Base, "selectors.json")), "en-US");
            var before = (VoiceState)d.Replay("voice", root);
            void Relabel(DesktopDiscord.Node n) { n.Name = "untranslated"; foreach (var child in n.Raw) Relabel(child); }
            Relabel(root);
            var after = (VoiceState)d.Replay("voice", root);
            Assert.Equal(before.Connected, after.Connected);
            Assert.Equal(before.Muted, after.Muted);
            Assert.Equal(before.Deafened, after.Deafened);
        }

        [Fact]
        public void Loading_another_locale_drops_the_previous_packs_status_words()
        {
            var root = DesktopDiscord.LoadTree(File.ReadAllText(Path.Combine(Base, "fixtures", "desktop", "dm.json")), out _);
            var d = new DesktopDiscord(); var selectors = Selectors.LoadOrDefault(Path.Combine(Base, "selectors.json"));
            d.LoadWords(Path.Combine(Base, "lang"), selectors, "en-US");
            Assert.Contains((List<DmInfo>)d.Replay("dms", root), dm => !dm.IsGroup && dm.Status != "unknown");
            d.LoadWords(Path.Combine(Base, "lang"), selectors, "missing-locale");
            var rows = (List<DmInfo>)d.Replay("dms", root);
            Assert.NotEmpty(rows);
            Assert.All(rows.Where(dm => !dm.IsGroup), dm => Assert.Equal("unknown", dm.Status));
        }

        private static void Varint(List<byte> o, ulong v) { while (v >= 0x80) { o.Add((byte)(v | 0x80)); v >>= 7; } o.Add((byte)v); }
        private static void Bytes(List<byte> o, int field, List<byte> b) { Varint(o, (ulong)(field << 3 | 2)); Varint(o, (ulong)b.Count); o.AddRange(b); }
        /// <summary>The settings as Discord writes them: field 12 = localization {1 StringValue locale {1 value}}.</summary>
        private static string Json(string locale)
        {
            var settings = new List<byte>(); Bytes(settings, 14, new List<byte>());
            if (locale != null) { var sv = new List<byte>(); Bytes(sv, 1, Encoding.UTF8.GetBytes(locale).ToList()); var loc = new List<byte>(); Bytes(loc, 1, sv); Bytes(settings, 12, loc); }
            return "{\"_state\":{\"1\":{\"proto\":\"" + Convert.ToBase64String(settings.ToArray()) + "\"}},\"_version\":0}";
        }

        [Fact]
        public void The_stored_settings_name_the_account_language()
        {
            Assert.Equal("fr", UserLocale.Parse(Json("fr")));
            Assert.Equal("zh-CN", UserLocale.Parse(Json("zh-CN")));
            Assert.Null(UserLocale.Parse(Json(null)));
            Assert.Null(UserLocale.Parse(Json("")));
            Assert.Null(UserLocale.Parse("{\"_state\":{}}")); Assert.Null(UserLocale.Parse("not json")); Assert.Null(UserLocale.Parse(null));
        }
    }
}

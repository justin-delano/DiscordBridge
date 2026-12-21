using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;
using FlaUI.Core.Definitions;
using Xunit;
using Node = DiscordBridge.DesktopDiscord.Node;

namespace DiscordBridge.Tests
{
    /// <summary>Discord Desktop rows as the integration run recorded them (UIA raw view, IA2 tree; names anonymized): timestamps, hidden spoilers, headings, the edited mark.</summary>
    public class LiveFormattingTests
    {
        private static Node N(ControlType type, string name = "", string cls = "", string id = "", params Node[] kids) =>
            new Node { Type = type, Name = name, Class = cls, Id = id, Control = type != ControlType.Group || name.Length > 0 || cls.StartsWith("message_"), Raw = kids.ToList() };
        private static Node G(string cls, params Node[] kids) => N(ControlType.Group, "", cls, "", kids);
        private static Node T(string text, params Node[] kids) => N(ControlType.Text, text, "", "", kids);
        /// <summary>A grouped row as recorded: the hover time, its screen-reader date, the content.</summary>
        private static Node Row(string mid, params Node[] content) =>
            N(ControlType.ListItem, "", "messageListItem__5126c", "chat-messages-1-" + mid,
                N(ControlType.Group, "friend , 5:31 PM", "message__5126c cozyMessage__5126c", "",
                    G("", N(ControlType.Text, "", "", "message-timestamp-" + mid, T("5:31 PM"))),
                    G("hiddenVisually_b18fe2", T("Saturday, October 31, 2026 5:31 PM")),
                    N(ControlType.Group, "", "markup__75297 messageContent_c19a55", "message-content-" + mid, content)));
        private static MessageInfo Read(Node row) => DesktopDiscord.RowOf(row, new DesktopDiscord.RowRun());

        [Fact]
        public void A_timestamp_reads_its_words_and_takes_its_epoch_from_the_raw_text()
        {
            var m = Read(Row("201", N(ControlType.Group, "", "timestamp__75297", "", T("9 hours ago"))));
            Assert.Equal("9 hours ago", m.Text);
            var t = Assert.Single(m.Formats); Assert.Equal(("time", 0, 11, (long?)null), (t.Kind, t.At, t.Length, t.Epoch));
            Assert.True(Markdown.FromContent(m, "<t:1793403600:R>"));
            Assert.Equal((1793403600L, "R"), (t.Epoch.Value, t.Format));
            Assert.Equal("9 hours ago", m.Text);   // Discord's words stay
            Assert.False(Markdown.FromContent(m, "<t:1:R> <t:2:R>"));   // counts differ: nothing
        }

        [Fact]
        public void A_hidden_spoiler_is_a_placeholder_until_the_raw_text_names_it()
        {
            var m = Read(Row("202",
                N(ControlType.Button, "Spoiler", "obscured spoilerContent__299eb spoilerMarkdownContent__299eb hidden__299eb"),
                G("hiddenVisually_b18fe2", G("text-sm/normal_cf4812", T("Spoiler")))));
            Assert.Equal("", m.Text); Assert.Empty(m.Attachments);
            var s = Assert.Single(m.Formats); Assert.Equal(("spoiler", 0, 0), (s.Kind, s.At, s.Length));
            var parts = Markdown.Stylize(Emoji.Split(m.Text, null), m.Formats, m.Id);
            var p = Assert.Single(parts); Assert.Equal("", p.Text); Assert.True(p.Has(TextStyle.Spoiler));
            Assert.True(Markdown.FromContent(m, "||secret||"));
            Assert.Equal("secret", m.Text); Assert.Equal(6, s.Length);
            var m2 = Read(Row("203", T("say "), N(ControlType.Button, "Spoiler", "obscured spoilerContent__299eb hidden__299eb"), T(" now")));
            Assert.Equal("say  now", m2.Text);
            Assert.True(Markdown.FromContent(m2, null, new[] { "boo" }));   // the store's read of it
            Assert.Equal("say boo now", m2.Text); Assert.Equal("boo", m2.Text.Substring(m2.Formats[0].At, m2.Formats[0].Length));
        }

        [Fact]
        public void The_space_before_a_hidden_spoiler_at_the_end_stays()
        {
            // live: "and ||second||" read "and" + the hidden span, filled "andsecond"
            var m = Read(Row("207", T("and "), N(ControlType.Button, "Spoiler", "obscured spoilerContent__299eb hidden__299eb")));
            Assert.Equal("and ", m.Text);
            Assert.True(Markdown.FromContent(m, "and ||second||"));
            Assert.Equal("and second", m.Text);
        }

        [Fact]
        public void A_spoiler_hidden_again_keeps_the_text_one_reveal_read()
        {
            static MessageInfo Two(string first) => new MessageInfo { Id = "206", Text = "a " + first + " b ", Formats = new List<FormatSpan> {
                new FormatSpan { At = 2, Length = first.Length, Kind = "spoiler" }, new FormatSpan { At = 5 + first.Length, Length = 0, Kind = "spoiler" } } };
            var revealed = Two("boo"); var hidden = Two("");
            Assert.True(Markdown.SpoilersFrom(hidden, revealed));   // one of two revealed: that one fills, the other stays hidden
            Assert.Equal("a boo b ", hidden.Text);
            Assert.Equal(new[] { 3, 0 }, hidden.Formats.Select(f => f.Length));
            var other = Two(""); other.Text = "x  b ";
            Assert.False(Markdown.SpoilersFrom(other, revealed));   // other text around them: nothing

            var path = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "DiscordBridge.Tests", System.Guid.NewGuid().ToString("N") + ".db");
            using (var store = new CacheStore(path))
            {
                store.Upsert("@me/1", new[] { Two("boo") });
                store.Upsert("@me/1", new[] { Two("") });   // Discord re-rendered the row: hidden again
                Assert.Equal("a boo b ", store.Message("206").Text);
            }
        }

        [Fact]
        public void A_revealed_spoiler_keeps_obscured_and_shows_its_text()
        {
            // as Discord Desktop showed it live after a click: `hidden_` gone, `obscured` kept, the text inside
            var m = Read(Row("205", T("say "), G("obscured spoilerContent__299eb spoilerMarkdownContent__299eb", G("obscuredTextContentInner__299eb", T("boo"))), T(" now")));
            Assert.Equal("say boo now", m.Text);
            var s = Assert.Single(m.Formats); Assert.Equal(("spoiler", 4, 3), (s.Kind, s.At, s.Length));
        }

        [Fact]
        public void Headings_and_items_drop_the_screen_reader_comma()
        {
            // as Discord Desktop showed them live: the hidden span's "," a classless Text leaf, last in the heading / the item
            var h = N(ControlType.Text, "h1 ,", "", "", T("h1"), T(","));
            h.Level = 1;
            var m = Read(Row("204", h, N(ControlType.List, "", "", "",
                N(ControlType.ListItem, "a,", "", "", T("• "), T("a"), T(",")),
                N(ControlType.ListItem, "b,", "", "", T("• "), T("b"), T(",")))));
            Assert.Equal("h1\na\nb", m.Text);
            Assert.Equal(new[] { "h:h1", "li:a", "li:b" }, m.Formats.Select(f => f.Kind + ":" + m.Text.Substring(f.At, f.Length)));
        }

        [Fact]
        public void The_edited_mark_is_no_text_with_or_without_its_class()
        {
            var classed = Read(Row("205", T("edited x"), G("timestamp_c19a55", N(ControlType.Text, "", "", "", T("(edited)")), G("hiddenVisually_b18fe2", T("Saturday")))));
            Assert.Equal("edited x", classed.Text); Assert.Null(classed.Formats);
            var bare = N(ControlType.Group, "", "", "", N(ControlType.Text, "", "", "", T("(edited)"))); bare.Control = true;
            var m = Read(Row("206", T("edited x "), bare));
            Assert.Equal("edited x", m.Text);
        }

        /// <summary>`**b** *i* __u__ ~~s~~ `c`` as Discord Desktop showed it live: <u> a bare Text leaf beside the space runs (role description) — undecided, IA2 names it; plain text alone stays decided.</summary>
        [Fact]
        public void A_flattened_inline_wrapper_leaves_the_row_undecided()
        {
            Node R(string role, string cls, params Node[] kids) { var n = N(ControlType.Text, "", cls, "", kids); n.Role = role; return n; }
            Node D(string text) { var t = T(text); t.Role = "description"; return t; }
            var m = Read(Row("209", R("strong", "", D("b")), D(" "), R("emphasis", "", D("i")), D(" "), D("u"), D(" "), R("deletion", "", D("s")), D(" "), R("code", "inline", D("c"))));
            Assert.Equal("b i u s c", m.Text);
            Assert.True(m.FormatsUnsure);
            Assert.Equal(new[] { "b:b", "i:i", "s:s", "code:c" }, m.Formats.Select(f => f.Kind + ":" + m.Text.Substring(f.At, f.Length)));
            Assert.False(Read(Row("210", D("just words"))).FormatsUnsure);
            Assert.False(Read(Row("211", D("hi "), N(ControlType.Button, "@friend", "mention wrapper_f61d60 interactive"), D(" there"))).FormatsUnsure);
        }

        [Fact]
        public void Desktop_confirmations_compare_visible_words_a_hidden_spoiler_aside()
        {
            Assert.True(Markdown.SameText("**x** *y* ~~z~~ `c` ||s|| > q", "x y z c  > q"));
            Assert.True(Markdown.SameText("**edited** _x_", "edited x"));
            Assert.False(Markdown.SameText("**edited** _x_", "edited y"));
        }

        // ---------- IA2, as the media read sees the same rows (SnapIa: tags, classes, text leaves)
        /// <summary>A recorded IA2 dump ("rNN 'name' [box] key:value;…", two spaces per level) → IaNode tree.</summary>
        private static IaNode Ia(params string[] lines)
        {
            var root = new IaNode(); var stack = new List<(int depth, IaNode n)> { (-1, root) };
            foreach (var line in lines)
            {
                var depth = (line.Length - line.TrimStart().Length) / 2;
                var m = Regex.Match(line.Trim(), @"^r(\d+) '(.*?)' \[[^\]]*\]\s*(.*)$");
                var n = new IaNode { Role = int.Parse(m.Groups[1].Value), Name = m.Groups[2].Value };
                foreach (var kv in m.Groups[3].Value.Split(';').Where(x => x.Contains(':'))) { var i = kv.IndexOf(':'); n.At[kv.Substring(0, i)] = kv.Substring(i + 1); }
                while (stack[stack.Count - 1].depth >= depth) stack.RemoveAt(stack.Count - 1);
                stack[stack.Count - 1].n.Kids.Add(n); stack.Add((depth, n));
            }
            return root.Kids[0];
        }

        /// <summary>
        /// `**b** *i* __u__ ~~s~~ `c`` as IA2 showed it live: no `u` element (Chromium prunes it), the run's text style says underline
        /// (`text-underline` from IAccessibleText, set by the media read); laid onto the undecided UIA row, every style is there.
        /// </summary>
        [Fact]
        public void Ia2_underline_comes_from_the_runs_text_style()
        {
            var row = Ia(
                "r34 '' [1,1,1,1] tag:li;class:messageListItem__5126c;id:chat-messages-1-212",
                "  r15 'friend , b i u s c , 6:56 PM' [1,1,1,1] tag:div;xml-roles:article;class:message__5126c cozyMessage__5126c",
                "    r20 '' [1,1,1,1] tag:div;class:markup__75297 messageContent_c19a55;id:message-content-212",
                "      r42 '' [1,1,1,1] tag:strong",
                "        r41 'b' [1,1,1,1] name-from:contents",
                "      r41 ' ' [1,1,1,1] name-from:contents",
                "      r42 '' [1,1,1,1] tag:em",
                "        r41 'i' [1,1,1,1] name-from:contents",
                "      r41 ' ' [1,1,1,1] name-from:contents",
                "      r41 'u' [1,1,1,1] name-from:contents;text-underline:1",
                "      r41 ' ' [1,1,1,1] name-from:contents",
                "      r20 '' [1,1,1,1] tag:s",
                "        r41 's' [1,1,1,1] name-from:contents",
                "      r41 ' ' [1,1,1,1] name-from:contents",
                "      r42 '' [1,1,1,1] tag:code;class:inline",
                "        r41 'c' [1,1,1,1] name-from:contents");
            var media = RowMedia.Of(row, "212");
            var m = new MessageInfo { Id = "212", Text = "b i u s c", FormatsUnsure = true,
                                      Formats = new List<FormatSpan> { new FormatSpan { At = 0, Length = 1, Kind = "b" }, new FormatSpan { At = 2, Length = 1, Kind = "i" } } };
            media.ApplyTo(m);
            Assert.Equal(new[] { "b:b", "i:i", "u:u", "s:s", "code:c" }, m.Formats.Select(f => f.Kind + ":" + m.Text.Substring(f.At, f.Length)));
            Assert.False(m.FormatsUnsure);
        }

        [Fact]
        public void Ia2_reads_the_recorded_timestamp_and_hidden_spoiler()
        {
            var time = Ia(
                "r34 '' [1,1,1,1] tag:li;class:messageListItem__5126c;id:chat-messages-1-207",
                "  r15 'friend , 9 hours ago , 5:31 PM' [1,1,1,1] tag:div;xml-roles:article;class:message__5126c cozyMessage__5126c",
                "    r20 '' [1,1,1,1] tag:span",
                "      r20 '' [1,1,1,1] tag:time;datetime:2026-10-31T21:31:33.073Z;id:message-timestamp-207",
                "        r41 '5:31 PM' [1,1,1,1] name-from:contents",
                "    r20 '' [1,1,1,1] tag:span;class:hiddenVisually_b18fe2",
                "      r41 'Saturday, October 31, 2026 5:31 PM' [1,1,1,1] name-from:contents",
                "    r20 '' [1,1,1,1] tag:div;class:markup__75297 messageContent_c19a55;id:message-content-207",
                "      r20 '' [1,1,1,1] tag:span;class:timestamp__75297",
                "        r41 '9 hours ago' [1,1,1,1] name-from:contents");
            var media = RowMedia.Of(time, "207");
            Assert.Equal("9 hours ago", media.FormatText); Assert.Equal("time", Assert.Single(media.Formats).Kind);

            var spoiler = Ia(
                "r34 '' [1,1,1,1] tag:li;class:messageListItem__5126c;id:chat-messages-1-208",
                "  r15 'friend , Spoiler Spoiler , 5:31 PM' [1,1,1,1] tag:div;xml-roles:article;class:message__5126c cozyMessage__5126c",
                "    r20 '' [1,1,1,1] tag:div;class:markup__75297 messageContent_c19a55;id:message-content-208",
                "      r43 'Spoiler' [1,1,1,1] tag:span;xml-roles:button;name-from:attribute;class:obscured spoilerContent__299eb spoilerMarkdownContent__299eb hidden__299eb",
                "      r20 '' [1,1,1,1] tag:span;class:hiddenVisually_b18fe2",
                "        r20 '' [1,1,1,1] tag:div;class:text-sm/normal_cf4812",
                "          r41 'Spoiler' [1,1,1,1] name-from:contents");
            var sm = RowMedia.Of(spoiler, "208");
            Assert.Equal("", sm.FormatText); var s = Assert.Single(sm.Formats); Assert.Equal(("spoiler", 0), (s.Kind, s.Length));
            // an unsure row keeps its placeholder through the IA2 read
            var row = new MessageInfo { Id = "208", Text = "", FormatsUnsure = true };
            sm.ApplyTo(row); Assert.Equal("spoiler", Assert.Single(row.Formats).Kind);
        }
    }
}

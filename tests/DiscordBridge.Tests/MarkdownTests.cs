using System.Collections.Generic;
using System.Linq;
using Xunit;

namespace DiscordBridge.Tests
{
    /// <summary>Discord's Markdown over raw text (ComposeBox, the HTTP cache's message content) and spans onto parts.</summary>
    public class MarkdownTests
    {
        /// <summary>Each span as "kind[n]:covered text", markers left out, in order.</summary>
        private static string Spans(string text) =>
            string.Join(" ", Markdown.Parse(text).Where(s => s.Kind != "mark").Select(s => s.Kind + (s.N != 0 ? s.N.ToString() : "") + (s.Depth > 1 ? "/" + s.Depth : "") + (s.Lang != null ? "(" + s.Lang + ")" : "") + ":" + text.Substring(s.At, s.Length).Replace("\n", "\\n")));
        /// <summary>The markers alone, joined by '|'.</summary>
        private static string Marks(string text) => string.Join("|", Markdown.Parse(text).Where(s => s.Kind == "mark").Select(s => text.Substring(s.At, s.Length).Replace("\n", "\\n")));

        [Theory]
        [InlineData("**bold**", "b:bold")]
        [InlineData("*it* and _it_", "i:it i:it")]
        [InlineData("__under__ ~~gone~~ ||secret||", "u:under s:gone spoiler:secret")]
        [InlineData("***both***", "b:*both* i:both")]
        [InlineData("**a *b* c**", "b:a *b* c i:b")]
        [InlineData("snake_case_name", "")]
        [InlineData("a * not italic *", "")]
        [InlineData("`**not bold**`", "code:**not bold**")]
        [InlineData("``a ` b``", "code:a ` b")]
        [InlineData(@"\*plain\*", "")]
        [InlineData("<:big_smile:123456789012345678> and <@123456789012345678>", "")]
        [InlineData("https://example.com/a_b_c_ end", "")]
        [InlineData("**open", "")]
        public void Inline_rules(string text, string expected) => Assert.Equal(expected, Spans(text));

        [Theory]
        [InlineData("# One\n## Two\n### Three\n#### none", "h1:One h2:Two h3:Three")]
        [InlineData("#nospace", "")]
        [InlineData("-# small print", "sub:small print")]
        [InlineData("> quoted\n> again\nafter", "quote:quoted\\n quote:again\\n")]
        [InlineData("a\n>>> rest\nof it", "quote:rest\\nof it")]
        [InlineData("- one\n- two\n  - nested", "li:one li:two li/2:nested")]
        [InlineData("1. a\n1. b\n5. c", "li1:a li2:b li3:c")]
        [InlineData("text - not a list", "")]
        [InlineData("> # quoted heading", "quote:# quoted heading h1:quoted heading")]
        public void Line_rules(string text, string expected) => Assert.Equal(expected, Spans(text));

        [Fact]
        public void Code_blocks_hold_no_markdown_and_keep_their_language()
        {
            Assert.Equal("pre(cs):var **x** = 1;", Spans("```cs\nvar **x** = 1;\n```"));
            Assert.Equal("```cs\\n|\\n```", Marks("```cs\nvar **x** = 1;\n```"));
            Assert.Equal("b:a pre:code", Spans("**a** ```code```"));
            Assert.Equal("", Spans("``` never closed **x"));
        }

        [Fact]
        public void Timestamps_keep_their_epoch_and_style()
        {
            var s = Markdown.Parse("at <t:1793451600:R> and <t:1793451600>").Where(x => x.Kind == "time").ToList();
            Assert.Equal(2, s.Count);
            Assert.Equal((1793451600L, "R"), (s[0].Epoch.Value, s[0].Format));
            Assert.Null(s[1].Format);
        }

        [Fact]
        public void Markers_are_exactly_the_syntax()
        {
            Assert.Equal("**|**", Marks("**bold**"));
            Assert.Equal("> |# ", Marks("> # h"));
            Assert.Equal("- |  - ", Marks("- a\n  - b"));
            Assert.Equal(@"\", Marks(@"\*x"));
        }

        [Fact]
        public void Stylize_cuts_runs_at_span_edges_and_keeps_the_text()
        {
            var text = "say **hi** 😀 ||boo|| - x";
            var parts = Markdown.Stylize(Emoji.Split(text, null), Markdown.Parse(text), "42");
            Assert.Equal(text, string.Concat(parts.Select(p => p.Text)));
            Assert.True(parts.Single(p => p.Text == "hi").Has(TextStyle.Bold));
            Assert.Equal(2, parts.Count(p => p.Text == "**" && p.Has(TextStyle.Marker)));
            var boo = parts.Single(p => p.Text == "boo"); Assert.True(boo.Has(TextStyle.Spoiler)); Assert.Equal("42|0", boo.SpoilerKey);
            Assert.True(parts.Single(p => p.IsEmoji).Style == TextStyle.None);
        }

        [Fact]
        public void A_list_item_marks_its_first_part_with_discords_bullet_or_number()
        {
            var text = "1. **a** b\n2. c\n- d";
            var parts = Markdown.Stylize(Emoji.Split(text, null), Markdown.Parse(text));
            Assert.Equal(new[] { "1.", "2.", "•" }, parts.Where(p => p.ListMarker != null).Select(p => p.ListMarker));
            Assert.Equal("**", parts.First(p => p.ListMarker == "1.").Text);   // the item starts at its bold marker: a message hides that, never the bullet
            Assert.True(parts.Where(p => !p.Has(TextStyle.Marker) && p.Text.Trim().Length > 0).All(p => p.Has(TextStyle.ListItem)));
        }

        [Fact]
        public void Reader_spans_style_links_and_emoji_too()
        {
            var parts = Markdown.Stylize(TextPart.Linkify(Emoji.Split("see docs 😀", null), new[] { new LinkInfo { Text = "docs", Url = "https://x.test" } }),
                new[] { new FormatSpan { At = 0, Length = 11, Kind = "b" } });
            Assert.True(parts.All(p => p.Has(TextStyle.Bold)));
            Assert.Equal("https://x.test", parts.Single(p => p.Text == "docs").LinkUrl);
        }

        [Fact]
        public void Time_text_follows_discords_styles_in_the_given_culture()
        {
            var en = System.Globalization.CultureInfo.GetCultureInfo("en-US");
            var epoch = new System.DateTimeOffset(new System.DateTime(2026, 10, 31, 15, 0, 0, System.DateTimeKind.Local)).ToUnixTimeSeconds();
            Assert.Equal("3:00 PM", Markdown.TimeText(epoch, "t", en));
            Assert.Equal("October 31, 2026", Markdown.TimeText(epoch, "D", en));
            Assert.Equal("October 31, 2026 3:00 PM", Markdown.TimeText(epoch, null, en));
            Assert.Equal("Saturday, October 31, 2026 3:00 PM", Markdown.TimeText(epoch, "F", en));
        }

        /// <summary>Canonical Markdown comes back exactly from what Discord shows of it; Serialize ∘ Visible keeps the Shape of anything.</summary>
        [Theory]
        [InlineData("**bold** *it* __under__ ~~gone~~ `code` ||boo||")]
        [InlineData("***both*** and **a *b* c**")]
        [InlineData("# One\n## Two\n### Three\n-# small")]
        [InlineData("> quoted **line**\n> two\nafter")]
        [InlineData("- one\n- two\n  - nested\n1. first\n2. second")]
        [InlineData("```cs\nvar x = 1;\n```")]
        [InlineData("at <t:1793451600:R> ok")]
        [InlineData("``a ` b``")]
        public void Canonical_markdown_round_trips_exactly(string raw)
        {
            var v = Markdown.Visible(raw);
            var back = Markdown.Serialize(v.text, v.formats);
            Assert.Equal(raw, back);
            Assert.Equal(Markdown.Shape(raw, Markdown.Parse(raw)), Markdown.Shape(back, Markdown.Parse(back)));
        }

        [Theory]
        [InlineData("_it_ and ~~s~~ and 1. a\n5. b")]
        [InlineData("> # quoted heading\n>>> rest\nof it")]
        [InlineData(@"2\*3\*4 snake\_case \# not")]
        public void Any_markdown_keeps_its_shape_through_serialize(string raw)
        {
            var v = Markdown.Visible(raw);
            var back = Markdown.Serialize(v.text, v.formats);
            Assert.Equal(Markdown.Shape(raw, Markdown.Parse(raw)), Markdown.Shape(back, Markdown.Parse(back)));
        }

        /// <summary>A reader's spans (blocks end their line, a quote one span over its lines, an item holding its nested list) serialize to Markdown of the same shape.</summary>
        [Fact]
        public void Reader_spans_serialize_to_markdown_of_the_same_shape()
        {
            const string text = "Title\nsay hi\nq1\nq2\nthree\nfour\nsub\nvar y;\nend";
            int At(string s) => text.IndexOf(s, System.StringComparison.Ordinal);
            var f = new List<FormatSpan>
            {
                new FormatSpan { At = 0, Length = 5, Kind = "h", N = 2 }, new FormatSpan { At = 0, Length = 5, Kind = "u" },
                new FormatSpan { At = At("hi"), Length = 2, Kind = "b" }, new FormatSpan { At = At("q1"), Length = 5, Kind = "quote" },
                new FormatSpan { At = At("three"), Length = 5, Kind = "li", N = 3, Depth = 1 }, new FormatSpan { At = At("four"), Length = 8, Kind = "li", N = 4, Depth = 1 },
                new FormatSpan { At = At("sub"), Length = 3, Kind = "li", Depth = 2 }, new FormatSpan { At = At("var"), Length = 6, Kind = "pre", Lang = "cs" },
            };
            var md = Markdown.Serialize(text, f);
            Assert.Equal("## __Title__\nsay **hi**\n> q1\n> q2\n3. three\n4. four\n  - sub\n```cs\nvar y;\n```\nend", md);
            Assert.Equal(Markdown.Shape(text, f), Markdown.Shape(md, Markdown.Parse(md)));
            Assert.True(Markdown.Same(md, new MessageInfo { Text = text, Formats = f }));
            Assert.False(Markdown.Same("## Title\nsay hi", new MessageInfo { Text = text, Formats = f }));
        }

        [Fact]
        public void Plain_text_that_reads_as_markdown_is_escaped()
        {
            Assert.Equal("plain words", Markdown.Serialize("plain words", null));
            var md = Markdown.Serialize("2*3*4 and a_b_ - x\n# no\n1. no", null);
            Assert.Equal("2*3*4 and a_b_ - x\n# no\n1. no", Markdown.Visible(md).text);
            Assert.Empty(Markdown.Visible(md).formats);
        }
    }
}

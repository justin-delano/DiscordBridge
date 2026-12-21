using System;
using System.Linq;
using System.Threading;
using System.Windows.Controls;
using System.Windows.Documents;
using Xunit;

namespace DiscordBridge.Tests
{
    public class EmojiTests
    {
        private static string Custom(string name) => name == "pog" ? Emoji.CustomUrl("123", false) : null;

        [Fact]
        public void The_desktop_picker_is_read_every_few_keys_and_every_third_key_where_sections_follow_each_other()
        {
            // live, Discord Desktop: ~10 rows rendered (2 above the viewport); a key scrolls one row, two across a header
            Assert.Equal(6, DesktopDiscord.EmojiReadEvery(10, 1));   // inside one long section (the sticky header only)
            Assert.Equal(3, DesktopDiscord.EmojiReadEvery(10, 2));   // a second header in view: 1-2-row sections lost a row at 6
            Assert.Equal(2, DesktopDiscord.EmojiReadEvery(6, 3));
            Assert.Equal(1, DesktopDiscord.EmojiReadEvery(3, 1));    // never less than every key
            Assert.Equal(1, DesktopDiscord.EmojiReadEvery(0, 0));
        }

        [Fact]
        public void The_web_picker_read_stops_at_the_first_standard_section_after_the_servers()
        {
            var rows = new System.Collections.Generic.Dictionary<string, int> { ["Frequently Used"] = 1, ["Hollow Knight"] = 2, ["Guitar"] = 36 };
            // the first section (pinned while scrolled through, standard emojis only) never ends the read
            Assert.False(DiscordActions.PastServerSections(rows, new[] { ("Frequently Used", false, 9, 0) }));
            Assert.False(DiscordActions.PastServerSections(rows, new[] { ("Guitar", true, 18, 18) }));
            rows["People"] = 46;
            Assert.False(DiscordActions.PastServerSections(rows, new[] { ("Guitar", true, 9, 9), ("People", false, 0, 0) }));   // its cells not rendered yet
            Assert.True(DiscordActions.PastServerSections(rows, new[] { ("Guitar", true, 9, 9), ("People", false, 9, 0) }));
            // a server header without the Nitro class still holds server emojis
            Assert.False(DiscordActions.PastServerSections(rows, new[] { ("People", false, 9, 3) }));
            Assert.False(DiscordActions.PastServerSections(new System.Collections.Generic.Dictionary<string, int>(), new[] { ("People", false, 9, 0) }));
        }

        [Fact]
        public void Picker_rows_no_read_saw_are_the_gaps_from_the_first_row_to_the_last()
        {
            Assert.Empty(DesktopDiscord.EmojiGapRows(new[] { 0, 1, 2, 3 }));
            Assert.Empty(DesktopDiscord.EmojiGapRows(new int[0]));
            Assert.Equal(new[] { 168 }, DesktopDiscord.EmojiGapRows(Enumerable.Range(0, 175).Where(r => r != 168).ToList()));
            Assert.Equal(new[] { 0, 1, 4 }, DesktopDiscord.EmojiGapRows(new[] { 2, 3, 5 }));   // rows before the first read count too
        }

        [Fact]
        public void A_reactions_tab_is_picked_by_its_emojis_id_or_characters_never_by_a_shared_name()
        {
            // live: one message's modal held two different custom emojis both named :lancerSpin:
            var tabs = new[] { ("👍", ":thumbsup:", (string)null), ("", ":lancerSpin:", "https://cdn.discordapp.com/emojis/1541077983815663626.webp?size=40"),
                               ("", ":lancerSpin:", "https://cdn.discordapp.com/emojis/1540821022666661908.webp?size=40"), ("", ":grub:", "https://cdn.discordapp.com/emojis/111111111111111111.webp") }.ToList();
            Assert.Equal("<:lancerSpin:1540821022666661908>", Emoji.Identity("lancerSpin", "https://cdn.discordapp.com/emojis/1540821022666661908.webp?size=40"));
            Assert.Equal("<a:x:1540821022666661908>", Emoji.Identity(":x:", "https://cdn.discordapp.com/emojis/1540821022666661908.gif"));
            Assert.Equal("👍", Emoji.Identity("👍", Emoji.ImageOf("👍", null)));   // a standard emoji: its characters
            Assert.Equal(2, Emoji.PickTab(tabs, "<:lancerSpin:1540821022666661908>"));
            Assert.Equal(1, Emoji.PickTab(tabs, "<a:lancerSpin:1541077983815663626>"));
            Assert.Equal(-1, Emoji.PickTab(tabs, "lancerSpin"));                       // the name alone: two tabs, none picked
            Assert.Equal(3, Emoji.PickTab(tabs, ":grub:"));                            // a name only one custom tab has
            Assert.Equal(0, Emoji.PickTab(tabs, "👍️")); Assert.Equal(0, Emoji.PickTab(tabs, null));
            Assert.Equal(-1, Emoji.PickTab(tabs, "thumbsup"));                        // a standard emoji is its character, not its :code:
        }

        [Fact]
        public void Standard_emoji_become_twemoji_images_by_twemojis_file_names()
        {
            Assert.Equal("1f600", Emoji.FileName("😀"));
            Assert.Equal("2764", Emoji.FileName("❤️"));                                  // FE0F dropped without a ZWJ
            Assert.Equal("1f468-200d-1f469-200d-1f467", Emoji.FileName("👨‍👩‍👧"));
            Assert.Equal("1f44d-1f3fd", Emoji.FileName("👍🏽"));
            Assert.Equal("1f1fa-1f1f8", Emoji.FileName("🇺🇸"));
            Assert.Equal("23-20e3", Emoji.FileName("#️⃣"));
            Assert.Equal(Emoji.TwemojiBase + "1f600.png", Emoji.ImageOf("😀", Custom));
        }

        [Fact]
        public void Links_mark_their_shown_text_in_order_and_an_unfound_link_stays_text()
        {
            var text = "see docs and docs 👍 here https://x.io/a";
            var links = new[] { new LinkInfo { Text = "docs", Url = "https://a/1" }, new LinkInfo { Text = "docs 👍", Url = "https://a/2" },
                                new LinkInfo { Text = "missing", Url = "https://a/3" }, new LinkInfo { Text = "https://x.io/a", Url = "https://x.io/a" } };
            var parts = TextPart.Linkify(Emoji.Split(text, null), links);
            Assert.Equal(text, string.Concat(parts.Select(p => p.Text)));
            Assert.Equal(new[] { "docs", "docs ", "👍", "https://x.io/a" }, parts.Where(p => p.IsLink).Select(p => p.Text));
            Assert.Equal(new[] { "https://a/1", "https://a/2", "https://a/2", "https://x.io/a" }, parts.Where(p => p.IsLink).Select(p => p.LinkUrl));
            Assert.True(parts.Single(p => p.Text == "👍").IsEmoji);
            Assert.Equal("link.open:https://a/1", parts.First(p => p.IsLink).OpenCommand);
            Assert.Same(parts, TextPart.Linkify(parts, new LinkInfo[0]));
            // a channel-mention chip (no href): pressed in Discord by its position among the message's chips
            var chip = TextPart.Linkify(Emoji.Split("see #jdd2 › 💬", null), new[] { new LinkInfo { Text = "#jdd2 › 💬", Mention = 0 } }, "77");
            Assert.Equal(new[] { "link.mention:77|0", "link.mention:77|0" }, chip.Where(p => p.IsLink).Select(p => p.OpenCommand));
            Assert.Null(chip.First(p => p.IsLink).LinkUrl);
            Assert.DoesNotContain(TextPart.Linkify(Emoji.Split("#jdd2", null), new[] { new LinkInfo { Text = "#jdd2", Mention = 0 } }), p => p.IsLink);   // no message id: inert
        }

        [Fact]
        public void Message_box_text_splits_server_emoji_markup_and_standard_emoji_and_gives_the_text_back()
        {
            var text = "hi 👍 <:pog:123456789012345678> and <a:dance:223456789012345678>!";
            var parts = Emoji.SplitMarkup(text);
            Assert.Equal(text, string.Concat(parts.Select(p => p.Text)));
            Assert.Equal(new[] { "👍", "<:pog:123456789012345678>", "<a:dance:223456789012345678>" }, parts.Where(p => p.IsEmoji).Select(p => p.Text));
            Assert.Equal(Emoji.CustomUrl("123456789012345678", false), parts.First(p => p.Text.StartsWith("<:")).ImageUrl);
            Assert.Empty(Emoji.SplitMarkup(":pog: <@123456789012345678>").Where(p => p.IsEmoji));     // a bare :name: and a mention stay text
        }

        [Fact]
        public void RichText_draws_emoji_as_images_sized_to_the_font_and_leaves_plain_text_plain()
        {
            Exception err = null;
            var t = new Thread(() =>
            {
                try
                {
                    var tb = new TextBlock { FontSize = 16 };
                    BridgeElements.SetRichText(tb, "general");
                    Assert.Equal("general", tb.Text); Assert.Empty(tb.Inlines.OfType<InlineUIContainer>());
                    BridgeElements.SetRichText(tb, "🎮 Guild <a:kek:123456789012345678> :pog:");   // a :name: in a name stays text
                    var images = tb.Inlines.OfType<InlineUIContainer>().Select(c => (Image)c.Child).ToList();
                    Assert.Equal(new[] { "🎮", "<a:kek:123456789012345678>" }, images.Select(i => (string)i.ToolTip));
                    Assert.Equal(20, images[0].Width);                                                    // 1.25 em, following the font
                    tb.FontSize = 24; Assert.Equal(30, images[0].Width);
                    Assert.Contains(tb.Inlines.OfType<Run>(), r => r.Text.Contains(":pog:"));
                    BridgeElements.SetRichText(tb, new MessageInfo { Text = "a :pog:", Parts = Emoji.Split("a :pog:", Custom) });   // parts the view-model resolved draw as they are
                    Assert.Single(tb.Inlines.OfType<InlineUIContainer>());
                    BridgeElements.SetRichText(tb, null); Assert.Equal("", tb.Text);
                }
                catch (Exception e) { err = e; }
            });
            t.SetApartmentState(ApartmentState.STA); t.Start(); t.Join();
            if (err != null) throw new Exception(err.Message, err);
        }

        [Fact]
        public void ComposeBox_draws_emoji_as_images_and_keeps_compose_text_and_caret_exact()
        {
            Exception err = null;
            var t = new Thread(() =>
            {
                try
                {
                    var vm = new BridgeViewModel(new FakeBackend { Name = "web" }, new FakeBackend { Name = "desktop" }, null, null) { Mode = BridgeViewModel.BackendMode.Web };
                    var box = new BridgeElements.ComposeBoxElement(ElementCatalog.Find("ComposeBox"), vm);
                    var rtb = (RichTextBox)((Grid)box.Content).Children[0];
                    vm.ComposeText = "a 👍 b <:pog:123456789012345678> c"; vm.ComposeCaret = vm.ComposeText.Length;
                    var images = rtb.Document.Blocks.OfType<Paragraph>().SelectMany(p => p.Inlines.OfType<InlineUIContainer>()).ToList();
                    Assert.Equal(new[] { "👍", "<:pog:123456789012345678>" }, images.Select(i => (string)i.Tag));
                    rtb.CaretPosition = images[1].ElementEnd;                                            // after the server emoji
                    Assert.Equal("a 👍 b <:pog:123456789012345678>".Length, vm.ComposeCaret);
                    rtb.CaretPosition.InsertTextInRun("x");                                              // typing goes to the VM as text
                    Assert.Equal("a 👍 b <:pog:123456789012345678>x c", vm.ComposeText);
                    vm.ComposeText = ""; Assert.Equal("", new TextRange(rtb.Document.ContentStart, rtb.Document.ContentEnd).Text.Trim());
                }
                catch (Exception e) { err = e; }
            });
            t.SetApartmentState(ApartmentState.STA); t.Start(); t.Join();
            if (err != null) throw new Exception(err.Message, err);
        }

        [Fact]
        public void Text_splits_into_runs_and_emoji_and_leaves_text_symbols_alone()
        {
            var parts = Emoji.Split("hi 👍🏽 and ❤️, 1 + 2 © ▸ :pog: :nope:", Custom);
            Assert.Equal(new[] { "hi ", "👍🏽", " and ", "❤️", ", 1 + 2 © ▸ ", ":pog:", " :nope:" }, parts.Select(p => p.Text));
            Assert.Equal(new[] { false, true, false, true, false, true, false }, parts.Select(p => p.IsEmoji));
            Assert.Equal("https://cdn.discordapp.com/emojis/123.webp?size=48", parts[5].ImageUrl);
            Assert.Single(Emoji.Split("👨‍👩‍👧", null));                                 // one ZWJ family, one image
            Assert.Equal(Emoji.CustomUrl("123", false), Emoji.ImageOf(":pog:", Custom));
            Assert.Null(Emoji.ImageOf("nope", Custom));                                   // an unknown custom name stays text
        }

        [Fact]
        public void Custom_emoji_ids_come_from_the_image_address_only()
        {
            Assert.Equal("1536118525985554602", Emoji.CustomId("https://cdn.discordapp.com/emojis/1536118525985554602.webp?size=56", out var a)); Assert.False(a);
            Assert.Equal("1551794594759577700", Emoji.CustomId("https://cdn.discordapp.com/emojis/1551794594759577700.webp?size=56&animated=true", out a)); Assert.True(a);
            Assert.Equal("7", Emoji.CustomId("https://cdn.discordapp.com/emojis/7.gif", out a)); Assert.True(a);
            Assert.Null(Emoji.CustomId("https://discord.com/assets/8838f014a5d2ce59.svg", out a));                  // a standard emoji
            Assert.Null(Emoji.CustomId("https://cdn.discordapp.com/avatars/1/x.webp", out a));
            Assert.Null(Emoji.CustomId(null, out a));
        }

        [Fact]
        public void Ia2_attributes_unescape_and_split()
        {
            var at = Ia2.Parse(@"tag:img;class:emoji jumboable;src:https\://cdn.discordapp.com/emojis/1.webp?size=56&animated=true;x\;y:a\:b;empty:");
            Assert.Equal("img", at["tag"]);
            Assert.Equal("emoji jumboable", at["class"]);
            Assert.Equal("https://cdn.discordapp.com/emojis/1.webp?size=56&animated=true", at["src"]);
            Assert.Equal("a:b", at["x;y"]);
            Assert.Equal("", at["empty"]);
            Assert.Equal("https://media.discordapp.net/x.png?a=1", Ia2.Parse("src:https://media.discordapp.net/x.png?a=1;")["src"]);   // an unescaped ':' in a value stays
            Assert.True(Ia2.HasClass(at, "jumbo")); Assert.False(Ia2.HasClass(at, "lazyImg_"));
            Assert.Empty(Ia2.Parse(null));
        }
    }
}

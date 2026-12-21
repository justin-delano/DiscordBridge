using System.Linq;
using FlaUI.Core.Definitions;
using Xunit;
using Node = DiscordBridge.DesktopDiscord.Node;

namespace DiscordBridge.Tests
{
    /// <summary>Discord Desktop message rows as UIA's raw view showed them (generic containers are no control elements: the control view lifts their children).</summary>
    public class DesktopRowTests
    {
        private static Node N(ControlType type, string name = "", string cls = "", string id = "", params Node[] kids) =>
            new Node { Type = type, Name = name, Class = cls, Id = id, Control = type != ControlType.Group || name.Length > 0 || cls.StartsWith("message_"), Raw = kids.ToList() };
        private static Node G(string cls, params Node[] kids) => N(ControlType.Group, "", cls, "", kids);
        private static Node T(string text) => N(ControlType.Text, text);
        private static Node Bold(string text) { var b = N(ControlType.Text, "", "", "", T(text)); b.Role = "strong"; return b; }
        private static Node Hidden(string text) => G("hiddenVisually_b18fe2", T(text));
        private static Node Header(string mid, string author) =>
            N(ControlType.Text, author + " 2:06 PM", "header_c19a55", "",
                N(ControlType.Group, "", "headerText_c19a55", "message-username-" + mid, N(ControlType.Button, author, "username_c19a55 clickable_c19a55")),
                G("timestamp_c19a55 timestampInline_c19a55", G("", N(ControlType.Text, "", "", "message-timestamp-" + mid, T("2:06 PM"))), Hidden("Saturday, October 31, 2026 2:06 PM")));
        private static Node Row(string mid, params Node[] message) =>
            N(ControlType.ListItem, "", "messageListItem__5126c", "chat-messages-10-" + mid, N(ControlType.Group, "", "message__5126c cozyMessage__5126c", "", message));
        private static Node Content(string mid, params Node[] kids) => N(ControlType.Group, "", "markup__75297 messageContent_c19a55", "message-content-" + mid, kids);
        private static Node Accessories(string mid, params Node[] kids) => N(ControlType.Group, "", "container_b7e1cb", "message-accessories-" + mid, kids);
        private static Node Image() =>
            G("mosaicItem__6c706 mosaicItemMediaMosaic__6c706", G("imageWrapper_af017a lazyImgContainer_f4758a", N(ControlType.Button, "Image", "clickableWrapper_af017a", "", N(ControlType.Image, "Image", "lazyImg_f4758a"))),
                G("hoverButtonGroup__06ab4", N(ControlType.Button, "Modify Attachment", "hoverButton__06ab4"), Hidden("Modify Attachment"), N(ControlType.Button, "Delete", "hoverButton__06ab4"), Hidden("Delete")),
                G("sizer__06ab4"));

        /// <summary>Own message: text, a mention chip, two images with their hover buttons and a text file's preview; only the content is text.</summary>
        [Fact]
        public void Text_is_the_rows_own_content_never_accessories_or_screen_reader_labels()
        {
            var li = Row("500", Header("500", "jdd2"),
                Content("500", T("dbtest attachments "), N(ControlType.Button, "@jdd", "mention wrapper_f61d60 interactive")),
                Accessories("500", Image(), Image(),
                    G("mosaicItem__6c706 mosaicItemMediaMosaic__6c706",
                        G("textContainer__4d95d collapsedTextContainer__4d95d", N(ControlType.Text, "", "hljs codeView__4d95d", "", T("DiscordBridge file card test\nline 2\n"))),
                        N(ControlType.Group, "Plaintext file preview controls", "footer__4d95d", "",
                            G("text-sm/normal_cf4812 fileName__4d95d", T("dbtest.txt")), Hidden("dbtest.txt (1 KB)"), G("text-xs/normal_cf4812", T("1 KB")),
                            N(ControlType.Button, "View whole file", "openFullPreviewSection__4d95d"), N(ControlType.Button, "Click to show more", "expandCollapseSection__4d95d")),
                        G("sizer__06ab4"))));
            var m = DesktopDiscord.RowOf(li, new DesktopDiscord.RowRun());
            Assert.Equal("dbtest attachments @jdd", m.Text);
            Assert.Equal(new[] { "image", "image", "file" }, m.Attachments.Select(a => a.Type));
            Assert.Equal(("dbtest.txt", "1 KB", "DiscordBridge file card test\nline 2\n"), (m.Attachments[2].Name, m.Attachments[2].Size, m.Attachments[2].Preview));
            Assert.Equal(3, m.AttachmentsShown);
            Assert.Equal(new[] { "user @jdd" }, m.RoleMentions.Select(r => r.ToString()));
        }

        /// <summary>Emoji in the text (live shape, Discord Desktop 1.0.9266): `emojiContainer_` Buttons named ":name:" or the character; a server emoji's
        /// name may hold digits (":IMG_9446:" was dropped) — the text reads as the web's.</summary>
        [Fact]
        public void A_custom_emoji_with_digits_stays_in_the_text()
        {
            Node Em(string name) => N(ControlType.Button, name, "emojiContainer__75abc emojiContainerClickable__75abc", "", N(ControlType.Image, name, "emoji"));
            var li = Row("700", Header("700", "jdd2"), Content("700", T("seed emoji "), Em(":IMG_9446:"), T(" "), Em("😀")));
            Assert.Equal("seed emoji :IMG_9446: 😀", DesktopDiscord.RowOf(li, new DesktopDiscord.RowRun()).Text);
        }

        /// <summary>A reply's preview (live shape, Discord Desktop 1.0.9266): the quote holds the quoted message's `message-content-&lt;id&gt;` → ReplyId,
        /// as the web reads it; the preview's words stay out of the text.</summary>
        [Fact]
        public void A_reply_names_the_quoted_message_by_id()
        {
            var preview = N(ControlType.Group, "jdd2 replied to jdd", "repliedMessage_c19a55", "message-reply-context-601",
                N(ControlType.Button, "Jump To Reply", "repliedMessageClickableSpine_c19a55"), N(ControlType.Image, "", "replyAvatar_c19a55 clickable_c19a55"),
                N(ControlType.Button, "jdd", "username_c19a55 clickable_c19a55"),
                N(ControlType.Button, "the original (edited)", "repliedTextPreview_c19a55 clickable_c19a55", "",
                    N(ControlType.Group, "", "repliedTextContent_c19a55 markup__75297 messageContent_c19a55", "message-content-600", T("the original"))));
            var m = DesktopDiscord.RowOf(Row("601", preview, Header("601", "jdd2"), Content("601", T("the answer"))), new DesktopDiscord.RowRun());
            Assert.Equal("600", m.ReplyId);
            Assert.Equal("the answer", m.Text);
            Assert.StartsWith("jdd: the original", m.ReplyTo);
        }

        /// <summary>An edited original (live shape, Discord Desktop 1.0.9273): the quote's label ends with "(edited)" and the edit's full date
        /// (screen-reader text); an attachment-only original is Discord's placeholder alone.</summary>
        [Fact]
        public void A_reply_quote_ends_before_the_edited_mark()
        {
            Node Preview(string mid, string label, params Node[] quoted) =>
                N(ControlType.Group, "jdd2 replied to jdd", "repliedMessage_2i8Bfm", "message-reply-context-" + mid,
                    N(ControlType.Button, "Jump To Reply", "repliedMessageClickableSpine_2i8Bfm"), N(ControlType.Image, "", "replyAvatar_2i8Bfm clickable_2i8Bfm"),
                    N(ControlType.Button, "jdd", "username_2i8Bfm clickable_2i8Bfm"), N(ControlType.Button, label, "repliedTextPreview_2i8Bfm clickable_2i8Bfm", "", quoted));
            var edited = Preview("611", "said (edited) twice  (edited)Saturday, December 19, 2026 12:23 PM",
                N(ControlType.Group, "", "repliedTextContent_2i8Bfm markup_ku1OHH messageContent_2i8Bfm", "message-content-610", T("said (edited) twice"), T(" "),
                    G("timestamp_2i8Bfm", G("", N(ControlType.Text, "", "", "", T("("), T("edited"), T(")"))), Hidden("Saturday, December 19, 2026 12:23 PM"))));
            Assert.Equal("jdd: said (edited) twice", DesktopDiscord.RowOf(Row("611", edited, Header("611", "jdd2"), Content("611", T("the answer"))), new DesktopDiscord.RowRun()).ReplyTo);
            var m = DesktopDiscord.RowOf(Row("621", Preview("621", "Click to see attachment"), Header("621", "jdd2"), Content("621", T("the answer"))), new DesktopDiscord.RowRun());
            Assert.Equal("jdd: Click to see attachment", m.ReplyTo);
        }

        /// <summary>The thread box under its starting message (live shape, Discord Desktop 1.0.9266): a thread with the row's id, never an attachment.
        /// Beside it an image still loading (its Button holds only `loadingOverlay_`).</summary>
        [Fact]
        public void A_thread_box_is_the_rows_thread()
        {
            Node Leaf(string text) { var t = T(text); t.Control = false; return t; }
            var box = N(ControlType.Button, "Thread Itching for Games 3... 1 Message ›", "container__9271d", "",
                Leaf("Thread"), Leaf("Itching for Games 3..."), G("cta__9271d text-sm/semibold__9271d", Leaf("1 Message ›")));
            box.Raw[2].Control = true;
            var loading = G("mosaicItem__6c706 mosaicItemMediaMosaic__6c706", G("imageWrapper_af017a lazyImgContainer_f4758a", N(ControlType.Button, "Image", "clickableWrapper_af017a", "", G("loadingOverlay_af017a"))));
            var li = Row("502", Header("502", "jdd2"), Content("502", T("free games")), Accessories("502", loading, box));
            var m = DesktopDiscord.RowOf(li, new DesktopDiscord.RowRun());
            Assert.Equal("free games", m.Text);
            Assert.Equal(new[] { ("image", "Image") }, m.Attachments.Select(a => (a.Type, a.Name)));   // an image still loading keeps its slot; the box is none
            Assert.Equal(("502", "Itching for Games 3...", "1 Message ›", "thread.open:502"), (m.Thread.Id, m.Thread.Name, m.Thread.Label, m.Thread.OpenCommand));
        }

        /// <summary>A sticker's tooltip ("Smile", "Click to learn more") is screen-reader text in the accessories; a row without content has no text.</summary>
        [Fact]
        public void A_stickers_tooltip_is_no_text()
        {
            var li = Row("501", Header("501", "jdd2"),
                Accessories("501", G("stickerContainer_abd7a8", N(ControlType.Button, "Sticker, Smile, Wumpus smiles", "clickableSticker_abd7a8", "", N(ControlType.Image, "Sticker, Smile, Wumpus smiles")),
                    G("hiddenVisually_b18fe2", G("tooltipEmojiName__0f481", T("Smile")), G("clickCTA__0f481", T("Click to learn more"))))));
            var m = DesktopDiscord.RowOf(li, new DesktopDiscord.RowRun());
            Assert.Equal("", m.Text);
            Assert.Empty(m.Attachments);                                                          // a sticker, not a URL-less attachment slot
            var s = Assert.Single(m.Stickers); Assert.Equal("Smile", s.Name); Assert.True(s.MediaMissing);   // a Lottie sticker: no image anywhere, its name
            var media = new RowMedia(); media.Stickers.Add(new StickerInfo { Url = "https://media.discordapp.net/stickers/5.png" });
            media.ApplyTo(m); Assert.Equal("https://media.discordapp.net/stickers/5.png", m.Stickers[0].Url);   // a PNG sticker's image from IA2, by position
        }

        /// <summary>
        /// A forward as Discord's bundle builds it (live structure **spike**): the row's own content empty, the forwarded message in its accessories
        /// (bar, "Forwarded" label, the snapshot's content under the same id, the snapshot's own accessories, the origin footer Button).
        /// </summary>
        [Fact]
        public void A_forward_reads_the_forwarded_text_without_its_chrome()
        {
            var li = Row("504", Header("504", "Phoenixy"), Content("504"),
                Accessories("504", G("container_aaaaaa", G("bar_aaaaaa"), G("body_aaaaaa",
                    G("header_aaaaaa", N(ControlType.Image, "", "icon_aaaaaa"), T("Forwarded")),
                    Content("504", T("We have "), Bold("one day"), T(" left on the mod jam!")),
                    Accessories("504", Image()),
                    N(ControlType.Button, "Forwarded from #mod-jam", "footer_aaaaaa", "", N(ControlType.Image, "", "icon_aaaaaa"), T("#mod-jam  •  10/27/2026"))))));
            var m = DesktopDiscord.RowOf(li, new DesktopDiscord.RowRun());
            Assert.True(m.IsForwarded);
            Assert.Equal("We have one day left on the mod jam!", m.Text);
            var f = Assert.Single(m.Formats); Assert.Equal(("b", "one day"), (f.Kind, m.Text.Substring(f.At, f.Length)));   // the forward goes through the formatting reader
            Assert.Equal(new[] { "image" }, m.Attachments.Select(a => a.Type));   // the forwarded image; the footer is no attachment
            Assert.False(DesktopDiscord.RowOf(Row("505", Header("505", "jdd2"), Content("505", T("plain"))), new DesktopDiscord.RowRun()).IsForwarded);
        }

        /// <summary>A message edited while shown (live read): "(edited)" as a classless Group > `time`, then the edit's date as screen-reader text.</summary>
        [Fact]
        public void The_edited_mark_before_the_edits_date_is_no_text()
        {
            var mark = N(ControlType.Group, "", "", "", N(ControlType.Text, "", "", "", T("("), T("edited"), T(")"))); mark.Control = true;
            var date = Hidden("Sunday, November 1, 2026 11:08 PM"); date.Raw[0].Control = true;
            var m = DesktopDiscord.RowOf(Row("506", Header("506", "jdd"), Content("506", T("first time user flow"), T(" "), mark, date)), new DesktopDiscord.RowRun());
            Assert.Equal("first time user flow", m.Text); Assert.True(m.Edited);
        }

        /// <summary>Discord's own inline editor open on a row: an Edit where the content was (**spike**: shape assumed from the plugin's own edits).</summary>
        [Fact]
        public void A_row_holding_Discords_editor_is_marked()
        {
            var li = Row("507", Header("507", "jdd"), G("channelTextArea_f75fb0", N(ControlType.Edit, "Edit message", "markup__75297 editor__1b31f slateTextArea_ec4baf")));
            Assert.True(DesktopDiscord.RowOf(li, new DesktopDiscord.RowRun()).InDiscordEdit);
            Assert.False(DesktopDiscord.RowOf(Row("508", Header("508", "jdd"), Content("508", T("plain"))), new DesktopDiscord.RowRun()).InDiscordEdit);
        }

        /// <summary>Screen-reader text inside the content (a hidden label) is no text either; the header's run carries to a grouped row.</summary>
        [Fact]
        public void Hidden_labels_inside_the_content_are_skipped()
        {
            var run = new DesktopDiscord.RowRun();
            DesktopDiscord.RowOf(Row("502", Header("502", "jdd2"), Content("502", T("first"))), run);
            var m = DesktopDiscord.RowOf(Row("503", G("timestampVisibleOnHover_c19a55", N(ControlType.Text, "", "", "message-timestamp-503", T("2:07 PM"))), Content("503", T("hi "), Hidden("label"), T("there"))), run);
            Assert.Equal("hi there", m.Text); Assert.Equal("jdd2", m.Author);
        }

        /// <summary>
        /// Markdown in the content (**spike**: Chromium's UIA mapping, no live read yet): a list (List / ListItem, Chromium's marker Text skipped) — its
        /// text was dropped before —, a quote, a code block, a spoiler Button (text, never an attachment), bold / a heading through AriaRole / HeadingLevel.
        /// </summary>
        [Fact]
        public void Markdown_blocks_and_list_items_are_text_with_formats()
        {
            var bold = N(ControlType.Text, "", "", "", T("loud")); bold.Role = "strong";
            var head = N(ControlType.Text, "Title"); head.Level = 2;
            var li = Row("504", Header("504", "jdd2"),
                Content("504", head, T("intro "), bold,
                    N(ControlType.List, "", "", "",
                        N(ControlType.ListItem, "", "", "", T("1. "), T("first")),
                        N(ControlType.ListItem, "", "", "", T("2. "), T("second"), N(ControlType.List, "", "", "", N(ControlType.ListItem, "", "", "", T("• "), T("inner"))))),
                    G("blockquoteContainer__75297", G("blockquoteDivider__75297"), G("", T("quoted"))),
                    G("", N(ControlType.Text, "", "hljs cs scrollbarGhostHairline_e0c1c1", "", T("var x;\n"))),
                    N(ControlType.Button, "Spoiler", "spoilerContent__299eb spoilerMarkdownContent__299eb", "", G("spoilerInnerContainer__299eb", T("boo"))),
                    G("timestamp_c19a55", N(ControlType.Text, "", "", "", G("edited_c19a55", T("(edited)"))))));
            var m = DesktopDiscord.RowOf(li, new DesktopDiscord.RowRun());
            Assert.Equal("Title\nintro loud\nfirst\nsecond\ninner\nquoted\nvar x;\nboo", m.Text);
            Assert.Empty(m.Attachments);
            string Of(string k) => string.Join("|", m.Formats.Where(f => f.Kind == k).Select(f => m.Text.Substring(f.At, f.Length) + (f.N != 0 ? "#" + f.N : "") + (f.Depth > 1 ? "/" + f.Depth : "") + (f.Lang != null ? ":" + f.Lang : "")));
            Assert.Equal("Title#2", Of("h")); Assert.Equal("loud", Of("b"));
            Assert.Equal("first#1|second\ninner#2|inner/2", Of("li"));
            Assert.Equal("quoted", Of("quote")); Assert.Equal("var x;:cs", Of("pre")); Assert.Equal("boo", Of("spoiler"));
        }
    }
}

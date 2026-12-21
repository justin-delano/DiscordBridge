using System.Collections.Generic;
using System.Linq;
using Xunit;

namespace DiscordBridge.Tests
{
    public class RowMediaTests
    {
        private static IaNode N(string attrs, int role = 20, string name = null, params IaNode[] kids) =>
            new IaNode { Role = role, Name = name, At = Ia2.Parse(attrs), Kids = kids.ToList() };
        private static IaNode Img(string src, string name = "Image", string cls = "lazyImg_f4758a") => N($"tag:img;class:{cls};src:{src.Replace(":", @"\:")}", 40, name);
        private static IaNode T(string text) => new IaNode { Role = 41, Name = text };

        /// <summary>A row as Discord Desktop's IA2 tree shows it: quote of another message, own text, accessories, pills.</summary>
        private static IaNode Row() =>
            N("tag:li;id:chat-messages-10-500", 34, null,
                N("tag:div;xml-roles:article", 15, null,
                    N("tag:div;class:repliedMessage_c19a55;id:message-reply-context-500", 20, null,
                        Img("https://cdn.discordapp.com/avatars/232256170952359936/994e16c17e2bfed98c35135d4827bf40.webp?size=20", "", "replyAvatar_c19a55 clickable_c19a55"),
                        N("tag:div;id:message-content-400", 20, null, Img("https://cdn.discordapp.com/emojis/9.webp?size=56", ":other:", "emoji"))),
                    N("tag:div;id:message-content-500", 20, null, T("hi "), Img("https://cdn.discordapp.com/emojis/1536118525985554602.webp?size=56", ":GrimmDespair:", "emoji")),
                    N("tag:div;id:message-accessories-500", 20, null,
                        Img("https://media.discordapp.net/attachments/10/7/a.png?ex=1&is=2&hm=3&=&format=webp&quality=lossless&width=400"),
                        Img("https://media.discordapp.net/stickers/8.webp?size=240", "Sticker, x, y", "pngImage__31fc2 stickerAsset__31fc2"),
                        N("tag:article;class:embedFull__623de", 15, null,
                            N("tag:div;class:embedProvider__623de", 20, null, new IaNode { Role = 30, Name = "YouTube", Value = "https://www.youtube.com/" }),
                            N("tag:div;class:embedTitle__623de", 20, null, new IaNode { Role = 30, Name = "Title", Value = "https://youtu.be/x", Kids = { T("Title") } }),
                            N("tag:div;class:embedVideo__623de embedMedia__623de", 20, null, Img("https://images-ext-1.discordapp.net/external/q/https/i.ytimg.com/x.jpg?format=webp&width=400")))),
                    N("tag:div;id:message-reactions-500", 20, null,
                        N("tag:div;class:reaction__23977", 20, null, Img("https://cdn.discordapp.com/emojis/1551794594759577700.webp?size=56&animated=true", ":HornetDance:", "emoji"), T("2")),
                        N("tag:div;class:reaction__23977", 20, null, Img("https://discord.com/assets/8838f014a5d2ce59.svg", "❤️", "emoji"), T("1")))));

        [Fact]
        public void A_rows_images_come_from_its_own_ids_only()
        {
            var media = RowMedia.Of(Row(), "500");
            Assert.Equal(new[] { "GrimmDespair" }, media.Emojis.Keys);                                  // the quote's :other: belongs to message 400
            Assert.Equal("https://media.discordapp.net/attachments/10/7/a.png?ex=1&is=2&hm=3&=", media.Images.Single().Url);
            Assert.Equal("https://media.discordapp.net/stickers/8.webp?size=240", media.Stickers.Single().Url);
            var e = media.Embeds.Single();
            Assert.Equal(("YouTube", "Title", "https://www.youtube.com/", "https://images-ext-1.discordapp.net/external/q/https/i.ytimg.com/x.jpg"), (e.Provider, e.Title, e.Url, e.ImageUrl));
            Assert.Equal(new[] { ":HornetDance:" }, media.Reactions.Keys);                                // a standard pill has no custom image
            Assert.Equal(("400", "https://cdn.discordapp.com/avatars/232256170952359936/994e16c17e2bfed98c35135d4827bf40.webp?size=64"), (media.ReplyId, media.ReplyAvatarUrl));
            Assert.Empty(media.Images.Where(i => i.Url.Contains("/avatars/")));                            // the quote's avatar is no attachment
        }

        /// <summary>A bot's card (PlayBot's shape): author line, title, description, the addon's icon as the small thumbnail at the right.</summary>
        [Fact]
        public void A_cards_author_thumbnail_and_description_are_read_apart_from_its_picture()
        {
            var row = N("tag:li;id:chat-messages-10-600", 34, null,
                N("tag:div;id:message-accessories-600", 20, null,
                    N("tag:article;class:embedFull__623de embed__623de", 15, null,
                        N("tag:div;class:embedAuthor__623de", 20, null,
                            Img("https://images-ext-1.discordapp.net/external/a/icon.png", "", "embedAuthorIcon__623de"),
                            N("tag:span;class:embedAuthorName__623de", 20, null, T("The Bearclaw"))),
                        N("tag:div;class:embedTitle__623de", 20, null, new IaNode { Role = 30, Name = "Addon", Value = "https://playnite.link/addons.html#x", At = Ia2.Parse("tag:a;class:embedTitleLink__623de"), Kids = { T("Addon") } }),
                        N("tag:div;class:embedDescription__623de", 20, null, T("Updated to 0.3.2")),
                        N("tag:a;class:embedThumbnail__623de", 20, null, Img("https://images-ext-1.discordapp.net/external/t/icon.png?width=80", "Image", "embedThumbnail__623de")))));
            var e = RowMedia.Of(row, "600").Embeds.Single();
            Assert.Equal(("The Bearclaw", "Addon", "Updated to 0.3.2", "https://playnite.link/addons.html#x"), (e.AuthorName, e.Title, e.Description, e.Url));
            Assert.Equal("https://images-ext-1.discordapp.net/external/a/icon.png", e.AuthorIconUrl);
            Assert.Equal("https://images-ext-1.discordapp.net/external/t/icon.png", e.ThumbnailUrl);
            Assert.True(string.IsNullOrEmpty(e.ImageUrl));                                                  // the thumbnail is no picture
            Assert.True(e.Card);
        }

        [Fact]
        public void Uia_slots_pair_with_images_and_stickers_in_order_or_not_at_all()
        {
            var media = RowMedia.Of(Row(), "500");
            var m = new MessageInfo { Id = "500", Text = "hi :GrimmDespair:", Attachments = { new AttachmentInfo { Type = "image", Name = "Image", Url = "" }, new AttachmentInfo { Type = "image", Name = "Image", Url = "" } },
                                      Reactions = { new ReactionInfo { Emoji = ":HornetDance:", Count = 2 }, new ReactionInfo { Emoji = "❤️", Count = 1 } } };
            media.ApplyTo(m);
            Assert.Equal(new[] { "https://media.discordapp.net/attachments/10/7/a.png?ex=1&is=2&hm=3&=" }, m.Attachments.Select(a => a.Url));   // the sticker's slot went
            Assert.Single(m.Stickers); Assert.Single(m.Embeds);
            Assert.Equal("https://cdn.discordapp.com/emojis/1551794594759577700.webp?size=56&animated=true", m.Reactions[0].ImageUrl);
            Assert.Null(m.Reactions[1].ImageUrl);
            Assert.Equal("https://cdn.discordapp.com/emojis/1536118525985554602.webp?size=56", m.EmojiUrls["GrimmDespair"]);

            var three = new MessageInfo { Id = "500", Attachments = Enumerable.Range(0, 3).Select(_ => new AttachmentInfo { Type = "image", Url = "" }).ToList() };
            media.ApplyTo(three);
            Assert.All(three.Attachments, a => Assert.Equal("", a.Url));                                   // three slots, two visuals: nothing paired
        }

        private static MessageInfo Stored() => new MessageInfo
        {
            Id = "500", Text = "hi :GrimmDespair:", ReplyTo = "@jdd: yo", ReplyId = "400", ReplyAvatarUrl = "https://cdn.discordapp.com/avatars/2/a.webp?size=64",
            Attachments = { new AttachmentInfo { Type = "file", Url = "https://cdn.discordapp.com/attachments/10/6/a.zip", Name = "a.zip" },
                            new AttachmentInfo { Type = "image", Url = "https://media.discordapp.net/attachments/10/7/a.png", Name = "a.png" } },
            Reactions = { new ReactionInfo { Emoji = ":HornetDance:", Count = 2, ImageUrl = "https://cdn.discordapp.com/emojis/155.webp?size=48" }, new ReactionInfo { Emoji = "❤️", Count = 1 } },
            EmojiUrls = new Dictionary<string, string> { ["GrimmDespair"] = "https://cdn.discordapp.com/emojis/153.webp?size=56" },
        };

        [Fact]
        public void A_complete_stored_row_gives_its_media_by_position()
        {
            var live = new MessageInfo
            {
                Id = "500", Text = "hi :GrimmDespair:", ReplyTo = "@jdd: yo",
                Attachments = { new AttachmentInfo { Type = "file", Url = "https://cdn.discordapp.com/attachments/10/6/a.zip" }, new AttachmentInfo { Type = "image", Url = "" } },
                Reactions = { new ReactionInfo { Emoji = ":HornetDance:", Count = 2 }, new ReactionInfo { Emoji = "❤️", Count = 1 } },
            };
            RowMedia.From(Stored()).ApplyTo(live);
            Assert.Equal("https://media.discordapp.net/attachments/10/7/a.png", live.Attachments[1].Url);       // the blank slot takes the stored one at its position
            Assert.Equal("https://cdn.discordapp.com/attachments/10/6/a.zip", live.Attachments[0].Url);
            Assert.Equal("https://cdn.discordapp.com/emojis/155.webp?size=48", live.Reactions[0].ImageUrl);
            Assert.Null(live.Reactions[1].ImageUrl);                                                            // a standard pill: the view-model's Twemoji
            Assert.Equal("https://cdn.discordapp.com/emojis/153.webp?size=56", live.EmojiUrls["GrimmDespair"]);
            Assert.Equal("400", live.ReplyId);
        }

        [Fact]
        public void A_stored_row_missing_any_image_gives_nothing()
        {
            var s = Stored(); s.Attachments[1].Url = ""; Assert.Null(RowMedia.From(s));
            s = Stored(); s.Reactions[0].ImageUrl = null; Assert.Null(RowMedia.From(s));
            s = Stored(); s.EmojiUrls = null; Assert.Null(RowMedia.From(s));
            s = Stored(); s.ReplyAvatarUrl = null; Assert.Null(RowMedia.From(s));
            s = Stored(); s.Embeds.Add(new EmbedInfo()); Assert.Null(RowMedia.From(s));                    // a slot stored unmarked: IA2 reads the row again
            s = Stored(); s.Embeds.Add(new EmbedInfo { Gifv = true }); Assert.NotNull(RowMedia.From(s));     // a known "GIF" IA2 cannot complete
            Assert.NotNull(RowMedia.From(Stored()));
        }

        /// <summary>A copy stored before Discord rendered its `inlineMediaEmbed_` (an unmarked "GIF") holds fewer embeds than the live row shows: IA2 reads it.</summary>
        [Fact]
        public void A_stored_row_holding_fewer_embeds_than_the_row_renders_is_read_again()
        {
            var s = Stored(); var n = s.Embeds.Count;
            Assert.NotNull(RowMedia.From(s, n));
            Assert.NotNull(RowMedia.From(s));                                                                   // a row not read from the app
            Assert.Null(RowMedia.From(s, n + 1));
            Assert.Null(RowMedia.From(new MessageInfo { Id = "1565824586518368266" }, 1));                    // stored with no embeds, the app renders one
        }

        /// <summary>A `data:` URL (Discord's placeholder, a video's poster while it loads) is never a media URL, on any tier or from the store.</summary>
        [Fact]
        public void A_data_url_is_never_a_media_url()
        {
            const string data = "data:image/png;base64,iVBORw0KGgoAAAANSUhEUgAAABsAAAAg";
            Assert.Equal("", new EmbedInfo { ImageUrl = data }.ImageUrl);
            Assert.Equal("", new EmbedInfo { VideoUrl = data }.VideoUrl);
            Assert.Equal("", new AttachmentInfo { Type = "image", Url = data }.Url);
            Assert.Equal("", new StickerInfo { Url = data }.Url);
            Assert.Equal("https://x/y.png", MediaUrls.Real("https://x/y.png"));
            var stored = Newtonsoft.Json.JsonConvert.DeserializeObject<MessageInfo>("{\"id\":\"1565739049170505909\",\"embeds\":[{\"title\":\"\",\"description\":\"\",\"url\":\"\",\"image\":\"" + data + "\"}]}");
            Assert.Equal("", stored.Embeds[0].ImageUrl);
            Assert.Null(RowMedia.From(stored));                                                                 // blank: IA2 reads the row again
            var placeholder = new IaNode { Role = 40, Name = "", At = new Dictionary<string, string> { ["tag"] = "img", ["class"] = "imagePlaceholder_af017a", ["src"] = data } };
            var row = N("tag:li;id:chat-messages-10-502", 34, null,
                N("tag:div;id:message-accessories-502", 20, null,
                    N("tag:div;class:inlineMediaEmbed__a1b2c", 20, null, placeholder, Img("https://images-ext-1.discordapp.net/external/q/https/x.png"))));
            Assert.Null(Ia2.Src(placeholder.At));
            Assert.Equal("https://images-ext-1.discordapp.net/external/q/https/x.png", RowMedia.Of(row, "502").Embeds.Single().ImageUrl);
        }

        /// <summary>
        /// A live "GIF" (gifv) as Discord Desktop's IA2 shows it: `inlineMediaEmbed_` > `imageContent_ embedVideo_` > `imageWrapper_` > a button > a
        /// `video` without src. Marked by the `embedVideo_` node, never by its localized names; an image link stays unmarked.
        /// </summary>
        [Fact]
        public void A_bare_video_embed_is_marked_gifv_without_media()
        {
            var row = N("tag:li;id:chat-messages-10-501", 34, null,
                N("tag:div;id:message-accessories-501", 20, null,
                    N("tag:div;class:inlineMediaEmbed__a1b2c", 20, null,
                        N("tag:div;class:imageContent__a1b2c embedVideo__a1b2c", 20, null,
                            N("tag:div;class:imageWrapper__a1b2c", 20, null, N("tag:div;xml-roles:button", 43, "GIF", N("tag:video", 20, "Unable to play media."))))),
                    N("tag:div;class:inlineMediaEmbed__a1b2c", 20, null, Img("https://images-ext-1.discordapp.net/external/q/https/x.png?format=webp", "Image", "lazyImg_f4758a"))));
            var media = RowMedia.Of(row, "501");
            Assert.Equal(2, media.Embeds.Count);
            var gif = media.Embeds[0];
            Assert.True(gif.Gifv && gif.MediaMissing && gif.Drawn, "a GIF without a poster draws its placeholder");
            Assert.True(gif.Inline && media.Embeds[1].Inline, "both are bare media");
            Assert.False(media.Embeds[1].Gifv); Assert.False(media.Embeds[1].MediaMissing); Assert.Equal(MediaKind.Image, media.Embeds[1].MediaKind);
            var raised = new List<string>(); gif.PropertyChanged += (s, e) => raised.Add(e.PropertyName);
            gif.ImageUrl = "https://media.tenor.com/x.webp";
            Assert.False(gif.MediaMissing); Assert.Contains(nameof(EmbedInfo.MediaMissing), raised);
            var json = Newtonsoft.Json.JsonConvert.SerializeObject(gif);
            Assert.True(Newtonsoft.Json.JsonConvert.DeserializeObject<EmbedInfo>(json).Gifv, "the mark is stored: " + json);
            Assert.DoesNotContain("gifv", Newtonsoft.Json.JsonConvert.SerializeObject(media.Embeds[1]));
        }

        [Fact]
        public void Media_items_name_their_kind_and_report_a_url_that_failed_to_load()
        {
            var a = new AttachmentInfo { Type = "image", Url = "u" }; Assert.False(a.MediaMissing);
            a.LoadFailed("u"); Assert.True(a.MediaMissing); a.Url = "v"; Assert.False(a.MediaMissing);            // a new URL is tried again
            Assert.True(new AttachmentInfo { Type = "image", Url = "" }.MediaMissing);
            Assert.True(new AttachmentInfo { Type = "video", Url = "x.mp4" }.MediaMissing);                         // never played
            Assert.False(new AttachmentInfo { Type = "file", Url = "" }.MediaMissing);                              // the file card draws itself
            Assert.Equal(MediaKind.Media, new AttachmentInfo { Type = "media" }.MediaKind);
            var st = new StickerInfo { Url = "s" }; Assert.False(st.MediaMissing); st.LoadFailed("s"); Assert.True(st.MediaMissing && st.MediaKind == MediaKind.Sticker);
            var card = new EmbedInfo { Title = "t", ImageUrl = "i" }; Assert.False(card.MediaMissing);
            card.LoadFailed("i"); Assert.True(card.MediaMissing && card.MediaKind == MediaKind.Image);
            Assert.False(new EmbedInfo { Title = "t" }.MediaMissing);                                                // a text card has no media
        }

        private static IaNode C(string cls, params IaNode[] kids) => N("tag:div;class:" + cls, 20, null, kids);
        private static IaNode Li(string id) => N("tag:li;id:chat-messages-200-" + id);
        private static List<IaNode> Lists(IaNode root) => Ia2.ChatLists(root, n => n.Kids, n => n.At, () => false);

        [Fact]
        public void Row_lists_are_found_by_structure_without_a_screen_point()
        {
            var ol = N("tag:ol", 20, null, Li("1"), Li("2"));
            var sidebar = C("sidebar_abc123", C("scroller_abc123", N("tag:li;id:channels-1")));
            var page = C("app_x1", C("layers_x1", C("baseLayer_x1", C("container_x1", C("base_x1", N("tag:div", 20, null, sidebar, C("page_x1", C("chat_x1", C("messagesWrapper_x1", ol)))))))));
            Assert.Same(ol, Assert.Single(Lists(N("tag:#document", 15, null, page))));
        }

        [Fact]
        public void A_thread_beside_its_parent_gives_two_row_lists_and_a_missing_layer_still_finds_them()
        {
            var a = N("tag:ol", 20, null, Li("1")); var b = N("tag:ol", 20, null, Li("9"));
            var root = N("tag:#document", 15, null, C("app_x1", C("other_x1", C("chat_x1", C("content_x1", a), C("chatLayerWrapper_x1", C("floating_x1", b))))));
            Assert.Equal(new[] { a, b }, Lists(root));
            Assert.Empty(Lists(N("tag:#document", 15, null, C("app_x1", C("page_x1")))));
        }
    }
}

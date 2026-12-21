using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Xunit;

namespace DiscordBridge.Tests
{
    public class CoreTests
    {
        [Fact]
        public void Snowflakes_order_by_length_then_value()
        {
            Assert.True(Snowflake.Compare("999", "1000") < 0);
            Assert.True(Snowflake.Compare("1001", "1000") > 0);
            Assert.Equal(0, Snowflake.Compare("5", "5"));
            Assert.True(Snowflake.Compare(null, "1") < 0);
        }

        [Fact]
        public void A_sidebar_row_title_drops_unread_and_mention_tokens()
        {
            Assert.Equal("Aniki ReMake", DesktopDiscord.RowTitle("Aniki ReMake (thread)"));
            Assert.Equal("Aniki ReMake", DesktopDiscord.RowTitle("unread, Aniki ReMake (thread)"));
            Assert.Equal("Aniki ReMake", DesktopDiscord.RowTitle("unread, Aniki ReMake (thread), 2 mentions"));
        }

        [Fact]
        public void MessagePager_merges_sorts_refreshes_edits_and_bounds()
        {
            var p = new MessagePager(3);
            var fresh = p.Merge(new[] { M("1002", "b"), M("1001", "a") });
            Assert.Equal(2, fresh.Count); Assert.Equal(new[] { "1001", "1002" }, p.All.Select(m => m.Id));
            Assert.Empty(p.Merge(new[] { M("1001", "a") }));
            p.Merge(new[] { M("1001", "a2", edited: true) });
            Assert.Equal("a2", p.All[0].Text);
            p.Merge(new[] { M("1003", "c"), M("1004", "d") });
            Assert.Equal(3, p.All.Count); Assert.Equal("1002", p.All[0].Id); Assert.Equal("1004", p.NewestId);
        }

        [Fact]
        public void MessagePager_keeps_a_row_while_Discords_own_editor_is_open_on_it()
        {
            var p = new MessagePager(); p.Merge(new[] { M("1001", "a") }); var shown = p.All[0];
            var editing = M("1001", ""); editing.InDiscordEdit = true;
            p.Merge(new[] { editing });
            Assert.Same(shown, p.All[0]); Assert.Equal("a", p.All[0].Text);
            p.Merge(new[] { M("1001", "a2", edited: true) });   // saved: the row Discord renders again
            Assert.Equal("a2", p.All[0].Text);
        }

        [Fact]
        public void MessagePager_never_blanks_what_a_row_was_filled_with()
        {
            var p = new MessagePager();
            p.Merge(new[] { new MessageInfo { Id = "1", Text = "a" } });
            var shown = p.All[0]; shown.AvatarUrl = "av"; shown.AuthorId = "7"; shown.Attachments.Add(new AttachmentInfo { Type = "image", Url = "gif" });   // filled later
            p.Merge(new[] { new MessageInfo { Id = "1", Text = "a" } });                                      // the app's next read: blank again
            Assert.Same(shown, p.All[0]);
            p.Merge(new[] { new MessageInfo { Id = "1", Text = "b" } });                                      // a real change still refreshes, filled values kept
            Assert.Equal("b", p.All[0].Text); Assert.Equal("av", p.All[0].AvatarUrl); Assert.Equal("7", p.All[0].AuthorId); Assert.Equal("gif", p.All[0].Attachments[0].Url);
            p.Merge(new[] { new MessageInfo { Id = "1", Text = "c", Edited = true } });                       // an edit may remove an attachment: not kept
            Assert.Empty(p.All[0].Attachments);
        }

        /// <summary>A desktop row's IA2 formatting arrives after its first read: the shown row takes it; an undecided read in between keeps it.</summary>
        [Fact]
        public void MessagePager_takes_formatting_that_arrives_later()
        {
            var p = new MessagePager();
            p.Merge(new[] { new MessageInfo { Id = "1", Text = "sub", FormatsUnsure = true } });
            var decided = new MessageInfo { Id = "1", Text = "sub", Formats = new List<FormatSpan> { new FormatSpan { At = 0, Length = 3, Kind = "sub" } } };
            p.Merge(new[] { decided });
            Assert.Same(decided, p.All[0]);
            p.Merge(new[] { new MessageInfo { Id = "1", Text = "sub", FormatsUnsure = true } });   // a read before its IA2 read: the formatting stays
            Assert.Equal("sub", p.All[0].Formats.Single().Kind);
        }

        /// <summary>A "GIF" placeholder filled later (cache, web) is never blanked by the app's next read; a read that newly marks bare media swaps the row.</summary>
        [Fact]
        public void MessagePager_keeps_embed_marks_and_their_filled_media()
        {
            MessageInfo App() => new MessageInfo { Id = "1", Text = "", Embeds = { new EmbedInfo { Inline = true, Gifv = true } } };
            var p = new MessagePager();
            p.Merge(new[] { new MessageInfo { Id = "1", Text = "", Embeds = { new EmbedInfo() } } });         // stored before the marks existed
            p.Merge(new[] { App() });
            var shown = p.All[0]; Assert.True(shown.Embeds[0].Gifv && shown.Embeds[0].MediaMissing, "the marked read replaced the unmarked row");
            shown.Embeds[0].ImageUrl = "poster"; shown.Embeds[0].VideoUrl = "mp4"; shown.Embeds[0].Url = "https://tenor.com/view/x";   // filled in place
            p.Merge(new[] { App() });
            Assert.Same(shown, p.All[0]);
            Assert.True(shown.Embeds[0].Gifv && !shown.Embeds[0].MediaMissing && shown.Embeds[0].ImageUrl == "poster" && shown.Embeds[0].VideoUrl == "mp4");
            p.Merge(new[] { new MessageInfo { Id = "1", Text = "b", Embeds = { new EmbedInfo() } } });       // a real change: the new row takes media and marks
            var e = p.All[0].Embeds[0]; Assert.True(e.Gifv && e.Inline && e.ImageUrl == "poster" && e.VideoUrl == "mp4");
        }

        [Fact]
        public void MessagePager_swaps_a_row_whose_extras_changed_and_keeps_a_filled_role_color()
        {
            var p = new MessagePager();
            p.Merge(new[] { new MessageInfo { Id = "1", Text = "a", Header = true } });
            p.Merge(new[] { new MessageInfo { Id = "1", Text = "a", Header = true, MentionsMe = true, IsBot = true, IsFirstUnread = true } });
            Assert.True(p.All[0].MentionsMe); Assert.True(p.All[0].IsBot); Assert.True(p.All[0].IsFirstUnread);
            p.All[0].AuthorColor = "#3498db"; p.All[0].RoleIconUrl = "https://cdn.discordapp.com/role-icons/42/x.webp";   // the web session's fill
            var shown = p.All[0];
            p.Merge(new[] { new MessageInfo { Id = "1", Text = "a", Header = true, MentionsMe = true, IsBot = true, IsFirstUnread = true, RoleIconShown = true } });   // the app's next read
            Assert.Same(shown, p.All[0]); Assert.Equal("42", p.All[0].RoleId);
            p.Merge(new[] { new MessageInfo { Id = "1", Text = "a", Header = true, MentionsMe = true, IsBot = true } });   // the divider moved: swapped, the color kept
            Assert.False(p.All[0].IsFirstUnread); Assert.Equal("#3498db", p.All[0].AuthorColor);
            Assert.Null(p.All[0].RoleIconUrl);                                                   // a header read without an icon: none
        }

        /// <summary>One fill for the pager, the web mirror and IA2 reads: blanks only, lists whole when lacking, embeds by position, system rows,
        /// and the earlier-copy guards (an edited row keeps an empty list; a header without an icon has none) only for an earlier copy.</summary>
        [Fact]
        public void FillBlanks_is_the_union_of_the_pager_mirror_and_ia2_fills()
        {
            MessageInfo Other() => new MessageInfo
            {
                Id = "1", AuthorId = "7", AvatarUrl = "av", AuthorColor = "#3498db", RoleIconUrl = "https://cdn.discordapp.com/role-icons/42/x.webp", ReplyId = "9", ReplyAvatarUrl = "rav",
                Attachments = { new AttachmentInfo { Type = "image", Url = "a.png" } }, Embeds = { new EmbedInfo { Inline = true, Gifv = true, ImageUrl = "poster" } },
                Stickers = { new StickerInfo { Url = "s.png" } }, IsSystem = true, SystemInfo = new SystemInfo { Kind = SystemKind.Pin, TargetId = "5" },
            };
            var m = new MessageInfo { Id = "1", AuthorId = "8", Header = true, Edited = true, IsSystem = true, Embeds = { new EmbedInfo() } };
            Assert.True(m.FillBlanks(Other()));                                                   // a read as live as this one (mirror, IA2)
            Assert.Equal("8", m.AuthorId); Assert.Equal("av", m.AvatarUrl); Assert.Equal("#3498db", m.AuthorColor); Assert.Equal("42", m.RoleId);
            Assert.Equal("9", m.ReplyId); Assert.Equal("rav", m.ReplyAvatarUrl); Assert.Equal("s.png", m.Stickers.Single().Url);
            Assert.Equal("a.png", m.Attachments.Single().Url);                                     // edited, yet the other read is as new
            var e = m.Embeds.Single(); Assert.True(e.Gifv && e.Inline && e.ImageUrl == "poster");   // by position, in place
            Assert.Equal(SystemKind.Pin, m.SystemKind); Assert.Equal("5", m.SystemInfo.TargetId);
            Assert.False(m.FillBlanks(Other()), "nothing left blank");

            var fresh = new MessageInfo { Id = "1", Header = true, Edited = true };
            Assert.True(fresh.FillBlanks(Other(), stale: true));                                   // an earlier copy into a fresh read (the pager)
            Assert.Empty(fresh.Attachments); Assert.Empty(fresh.Embeds);                           // an edit may drop them
            Assert.Null(fresh.RoleIconUrl);                                                        // a header read without an icon: none
            Assert.Equal("av", fresh.AvatarUrl); Assert.Null(fresh.SystemInfo);                    // not a system row as read
            var withIcon = new MessageInfo { Id = "1", Header = true, RoleIconShown = true };
            withIcon.FillBlanks(Other(), stale: true); Assert.Equal("42", withIcon.RoleId);
        }

        /// <summary>A live read's rendered slots and embeds bound what another read fills: a removed attachment or embed leaves its placeholder
        /// behind nowhere; a slot UIA does not list (a GIF) or a stored row (no counts) still fills.</summary>
        [Fact]
        public void Rendered_counts_bound_what_fills_a_row()
        {
            MessageInfo Shown() => new MessageInfo { Id = "1", Text = "a",
                Attachments = { new AttachmentInfo { Type = "image", Url = "a.png" }, new AttachmentInfo { Type = "image", Url = "b.png" } }, Embeds = { new EmbedInfo { ImageUrl = "e.png" } } };
            var removed = new MessageInfo { Id = "1", Text = "a", AttachmentsShown = 0, EmbedsShown = 0 };
            Assert.False(removed.FillBlanks(Shown(), stale: true));
            Assert.Empty(removed.Attachments); Assert.Empty(removed.Embeds);
            var gif = new MessageInfo { Id = "1", Text = "a", AttachmentsShown = 2, EmbedsShown = 1 };   // the app listed none of the two slots
            Assert.True(gif.FillBlanks(Shown(), stale: true)); Assert.Equal(2, gif.Attachments.Count); Assert.Single(gif.Embeds);
            var stored = new MessageInfo { Id = "1", Text = "a" };
            stored.FillBlanks(Shown(), stale: true); Assert.Equal(2, stored.Attachments.Count);

            var p = new MessagePager(); p.Merge(new[] { Shown() });
            p.Merge(new[] { new MessageInfo { Id = "1", Text = "a", Edited = true, AttachmentsShown = 1, EmbedsShown = 0, Attachments = { new AttachmentInfo { Type = "image", Url = "" } } } });   // one removed in Discord
            Assert.Single(p.All[0].Attachments); Assert.Empty(p.All[0].Embeds);
            Assert.True(new MessageInfo { AttachmentsShown = 1 }.FitsAttachments(1)); Assert.False(new MessageInfo { AttachmentsShown = 1 }.FitsAttachments(2));
            Assert.True(new MessageInfo().FitsEmbeds(3)); Assert.False(new MessageInfo { EmbedsShown = 0 }.FitsEmbeds(1));

            // two removed of three: the remaining file still takes its link by name; an image slot (no name in UIA) does not guess
            var left = new List<AttachmentInfo> { new AttachmentInfo { Type = "image", Name = "Image", Url = "" }, new AttachmentInfo { Type = "file", Name = "dbtest.txt", Url = "" } };
            Assert.True(AttachmentInfo.FillFrom(left, new List<AttachmentInfo> { new AttachmentInfo { Name = "a.png", Url = "a" }, new AttachmentInfo { Name = "b.png", Url = "b" }, new AttachmentInfo { Name = "dbtest.txt", Url = "t", Size = "1 KB" } }));
            Assert.Equal(new[] { "", "t" }, left.Select(a => a.Url ?? "")); Assert.Equal("1 KB", left[1].Size);

            var web = Newtonsoft.Json.JsonConvert.DeserializeObject<MessageInfo>("{\"id\":\"1\",\"slots\":0,\"embedsShown\":2}");   // the web reader's row
            Assert.Equal((0, 2), (web.AttachmentsShown, web.EmbedsShown));
            var json = Newtonsoft.Json.JsonConvert.SerializeObject(web); Assert.DoesNotContain("slots", json); Assert.DoesNotContain("embedsShown", json);   // never stored
        }

        /// <summary>One chip kind for users, roles and channels: a user chip next to a role chip of the same text order, a channel chip that stays a
        /// link (live) or only a chip (stored: no message id to press).</summary>
        [Fact]
        public void User_role_and_channel_mentions_are_one_chip_kind()
        {
            var links = new List<LinkInfo> { new LinkInfo { Text = "Server › #general", Mention = 0 } };
            var roles = new List<RoleMentionInfo> { new RoleMentionInfo { Text = "@Alex Rivers", Color = "", User = true }, new RoleMentionInfo { Text = "@Mods", Color = "#3498db" } };
            var parts = TextPart.Mentionify(TextPart.Linkify(new List<TextPart> { new TextPart { Text = "hi @Alex Rivers see Server › #general, @Mods" } }, links, "5"), roles);
            Assert.Equal("hi @Alex Rivers see Server › #general, @Mods", string.Concat(parts.Select(p => p.Text)));
            Assert.Equal(new[] { "user @Alex Rivers", "channel Server › #general", "role @Mods" }, parts.Where(p => p.IsMention).Select(p => p.Mention + " " + p.Text));
            var ch = parts.Single(p => p.Mention == "channel"); Assert.Equal("link.mention:5|0", ch.OpenCommand);
            Assert.Null(parts.Single(p => p.Mention == "user").MentionColor); Assert.Equal("#3498db", parts.Single(p => p.IsRoleMention).MentionColor);
            var stored = TextPart.Linkify(new List<TextPart> { new TextPart { Text = "see Server › #general" } }, links, null);
            Assert.Equal("channel", stored.Single(p => p.IsMention).Mention); Assert.False(stored.Single(p => p.IsMention).IsLink);
        }

        [Fact]
        public void Role_mentions_become_chip_parts_in_reading_order()
        {
            var parts = new List<TextPart> { new TextPart { Text = "hi @Mods and @everyone, @Mods" } };
            var roles = new List<RoleMentionInfo> { new RoleMentionInfo { Text = "@Mods", Color = "#3498db" }, new RoleMentionInfo { Text = "@everyone" }, new RoleMentionInfo { Text = "@Mods", Color = "#3498db" } };
            var out_ = TextPart.Mentionify(parts, roles);
            Assert.Equal("hi @Mods and @everyone, @Mods", string.Concat(out_.Select(p => p.Text)));
            Assert.Equal(new[] { "@Mods", "@everyone", "@Mods" }, out_.Where(p => p.IsRoleMention).Select(p => p.Text));
            Assert.Equal(new[] { "#3498db", null, "#3498db" }, out_.Where(p => p.IsRoleMention).Select(p => p.MentionColor));
            Assert.Same(parts, TextPart.Mentionify(parts, new List<RoleMentionInfo> { new RoleMentionInfo { Text = "@Absent" } }));
            var shown = new List<RoleMentionInfo> { new RoleMentionInfo { Text = "@Mods", Color = "" } };
            Assert.True(MessagePager.FillRoleColors(shown, new List<RoleMentionInfo> { new RoleMentionInfo { Text = "@Mods", Color = "#3498db" } }));
            Assert.Equal("#3498db", shown[0].Color);
        }

        [Fact]
        public void First_unread_is_the_row_after_discords_new_divider()
        {
            Assert.Equal("12", DesktopDiscord.FirstUnread(new[] { "chat-messages-5-11", DesktopDiscord.NewMessagesBar, "chat-messages-5-12" }));
            Assert.Null(DesktopDiscord.FirstUnread(new[] { "chat-messages-5-11", DesktopDiscord.NewMessagesBar }));
            Assert.Null(DesktopDiscord.FirstUnread(new[] { DesktopDiscord.NewMessagesBar, "people___1" }));
            Assert.Null(DesktopDiscord.FirstUnread(new[] { "chat-messages-5-11" }));
        }

        [Fact]
        public void A_divider_goes_before_the_first_row_and_each_new_local_day()
        {
            string Id(DateTime local) => (((ulong)(new DateTimeOffset(local).ToUnixTimeMilliseconds() - 1420070400000)) << 22).ToString();
            var d = new DateTime(2026, 10, 29, 23, 50, 0, DateTimeKind.Local);
            var rows = new List<MessageInfo> { new MessageInfo { Id = Id(d), Author = "a" }, new MessageInfo { Id = Id(d.AddMinutes(5)), Author = "a" },
                                               new MessageInfo { Id = Id(d.AddMinutes(20)), Author = "a" }, new MessageInfo { Id = Id(d.AddMinutes(21)), Author = "a" } };
            var culture = System.Threading.Thread.CurrentThread.CurrentCulture; System.Threading.Thread.CurrentThread.CurrentCulture = new System.Globalization.CultureInfo("en-US");
            HashSet<MessageInfo> changed; try { changed = BridgeViewModel.Group(rows); } finally { System.Threading.Thread.CurrentThread.CurrentCulture = culture; }
            Assert.Equal(new[] { true, false, true, false }, rows.Select(m => m.IsFirstOfDay));
            Assert.Equal("October 30, 2026", rows[2].DayText); Assert.Null(rows[1].DayText);
            Assert.False(rows[1].ShowHeader); Assert.True(rows[2].ShowHeader);                      // a new day starts a new run
            Assert.Contains(rows[0], changed); Assert.Contains(rows[2], changed);
            Assert.Empty(BridgeViewModel.Group(rows).Where(m => m.IsFirstOfDay));
        }

        [Fact]
        public void MessagePager_drops_only_rows_vanished_inside_the_rendered_range()
        {
            var p = new MessagePager();
            p.Merge(new[] { M("1000", "older page"), M("1001", "a"), M("1002", "nonce"), M("1003", "b"), M("1005", "newer, scrolled away") });
            Assert.Equal(new[] { "1002" }, p.RemoveVanished(new[] { "1001", "1003" }));
            Assert.Equal(new[] { "1000", "1001", "1003", "1005" }, p.All.Select(m => m.Id));
            Assert.Empty(p.RemoveVanished(new[] { "label:x", "1001" }));      // no snowflake range, nothing removed
            var fixedName = M("1001", "a"); fixedName.Author = "jdd";
            p.Merge(new[] { fixedName });                                      // a cached row's stale author is replaced
            Assert.Equal("jdd", p.All[1].Author);
            var cached = M("1003", "b"); cached.Attachments.Add(new AttachmentInfo { Type = "image" }); cached.Attachments.Add(new AttachmentInfo { Type = "file" });
            p.Merge(new[] { cached }); var live = M("1003", "b"); live.Attachments.Add(new AttachmentInfo { Type = "image" });
            p.Merge(new[] { live });                                           // an attachment an older build read twice is corrected
            Assert.Single(p.All.Single(m => m.Id == "1003").Attachments);
        }

        [Fact]
        public void CleanAuthor_cuts_the_server_tag_copy_text()
        {
            Assert.Equal("jdd", MessageInfo.CleanAuthor("jdd\u00a0[FICS],"));
            Assert.Equal("jdd", MessageInfo.CleanAuthor("jdd\u00a0[FICS],\u00a0Server Tag: FICSFICS"));
            Assert.Equal("Alex Rivers", MessageInfo.CleanAuthor("Alex Rivers"));
            Assert.Equal("a [b]", MessageInfo.CleanAuthor("a [b]"));            // a plain space is part of a name
        }

        [Fact]
        public void Selectors_roundtrip_and_report_missing_icons()
        {
            var s = Selectors.Default();
            s.AddIcon("mute", "abc#3");
            var back = Selectors.FromJson(s.ToJson());
            Assert.Contains("abc#3", back.Icons["mute"]);
            Assert.Contains("deafen", back.MissingIcons());
            Assert.DoesNotContain("mute", back.MissingIcons());
            Assert.Equal(Selectors.CurrentSignatureVersion, back.SignatureVersion);
        }

        [Fact]
        public void CacheStore_upserts_searches_and_lists_conversations()
        {
            var path = Path.Combine(Path.GetTempPath(), "DiscordBridge.Tests", Guid.NewGuid().ToString("N") + ".db");
            using (var h = new CacheStore(path))
            {
                h.Touch(new CacheStore.Conversation { Id = "@me/1", Name = "friend", Kind = "dm" });
                Assert.Equal(2, h.Upsert("@me/1", new[] { M("1000", "hello world"), M("1001", "second") }));
                Assert.Equal(0, h.Upsert("@me/1", new[] { M("1000", "hello world (edited)", edited: true) }));
                var recent = h.Recent("@me/1");
                Assert.Equal(new[] { "1000", "1001" }, recent.Select(m => m.Id));
                Assert.True(recent[0].Edited);
                Assert.Single(h.Search("second"));
                Assert.Single(h.Search("hello"));
                Assert.Empty(h.Search("nothing"));
                Assert.Equal("friend", h.Search("second")[0].ConversationName);
                Assert.Single(h.Conversations());
                h.Clear();
                Assert.Equal(0L, h.Stats().Item1);
            }
            File.Delete(path);
        }

        [Fact]
        public void CacheStore_keeps_message_details()
        {
            var path = Path.Combine(Path.GetTempPath(), "DiscordBridge.Tests", Guid.NewGuid().ToString("N") + ".db");
            using (var h = new CacheStore(path))
            {
                var m = M("1", "pic"); m.Attachments.Add(new AttachmentInfo { Type = "image", Url = "https://cdn/x.png", Name = "x.png" }); m.Reactions.Add(new ReactionInfo { Emoji = "👍", Count = 2, Me = true }); m.ReplyTo = "0";
                h.Upsert("100/200", new[] { m });
                var back = h.Recent("100/200")[0];
                Assert.Equal("x.png", back.Attachments[0].Name); Assert.Equal(2, back.Reactions[0].Count); Assert.True(back.Reactions[0].Me); Assert.Equal("0", back.ReplyTo);
            }
            File.Delete(path);
        }

        [Fact]
        public void Open_command_for_conversation_keys()
        {
            Assert.Equal("dm.open:1", CacheStore.OpenCommandFor("@me/1"));
            Assert.Equal("ch.open:100/200", CacheStore.OpenCommandFor("100/200"));
            Assert.Null(CacheStore.OpenCommandFor(""));
        }

        private static string TempDb() => Path.Combine(Path.GetTempPath(), "DiscordBridge.Tests", Guid.NewGuid().ToString("N") + ".db");

        [Fact]
        public void CacheStore_names_each_conversations_authors_from_live_rows_only()
        {
            var path = TempDb();
            using (var c = new CacheStore(path))
            {
                MessageInfo By(string id, string author) => new MessageInfo { Id = id, ChannelId = "300", AuthorId = author };
                c.Upsert("@me/300", new[] { By("1", "me"), By("2", "partner"), By("3", "partner"), By("4", null) });
                c.Upsert("@me/301", new[] { By("5", "me") });
                c.Upsert(null, new[] { By("6", "stranger") }, CacheStore.Http);
                var a = c.AuthorsIn(new[] { "@me/300", "@me/301", "@me/302" });
                Assert.Equal(new[] { "me", "partner" }, a["@me/300"].OrderBy(x => x));
                Assert.Equal(new[] { "me" }, a["@me/301"]);
                Assert.False(a.ContainsKey("@me/302"));
            }
            File.Delete(path);
        }

        [Fact]
        public void CacheStore_keeps_the_whole_model_and_never_shows_http_cache_rows()
        {
            var path = TempDb();
            using (var c = new CacheStore(path))
            {
                var live = M("2000", "seen live"); live.ChannelId = "200"; live.Header = true;   // not a column: travels in Data
                c.Upsert("100/200", new[] { live });
                Assert.True(c.Recent("100/200")[0].Header); Assert.Equal("200", c.Recent("100/200")[0].ChannelId);
                c.Upsert(null, new[] { new MessageInfo { Id = "2001", ChannelId = "200", AuthorId = "7" }, new MessageInfo { Id = "2000", ChannelId = "200", AuthorId = "8" } }, CacheStore.Http);
                Assert.Single(c.Recent("100/200"));                         // the HTTP-cache row is not history
                Assert.Empty(c.Search("2001"));
                Assert.Equal("7", c.AuthorIdOf("2001"));
                Assert.Equal("seen live", c.Message("2000").Text);         // an HTTP-cache row never replaces a live one
                c.Upsert("100/200", new[] { M("2001", "now live") });
                Assert.Equal(2, c.Recent("100/200").Count);
            }
            File.Delete(path);
        }

        [Fact]
        public void CacheStore_caps_messages_per_conversation()
        {
            var path = TempDb();
            using (var c = new CacheStore(path))
            {
                c.Upsert("@me/1", Enumerable.Range(0, CacheStore.MessagesPerConversation + 3).Select(i => M((100000 + i).ToString(), "m" + i)));
                var kept = c.Recent("@me/1", CacheStore.MessagesPerConversation + 10);
                Assert.Equal(CacheStore.MessagesPerConversation, kept.Count);
                Assert.Equal("100003", kept[0].Id);                           // the oldest went
            }
            File.Delete(path);
        }

        [Fact]
        public void CacheStore_lists_are_per_account_and_facts_are_shared()
        {
            var path = TempDb();
            using (var c = new CacheStore(path))
            {
                c.PutList("jdd", "dms", new[] { new DmInfo { Id = "1", Name = "a" }, new DmInfo { Id = "2", Name = "b" } }, d => d.Id);
                c.PutList("jdd", "dms", new[] { new DmInfo { Id = "3", Name = "c" } }, d => d.Id, append: true);
                Assert.Equal(new[] { "a", "b", "c" }, c.List<DmInfo>("jdd", "dms").Select(d => d.Name));
                Assert.Empty(c.List<DmInfo>("other", "dms"));
                c.PutAccount("desktop", "jdd"); Assert.Equal("jdd", c.Account("desktop"));

                c.PutChannels(new[] { new CacheStore.ChannelRow { Id = "10", Guild = "1" } });
                c.PutChannels(new[] { new CacheStore.ChannelRow { Id = "11", ParentId = "10", Name = "bug", Kind = "thread" }, new CacheStore.ChannelRow { Id = "12", ParentId = "10", Name = "dup" }, new CacheStore.ChannelRow { Id = "13", ParentId = "10", Name = "dup" } });
                c.PutChannels(new[] { new CacheStore.ChannelRow { Id = "11", Guild = "1" } });   // a later link keeps the thread's name
                Assert.Equal("11", c.ThreadId("10", "bug"));
                Assert.Null(c.ThreadId("10", "dup"));                         // two threads share the name: neither
                Assert.Equal("bug", c.Channels().Single(x => x.Id == "11").Name);

                c.Upsert(null, new[] { new MessageInfo { Id = "500", ChannelId = "10", Text = "pinned" } }, CacheStore.Http);
                Assert.Null(c.Pins("10"));
                c.PutPins("10", new[] { "500" }, 100);
                c.PutPins("10", new string[0], 50);                           // an older pins list does not replace a newer one
                Assert.Equal("pinned", c.Pins("10").Single().Text);
                c.PutServer("1", "Guild", "https://cdn.discordapp.com/icons/1/a.webp"); c.PutServer("1", "Guild", null);
                Assert.Equal("https://cdn.discordapp.com/icons/1/a.webp", c.Servers().Single().Icon);
            }
            File.Delete(path);
        }

        [Fact]
        public void Emoji_by_name_takes_only_a_row_the_picker_filed_under_that_server()
        {
            var path = TempDb();
            using (var c = new CacheStore(path))
            {
                c.PutEmojis(new[] { new CacheStore.EmojiRow { Id = "1", Name = "bruh" } });               // seen in a message: no server
                Assert.Null(c.EmojiByName("bruh", "Campus Community Hub"));                          // may be any server's :bruh:
                Assert.Equal("1", c.EmojiByName("bruh")?.Id);
                c.PutEmojis(new[] { new CacheStore.EmojiRow { Id = "2", Name = "bruh", Server = "Campus Community Hub" } });
                Assert.Equal("2", c.EmojiByName("bruh", "Campus Community Hub")?.Id);
                Assert.Null(c.EmojiByName("bruh"));                                                    // two rows: neither
                Assert.Null(c.Emoji("1").Server);                                                      // nothing wrote a server onto the message's row
                c.PutEmojis(new[] { new CacheStore.EmojiRow { Id = "2", Name = "bruh" } });               // a later sighting keeps the picker's server
                Assert.Equal("Campus Community Hub", c.Emoji("2").Server);
            }
            File.Delete(path);
        }

        [Fact]
        public void Identities_survive_a_restart_through_the_store()
        {
            var path = TempDb();
            using (var c = new CacheStore(path))
            {
                c.PutUsers(new[] { new CacheStore.UserRow { Id = "7", Username = "alrik", GlobalName = "Alex", Seen = 10 } });
                c.PutChannelUsers(new[] { new KeyValuePair<string, string>("200", "7") });
                c.PutServerMembers(new[] { new CacheStore.ServerMember { Guild = "100", User = "7", Nick = "Al" } });
                c.PutChannels(new[] { new CacheStore.ChannelRow { Id = "200", Guild = "100" } });
                c.Upsert(null, new[] { new MessageInfo { Id = "900", ChannelId = "200", AuthorId = "7" } }, CacheStore.Http);
                var cache = new ChromiumCache(Path.Combine(Path.GetTempPath(), "DiscordBridge.Tests", "no-cache"));
                cache.Attach(c);
                Assert.Equal("7", cache.UserInChannel("200", "Al")?.Id);       // the name shown in that server
                Assert.Null(cache.UserInChannel("200", "Alex"));               // not the global name there
                Assert.Equal("7", cache.UserInServer("201", "Al", "100")?.Id);
                Assert.Equal("7", cache.AuthorOf("900")?.Id);                  // evicted from Discord's cache: the stored author
                Assert.Equal("7", cache.UserByUsername("alrik")?.Id);
                Assert.Equal(new[] { "200" }, cache.ChannelsOf("100"));
            }
            File.Delete(path);
        }

        [Fact]
        public void A_server_name_pairs_with_one_username_across_its_member_lists()
        {
            var a = new Dictionary<string, string> { ["jdd (PA+DB)"] = "jdd056", ["Alex"] = "alrik" };
            var b = new Dictionary<string, string> { ["jdd (PA+DB)"] = "jdd056", ["Alex"] = "alex_2", ["Sam"] = null };
            Assert.Equal("jdd056", DesktopBackend.OneUsername(new[] { a, b }, "jdd (PA+DB)"));
            Assert.Null(DesktopBackend.OneUsername(new[] { a, b }, "Alex"));                          // two people: nobody
            Assert.Null(DesktopBackend.OneUsername(new[] { a, b }, "Sam"));                           // two rows in one list: nobody
            Assert.Null(DesktopBackend.OneUsername(new[] { a }, "Nobody"));
        }

        private static MessageInfo M(string id, string text, bool edited = false) => new MessageInfo { Id = id, Author = "a", Text = text, Edited = edited };
        [Fact]
        public void A_cached_card_completes_a_live_one_without_overriding_it()
        {
            var live = new EmbedInfo { Title = "Addon", Description = "Updated to 0.3.2: Fixed a crash", Url = "https://playnite.link/a" };
            var cached = new EmbedInfo { Title = "Addon", Description = "Updated to 0.3.2:\n\n- **Fixed** a crash", Url = "https://other", Color = "#bf0086",
                                         AuthorName = "The Bearclaw", ThumbnailUrl = "https://images-ext-1.discordapp.net/t.png" };
            cached.DescriptionFormats = Markdown.Parse(cached.Description);
            Assert.True(live.FillFrom(cached));
            Assert.Equal(("#bf0086", "The Bearclaw", "https://images-ext-1.discordapp.net/t.png", "https://playnite.link/a"), (live.Color, live.AuthorName, live.ThumbnailUrl, live.Url));
            Assert.Equal(cached.Description, live.Description);                                              // plain live words take the raw Markdown with its spans
            Assert.All(live.DescriptionParts.Where(p => p.Text != null && p.Text.Contains("**")), p => Assert.True(p.Style.HasFlag(TextStyle.Marker)));   // markers are not drawn
            Assert.False(live.FillFrom(cached));                                                             // add-only: nothing left to add

            var formatted = new EmbedInfo { Description = "Fixed a crash", DescriptionFormats = new List<FormatSpan> { new FormatSpan { At = 0, Length = 5, Kind = "b" } } };
            formatted.FillFrom(cached);
            Assert.Equal("Fixed a crash", formatted.Description);                                           // a live read with its own formatting keeps it
        }

        [Fact]
        public void Live_link_buttons_take_their_urls_by_position_and_label()
        {
            var m = new MessageInfo { Buttons = { new ButtonInfo { Label = "Details" }, new ButtonInfo { Label = "Source" } } };
            Assert.Null(m.Buttons[0].Do["open"]);                                                            // no url yet: greyed
            Assert.True(m.FillButtons(new List<ButtonInfo> { new ButtonInfo { Label = "Details", Url = "https://playnite.link/x" }, new ButtonInfo { Label = "GitHub", Url = "https://github.com/x" } }));
            Assert.Equal("link.open:https://playnite.link/x", m.Buttons[0].Do["open"]);
            Assert.Null(m.Buttons[1].Url);                                                                   // another label: never paired
            var none = new MessageInfo();
            Assert.True(none.FillBlanks(new MessageInfo { Buttons = { new ButtonInfo { Label = "Details", Url = "https://playnite.link/x" } } }));
            Assert.Single(none.Buttons);
        }
    }
}

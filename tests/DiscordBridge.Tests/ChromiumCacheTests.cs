using System;
using System.IO;
using System.Linq;
using System.Text;
using Xunit;

namespace DiscordBridge.Tests
{
    /// <summary>A hand-built blockfile cache (data_1 entries + f_ bodies, as Chromium writes them): keys, bodies, gzip, Discord's message pages.</summary>
    public class ChromiumCacheTests : IDisposable
    {
        private readonly string _dir = Path.Combine(Path.GetTempPath(), "DiscordBridge.Tests", "cache-" + Guid.NewGuid().ToString("N"));
        public void Dispose() { try { Directory.Delete(_dir, true); } catch { } }

        /// <summary>System messages as Discord's message pages carry them (shapes from the jdd2 DM's cached pages).</summary>
        [Fact]
        public void System_messages_give_kind_people_target_call_length_and_poll_result_by_type()
        {
            SystemInfo Of(string json) => ChromiumCache.SystemOf(Newtonsoft.Json.Linq.JObject.Parse(json), "150412296185839618");
            Assert.Null(Of(@"{""type"":0,""content"":""hi""}")); Assert.Null(Of(@"{""type"":19,""content"":""a reply""}"));
            var call = Of(@"{""type"":3,""content"":"""",""timestamp"":""2026-10-28T13:20:12.000000+00:00"",""call"":{""ended_timestamp"":""2026-10-28T13:21:27.684000+00:00"",""participants"":[""150412296185839618"",""1564405507823767724""]}}");
            Assert.Equal(SystemKind.Call, call.Kind); Assert.Equal(new[] { "150412296185839618", "1564405507823767724" }, call.People.Select(p => p.Id));
            Assert.Equal("1:16", call.DurationText); Assert.False(call.Ongoing);
            var ongoing = Of(@"{""type"":3,""timestamp"":""2026-10-29T18:12:30.000000+00:00"",""call"":{""ended_timestamp"":null,""participants"":[""150412296185839618""]}}");
            Assert.True(ongoing.Ongoing); Assert.Null(ongoing.DurationText);
            var pin = Of(@"{""type"":6,""content"":"""",""message_reference"":{""type"":0,""channel_id"":""1564407124858114148"",""message_id"":""1565743631804014593""}}");
            Assert.Equal(SystemKind.Pin, pin.Kind); Assert.Equal("msgs.jump:1565743631804014593", pin.JumpCommand);
            var won = Of(@"{""type"":46,""embeds"":[{""type"":""poll_result"",""fields"":[{""name"":""poll_question_text"",""value"":""test2""},{""name"":""victor_answer_votes"",""value"":""1""},
                {""name"":""total_votes"",""value"":""1""},{""name"":""victor_answer_id"",""value"":""2""},{""name"":""victor_answer_text"",""value"":""2""},{""name"":""victor_answer_emoji_name"",""value"":""🤔""}]}],
                ""message_reference"":{""message_id"":""1565794329862217820""}}");
            Assert.Equal(SystemKind.PollResult, won.Kind); Assert.Equal("1565794329862217820", won.TargetId); Assert.Equal("test2", won.Question);
            Assert.Equal("🤔 2", won.WinnerText); Assert.Equal("100%", won.WinnerPercentText);
            var none = Of(@"{""type"":46,""embeds"":[{""type"":""poll_result"",""fields"":[{""name"":""poll_question_text"",""value"":""test1""},{""name"":""victor_answer_votes"",""value"":""0""},{""name"":""total_votes"",""value"":""0""}]}],
                ""message_reference"":{""message_id"":""1565794286090457323""}}");
            Assert.False(none.HasWinner); Assert.Null(none.WinnerPercentText);
            Assert.Equal(SystemKind.Other, Of(@"{""type"":7,""content"":""""}").Kind);
            // a live read (the page's winner only) takes the cache's facts; a live kind other than Other stays
            var live = SystemInfo.Fill(new SystemInfo { Kind = SystemKind.PollResult, Winner = "2" }, won);
            Assert.Equal("1565794329862217820", live.TargetId); Assert.Equal("2", live.Winner);
            Assert.Equal(SystemKind.Pin, SystemInfo.Fill(new SystemInfo(), pin).Kind);
        }

        [Fact]
        public void A_cached_poll_gives_counts_and_your_vote_to_a_shown_poll_without_them()
        {
            var json = Newtonsoft.Json.Linq.JObject.Parse(@"{""question"":{""text"":""Which view?""},""allow_multiselect"":true,
                ""answers"":[{""answer_id"":1,""poll_media"":{""text"":""Horizontal""}},{""answer_id"":2,""poll_media"":{""text"":""Vertical"",""emoji"":{""id"":""123456789012345678"",""name"":""v""}}},{""answer_id"":3,""poll_media"":{""text"":""List""}}],
                ""results"":{""is_finalized"":false,""answer_counts"":[{""id"":1,""count"":6,""me_voted"":false},{""id"":2,""count"":2,""me_voted"":true}]}}");
            var cached = ChromiumCache.PollOf(json);
            Assert.Equal("Which view?", cached.Question); Assert.True(cached.Multi);
            Assert.Equal(new int?[] { 6, 2, 0 }, cached.Answers.Select(a => a.Votes));   // an answer without a count has none
            Assert.Equal(new int?[] { 75, 25, 0 }, cached.Answers.Select(a => a.Percent)); Assert.Equal(8, cached.TotalVotes);
            Assert.True(cached.Answers[1].Mine); Assert.Equal(Emoji.CustomUrl("123456789012345678", false), cached.Answers[1].EmojiUrl);

            // the voting view: choices, no counts → the cache's counts; what the page shows (ticks, footer) stays
            var shown = new MessageInfo { Id = "1", Poll = new PollInfo { Question = "Which view?", Footer = "6d left", TotalVotes = 10,
                Answers = { new PollAnswer { Index = 1, Text = "Horizontal", Selected = true }, new PollAnswer { Index = 2, Text = "Vertical" }, new PollAnswer { Index = 3, Text = "List" } } } };
            ChromiumCache.FillPoll(shown, cached);
            Assert.Equal(new int?[] { 6, 2, 0 }, shown.Poll.Answers.Select(a => a.Votes)); Assert.True(shown.Poll.Answers[0].Selected); Assert.Equal(10, shown.Poll.TotalVotes);
            var none = new MessageInfo { Id = "2" }; ChromiumCache.FillPoll(none, cached); Assert.Same(cached, none.Poll);   // the row's reader saw none
            Assert.All(shown.Poll.Answers, a => Assert.False(a.Mine));   // the page shows the choices: no vote of yours, whatever the cache last said (a Remove Vote)
            Assert.False(cached.Closed);
            var ended = ChromiumCache.PollOf(Newtonsoft.Json.Linq.JObject.Parse(@"{""question"":{""text"":""q""},""answers"":[{""answer_id"":1,""poll_media"":{""text"":""a""}}],""results"":{""is_finalized"":true,""answer_counts"":[]}}"));
            Assert.True(ended.Closed);
            var live = new MessageInfo { Id = "3", Poll = new PollInfo { Results = true, Answers = { new PollAnswer { Index = 1, Text = "a", Votes = 1 } } } };
            ChromiumCache.FillPoll(live, ended); Assert.True(live.Poll.Closed);   // a finalized poll never reopens
            var broken = ChromiumCache.PollOf(Newtonsoft.Json.Linq.JObject.Parse(@"{""question"":{""text"":""One?\n\nTwo.""},""answers"":[{""answer_id"":1,""poll_media"":{""text"":""a""}}]}"));
            var flat = new MessageInfo { Id = "4", Poll = new PollInfo { Question = "One? Two.", Answers = { new PollAnswer { Index = 1, Text = "a" } } } };
            ChromiumCache.FillPoll(flat, broken); Assert.Equal("One?\n\nTwo.", flat.Poll.Question);   // UIA folds line breaks: the cached text when it is the same text
            var other = new MessageInfo { Id = "5", Poll = new PollInfo { Question = "Other", Answers = { new PollAnswer { Index = 1, Text = "a" } } } };
            ChromiumCache.FillPoll(other, broken); Assert.Equal("Other", other.Poll.Question);
        }

        /// <summary>
        /// A text attachment's preview is a range request: Chromium keeps it sparse, the bytes in child entries "Range_&lt;key&gt;:&lt;signature&gt;:&lt;n&gt;"
        /// (seen in Discord Desktop's cache) → child 0 = the file's start, a cut UTF-8 character dropped. The message page gives the size.
        /// </summary>
        [Fact]
        public void A_text_files_preview_bytes_and_its_size_come_from_the_cache()
        {
            const string url = "https://cdn.discordapp.com/attachments/300/7/run.log?ex=6ae491b4&is=6ae34034&hm=85";
            var text = Encoding.UTF8.GetBytes("line one\r\nline two é"); var cut = text.Take(text.Length - 1).ToArray();   // é cut after its first byte
            Write(("Range_1/0/" + url + ":2fbd90a43d6dd0:0", 1, cut), ("Range_1/0/" + url + ":2fbd90a43d6dd0:1", 2, Encoding.UTF8.GetBytes("later megabyte")),
                  ("1/0/https://discord.com/api/v9/channels/300/messages?limit=50", 3, Encoding.UTF8.GetBytes(
                   "[{\"id\":\"1000\",\"channel_id\":\"300\",\"author\":{\"id\":\"42\",\"username\":\"friend\",\"avatar\":\"abc\"}," +
                   "\"attachments\":[{\"url\":\"" + url + "\",\"filename\":\"run.log\",\"content_type\":\"text/plain\",\"size\":2097152}]}]")));
            var c = new ChromiumCache(_dir); c.RefreshNow();
            Assert.Equal("line one\nline two ", c.FileText("https://cdn.discordapp.com/attachments/300/7/run.log?ex=other"));
            var cached = c.AttachmentsOf("1000").Single(); Assert.Equal("2 MB", cached.Size); Assert.Equal("file", cached.Type);
            // Discord Desktop's preview row: name, size and text, no link → the URL by name; what the row read stays
            var row = new MessageInfo { Id = "1000", ChannelId = "300", Author = "friend", Header = true, Attachments = { new AttachmentInfo { Type = "file", Name = "run.log", Preview = "line one", Url = "" } } };
            c.CompleteRows(new[] { row }, true);
            Assert.Equal(url, row.Attachments[0].Url); Assert.Equal("line one", row.Attachments[0].Preview); Assert.Equal("2 MB", row.Attachments[0].Size);
        }

        [Fact]
        public void Sizes_read_like_discords_and_blanks_fill_by_file_name_first()
        {
            Assert.Equal("5 KB", AttachmentInfo.FormatSize(5 * 1024)); Assert.Equal("6.90 MB", AttachmentInfo.FormatSize((long)(6.9 * 1024 * 1024)));
            Assert.Equal("2 MB", AttachmentInfo.FormatSize(2 * 1024 * 1024)); Assert.Equal("900 bytes", AttachmentInfo.FormatSize(900));
            var shown = new System.Collections.Generic.List<AttachmentInfo> { new AttachmentInfo { Type = "media", Name = "Image", Url = "" }, new AttachmentInfo { Type = "file", Name = "b.txt", Url = "" } };
            var known = new System.Collections.Generic.List<AttachmentInfo> { new AttachmentInfo { Type = "file", Name = "b.txt", Url = "u/b.txt", Size = "1 KB" }, new AttachmentInfo { Type = "image", Name = "a.png", Url = "u/a.png" } };
            Assert.True(AttachmentInfo.FillFrom(shown, known));
            Assert.Equal("u/a.png", shown[0].Url); Assert.Equal("image", shown[0].Type); Assert.Equal("u/b.txt", shown[1].Url); Assert.Equal("1 KB", shown[1].Size);
            Assert.False(AttachmentInfo.FillFrom(shown, known.Take(1).ToList()));   // another count: nothing
        }

        private void Write(params (string key, int file, byte[] body)[] entries)
        {
            Directory.CreateDirectory(_dir);
            var d1 = new byte[8192 + 256 * entries.Length];
            for (var i = 0; i < entries.Length; i++)
            {
                var off = 8192 + 256 * i; var key = Encoding.UTF8.GetBytes(entries[i].key);
                BitConverter.GetBytes(0).CopyTo(d1, off + 20);                                                   // state normal
                BitConverter.GetBytes(DateTime.UtcNow.ToFileTimeUtc() / 10).CopyTo(d1, off + 24);
                BitConverter.GetBytes(key.Length).CopyTo(d1, off + 32);
                BitConverter.GetBytes(entries[i].body.Length).CopyTo(d1, off + 44);                             // stream 1 size
                BitConverter.GetBytes(0x80000000u | (uint)entries[i].file).CopyTo(d1, off + 60);                 // stream 1 → f_<file>
                key.CopyTo(d1, off + 96);
                File.WriteAllBytes(Path.Combine(_dir, "f_" + entries[i].file.ToString("x6")), entries[i].body);
            }
            File.WriteAllBytes(Path.Combine(_dir, "data_1"), d1);
        }
        private static byte[] Gzip(string s)
        {
            using (var ms = new MemoryStream()) { using (var gz = new System.IO.Compression.GZipStream(ms, System.IO.Compression.CompressionMode.Compress)) { var b = Encoding.UTF8.GetBytes(s); gz.Write(b, 0, b.Length); } return ms.ToArray(); }
        }

        [Fact]
        public void Images_match_any_size_and_message_pages_complete_desktop_rows()
        {
            var webp = Encoding.ASCII.GetBytes("RIFF\0\0\0\0WEBPVP8 fake");
            Write(("1/0/_dk_https://discord.com https://discord.com https://cdn.discordapp.com/avatars/42/abc.webp?size=40", 1, webp),
                  ("1/0/https://discord.com/api/v9/channels/300/messages?limit=50", 2,
                   Gzip("[{\"id\":\"1000\",\"channel_id\":\"300\",\"author\":{\"id\":\"42\",\"username\":\"friend\",\"global_name\":\"Friend\",\"avatar\":\"abc\"}," +
                        "\"attachments\":[{\"url\":\"https://cdn.discordapp.com/attachments/300/1/a.png\",\"filename\":\"a.png\",\"content_type\":\"image/png\"}]}]")));
            var c = new ChromiumCache(_dir); c.RefreshNow();
            Assert.Equal(webp, c.Image("https://cdn.discordapp.com/avatars/42/abc.png?size=128"));          // other size, other format: same image
            Assert.Equal("42", c.AuthorOf("1000").Id);                                                        // rule 1: message id
            Assert.Contains("/avatars/42/abc", c.AvatarUrl("42"));
            Assert.Equal("https://cdn.discordapp.com/attachments/300/1/a.png", c.AttachmentsOf("1000")[0].Url);
            Assert.Equal("42", c.UserByUsername("friend").Id);                                               // rule 3: unique username
            Assert.Equal("42", c.UserInChannel("300", "Friend").Id);                                         // rule 4: display name in its channel
            Assert.Null(c.UserInChannel("301", "Friend"));                                                    // never across channels
            Assert.Single(c.Authors("300"));
        }

        [Fact]
        public void One_exact_row_resolves_its_run_history_rows_only_themselves_and_no_avatar_means_discords_default()
        {
            Write(("1/0/https://discord.com/api/v9/channels/300/messages?limit=50", 1, Encoding.UTF8.GetBytes(
                "[{\"id\":\"1000\",\"author\":{\"id\":\"4194304\",\"username\":\"alex1\",\"global_name\":\"Alex\",\"avatar\":null}}," +
                " {\"id\":\"1001\",\"author\":{\"id\":\"43\",\"username\":\"alex2\",\"global_name\":\"Alex\",\"avatar\":\"b\"}}]")));
            var c = new ChromiumCache(_dir); c.RefreshNow();
            var live = new[] { new MessageInfo { Id = "1000", ChannelId = "300", Author = "Alex", Header = true }, new MessageInfo { Id = "2000", ChannelId = "300", Author = "Alex" } };
            c.CompleteRows(live, true);
            Assert.Equal("4194304", live[1].AuthorId);                                                       // same run as an exact row
            Assert.Equal("https://cdn.discordapp.com/embed/avatars/1.png", live[1].AvatarUrl);                // (4194304 >> 22) % 6 = 1
            var stored = new[] { new MessageInfo { Id = "1000", ChannelId = "300", Author = "Alex" }, new MessageInfo { Id = "2000", ChannelId = "300", Author = "Alex" } };
            c.CompleteRows(stored, false);
            Assert.Equal("4194304", stored[0].AuthorId);
            Assert.Null(stored[1].AuthorId);                                                                  // no header flags: no run, and "Alex" is two people here
        }

        [Fact]
        public void A_forwards_content_is_the_forwarded_messages_and_fills_its_hidden_spoiler()
        {
            Write(("1/0/https://discord.com/api/v9/channels/300/messages?limit=50", 1, Encoding.UTF8.GetBytes(
                "[{\"id\":\"1100\",\"content\":\"\",\"author\":{\"id\":\"43\",\"username\":\"alex2\",\"avatar\":\"b\"},\"message_snapshots\":[{\"message\":{\"content\":\"a ||secret|| b\"}}]}," +
                " {\"id\":\"1101\",\"content\":\"own\",\"author\":{\"id\":\"43\",\"username\":\"alex2\",\"avatar\":\"b\"}}]")));
            var c = new ChromiumCache(_dir); c.RefreshNow();
            Assert.Equal("a ||secret|| b", c.ContentOf("1100"));
            Assert.Equal("own", c.ContentOf("1101"));
            var row = new MessageInfo { Id = "1100", Text = "a  b", Formats = new System.Collections.Generic.List<FormatSpan> { new FormatSpan { Kind = "spoiler", At = 2, Length = 0 } } };   // Discord Desktop: the hidden spoiler has no text
            Assert.True(Markdown.FromContent(row, c.ContentOf("1100")));
            Assert.Equal("a secret b", row.Text);
        }

        [Fact]
        public void A_reply_preview_names_its_quoted_messages_author_and_search_hits_count_as_message_pages()
        {
            Write(("1/0/https://discord.com/api/v9/guilds/9/messages/search?content=x", 1, Encoding.UTF8.GetBytes(
                "{\"total_results\":1,\"messages\":[[{\"id\":\"1500\",\"channel_id\":\"301\",\"author\":{\"id\":\"44\",\"username\":\"seeker\",\"avatar\":\"s\"}}]]}")),
                  ("1/0/https://discord.com/api/v9/users/@me/mentions?limit=25", 2, Encoding.UTF8.GetBytes(
                "[{\"id\":\"1600\",\"channel_id\":\"302\",\"author\":{\"id\":\"45\",\"username\":\"pinger\",\"avatar\":null}}]")));
            var c = new ChromiumCache(_dir); c.RefreshNow();
            Assert.Equal("44", c.AuthorOf("1500").Id); Assert.Equal("45", c.UserByUsername("pinger").Id);
            Assert.Equal("46", ChromiumCache.UserOfAvatar("https://cdn.discordapp.com/avatars/46/h.webp?size=64"));
            Assert.Equal("47", ChromiumCache.UserOfAvatar("https://cdn.discordapp.com/guilds/9/users/47/avatars/g.webp?size=64"));
            Assert.Null(ChromiumCache.UserOfAvatar("https://discord.com/assets/5d6a5e9d7d77ac29.png"));                // a default avatar names nobody
            const string av = "https://cdn.discordapp.com/guilds/9/users/47/avatars/g.webp?size=64";
            c.Quoted("2000", av); c.Quoted("2002", "https://discord.com/assets/5d6a5e9d7d77ac29.png");
            var rows = new[] { new MessageInfo { Id = "2000", ChannelId = "301", Author = "Nobody Cached", Header = true }, new MessageInfo { Id = "2001", ChannelId = "301", Author = "Nobody Cached" },
                               new MessageInfo { Id = "2002", ChannelId = "301", Author = "Other", Header = true } };
            c.CompleteRows(rows, true);
            Assert.Equal(("47", av), (rows[1].AuthorId, rows[1].AvatarUrl));                                   // the quoted row's run, the avatar Discord draws there
            Assert.Null(rows[2].AuthorId);
        }

        [Fact]
        public void The_friends_response_names_every_friends_avatar_and_a_server_profile_its_nickname()
        {
            Write(("1/0/https://discord.com/api/v9/users/@me/relationships", 1, Encoding.UTF8.GetBytes(
                "[{\"id\":\"50\",\"type\":1,\"nickname\":null,\"user\":{\"id\":\"50\",\"username\":\"pal\",\"global_name\":\"Pal\",\"avatar\":\"p\"}}]")),
                  ("1/0/https://discord.com/api/v9/users/51/profile?with_mutual_guilds=true&guild_id=9", 2, Encoding.UTF8.GetBytes(
                "{\"user\":{\"id\":\"51\",\"username\":\"member\",\"avatar\":null},\"guild_member\":{\"nick\":\"Captain\",\"avatar\":null}}")));
            var c = new ChromiumCache(_dir); c.RefreshNow();
            Assert.Equal("50", c.UserByUsername("pal").Id);
            Assert.Contains("/avatars/50/p", c.AvatarUrl("50"));
            Assert.Equal("51", c.UserInServer(null, "Captain", "9")?.Id);
        }

        [Fact]
        public void A_channels_server_is_known_only_once_linked()
        {
            var c = new ChromiumCache(_dir);
            Assert.Null(c.ServerOf("301")); Assert.Null(c.ServerOf(null));
            c.LinkChannel("301", "9");
            Assert.Equal("9", c.ServerOf("301"));
        }

        [Fact]
        public void An_avatar_label_gives_its_username_in_any_script_or_nothing()
        {
            Assert.Equal("jdd2_42011", DesktopDiscord.HandleOfLabel("jdd2_42011, Online"));
            Assert.Equal("galva._.", DesktopDiscord.HandleOfLabel("galva._.、オフライン"));
            Assert.Equal("synkro_", DesktopDiscord.HandleOfLabel("synkro_"));
            Assert.Null(DesktopDiscord.HandleOfLabel("Alex Rivers, Online"));                                   // a display name is no username
            Assert.Null(DesktopDiscord.HandleOfLabel(""));
        }

        [Fact]
        public void The_desktop_box_holds_typed_markup_as_discord_renders_it()
        {
            Assert.True(DesktopDiscord.Holds("\uFEFF@jdd2 mention check\n", "<@1564405507823767724> mention check"));
            Assert.True(DesktopDiscord.Holds("see #general and @Alex Rivers", "see <#223456789012345678> and <@123456789012345678>"));
            Assert.True(DesktopDiscord.Holds("see \n\n\u2060feedback\n\uFEFF", "see <#699578268373876756>"));        // a channel link: icon, word joiner, name
            Assert.True(DesktopDiscord.Holds("nice  ", "nice <:pog:123456789012345678> "));                    // the emoji is an image
            Assert.True(DesktopDiscord.Holds("l1\nl2\n", "l1\nl2"));                                           // a pasted multi-line text: one line per Slate line
            Assert.True(DesktopDiscord.Holds("l1\n" + (char)0xFEFF + "\nl2\n", "l1\n\nl2"));                  // an empty line reads as Slate's placeholder
            Assert.False(DesktopDiscord.Holds("l1\nl2\n", "l1\nl3"));
            Assert.False(DesktopDiscord.Holds("@jdd2 mention chek", "<@1564405507823767724> mention check"));  // the words stay exact
            Assert.False(DesktopDiscord.Holds("mention check", "<@1564405507823767724> mention check"));
        }

        [Fact]
        public void A_member_group_label_gives_its_name_and_count_whatever_the_word()
        {
            void Is(string label, string name, int count) { var g = DesktopDiscord.MemberGroupOf(label); Assert.True(g.IsCategory); Assert.Equal(name, g.Name); Assert.Equal(count, g.Count); Assert.Equal("category:" + name, g.Id); }
            Is("Online, 47 members", "Online", 47);
            Is("Offline, 1,284 members", "Offline", 1284);
            Is("Level 5, 3 members", "Level 5", 3);                     // the group's own digits stay in its name
            Is("Mods, Admins, 2 members", "Mods, Admins", 2);
            Is("オンライン、12人", "オンライン", 12);
            Assert.Null(DesktopDiscord.MemberGroupOf("47 members"));     // no name
        }

        [Fact]
        public void Live_image_slots_take_the_attachments_created_with_their_message_and_nothing_on_a_count_mismatch()
        {
            const ulong msg = 1565065631852920962UL, att = 1565065631462588456UL;                            // measured pair, 0.09 s apart
            var png = new byte[] { 0x89, 0x50, 0x4e, 0x47 };
            Write(($"1/0/https://media.discordapp.net/attachments/300/{att}/image.png?ex=1", 1, png),
                  ($"1/0/https://media.discordapp.net/attachments/300/{att - (5000UL << 22)}/old.png", 2, png));   // 5 s earlier: outside the window
            var c = new ChromiumCache(_dir); c.RefreshNow();
            var rows = new[] { new MessageInfo { Id = (msg - (60000UL << 22)).ToString(), ChannelId = "300", Author = "a", Header = true },
                               new MessageInfo { Id = msg.ToString(), ChannelId = "300", Author = "b", Header = true, Attachments = { new AttachmentInfo { Type = "image", Name = "Image", Url = "" } } } };
            c.CompleteRows(rows, true);
            Assert.Equal($"https://media.discordapp.net/attachments/300/{att}/image.png?ex=1", rows[1].Attachments[0].Url);
            var two = new[] { new MessageInfo { Id = msg.ToString(), ChannelId = "300", Author = "b", Header = true,
                                                Attachments = { new AttachmentInfo { Type = "image", Url = "" }, new AttachmentInfo { Type = "image", Url = "" } } } };
            c.CompleteRows(two, true);
            Assert.All(two[0].Attachments, a => Assert.Equal("", a.Url));                                    // 2 slots, 1 candidate → nothing
        }

        [Fact]
        public void Rows_evicted_from_discords_cache_resolve_from_the_store_in_one_read_and_a_scan_that_learned_something_says_so()
        {
            Write(("1/0/https://discord.com/api/v9/channels/300/messages?limit=50", 1, Encoding.UTF8.GetBytes(
                "[{\"id\":\"1000\",\"author\":{\"id\":\"42\",\"username\":\"friend\",\"global_name\":\"Friend\",\"avatar\":\"a\"}}]")));
            var path = Path.Combine(_dir, "store.db");
            using (var store = new CacheStore(path))
            {
                store.PutUsers(new[] { new CacheStore.UserRow { Id = "43", Username = "gone", GlobalName = "Gone", Avatar = "g", Seen = 1 } });
                store.Upsert("@me/300", new[] { new MessageInfo { Id = "900", ChannelId = "300", AuthorId = "43", Author = "Gone",
                                                                  Attachments = { new AttachmentInfo { Type = "image", Url = "https://cdn.discordapp.com/attachments/300/1/s.png" } } } });
                Assert.Equal(new[] { "900" }, store.Rows(new[] { "900", "901", null, "900" }).Keys);
                var c = new ChromiumCache(_dir); var learned = new System.Threading.ManualResetEventSlim();
                c.Learned += learned.Set; c.Attach(store); c.RefreshNow();                                       // Attach scans in the background already
                Assert.True(learned.Wait(5000));                                                                 // the message page was new
                var rows = new[] { new MessageInfo { Id = "900", ChannelId = "300", Author = "Gone", Header = true, Attachments = { new AttachmentInfo { Type = "image", Url = "" } } },
                                   new MessageInfo { Id = "1000", ChannelId = "300", Author = "Friend", Header = true } };
                c.CompleteRows(rows, true);
                Assert.Equal(("43", "42"), (rows[0].AuthorId, rows[1].AuthorId));
                Assert.Equal("https://cdn.discordapp.com/attachments/300/1/s.png", rows[0].Attachments[0].Url);
            }
        }

        [Fact]
        public void A_display_name_two_users_share_maps_to_nobody()
        {
            Write(("1/0/https://discord.com/api/v9/channels/300/messages?limit=50", 1, Encoding.UTF8.GetBytes(
                "[{\"id\":\"1\",\"author\":{\"id\":\"42\",\"username\":\"alex1\",\"global_name\":\"Alex\",\"avatar\":\"a\"}}," +
                " {\"id\":\"2\",\"author\":{\"id\":\"43\",\"username\":\"alex2\",\"global_name\":\"Alex\",\"avatar\":\"b\"}}]")),
                  ("1/0/https://discord.com/api/v9/channels/300/messages/2/reactions/%E2%9D%A4/?limit=100", 2, Encoding.UTF8.GetBytes(
                "[{\"id\":\"44\",\"username\":\"saeko\",\"global_name\":\"Saeko\",\"avatar\":\"c\"}]")));
            var c = new ChromiumCache(_dir); c.RefreshNow();
            Assert.Null(c.UserInChannel("300", "Alex"));                                                      // ambiguous → no image, never a guess
            Assert.Equal("43", c.AuthorOf("2").Id);                                                           // the exact route still works
            Assert.Equal("44", c.UserInChannel("300", "Saeko").Id);                                          // a reactor on this channel's message is in the channel
        }

        /// <summary>
        /// A "GIF" that arrived live (Discord Desktop: IA2 gives its video no src, the cache has no page for it) shows a placeholder; the rows keep
        /// asking for a rescan, and once Discord refetches the channel the same embed takes its poster and MP4 in place.
        /// </summary>
        [Fact]
        public void A_live_gif_placeholder_fills_in_place_once_the_cache_holds_its_message()
        {
            const string author = "{\"id\":\"42\",\"username\":\"friend\",\"global_name\":\"Friend\",\"avatar\":\"a\"}";
            var older = ("1/0/https://discord.com/api/v9/channels/300/messages?limit=50", 1, Encoding.UTF8.GetBytes("[{\"id\":\"1000\",\"author\":" + author + "}]"));
            Write(older);
            var c = new ChromiumCache(_dir); c.RefreshNow();
            var gif = new EmbedInfo { Inline = true, Gifv = true };
            var rows = new[] { new MessageInfo { Id = "1001", ChannelId = "300", Author = "Friend", Header = true, Embeds = { gif } } };
            c.CompleteRows(rows, true);
            Assert.True(gif.MediaMissing && gif.Drawn && gif.MediaKind == MediaKind.Gif, "no page holds it yet: the placeholder");
            var raised = new System.Collections.Generic.List<string>(); gif.PropertyChanged += (s, e) => raised.Add(e.PropertyName);

            Write(older, ("1/0/https://discord.com/api/v9/channels/300/messages?after=1000&limit=50", 2, Encoding.UTF8.GetBytes(
                "[{\"id\":\"1001\",\"author\":" + author + ",\"embeds\":[{\"type\":\"gifv\",\"url\":\"https://tenor.com/view/x\"," +
                "\"thumbnail\":{\"url\":\"https://media.tenor.com/x.png\",\"proxy_url\":\"https://images-ext-1.discordapp.net/external/p/https/media.tenor.com/x.png\"}," +
                "\"video\":{\"url\":\"https://media.tenor.com/x.mp4\",\"proxy_url\":\"https://images-ext-1.discordapp.net/external/v/https/media.tenor.com/x.mp4\"}}]}]")));
            for (var i = 0; i < 100 && gif.MediaMissing; i++) { c.CompleteRows(rows, true); System.Threading.Thread.Sleep(50); }   // each poll's Recomplete; its RefreshSoon rescans
            Assert.Same(gif, rows[0].Embeds.Single());
            Assert.False(gif.MediaMissing, "the rescan's page fills the shown embed");
            Assert.Equal("https://images-ext-1.discordapp.net/external/p/https/media.tenor.com/x.png", gif.ImageUrl);
            Assert.Equal("https://images-ext-1.discordapp.net/external/v/https/media.tenor.com/x.mp4", gif.VideoUrl);
            Assert.Contains(nameof(EmbedInfo.MediaMissing), raised);
        }
    }
}

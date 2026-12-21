using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Xunit;

namespace DiscordBridge.Tests
{
    /// <summary>The shown rows: opens, the poll's tail and follow, stored rows, grouping.</summary>
    [Collection("ViewModel")]
    public class ViewModelRowsTests : ViewModelTestBase
    {
        [Fact]
        public async Task Open_drops_cached_rows_the_page_no_longer_shows_and_fixes_stale_authors()
        {
            _cache.Upsert("@me/300", new[]
            {
                new MessageInfo { Id = "999", Author = "friend", Text = "older, not rendered" },
                new MessageInfo { Id = "1000", Author = "friend\u00a0[TAG],", Text = "hi" },     // stored by an older build
                new MessageInfo { Id = "1001", Author = "me", Text = "hello" },                  // the nonce row of 1002, stored before the ack
            });
            _web.Messages = new System.Collections.Generic.List<MessageInfo> { new MessageInfo { Id = "1000", Author = "friend", Text = "hi" }, new MessageInfo { Id = "1002", Author = "me", Text = "hello" } };
            await _vm.RunAsync("dm.open:300");
            Assert.Equal(new[] { "999", "1000", "1002" }, _vm.Messages.Select(m => m.Id).ToArray());
            Assert.Equal("friend", _vm.Messages[1].Author);
            Assert.Equal(new[] { "999", "1000", "1002" }, _cache.Recent("@me/300").Select(m => m.Id).ToArray());
            Assert.Equal("friend", _cache.Recent("@me/300")[1].Author);
        }

        [Fact]
        public async Task A_stored_row_without_image_urls_takes_them_when_the_same_message_comes_with_them()
        {
            _cache.Upsert("@me/300", new[] { new MessageInfo { Id = "1000", Author = "friend", Text = "look", Attachments = { new AttachmentInfo { Type = "image", Name = "Image", Url = "" } } } });
            _web.Messages = Rows("300", "1000"); _web.Messages[0].Author = "friend"; _web.Messages[0].Text = "look";
            _web.Messages[0].Attachments.Add(new AttachmentInfo { Type = "image", Name = "a.png", Url = "https://cdn.discordapp.com/attachments/300/1/a.png" });
            await _vm.RunAsync("dm.open:300");
            Assert.Equal("https://cdn.discordapp.com/attachments/300/1/a.png", _vm.Messages[0].Attachments[0].Url);   // same count, URL now known: replaced
            Assert.Equal("https://cdn.discordapp.com/attachments/300/1/a.png", _cache.Recent("@me/300")[0].Attachments[0].Url);
        }

        /// <summary>An attachment removed in Discord: the live row renders fewer slots than the stored and shown copies hold, and its placeholder goes
        /// (also a URL-less slot stored for a sticker); the store follows.</summary>
        [Fact]
        public async Task A_removed_attachment_leaves_no_placeholder()
        {
            _cache.Upsert("@me/300", new[]
            {
                new MessageInfo { Id = "1000", Author = "friend", Text = "look", Attachments = { new AttachmentInfo { Type = "image", Url = "https://cdn.discordapp.com/attachments/300/1/a.png" }, new AttachmentInfo { Type = "image", Url = "https://cdn.discordapp.com/attachments/300/2/b.png" } } },
                new MessageInfo { Id = "1001", Author = "friend", Text = "", Attachments = { new AttachmentInfo { Type = "media", Name = "Sticker", Url = "" } } },
            });
            _web.Messages = Rows("300", "1000", "1001"); _web.Messages[0].Text = "look"; _web.Messages[1].Text = "";
            _web.Messages[0].Attachments.Add(new AttachmentInfo { Type = "image", Url = "" }); _web.Messages[0].AttachmentsShown = 1; _web.Messages[0].Edited = true;
            _web.Messages[1].AttachmentsShown = 0;
            await _vm.RunAsync("dm.open:300");
            Assert.Single(_vm.Messages[0].Attachments); Assert.Empty(_vm.Messages[1].Attachments);
            await _vm.CacheWrites;
            Assert.Single(_cache.Recent("@me/300")[0].Attachments); Assert.Empty(_cache.Recent("@me/300")[1].Attachments);
            await _vm.RefreshLightAsync();
            Assert.Single(_vm.Messages[0].Attachments); Assert.Empty(_vm.Messages[1].Attachments);
        }

        [Fact]
        public async Task A_second_picture_read_later_joins_the_one_known()
        {
            const string a = "https://cdn.discordapp.com/attachments/300/1/a.png", b = "https://cdn.discordapp.com/attachments/300/2/b.png";
            _cache.Upsert("@me/300", new[] { new MessageInfo { Id = "1000", Author = "friend", Text = "look", Attachments = { new AttachmentInfo { Type = "image", Url = a } } } });   // read while the second loaded
            _web.Messages = Rows("300", "1000"); _web.Messages[0].Text = "look"; _web.Messages[0].AttachmentsShown = 2;
            _web.Messages[0].Attachments.Add(new AttachmentInfo { Type = "image", Url = "" }); _web.Messages[0].Attachments.Add(new AttachmentInfo { Type = "image", Url = "" });
            await _vm.RunAsync("dm.open:300");
            Assert.Equal(2, _vm.Messages[0].Attachments.Count);
            _web.Messages = Rows("300", "1000"); _web.Messages[0].Text = "look"; _web.Messages[0].AttachmentsShown = 2;
            _web.Messages[0].Attachments.Add(new AttachmentInfo { Type = "image", Url = a }); _web.Messages[0].Attachments.Add(new AttachmentInfo { Type = "image", Url = b });
            await _vm.RefreshLightAsync();
            Assert.Equal(new[] { a, b }, _vm.Messages[0].Attachments.Select(x => x.Url));
            var one = new MessageInfo { Id = "1", AttachmentsShown = 2, Attachments = { new AttachmentInfo { Type = "image", Url = a } } };   // one of two listed: another read's two, whole
            Assert.True(one.FillBlanks(new MessageInfo { Id = "1", Attachments = { new AttachmentInfo { Type = "image", Url = a }, new AttachmentInfo { Type = "image", Url = b } } }));
            Assert.Equal(2, one.Attachments.Count);
        }

        [Fact]
        public async Task Poll_appends_the_tail_and_counts_new_messages()
        {
            await _vm.RunAsync("dm.open:300");
            Assert.Equal(0, _vm.NewMessageCount);
            _web.Messages.Add(new MessageInfo { Id = "1002", Author = "friend", Text = "new" });
            await _vm.RefreshLightAsync();
            Assert.Equal(3, _vm.Messages.Count); Assert.Equal(1, _vm.NewMessageCount); Assert.Equal("1002", _vm.Messages[2].Id);
            await _vm.CacheWrites; Assert.Equal(3, _cache.Stats().Item1);   // polls write in the background
            _web.Messages[2] = new MessageInfo { Id = "1003", Author = "friend", Text = "new" };   // the ack re-keyed the row (temporary id → real id): one message, not two
            _web.Messages[0] = new MessageInfo { Id = "1000", Author = "friend", Text = "hi", Reactions = { new ReactionInfo { Emoji = "👍", Count = 1 } } };   // a reaction on an old row arrives through Recent
            await _vm.RefreshLightAsync();
            Assert.Equal(new[] { "1000", "1001", "1003" }, _vm.Messages.Select(m => m.Id).ToArray());
            Assert.Single(_vm.Messages[0].Reactions);
            await _vm.CacheWrites; Assert.Equal(3, _cache.Stats().Item1);   // polls write in the background
            await _vm.RunAsync("msgs.older");                 // fake has nothing older → exhausted
            Assert.True(_vm.HistoryDone);
        }

        [Fact]
        public async Task LatestMessage_is_the_newest_incoming_row_of_a_poll_never_ours_or_a_stored_one()
        {
            _cache.PutUsers(new[] { new CacheStore.UserRow { Id = "11", Username = "fake", Seen = 1 }, new CacheStore.UserRow { Id = "22", Username = "friend", Seen = 1 } });
            _web.Messages[0].AuthorId = "22";
            await _vm.RunAsync("dm.open:300");
            Assert.Null(_vm.LatestMessage);                                                              // what the open showed is not new
            _web.Messages.Add(new MessageInfo { Id = "1002", AuthorId = "22", Author = "friend", Text = "a" });
            _web.Messages.Add(new MessageInfo { Id = "1003", AuthorId = "11", Author = "fake", Text = "mine" });
            _web.Messages.Add(new MessageInfo { Id = "1004", Author = "who", Text = "author unknown" });
            await _vm.RefreshLightAsync();
            Assert.Equal("1002", _vm.LatestMessage.Id);
            await _vm.RunAsync("dm.open:301");
            Assert.Equal("1002", _vm.LatestMessage.Id);                                                 // kept across conversations
        }

        [Fact]
        public async Task Poll_follows_a_switch_made_in_Discord_and_never_merges_the_other_chat()
        {
            _web.Messages = Rows("300", "1000", "1001");
            await _vm.RunAsync("dm.open:300");
            _web.Messages = Rows("200", "5000", "5001"); _web.Path = "/channels/100/200";   // the user opened a server channel in Discord
            _web.Members = new List<MemberInfo> { new MemberInfo { Id = "401", Name = "member" } };
            await _vm.RefreshLightAsync();
            Assert.Equal("100/200", _vm.OpenConversation); Assert.Equal("100", _vm.OpenGuildId);
            Assert.Equal(new[] { "5000", "5001" }, _vm.Messages.Select(m => m.Id).ToArray());
            Assert.Contains("channels:100", _web.Calls);
            Assert.Equal(0, _vm.NewMessageCount);
            Assert.Equal(new[] { "401" }, _vm.Members.Select(m => m.Id));   // a follow reads members like an open
        }

        [Fact]
        public async Task Startup_shows_where_Discord_already_is()
        {
            _cache.Upsert("100/200", Rows("200", "4000"));                              // seen in an earlier run
            _web.Messages = Rows("200", "5000", "5001"); _web.Path = "/channels/100/200";
            await _vm.RefreshLightAsync();                                              // nothing opened in the plugin yet
            Assert.Equal("100/200", _vm.OpenConversation); Assert.Equal("100", _vm.OpenGuildId);
            Assert.Equal(new[] { "4000", "5000", "5001" }, _vm.Messages.Select(m => m.Id).ToArray());
            Assert.Contains("channels:100", _web.Calls);
            Assert.Equal(new[] { "400" }, _vm.Members.Select(m => m.Id));
        }

        [Fact]
        public async Task Desktop_follow_reads_the_path_only_on_a_switch()
        {
            _desktop.NoPollPath = true; _vm.Mode = BridgeViewModel.BackendMode.Desktop;
            _desktop.Messages = Rows("300", "1000", "1001");
            await _vm.RunAsync("dm.open:300");
            _desktop.Calls.Clear();
            await _vm.RefreshLightAsync();
            Assert.DoesNotContain("path", _desktop.Calls);                 // same channel: no path read
            _desktop.Messages = Rows("301", "7000"); _desktop.Path = "/channels/@me/301";
            await _vm.RefreshLightAsync();
            Assert.Equal("@me/300", _vm.OpenConversation);                 // no URL on desktop: one sighting is not a switch yet
            await _vm.RefreshLightAsync();
            Assert.Contains("path", _desktop.Calls);
            Assert.Equal("@me/301", _vm.OpenConversation);
            Assert.Equal(new[] { "7000" }, _vm.Messages.Select(m => m.Id).ToArray());
        }

        [Fact]
        public async Task Desktop_follows_the_url_into_a_call_view_that_renders_no_rows()
        {
            _vm.Mode = BridgeViewModel.BackendMode.Desktop;
            _cache.Upsert("100/200", Rows("200", "4000"));                     // the server's last text channel, stored
            _desktop.Messages = Rows("300", "1000"); await _vm.RunAsync("dm.open:300");
            _desktop.Messages = new List<MessageInfo>(); _desktop.Path = "/channels/100/210";   // Discord opens the server on a voice channel's call view
            await _vm.RunAsync("guild.open:100");
            Assert.Equal("100/210", _vm.OpenConversation);
            Assert.DoesNotContain(_vm.Messages, m => m.Id == "4000");          // the stored guess is gone: nothing to react to that Discord does not show
        }

        [Fact]
        public async Task Stored_rows_shown_before_the_live_read_draw_their_emoji()
        {
            _vm.Mode = BridgeViewModel.BackendMode.Desktop;
            var row = Rows("200", "4000"); row[0].Text = "nice 👍"; _cache.Upsert("100/200", row); _cache.Touch(new CacheStore.Conversation { Id = "100/200", Guild = "100" });
            MessageInfo shown = null; _desktop.OnOpenGuild = () => shown = _vm.Messages.FirstOrDefault(m => m.Id == "4000");
            await _vm.RunAsync("guild.open:100");                                // the server's last stored channel stands in while Discord switches
            Assert.NotNull(shown);
            Assert.Contains(shown.Parts, p => p.IsEmoji && p.Text == "👍");
        }

        [Fact]
        public async Task A_reply_preview_draws_the_quoted_rows_own_custom_emoji()
        {
            _web.Messages = new System.Collections.Generic.List<MessageInfo>
            {
                new MessageInfo { Id = "1000", Author = "friend", Text = "look :pog:", EmojiUrls = new System.Collections.Generic.Dictionary<string, string> { ["pog"] = "https://cdn.discordapp.com/emojis/900.webp?size=48" } },
                new MessageInfo { Id = "1001", Author = "me", Text = "nice 👍", ReplyId = "1000", ReplyTo = "friend: look :pog: 🎉" },
            };
            await _vm.RunAsync("dm.open:300");
            var reply = _vm.Messages.First(m => m.Id == "1001");
            Assert.Contains(reply.ReplyParts, p => p.IsEmoji && p.Text == ":pog:" && p.ImageUrl.Contains("/emojis/900."));
            Assert.Contains(reply.ReplyParts, p => p.IsEmoji && p.Text == "🎉");
        }

        [Fact]
        public async Task Our_own_open_is_not_undone_by_the_rows_Discord_still_shows()
        {
            _desktop.NoPollPath = true; _vm.Mode = BridgeViewModel.BackendMode.Desktop;
            _desktop.Messages = Rows("300", "1000", "1001");
            await _vm.RunAsync("dm.open:300");
            await _vm.RunAsync("ch.open:100/200");                         // Discord swaps the message list after the selected link
            await _vm.RefreshLightAsync(); await _vm.RefreshLightAsync(); await _vm.RefreshLightAsync();
            Assert.Equal("100/200", _vm.OpenConversation);
            Assert.Empty(_vm.Messages);                                     // the old rows are not shown under the new channel
            _desktop.Messages = Rows("200", "5000");
            await _vm.RefreshLightAsync();
            Assert.Equal(new[] { "5000" }, _vm.Messages.Select(m => m.Id).ToArray());
        }

        [Fact]
        public async Task A_toggled_count_refreshes_and_rows_keep_their_own_known_avatar_only()
        {
            _cache.Upsert("@me/300", new[] { new MessageInfo { Id = "1000", Author = "friend", AvatarUrl = "https://cdn.discordapp.com/avatars/1/a.png", Text = "hi" } });
            _desktop.NoPollPath = true; _vm.Mode = BridgeViewModel.BackendMode.Desktop;
            _desktop.Messages = Rows("300", "1000", "1001"); _desktop.Messages[0].Author = "friend"; _desktop.Messages[1].Author = "friend";
            _desktop.Messages[0].Reactions.Add(new ReactionInfo { Emoji = "❤️", Count = 1 });
            await _vm.RunAsync("dm.open:300");
            Assert.Equal("https://cdn.discordapp.com/avatars/1/a.png", _vm.Messages[0].AvatarUrl);   // the same message keeps its known avatar
            Assert.True(string.IsNullOrEmpty(_vm.Messages[1].AvatarUrl));                              // never borrowed by author name
            Assert.Equal("https://cdn.discordapp.com/avatars/1/a.png", _cache.Recent("@me/300")[0].AvatarUrl);
            _desktop.Messages[0] = new MessageInfo { Id = "1000", ChannelId = "300", Author = "friend", Text = "t1000", Reactions = { new ReactionInfo { Emoji = "❤️", Count = 2 } } };
            await _vm.RefreshLightAsync();
            Assert.Equal(2, _vm.Messages[0].Reactions[0].Count);
        }

        [Fact]
        public async Task Rows_of_another_channel_never_merge()
        {
            _web.Messages = Rows("300", "1000");
            await _vm.RunAsync("dm.open:300");
            _web.Messages = Rows("300", "1000", "1001"); _web.Messages.Add(new MessageInfo { Id = "1002", ChannelId = "999", Text = "search panel row" });
            await _vm.RefreshLightAsync();
            Assert.Equal(new[] { "1000", "1001" }, _vm.Messages.Select(m => m.Id).ToArray());
        }

        [Fact]
        public void Grouping_follows_author_time_replies_and_system_rows()
        {
            Func<int, string> at = min => ((((ulong)new DateTimeOffset(2026, 10, 28, 12, 0, 0, TimeSpan.Zero).AddMinutes(min).ToUnixTimeMilliseconds() - 1420070400000UL) << 22)).ToString();
            var rows = new System.Collections.Generic.List<MessageInfo>
            {
                new MessageInfo { Id = at(0), AuthorId = "a", Author = "A" },
                new MessageInfo { Id = at(3), AuthorId = "a", Author = "A" },                  // grouped
                new MessageInfo { Id = at(4), AuthorId = "a", Author = "A", ReplyTo = "B: x" }, // reply: header
                new MessageInfo { Id = at(5), AuthorId = "b", Author = "B" },                  // other author
                new MessageInfo { Id = at(13), AuthorId = "b", Author = "B" },                 // 8 min later
                new MessageInfo { Id = at(14), IsSystem = true },                               // system: no header
                new MessageInfo { Id = at(15), AuthorId = "b", Author = "B" },                 // after a system row
            };
            BridgeViewModel.Group(rows);
            Assert.Equal(new[] { true, false, true, true, true, false, true }, rows.Select(m => m.ShowHeader).ToArray());
            Assert.All(rows, m => Assert.False(string.IsNullOrEmpty(m.TimeText)));
            // a follow-up read without its avatar carries the run's (owner): same author by id, avatar from the header row
            var run = new System.Collections.Generic.List<MessageInfo>
            {
                new MessageInfo { Id = at(0), AuthorId = "a", Author = "A", AvatarUrl = "https://cdn.discordapp.com/avatars/a/h.webp" },
                new MessageInfo { Id = at(1), AuthorId = "a", Author = "A" },
                new MessageInfo { Id = at(2), AuthorId = "a", Author = "A" },
            };
            BridgeViewModel.Group(run);
            Assert.All(run, m => Assert.Equal("https://cdn.discordapp.com/avatars/a/h.webp", m.AvatarUrl));
            Assert.Equal(new[] { true, false, false }, run.Select(m => m.ShowHeader).ToArray());
            // shown rows flip in place: a regroup raises only what changed (every poll regroups)
            var raised = new System.Collections.Generic.List<string>(); foreach (var m in run) m.PropertyChanged += (s, e) => raised.Add(((MessageInfo)s).Id + "." + e.PropertyName);
            BridgeViewModel.Group(run); Assert.Empty(raised);
            run[1].AuthorId = "b"; raised.Clear(); BridgeViewModel.Group(run);
            Assert.Equal(new[] { run[1].Id + ".ShowHeader", run[2].Id + ".ShowHeader" }, raised.ToArray());
        }
    }
}

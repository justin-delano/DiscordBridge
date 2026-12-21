using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Xunit;

namespace DiscordBridge.Tests
{
    /// <summary>Message actions: compose modes, reactions, polls, pins, links, jumps and the emoji browser.</summary>
    [Collection("ViewModel")]
    public class ViewModelComposeTests : ViewModelTestBase
    {
        [Fact]
        public void The_character_counter_shows_near_the_limit_and_goes_negative_past_it()
        {
            _vm.ComposeText = new string('a', 100);
            Assert.Equal("", _vm.ComposeCountText); Assert.Equal(1900, _vm.ComposeRemaining); Assert.False(_vm.ComposeOverLimit);
            _vm.ComposeText = new string('a', 1801);
            Assert.Equal("199", _vm.ComposeCountText);
            _vm.ComposeText = new string('a', 1999) + "😀";   // one code point, two UTF-16 units: counted as Discord counts
            Assert.Equal("0", _vm.ComposeCountText); Assert.False(_vm.ComposeOverLimit);
            _vm.ComposeText = new string('a', 2001);
            Assert.Equal("-1", _vm.ComposeCountText); Assert.True(_vm.ComposeOverLimit);
            _vm.ComposeText = "";
            Assert.Equal("", _vm.ComposeCountText); Assert.Equal(2000, _vm.ComposeLimit);
        }

        [Fact]
        public async Task Reactors_page_until_every_emoji_holds_its_count()
        {
            _web.Messages[0].Reactions.Add(new ReactionInfo { Emoji = "👍", Count = 3 });
            await _vm.RunAsync("dm.open:300");
            Assert.True(_vm.Select("message", "1001")); await _vm.RunAsync("msg.reactors");   // no reactions: Discord is not asked
            Assert.DoesNotContain(_web.Calls, c => c.StartsWith("reactors:")); Assert.Empty(_vm.Reactors);
            Assert.True(_vm.Select("message", "1000")); await _vm.RunAsync("msg.reactors");   // the first reaction
            Assert.Equal(2, _vm.Reactors.Count); Assert.Equal("👍", _vm.ReactorsEmoji); Assert.False(_vm.ReactorsDone);
            Assert.All(_vm.Reactors, r => Assert.False(string.IsNullOrEmpty(r.EmojiUrl)));
            await _vm.RunAsync("reactors.more");
            Assert.Contains("reactors:1000|👍+", _web.Calls); Assert.Equal(3, _vm.Reactors.Count); Assert.True(_vm.ReactorsDone);
            await _vm.RunAsync("msg.reactors:1000|❤️");   // another reaction: its own list
            Assert.Single(_vm.Reactors); Assert.Equal("c", _vm.Reactors[0].Username); Assert.True(_vm.ReactorsDone);
            var asked = _web.Calls.Count(c => c.StartsWith("reactors:"));
            await _vm.RunAsync("msg.reactors:1000|❤️");   // the list shown again, counts unchanged: no modal
            Assert.Equal(asked, _web.Calls.Count(c => c.StartsWith("reactors:"))); Assert.Single(_vm.Reactors);
            _vm.Messages.First(m => m.Id == "1000").Reactions[0].Count = 4;   // someone reacted since
            await _vm.RunAsync("msg.reactors:1000|❤️");
            Assert.Equal(asked + 1, _web.Calls.Count(c => c.StartsWith("reactors:")));
            Assert.Equal("msg.reactors:1000|👍", new ReactionInfo { MessageId = "1000", Emoji = "👍" }.ReactorsCommand);
        }

        [Fact]
        public async Task Link_open_opens_discord_links_here_and_web_links_in_the_browser()
        {
            var browsed = new List<string>(); var was = BridgeViewModel.Browse; BridgeViewModel.Browse = browsed.Add;
            try
            {
                await _vm.RunAsync("link.open:https://discord.com/channels/@me/300/1000");
                Assert.Contains("dm:300", _web.Calls); Assert.Equal("1000", _vm.JumpTarget?.Id);
                await _vm.RunAsync("link.open:https://canary.discord.com/channels/100/200");
                Assert.Contains("ch:100/200", _web.Calls);
                await _vm.RunAsync("link.open:https://example.com/a?b=1"); Assert.Equal(new[] { "https://example.com/a?b=1" }, browsed);
                Assert.Equal("ok", _vm.LastResult);
                await _vm.RunAsync("link.open:file:///C:/Windows/notepad.exe"); Assert.Equal("refused", _vm.LastResult); Assert.Single(browsed);
                await _vm.RunAsync("dm.open:300"); _web.Path = "/channels/@me/300/1000";   // Discord moved to the chip's message
                await _vm.RunAsync("link.mention:1001|1"); Assert.Contains("mention:1001|1", _web.Calls); Assert.Equal("ok", _vm.LastResult); Assert.Equal("1000", _vm.JumpTarget?.Id);
            }
            finally { BridgeViewModel.Browse = was; }
        }

        [Fact]
        public async Task Poll_ticks_are_ours_until_the_vote_sends_them()
        {
            PollInfo P(bool multi) => new PollInfo { Question = "q", Multi = multi, Answers = { new PollAnswer { Index = 1, Text = "a" }, new PollAnswer { Index = 2, Text = "b" }, new PollAnswer { Index = 3, Text = "c" } } };
            _web.Messages.Add(new MessageInfo { Id = "1002", Author = "friend", Text = "", Poll = P(true) });
            _web.Messages.Add(new MessageInfo { Id = "1003", Author = "friend", Text = "", Poll = P(false) });
            await _vm.RunAsync("dm.open:300");
            await _vm.RunAsync("poll.vote:1002"); Assert.Equal("refused", _vm.LastResult); Assert.DoesNotContain(_web.Calls, c => c.StartsWith("vote:"));   // nothing ticked
            await _vm.RunAsync("poll.tick:1002|1"); await _vm.RunAsync("poll.tick:1002|3"); await _vm.RunAsync("poll.tick:1002|2"); await _vm.RunAsync("poll.tick:1002|2");
            var shown = _vm.Messages.First(m => m.Id == "1002").Poll;
            Assert.Equal(new[] { true, false, true }, shown.Answers.Select(a => a.Selected)); Assert.Equal("poll.vote:1002", shown.VoteCommand); Assert.Equal("poll.tick:1002|2", shown.Answers[1].TickCommand);
            Assert.DoesNotContain(_web.Calls, c => c.StartsWith("vote:"));   // ticks never reach Discord
            await _vm.RunAsync("poll.vote:1002"); Assert.Contains("vote:1002|1,3", _web.Calls); Assert.Equal("ok", _vm.LastResult);
            Assert.All(_vm.Messages.First(m => m.Id == "1002").Poll.Answers, a => Assert.False(a.Selected));   // sent: ticks cleared
            await _vm.RunAsync("poll.tick:1003|1"); await _vm.RunAsync("poll.tick:1003|2");   // one answer only
            Assert.Equal(new[] { false, true, false }, _vm.Messages.First(m => m.Id == "1003").Poll.Answers.Select(a => a.Selected));
            await _vm.RunAsync("poll.vote:1003|3"); Assert.Contains("vote:1003|3", _web.Calls);   // the argument's answers
            await _vm.RunAsync("poll.unvote:1003"); Assert.Contains("unvote:1003", _web.Calls);
            await _vm.RunAsync("poll.results:1003"); Assert.Contains("pollview:1003|True", _web.Calls);
            await _vm.RunAsync("poll.back:1003"); Assert.Contains("pollview:1003|False", _web.Calls);
            await _vm.RunAsync("poll.tick:1003|9"); Assert.Equal("failed", _vm.LastResult);
        }

        [Fact]
        public async Task An_ended_poll_refuses_ticks_and_votes()
        {
            _web.Messages.Add(new MessageInfo { Id = "1004", Author = "friend", Text = "", Poll = new PollInfo { Question = "q", Results = true, Closed = true, Answers = { new PollAnswer { Index = 1, Text = "a", Votes = 2 } } } });
            await _vm.RunAsync("dm.open:300");
            await _vm.RunAsync("poll.tick:1004|1"); Assert.Equal("refused", _vm.LastResult);
            await _vm.RunAsync("poll.vote:1004|1"); Assert.Equal("refused", _vm.LastResult);
            await _vm.RunAsync("poll.unvote:1004"); Assert.Equal("refused", _vm.LastResult);
            Assert.DoesNotContain(_web.Calls, c => c.StartsWith("vote:") || c.StartsWith("unvote:"));
        }

        [Fact]
        public async Task Poll_voters_fill_the_reactors_popout_per_answer_and_page()
        {
            _web.Messages.Add(new MessageInfo { Id = "1005", Author = "friend", Text = "", Poll = new PollInfo { Question = "q", Results = true, TotalVotes = 4,
                Answers = { new PollAnswer { Index = 1, Text = "a", Votes = 3 }, new PollAnswer { Index = 2, Text = "b", Votes = 1 } } } });
            foreach (var u in new[] { "u1", "u2", "u3" }) _web.VoterRows.Add(new ReactorInfo { Emoji = "a", EmojiCount = 3, Name = u.ToUpper(), Username = u });
            _web.VoterRows.Add(new ReactorInfo { Emoji = "b", EmojiCount = 1, Name = "U4", Username = "u4" });
            await _vm.RunAsync("dm.open:300");
            Assert.Equal("poll.voters:1005", _vm.Messages.First(m => m.Id == "1005").Poll.VotersCommand);
            await _vm.RunAsync("poll.voters:1005");
            Assert.True(_vm.ReactorsShown); Assert.True(_vm.ReactorsVoters); Assert.Equal("a", _vm.ReactorsEmoji);
            Assert.Equal(new[] { "u1", "u2" }, _vm.Reactors.Select(r => r.Username)); Assert.False(_vm.ReactorsDone);
            await _vm.RunAsync("reactors.more"); Assert.Contains("voters:1005|1+", _web.Calls);
            Assert.Equal(new[] { "u1", "u2", "u3" }, _vm.Reactors.Select(r => r.Username)); Assert.True(_vm.ReactorsDone);
            await _vm.RunAsync("msg.reactors");   // the popout's own load keeps the answer it lists
            Assert.True(_vm.ReactorsVoters); Assert.DoesNotContain(_web.Calls, c => c.StartsWith("reactors:"));
            await _vm.RunAsync("poll.voters:1005|2"); Assert.Equal(new[] { "u4" }, _vm.Reactors.Select(r => r.Username)); Assert.Equal("b", _vm.ReactorsEmoji); Assert.True(_vm.ReactorsDone);
            await _vm.RunAsync("poll.voters:1005|3"); Assert.Equal("failed", _vm.LastResult);   // no such answer
        }

        [Fact]
        public async Task A_link_jump_arrives_and_the_present_brings_Discord_back_too()
        {
            await _vm.RunAsync("dm.open:300");
            Assert.Single(_web.Calls, "present"); Assert.True(_web.Calls.IndexOf("present") > _web.Calls.IndexOf("messages"));   // an open ends at Discord's newest rows, after its read
            _web.Calls.Clear();
            _web.Path = "/channels/100/200/1000";   // the chip's target: another conversation, Discord on that message's window
            await _vm.RunAsync("link.mention:1001|0");
            Assert.Equal("100/200", _vm.OpenConversation); Assert.DoesNotContain("still loading", _vm.Status); Assert.Equal("1000", _vm.JumpTarget?.Id);
            Assert.DoesNotContain("present", _web.Calls);
            _vm.ViewingOlder = true; _vm.ViewingOlder = false;   // the list scrolled back down after the jump: Discord follows
            Assert.Contains("present", _web.Calls); Assert.Equal("1001", _vm.JumpTarget?.Id);
            _vm.ViewingOlder = true; _vm.ViewingOlder = false;   // back already: nothing more asked
            Assert.Single(_web.Calls, "present");
            _web.AtPresent = false;
            await Until(() => !_vm.Busy, "the scroll's msgs.present");
            await _vm.RunAsync("msgs.present"); Assert.Equal("failed", _vm.LastResult); Assert.Equal("1001", _vm.JumpTarget?.Id);
        }

        [Fact]
        public async Task Discords_own_older_window_shows_the_way_back_and_is_never_pressed_by_a_poll()
        {
            await _vm.RunAsync("dm.open:300"); _web.Calls.Clear();
            _web.PollAway = true; await _vm.RefreshLightAsync();
            Assert.True(_vm.ViewingOlder); Assert.DoesNotContain("present", _web.Calls);
            _web.PollAway = false;   // the bar goes with the press
            await _vm.RunAsync("msgs.present"); Assert.False(_vm.ViewingOlder); Assert.Single(_web.Calls, "present");
            _web.PollAway = true; await _vm.RefreshLightAsync(); Assert.True(_vm.ViewingOlder);
            _web.PollAway = false; await _vm.RefreshLightAsync(); Assert.False(_vm.ViewingOlder);   // scrolled back in Discord itself
        }

        [Fact]
        public async Task An_open_whose_first_read_had_no_rows_goes_to_the_present_with_the_poll_that_reads_them()
        {
            var rows = _web.Messages.ToList(); _web.Messages.Clear();
            await _vm.RunAsync("dm.open:300"); Assert.DoesNotContain("present", _web.Calls);
            _web.Messages.AddRange(rows); await _vm.RefreshLightAsync();
            Assert.Single(_web.Calls, "present");
            await _vm.RefreshLightAsync(); Assert.Single(_web.Calls, "present");
        }

        /// <summary>A reply to an attachment-only message: its preview holds no id, Discord's own preview names the message; the row keeps it.</summary>
        [Fact]
        public async Task A_reply_without_its_originals_id_asks_Discord_where_it_points()
        {
            _web.Messages[1] = new MessageInfo { Id = "1001", Author = "me", Text = "hello", Mine = true, ReplyTo = "friend: Click to see attachment" };
            await _vm.RunAsync("dm.open:300");
            var reply = _vm.Messages.Single(m => m.Id == "1001"); Assert.Equal("msgs.jump:reply:1001", reply.JumpCommand);
            await _vm.RunAsync(reply.JumpCommand);   // Discord flashed no row
            Assert.Equal("failed", _vm.LastResult); Assert.Null(_vm.JumpTarget);
            _web.ReplyTarget = "1000";
            await _vm.RunAsync(reply.JumpCommand);
            Assert.Equal("1000", _vm.JumpTarget?.Id); Assert.Equal("msgs.jump:1000", _vm.Messages.Single(m => m.Id == "1001").JumpCommand);
            Assert.Equal(2, _web.Calls.Count(c => c == "replytarget:1001"));
        }

        [Fact]
        public async Task A_jump_to_a_shown_row_never_waits_for_a_running_command()
        {
            await _vm.RunAsync("dm.open:300");
            _web.Slow = "edit:"; var edit = _vm.RunAsync("msg.edit:1001|changed");
            await _vm.RunAsync("msgs.jump:1000");
            Assert.Equal("1000", _vm.JumpTarget?.Id); Assert.False(edit.IsCompleted);
            _web.Release.SetResult(true); await edit;
        }

        [Fact]
        public async Task Jump_finds_a_message_paging_older_and_comes_back_to_the_present()
        {
            await _vm.RunAsync("dm.open:300");
            await _vm.RunAsync("msgs.jump:1000"); Assert.Equal("1000", _vm.JumpTarget?.Id); Assert.Equal("1000", _vm.SelectedMessage?.Id);
            Assert.DoesNotContain("older", _web.Calls);
            MessageInfo M(string id) => new MessageInfo { Id = id, Author = "friend", Text = id };
            _web.OlderPages.Enqueue(new List<MessageInfo> { M("950"), M("1000"), M("1001") });
            _web.OlderPages.Enqueue(new List<MessageInfo> { M("900"), M("950"), M("1000"), M("1001") });
            await _vm.RunAsync("msgs.jump:900");
            Assert.Equal("900", _vm.JumpTarget?.Id); Assert.Equal(2, _web.Calls.Count(c => c == "older"));
            await _vm.RunAsync("msgs.jump:1000500");   // newer than the oldest shown and not among them (deleted): no page asked
            Assert.Equal(2, _web.Calls.Count(c => c == "older")); Assert.Equal("900", _vm.JumpTarget?.Id);
            await _vm.RunAsync("msgs.present"); Assert.Equal("1001", _vm.JumpTarget?.Id); Assert.Contains("present", _web.Calls);   // Discord paged older too
            for (var i = 0; i < 8; i++) _web.OlderPages.Enqueue(new List<MessageInfo> { M("800"), M("900") });
            await _vm.RunAsync("msgs.jump:100");   // never there: Consts.JumpPagesMax pages, then it gives up
            Assert.Equal(2 + DiscordBridgePlugin.Consts.JumpPagesMax, _web.Calls.Count(c => c == "older"));
            Assert.Equal("msgs.jump:42", new MessageInfo { ReplyId = "42" }.JumpCommand); Assert.Null(new MessageInfo().JumpCommand);
        }

        [Fact]
        public async Task Emoji_browser_shows_a_live_read_pass_by_pass_and_stores_only_its_end()
        {
            var pog = new EmojiInfo { Id = "900", Name = "pog", Names = { "pog" }, Server = "Guild", Category = "server:Guild" };
            _web.EmojiBatches.Add(new List<EmojiInfo> { pog });
            _web.EmojiBatches.Add(new List<EmojiInfo> { new EmojiInfo { Id = "900", Name = "pog", Names = { "pog" }, Server = "Guild", Category = "server:Guild" },
                new EmojiInfo { Id = "950", Name = "wave", Names = { "wave" }, Server = "Partial", Category = "server:Partial" } });
            var seen = new List<string>();
            _web.AfterEmojiBatch = () => seen.Add(string.Join(",", _vm.EmojiCategories.Where(c => c.IsServer).Select(c => c.Key)));
            await _vm.RunAsync("refresh"); await _vm.RunAsync("dm.open:300"); await _vm.RunAsync("emojis.list");
            Assert.Equal(new[] { "server:Guild", "server:Guild,server:Partial" }, seen);                       // each pass shows at once
            Assert.DoesNotContain(_vm.EmojiCategories, c => c.Key == "server:Partial");                        // the end decides: no partial section kept
            await _vm.RunAsync("emoji.category:server:Guild"); Assert.Contains(_vm.EmojiBrowser, e => ReferenceEquals(e, pog));   // the first pass's cell stays
        }

        [Fact]
        public async Task Emoji_browser_sections_search_and_usability()
        {
            await _vm.RunAsync("refresh"); await _vm.RunAsync("dm.open:300"); await _vm.RunAsync("emojis.list");
            Assert.Equal("people", _vm.EmojiCategories[0].Key); Assert.Contains(_vm.EmojiCategories, c => c.Key == "server:Guild" && c.IsServer);
            Assert.Equal("people", _vm.EmojiCategory); Assert.True(_vm.EmojiBrowser.Count > 100); Assert.All(_vm.EmojiBrowser, e => Assert.Equal("people", e.Category));
            _vm.EmojiSearch = "thumbsu"; _vm.EmojiSearch = "thumbsup"; Assert.All(_vm.EmojiBrowser, e => Assert.Equal("people", e.Category));   // typing: nothing filtered yet
            _vm.Typed(); Assert.Contains(_vm.EmojiBrowser, e => e.Name == "thumbsup"); Assert.All(_vm.EmojiBrowser, e => Assert.Contains(e.Names, n => n.Contains("thumbsup")));
            await _vm.RunAsync("emoji.category:server:Guild"); Assert.Equal("", _vm.EmojiSearch); Assert.Equal(2, _vm.EmojiBrowser.Count);
            Assert.All(_vm.EmojiBrowser, e => Assert.False(e.Usable));   // a DM, no Nitro: another server's emoji
            Assert.True(_vm.Select("message", "1000"));
            await _vm.RunAsync("emoji.pick:900"); Assert.DoesNotContain(_web.Calls, c => c.StartsWith("react:")); Assert.Equal("", _vm.ComposeText);   // refused: not usable here
            await _vm.RunAsync("guild.open:100"); await _vm.RunAsync("ch.open:100/200"); Assert.Equal("Guild", _vm.OpenServer?.Name); Assert.All(_vm.EmojiBrowser, e => Assert.True(e.Usable));   // on its own server
            Assert.True(_vm.Select("message", "1000"));
            await _vm.RunAsync("emoji.pick:900"); Assert.DoesNotContain(_web.Calls, c => c.StartsWith("react:")); Assert.Equal("<:pog:900>", _vm.ComposeText);   // no React started: into the message box
            _vm.ComposeText = "ab"; _vm.ComposeCaret = 1; await _vm.RunAsync("emoji.pick:👍"); Assert.Equal("a👍b", _vm.ComposeText); Assert.Equal(1 + "👍".Length, _vm.ComposeCaret);   // at the caret, the caret after it
            _vm.ComposeCaret = -1; await _vm.RunAsync("emoji.pick:👍"); Assert.Equal("a👍b👍", _vm.ComposeText);                                                              // no caret: the end
            await _vm.RunAsync("compose.react:1000"); await _vm.RunAsync("emoji.pick:900"); Assert.Contains("react:1000|:pog:", _web.Calls); Assert.Equal("a👍b👍", _vm.ComposeText);
            await _vm.RunAsync("emojis.list"); Assert.Single(_web.Calls, c => c == "server-emojis");   // shown again within ServerEmojisMinutes: the stored list, no picker
        }

        [Fact]
        public async Task Opening_the_emoji_panel_loads_the_browser_without_a_list_element()
        {
            await _vm.RunAsync("refresh"); await _vm.RunAsync("dm.open:300");
            await _vm.RunAsync("panel.emoji:on"); await Until(() => !_vm.Busy, "the emoji browser");
            Assert.True(_vm.EmojiBrowser.Count > 100); Assert.Single(_web.Calls, c => c == "server-emojis");
            await _vm.RunAsync("panel.emoji:off"); await _vm.RunAsync("panel.emoji:on"); await Until(() => !_vm.Busy, "the reopened emoji browser");
            Assert.Single(_web.Calls, c => c == "server-emojis");   // within ServerEmojisMinutes: the stored list

            _vm.EmojiSearch = "thumb"; await _vm.RunAsync("panel.emoji:off"); await _vm.RunAsync("panel.emoji:on");
            Assert.Equal("", _vm.EmojiSearch);                     // reopened fresh, as Discord's picker
            await _vm.RunAsync("compose.react:1000"); Assert.True(_vm.Reacting);
            await _vm.RunAsync("panel.emoji:off"); Assert.False(_vm.Reacting);   // closing the popout ends the reaction: the next pick goes into the text
        }

        [Fact]
        public async Task A_reply_in_a_server_channel_can_go_without_a_mention_and_the_next_one_mentions_again()
        {
            await _vm.RunAsync("dm.open:300"); await _vm.RunAsync("compose.reply:1000");
            Assert.False(_vm.CanReplyPing);                                                      // a DM's reply bar has no switch
            await _vm.RunAsync("compose.cancel");
            await _vm.RunAsync("guild.open:100"); await _vm.RunAsync("ch.open:100/200"); await _vm.RunAsync("compose.reply:1000");
            Assert.True(_vm.CanReplyPing); Assert.True(_vm.ReplyPing);
            await _vm.RunAsync("compose.ping:off"); Assert.False(_vm.ReplyPing); Assert.Equal("@ Mention", _vm.ReplyPingLabel);
            _vm.ComposeText = "quiet"; await _vm.RunAsync("msg.send");
            Assert.Contains("reply:1000|quiet|noping", _web.Calls); Assert.False(_vm.CanReplyPing);
            await _vm.RunAsync("compose.reply:1001"); Assert.True(_vm.ReplyPing);                // on again for each new reply, like Discord's
        }

        [Fact]
        public async Task Reply_edit_and_react_start_on_a_message_and_finish_with_send_or_a_pick()
        {
            await _vm.RunAsync("dm.open:300");
            await _vm.RunAsync("compose.reply:1000"); Assert.Equal(BridgeViewModel.ComposeKind.Reply, _vm.ComposeMode); Assert.Equal("Replying to friend", _vm.ComposeBanner);
            Assert.DoesNotContain(_web.Calls, c => c.StartsWith("reply:"));   // starting sends nothing
            _vm.ComposeText = "re"; await _vm.RunAsync("msg.send");
            Assert.Contains("reply:1000|re", _web.Calls); Assert.DoesNotContain(_web.Calls, c => c.StartsWith("send:")); Assert.False(_vm.Composing); Assert.Equal("", _vm.ComposeText);

            // an edit is written in its row (Discord's inline editor): the draft in the message box stays as it was
            _vm.ComposeText = "draft";
            await _vm.RunAsync("compose.edit:1001"); Assert.Equal(BridgeViewModel.ComposeKind.Edit, _vm.ComposeMode); Assert.Equal("hello", _vm.EditText);   // the message's text to change
            Assert.True(_vm.EditingInRow); Assert.Equal(new[] { "1001" }, _vm.Messages.Where(m => m.BeingEdited).Select(m => m.Id)); Assert.Equal("draft", _vm.ComposeText);
            _vm.EditText = "hello!"; await _vm.RunAsync("msg.send"); Assert.Contains("edit:1001|hello!", _web.Calls); Assert.False(_vm.Composing);
            Assert.Equal("draft", _vm.ComposeText); Assert.Equal("", _vm.EditText); Assert.DoesNotContain(_vm.Messages, m => m.BeingEdited);
            Assert.DoesNotContain(_web.Calls, c => c == "send:draft");
            await _vm.RunAsync("compose.edit:1001"); await _vm.RunAsync("refresh"); Assert.True(_vm.Messages.First(m => m.Id == "1001").BeingEdited);   // a poll's new row instance too
            await _vm.RunAsync("compose.cancel"); Assert.False(_vm.Composing); Assert.Equal("", _vm.EditText); Assert.Equal("draft", _vm.ComposeText);   // the prefill goes with it
            _vm.ComposeText = "";

            _vm.ComposeText = "draft"; await _vm.RunAsync("compose.reply:1000"); await _vm.RunAsync("compose.cancel"); Assert.Equal("draft", _vm.ComposeText);   // a draft stays
            Assert.True(_vm.Select("message", "1001")); await _vm.RunAsync("compose.reply"); Assert.Equal("1001", _vm.ComposeTarget.Id);   // no id: the selection
            await _vm.RunAsync("compose.cancel");

            await _vm.RunAsync("emojis.list");
            var thumbs = EmojiCatalog.ByName("thumbsup");
            await _vm.RunAsync("compose.react:1000"); Assert.True(_vm.Reacting); Assert.True(_vm.Select("message", "1001"));   // the pick goes to the message of React, not the selection
            await _vm.RunAsync("emoji.pick:" + thumbs.Char); Assert.Contains("react:1000|:thumbsup:", _web.Calls); Assert.False(_vm.Composing);
            await _vm.RunAsync("compose.reply:1000"); await _vm.RunAsync("refresh"); await _vm.RunAsync("guild.open:100"); await _vm.RunAsync("ch.open:100/200");
            Assert.False(_vm.Composing);   // another conversation: the reply was for the old one
            _vm.ComposeText = "plain"; await _vm.RunAsync("msg.send"); Assert.Contains("send:plain", _web.Calls);
            Assert.Equal("compose.reply:7", new MessageInfo { Id = "7" }.ReplyCommand);
        }

        [Fact]
        public async Task Mine_is_the_accounts_user_id_and_edit_is_refused_on_someone_elses()
        {
            _cache.PutUsers(new[] { new CacheStore.UserRow { Id = "11", Username = "fake", Seen = 1 }, new CacheStore.UserRow { Id = "22", Username = "friend", Seen = 1 } });
            _web.Messages[0].AuthorId = "22"; _web.Messages[1].AuthorId = "11"; _web.Messages[1].Mine = false; _web.Messages[0].Mine = true;   // the page's own flag is not used
            _web.Messages.Add(new MessageInfo { Id = "1002", Author = "someone", Text = "?" });   // author unresolved
            await _vm.RunAsync("dm.open:300");
            Assert.Equal(new[] { "1001" }, _vm.Messages.Where(m => m.Mine).Select(m => m.Id));
            Assert.True(_vm.NotMine(_vm.Messages.First(m => m.Id == "1000"))); Assert.False(_vm.NotMine(_vm.Messages.First(m => m.Id == "1002")));
            await _vm.RunAsync("compose.edit:1000"); Assert.Equal("refused", _vm.LastResult); Assert.False(_vm.Composing);
            await _vm.RunAsync("compose.edit:1002"); Assert.Equal(BridgeViewModel.ComposeKind.Edit, _vm.ComposeMode);   // unknown: Discord decides
        }

        [Fact]
        public async Task A_picked_shortcode_toggles_the_pill_the_message_has()
        {
            _web.Messages[0].Reactions.Add(new ReactionInfo { Emoji = "👍", Count = 1 });
            await _vm.RunAsync("dm.open:300"); await _vm.RunAsync("msg.react:1000|:thumbsup:");
            Assert.Contains(_web.Calls, c => c == "react:1000|👍");
        }

        [Fact]
        public void The_word_at_the_caret_is_a_mention_a_channel_or_an_emoji_query()
        {
            Assert.Equal((4, '@', "al"), BridgeViewModel.TokenAt("hey @al", -1));
            Assert.Equal((0, '#', ""), BridgeViewModel.TokenAt("# x", 1));
            Assert.Equal((3, ':', "th"), BridgeViewModel.TokenAt("ok :th", 6));
            Assert.Equal('\0', BridgeViewModel.TokenAt("ok :t", 5).kind);                  // emojis from two letters, like Discord
            Assert.Equal('\0', BridgeViewModel.TokenAt("a <@123> ", 9).kind);              // markup already there
            Assert.Equal('\0', BridgeViewModel.TokenAt("mail@x.com", 10).kind);           // not at a word's start
        }

        [Fact]
        public async Task Compose_suggestions_follow_the_word_at_the_caret_and_a_pick_writes_discords_markup()
        {
            _web.Friends.Add(new FriendInfo { Id = "323456789012345678", Name = "Alma" });               // a friend outside the server: never offered there
            _web.Members = new List<MemberInfo> { new MemberInfo { Id = "0", Name = "Alice", AvatarUrl = "https://cdn.discordapp.com/avatars/123456789012345678/h.webp" }, new MemberInfo { Id = "1", Name = "Alf" } };
            _web.Channels.Add(new ChannelInfo { Id = "223456789012345678", GuildId = "100", Name = "announcements" });
            await _vm.RunAsync("friends.list:all"); await _vm.RunAsync("guild.open:100"); await _vm.RunAsync("ch.open:100/200");
            await _vm.RefreshLightAsync();   // the members: with the poll after the open
            _vm.ComposeText = "hey @al"; _vm.Typed();
            var alice = Assert.Single(_vm.FindCompose.Suggestions); Assert.Equal("Alice", ((MemberInfo)alice).Name);   // Alf has no user id, Alma is not here
            _vm.ComposeText = "hey @"; _vm.Typed();
            Assert.Contains(_vm.FindCompose.Suggestions, x => x is MentionKeyword k && k.Name == "@everyone");
            _vm.ComposeText = "hey @al"; _vm.Typed();
            _vm.Pick(_vm.FindCompose, alice);
            Assert.Equal("hey <@123456789012345678> ", _vm.ComposeText); Assert.Equal(_vm.ComposeText.Length, _vm.ComposeCaret);
            Assert.False(_vm.FindCompose.HasSuggestions);

            _vm.ComposeText += "#ann"; _vm.ComposeCaret = _vm.ComposeText.Length; _vm.Typed();
            _vm.Pick(_vm.FindCompose, _vm.FindCompose.Marked);
            Assert.Equal("hey <@123456789012345678> <#223456789012345678> ", _vm.ComposeText);

            _vm.ComposeText = "ok :thumbsu"; _vm.ComposeCaret = -1; _vm.Typed();
            Assert.Contains(_vm.FindCompose.Suggestions, x => ((EmojiInfo)x).Names.Contains("thumbsup"));
            _vm.DismissComposeSuggestions(); Assert.False(_vm.FindCompose.HasSuggestions);
            _vm.ComposeText = "ok :thumbsup"; _vm.Typed(); Assert.False(_vm.FindCompose.HasSuggestions);   // dismissed for this word
            _vm.ComposeText = "ok "; _vm.ComposeText = "ok :fire"; _vm.Typed(); Assert.True(_vm.FindCompose.HasSuggestions);
        }

        [Fact]
        public async Task Deleting_the_newest_message_removes_it()
        {
            _desktop.Caps |= Caps.Delete; _vm.Mode = BridgeViewModel.BackendMode.Desktop;
            _desktop.Messages = Rows("200", "1000", "1001");
            await _vm.RunAsync("ch.open:100/200");
            await _vm.RunAsync("msg.delete:1001");                      // newest: outside the rendered range RemoveVanished trusts
            Assert.Equal(new[] { "1000" }, _vm.Messages.Select(m => m.Id).ToArray());
        }

        [Fact]
        public async Task Removing_an_attachment_needs_your_message_with_other_content_and_runs_where_it_can()
        {
            AttachmentInfo F(string n) => new AttachmentInfo { Type = "file", Name = n, Url = "https://cdn.discordapp.com/attachments/200/9/" + n };
            List<MessageInfo> Shown()
            {
                var rows = Rows("200", "1000", "1001", "1002");
                rows[0].Attachments.Add(F("a.txt")); rows[0].Attachments.Add(F("b.txt"));   // two files, text
                rows[1].Text = ""; rows[1].Attachments.Add(F("c.txt"));                    // the file alone
                rows[2].Attachments.Add(F("d.txt")); rows[2].AuthorId = "22";             // someone else's
                return rows;
            }
            _cache.PutUsers(new[] { new CacheStore.UserRow { Id = "11", Username = "fake", Seen = 1 }, new CacheStore.UserRow { Id = "22", Username = "friend", Seen = 1 } });
            _desktop.Caps |= Caps.Delete; _desktop.Account = "fake"; _desktop.Messages = Shown(); _web.Messages = Shown();
            _vm.Mode = BridgeViewModel.BackendMode.Auto;
            await _vm.RunAsync("ch.open:100/200");
            var shown = _vm.Messages.First(m => m.Id == "1000");
            Assert.Equal("attachment.delete:1000|1", shown.Attachments[1].RemoveCommand);
            Assert.Equal(new[] { "open", "remove" }, shown.Attachments[1].Actions.Select(a => a.Key));
            Assert.True(shown.Attachments[1].Actions.Last().Confirm);
            Assert.Equal(new[] { "open" }, _vm.Messages.First(m => m.Id == "1001").Attachments[0].Actions.Select(a => a.Key));   // the only content
            Assert.Equal(new[] { "open" }, _vm.Messages.First(m => m.Id == "1002").Attachments[0].Actions.Select(a => a.Key));   // not yours

            await _vm.RunAsync("attachment.delete:1001|0"); Assert.Equal("refused", _vm.LastResult);
            await _vm.RunAsync("attachment.delete:1002|0"); Assert.Equal("refused", _vm.LastResult);
            await _vm.RunAsync("attachment.delete:1000|5"); Assert.Equal("failed", _vm.LastResult);
            Assert.DoesNotContain(_web.Calls.Concat(_desktop.Calls), c => c.StartsWith("removeattachment:"));

            await _vm.RunAsync("attachment.delete:1000|1");                         // Auto, one account: Discord's web page does it
            Assert.Contains("removeattachment:1000|b.txt", _web.Calls); Assert.Equal("ok", _vm.LastResult);
            Assert.Equal(new[] { "a.txt" }, _vm.Messages.First(m => m.Id == "1000").Attachments.Select(a => a.Name));

            _vm.Mode = BridgeViewModel.BackendMode.Desktop;                          // the app lacks it: refused, nothing pressed
            await _vm.RunAsync("attachment.delete:1000|0");
            Assert.Equal("refused", _vm.LastResult); Assert.DoesNotContain(_desktop.Calls, c => c.StartsWith("removeattachment:"));
        }

        [Fact]
        public async Task A_new_emoji_goes_to_the_web_session_an_existing_pill_stays_on_desktop()
        {
            _vm.Mode = BridgeViewModel.BackendMode.Auto;
            _desktop.Caps |= Caps.ToggleReaction;
            _web.Account = null;   // not read yet: the web session only fills the app's gaps (one known account sends actions there: Auto_with_one_account_…)
            _desktop.Messages = Rows("200", "1000"); _desktop.Messages[0].Reactions.Add(new ReactionInfo { Emoji = "👍", Count = 1 });
            await _vm.RunAsync("ch.open:100/200");
            Assert.Equal("1000", _vm.Messages[0].Reactions[0].MessageId);
            await _vm.RunAsync(_vm.Messages[0].Reactions[0].ToggleCommand);
            Assert.Contains("react:1000|👍", _desktop.Calls); Assert.DoesNotContain(_web.Calls, c => c.StartsWith("react"));
            await _vm.RunAsync("msg.react:1000|🎉");
            Assert.Contains("react:1000|🎉", _web.Calls); Assert.Contains("ch:100/200", _web.Calls);
        }

        [Fact]
        public async Task Pins_show_the_stored_list_at_once_then_the_live_one_which_is_stored()
        {
            await _vm.RunAsync("dm.open:300");
            _cache.Upsert("@me/300", Rows("300", "1000")); _cache.PutPins("300", new[] { "1000" }, 1);   // Discord's pins list as last seen
            _web.Slow = "pins";
            var show = _vm.RunAsync("pins.show");
            await Within(_web.Blocked.Task, "the live pins read");
            Assert.False(show.IsCompleted); Assert.Equal(new[] { "1000" }, _vm.Pinned.Select(m => m.Id));   // stored, while the live read runs
            _web.Release.SetResult(true); await Within(show, "pins.show");
            Assert.Equal(new[] { "1000", "1001" }, _vm.Pinned.Select(m => m.Id));                            // live
            Assert.Equal(new[] { "1001", "1000" }, _cache.Pins("300").Select(m => m.Id));                     // stored for the next show
            await _vm.RunAsync("dm.open:301"); Assert.Empty(_vm.Pinned);                                   // a move: the stored pins (none), Discord not asked
            await _vm.RunAsync("dm.open:300"); Assert.Equal(new[] { "1001", "1000" }, _vm.Pinned.Select(m => m.Id));
            Assert.Single(_web.Calls, c => c == "pins");
            _web.PinnedIds.Add("1001"); _vm.SelectedMessage = _vm.Messages.First(m => m.Id == "1001"); await _vm.RunAsync("msg.unpin");   // our own change is stored
            await _vm.RunAsync("dm.open:301"); await _vm.RunAsync("dm.open:300");
            Assert.Equal(new[] { "1000" }, _vm.Pinned.Select(m => m.Id)); Assert.Single(_web.Calls, c => c == "pins");
        }

        [Fact]
        public async Task Pin_toggle_follows_Discords_menu_when_pins_were_not_read()
        {
            await _vm.RunAsync("dm.open:300");
            var id = _vm.Messages[0].Id; _web.PinnedIds.Add(id);
            _vm.SelectedMessage = _vm.Messages[0];
            Assert.False(_vm.SelectedPinned); Assert.Equal("Pin", _vm.PinLabel);   // Pinned not read yet
            await _vm.RunAsync("msg.pin");                                          // Discord offers unpin only: that is what the press does
            Assert.Contains("unpin:" + id, _web.Calls); Assert.False(_vm.SelectedPinned);
            await _vm.RunAsync("msg.pin");
            Assert.True(_vm.SelectedPinned); Assert.Equal("Unpin", _vm.PinLabel);
        }

        [Fact]
        public async Task Mark_unread_moves_the_new_divider_before_the_selected_message()
        {
            await _vm.RunAsync("dm.open:300");
            var m = _vm.Messages[0]; _vm.SelectedMessage = m;
            await _vm.RunAsync("msg.unread");
            Assert.Contains("unread:" + m.Id, _web.Calls); Assert.Contains("ok(unread)", _vm.Status);
            Assert.True(_vm.Messages.Single(x => x.Id == m.Id).IsFirstUnread);   // the rows re-read after the action
            Assert.Equal("msg.unread:" + m.Id, m.Do["unread"]);
        }

        [Fact]
        public async Task Typing_line_follows_the_composer_read()
        {
            await _vm.RunAsync("dm.open:300");
            Assert.False(_vm.SomeoneTyping); Assert.Equal("", _vm.TypingText);
            _web.Composer.Typing = new System.Collections.Generic.List<string> { "friend" }; _web.Composer.SomeoneTyping = true;
            await _vm.RefreshLightAsync();
            Assert.True(_vm.SomeoneTyping); Assert.Equal(new[] { "friend" }, _vm.TypingUsers); Assert.Equal("friend is typing…", _vm.TypingText);
            _web.Composer.Typing.Add("pal"); await _vm.RefreshLightAsync();
            Assert.Equal("friend and pal are typing…", _vm.TypingText);
            _web.Composer.Typing.Add("bud"); await _vm.RefreshLightAsync();
            Assert.Equal("friend, pal, and bud are typing…", _vm.TypingText);
            _web.Composer.Typing.Clear(); await _vm.RefreshLightAsync();   // Discord names nobody: several people
            Assert.True(_vm.SomeoneTyping); Assert.Equal("Several people are typing…", _vm.TypingText);
            _web.Composer.SomeoneTyping = false; await _vm.RefreshLightAsync();
            Assert.False(_vm.SomeoneTyping); Assert.Empty(_vm.TypingUsers); Assert.Equal("", _vm.TypingText);
        }
    }
}

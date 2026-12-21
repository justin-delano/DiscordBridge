using System;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Xunit;

namespace DiscordBridge.Tests
{
    /// <summary>HistoryMessages: any conversation's stored rows, read-only, without asking Discord.</summary>
    public class HistoryViewTests : IDisposable
    {
        private readonly FakeBackend _web = new FakeBackend { Name = "web" };
        private readonly FakeBackend _desktop = new FakeBackend { Name = "desktop", Caps = Caps.Read | Caps.Voice | Caps.Poll | Caps.Pins | Caps.Volume };
        private readonly string _db = Path.Combine(Path.GetTempPath(), "DiscordBridge.Tests", Guid.NewGuid().ToString("N") + ".db");
        private readonly CacheStore _cache;
        private readonly BridgeViewModel _vm;

        public HistoryViewTests()
        {
            _cache = new CacheStore(_db);
            _vm = new BridgeViewModel(_web, _desktop, _cache, null) { Mode = BridgeViewModel.BackendMode.Web };
            _cache.Upsert("@me/300", new[] { new MessageInfo { Id = "1000", Author = "friend", Text = "a" }, new MessageInfo { Id = "1001", Author = "friend", Text = "b" } });
            _cache.Upsert("100/200", new[] { new MessageInfo { Id = "2000", Author = "other", Text = "c" } });
        }
        public void Dispose() { _cache.Dispose(); try { File.Delete(_db); } catch { } }

        [Fact]
        public async Task A_key_shows_its_stored_rows_and_another_key_replaces_them()
        {
            var calls = _web.Calls.Count;
            await _vm.RunAsync("history.show:@me/300");
            Assert.Equal("@me/300", _vm.HistoryKey); Assert.Equal(new[] { "1000", "1001" }, _vm.HistoryMessages.Select(m => m.Id));
            Assert.True(_vm.HistoryMessages[0].ShowHeader); Assert.False(_vm.HistoryMessages[1].ShowHeader);   // grouped like Messages
            Assert.True(_vm.HistoryMessagesDone); Assert.Null(_vm.OpenConversation); Assert.Equal(calls, _web.Calls.Count);   // nothing opened, Discord not asked
            await _vm.RunAsync("history.show:100/200");
            Assert.Equal(new[] { "2000" }, _vm.HistoryMessages.Select(m => m.Id));
            _vm.SelectedConversation = new CacheStore.Conversation { Id = "@me/300" }; await _vm.RunAsync("history.show");
            Assert.Equal("@me/300", _vm.HistoryKey); Assert.Equal(new[] { "1000", "1001" }, _vm.HistoryMessages.Select(m => m.Id));
        }

        [Fact]
        public async Task The_open_conversation_shows_too_and_its_rows_stay_read_only()
        {
            await _vm.RunAsync("dms.list"); await _vm.RunAsync("dm.open:300");
            await _vm.RunAsync("history.show:@me/300");
            Assert.NotEmpty(_vm.HistoryMessages);
            var row = _vm.HistoryMessages.First();
            Assert.DoesNotContain(_vm.Messages, m => ReferenceEquals(m, row));
            Assert.Equal(new[] { "copy" }, _vm.ActionsFor(row).Select(a => a.Key));
            Assert.Contains(_vm.ActionsFor(_vm.Messages.First()), a => a.Key == "reply");
        }

        [Fact]
        public async Task A_stored_row_offers_copy_and_web_links_only_while_the_live_row_keeps_every_verb()
        {
            _web.Messages = new System.Collections.Generic.List<MessageInfo> { new MessageInfo
            {
                Id = "1002", Author = "friend", Text = "see site and Server", ReplyId = "1000", ReplyTo = "friend: hi",
                Links = { new LinkInfo { Text = "site", Url = "https://example.com" }, new LinkInfo { Text = "Server", Mention = 0 } },
                Reactions = { new ReactionInfo { Emoji = "👍", Count = 1 } },
                Poll = new PollInfo { Question = "q", Answers = { new PollAnswer { Index = 1, Text = "a" } } },
            } };
            await _vm.RunAsync("dms.list"); await _vm.RunAsync("dm.open:300");
            await _vm.RunAsync("history.show:@me/300");
            var live = _vm.Messages.Single(m => m.Id == "1002"); var stored = _vm.HistoryMessages.Single(m => m.Id == "1002");
            var verbs = new[] { "select", "reply", "edit", "react", "react:👍", "pin", "unpin", "delete", "reactors", "reactors:👍", "jump" };
            Assert.True(stored.Stored); Assert.False(live.Stored);
            Assert.All(verbs, v => Assert.Null(stored.Do[v]));
            Assert.NotNull(stored.Do["copy"]);
            Assert.All(verbs.Where(v => v != "edit" && v != "delete"), v => Assert.NotNull(live.Do[v]));   // edit/delete: not Mine
            foreach (var (m, on) in new[] { (stored, false), (live, true) })
            {
                Assert.Equal(on, m.Reactions[0].Do["toggle"] != null); Assert.Equal(on, m.Reactions[0].Do["reactors"] != null);
                Assert.All(new[] { "vote", "unvote", "results", "back", "voters" }, v => Assert.Equal(on, m.Poll.Do[v] != null));
                Assert.Equal(on, m.Poll.Answers[0].Do["tick"] != null); Assert.Equal(on, m.Poll.Answers[0].Do["voters"] != null);
                Assert.Contains(m.Parts, p => p.OpenCommand == "link.open:https://example.com");
                Assert.Equal(on, m.Parts.Any(p => p.OpenCommand != null && p.OpenCommand.StartsWith("link.mention:")));
            }
            Assert.Equal(new[] { "copy" }, _vm.ActionsFor(stored).Select(a => a.Key));
        }

        [Fact]
        public async Task Pinned_rows_reaction_pills_toggle_and_ask_who_reacted()
        {
            _cache.Upsert("@me/300", new[] { new MessageInfo { Id = "1003", Author = "friend", Text = "pinned", Reactions = { new ReactionInfo { Emoji = "👍", Count = 1 } } } });
            _cache.PutPins("300", new[] { "1003" }, 1);   // a stored pin the page does not render: never read through the open's rows
            await _vm.RunAsync("dms.list"); await _vm.RunAsync("dm.open:300");
            var pill = _vm.Pinned.Single(m => m.Id == "1003").Reactions[0];
            Assert.Equal("msg.react:1003|👍", pill.Do["toggle"]); Assert.StartsWith("msg.reactors:1003|", pill.Do["reactors"]);
        }

        [Fact]
        public async Task Older_stored_rows_page_in_above_and_history_clear_empties_the_view()
        {
            _cache.Upsert("@me/301", Enumerable.Range(0, 150).Select(i => new MessageInfo { Id = (5000 + i).ToString(), Author = "friend", Text = "m" + i }).ToList());
            await _vm.RunAsync("history.show:@me/301");
            Assert.Equal(100, _vm.HistoryMessages.Count); Assert.Equal("5050", _vm.HistoryMessages[0].Id); Assert.False(_vm.HistoryMessagesDone);
            await _vm.RunAsync("history.more");
            Assert.Equal(150, _vm.HistoryMessages.Count); Assert.Equal("5000", _vm.HistoryMessages[0].Id); Assert.Equal("5149", _vm.HistoryMessages.Last().Id);
            Assert.True(_vm.HistoryMessagesDone);
            await _vm.RunAsync("history.clear");
            Assert.Empty(_vm.HistoryMessages); Assert.True(_vm.HistoryMessagesDone);
        }
    }
}

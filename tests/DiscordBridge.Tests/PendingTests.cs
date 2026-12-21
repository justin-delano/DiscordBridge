using System.Linq;
using System.Threading.Tasks;
using Xunit;

namespace DiscordBridge.Tests
{
    /// <summary>Your actions show before Discord confirms them: a sent message as a pending row, an edit's text, a reaction; a refusal undoes or marks them.</summary>
    [Collection("ViewModel")]
    public class PendingTests : ViewModelTestBase
    {
        [Fact]
        public async Task A_sent_message_shows_at_once_and_Discords_row_replaces_it()
        {
            await _vm.RunAsync("dm.open:300");
            _web.Slow = "send:"; _vm.ComposeText = "yo";
            var send = _vm.RunAsync("msg.send");
            var p = _vm.Messages.Last();
            Assert.True(p.Pending); Assert.Equal("yo", p.Text); Assert.Equal("", _vm.ComposeText); Assert.Empty(_vm.ActionsFor(p));
            _web.Messages.Add(new MessageInfo { Id = "1002", Author = "me", Text = "yo" });
            _web.Release.SetResult(true); await send;
            Assert.Equal("1002", _vm.Messages.Last().Id); Assert.DoesNotContain(_vm.Messages, m => m.Pending);
        }

        [Fact]
        public async Task A_refused_message_stays_marked_and_its_text_comes_back()
        {
            await _vm.RunAsync("dm.open:300");
            _web.SendReply = "\"send-failed\"";
            await _vm.RunAsync("msg.send:yo");
            var p = _vm.Messages.Last(); Assert.True(p.Pending && p.SendFailed); Assert.Equal("yo", _vm.ComposeText);
            await _vm.RefreshLightAsync(); Assert.Same(p, _vm.Messages.Last());   // a poll keeps it
            await _vm.RunAsync("dm.open:301"); Assert.DoesNotContain(_vm.Messages, m => m.Pending);
        }

        [Fact]
        public async Task A_retry_of_a_refused_message_replaces_its_failed_row()
        {
            await _vm.RunAsync("dm.open:300");
            _web.SendReply = "\"send-failed\"";
            await _vm.RunAsync("msg.send:yo"); await _vm.RunAsync("msg.send:yo");
            var p = Assert.Single(_vm.Messages, m => m.Pending); Assert.True(p.SendFailed);
            await _vm.RunAsync("msg.send:other words"); Assert.Equal(2, _vm.Messages.Count(m => m.SendFailed));   // another message keeps the earlier refusal
        }

        [Fact]
        public async Task A_failed_row_ends_when_Discord_shows_its_words_and_never_on_another_message_of_yours()
        {
            await _vm.RunAsync("dm.open:300");
            _web.SendReply = "\"sent-unconfirmed\"";
            await _vm.RunAsync("msg.send:yo");
            var p = _vm.Messages.Last(); Assert.True(p.SendFailed);
            _web.Messages.Add(new MessageInfo { Id = "1002", Author = "me", Text = "something else" });
            await _vm.RefreshLightAsync(); Assert.Same(p, _vm.Messages.Last());
            _web.Messages.Add(new MessageInfo { Id = "1003", Author = "me", Text = "yo" });   // sent after all
            await _vm.RefreshLightAsync(); Assert.DoesNotContain(_vm.Messages, m => m.Pending); Assert.Equal("1003", _vm.Messages.Last().Id);
        }

        [Fact]
        public async Task A_refused_press_removes_the_pending_row_and_gives_the_text_back()
        {
            await _vm.RunAsync("dm.open:300");
            _web.Refuses = "send:";
            await _vm.RunAsync("msg.send:yo");
            Assert.DoesNotContain(_vm.Messages, m => m.Pending); Assert.Equal("yo", _vm.ComposeText); Assert.Equal(ModifierHeldException.Code, _vm.LastResult);
        }

        [Fact]
        public void A_lone_link_Discord_shows_as_its_embed_is_the_row_that_was_sent()
        {
            const string link = "https://tenor.com/view/ok-nice-grafic-gif-13206845596055018221";
            var gif = new MessageInfo { Id = "12", Author = "me", Text = "", EmbedsShown = 1 };
            Assert.True(Markdown.SentAs(link, gif));                                                     // live: no text, one embed (desktop and web)
            Assert.True(Markdown.SentAs(link, new MessageInfo { Text = "", Embeds = { new EmbedInfo() } }));
            Assert.False(Markdown.SentAs(link, new MessageInfo { Text = "" }));                          // no embed: not it
            Assert.False(Markdown.SentAs("look " + link, gif));                                          // words besides the link stay in the row
            Assert.False(Markdown.SentAs("not a link", gif));
            Assert.True(Markdown.SentAs("hi", new MessageInfo { Text = "hi" }));
            var pager = new MessagePager();                                                              // a send that went unconfirmed ends on its GIF row
            pager.Merge(new[] { new MessageInfo { Id = "10", Author = "me", Text = "a" } });
            pager.AddPending(new MessageInfo { Id = "99", Author = "me", Text = link, SendFailed = true });
            pager.Merge(new[] { gif });
            Assert.True(pager.SettlePending(System.DateTime.UtcNow)); Assert.Empty(pager.Pending);
        }

        [Fact]
        public void A_sent_gifs_row_takes_the_picture_its_sending_row_had()
        {
            const string link = "https://tenor.com/view/ok-nice-grafic-gif-13206845596055018221", media = "https://media.tenor.com/abcAAAAM/ok.gif";
            var pager = new MessagePager();
            pager.Merge(new[] { new MessageInfo { Id = "10", Author = "me", Text = "a" } });
            pager.AddPending(new MessageInfo { Id = "99", Author = "me", Text = link, Embeds = { new EmbedInfo { Url = link, ImageUrl = media, Gifv = true, Inline = true } } });
            var row = new MessageInfo { Id = "12", Author = "me", Text = "", EmbedsShown = 1, Embeds = { new EmbedInfo { ImageUrl = "", Gifv = true, Inline = true } } };   // desktop: a "GIF" without its address
            pager.Merge(new[] { row });
            Assert.True(pager.SettlePending(System.DateTime.UtcNow));
            Assert.Equal(media, row.Embeds[0].ImageUrl); Assert.Equal(link, row.Embeds[0].Url); Assert.False(row.Embeds[0].MediaMissing);
            var again = new MessageInfo { Id = "12", Author = "me", Text = "", EmbedsShown = 1, Embeds = { new EmbedInfo { ImageUrl = "", Gifv = true, Inline = true } } };
            pager.Merge(new[] { again });                                                                // the next read keeps it
            Assert.Equal(media, pager.All.Single(m => m.Id == "12").Embeds[0].ImageUrl);
        }

        [Fact]
        public void A_pending_row_Discord_took_ends_on_its_own_after_a_while()
        {
            var pager = new MessagePager();
            pager.Merge(new[] { new MessageInfo { Id = "10", Author = "me", Text = "a" } });
            var p = new MessageInfo { Id = "99", Author = "me", Text = "b" }; pager.AddPending(p);
            var now = System.DateTime.UtcNow;
            Assert.False(pager.SettlePending(now));                                       // not taken yet: waits for Discord's row
            p.PendingSent = now; Assert.False(pager.SettlePending(now.AddSeconds(1)));
            Assert.True(pager.SettlePending(now.AddSeconds(MessagePager.PendingSeconds)));   // taken, no row seen under that name: gone after a while
            pager.AddPending(new MessageInfo { Id = "98", Author = "me", Text = "c" });
            pager.Merge(new[] { new MessageInfo { Id = "11", Author = "someone", Text = "c" } });   // same words, newer than the send
            Assert.True(pager.SettlePending(now)); Assert.Empty(pager.Pending);
        }

        [Fact]
        public void An_unchanged_edited_row_keeps_its_instance()
        {
            var pager = new MessagePager();
            pager.Merge(new[] { new MessageInfo { Id = "1", Text = "a", Edited = true } });
            var shown = pager.All[0];
            pager.Merge(new[] { new MessageInfo { Id = "1", Text = "a", Edited = true } });   // every poll reads it again
            Assert.Same(shown, pager.All[0]);
        }

        [Fact]
        public async Task An_edit_and_a_reaction_show_at_once_and_a_refusal_undoes_them()
        {
            await _vm.RunAsync("dm.open:300");
            _web.EditReply = "\"edit-failed\"";
            await _vm.RunAsync("msg.edit:1001|changed");
            Assert.Equal("hello", _vm.Messages.Single(m => m.Id == "1001").Text);
            _web.Slow = "edit:"; _web.EditReply = "\"ok(edit)\"";
            var edit = _vm.RunAsync("msg.edit:1001|changed");
            var shown = _vm.Messages.Single(m => m.Id == "1001"); Assert.Equal("changed", shown.Text); Assert.True(shown.Edited);
            _web.Release.SetResult(true); await edit;

            _web.ReactReply = "\"react-failed\"";
            await _vm.RunAsync("msg.react:1000|👍");
            Assert.Empty(_vm.Messages.Single(m => m.Id == "1000").Reactions);
        }

        [Fact]
        public async Task A_read_behind_your_reaction_does_not_take_it_back()
        {
            await _vm.RunAsync("dm.open:300");
            string pills() => string.Join(" ", _vm.Messages.Single(m => m.Id == "1000").Reactions.Select(r => r.Emoji + r.Count + (r.Me ? "*" : "")));
            void serve(params ReactionInfo[] r) => _web.Messages[0] = new MessageInfo { Id = "1000", Author = "friend", Text = "hi", Reactions = r.ToList() };
            serve(new ReactionInfo { Emoji = "👍", Count = 1 });
            await _vm.RefreshLightAsync();
            Assert.Equal("👍1", pills());

            await _vm.RunAsync("msg.react:1000|👍");   // its own re-read still shows the pill without you
            Assert.Equal("👍2*", pills());
            await _vm.RefreshLightAsync();
            Assert.Equal("👍2*", pills());

            serve(new ReactionInfo { Emoji = "👍", Count = 3, Me = true });   // a read that has it passes
            await _vm.RefreshLightAsync();
            Assert.Equal("👍3*", pills());

            serve(new ReactionInfo { Emoji = "👍", Count = 1 });   // past the hold, Discord's row wins
            _vm._reactedUntil = System.DateTime.UtcNow;
            await _vm.RefreshLightAsync();
            Assert.Equal("👍1", pills());
        }
    }
}

using System;
using System.Linq;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Controls;
using System.Windows.Markup;
using Xunit;

namespace DiscordBridge.Tests
{
    /// <summary>`Do[verb]`: every item's command by verb is a DSL command the view-model knows; unknown verbs give null (Run disabled).</summary>
    public class ItemVerbsTests : IDisposable
    {
        private readonly FakeBackend _web = new FakeBackend { Name = "web" };
        private readonly FakeBackend _desktop = new FakeBackend { Name = "desktop", Caps = Caps.Read | Caps.Voice | Caps.Poll | Caps.Pins | Caps.Volume };
        private readonly string _db = Path.Combine(Path.GetTempPath(), "DiscordBridge.Tests", Guid.NewGuid().ToString("N") + ".db");
        private readonly CacheStore _cache;
        private readonly BridgeViewModel _vm;

        public ItemVerbsTests()
        {
            _cache = new CacheStore(_db);
            _vm = new BridgeViewModel(_web, _desktop, _cache, null) { Mode = BridgeViewModel.BackendMode.Web };
        }
        public void Dispose() { _cache.Dispose(); try { File.Delete(_db); } catch { } }

        private static readonly MessageInfo Reply = new MessageInfo { Id = "1001", Text = "hello", Mine = true, ReplyId = "1000" };
        private static readonly (object item, string[] verbs)[] Items =
        {
            (Reply, new[] { "select", "reply", "edit", "react", "react:👍", "react::thumbsup:", "pin", "unpin", "unread", "delete", "copy", "reactors", "reactors:👍", "jump" }),
            (new DmInfo { Id = "300" }, new[] { "open", "select", "call", "read" }),
            (new FriendInfo { Id = "400" }, new[] { "open", "select", "call" }),
            (new MemberInfo { Id = "user:friend", Name = "Friend" }, new[] { "dm", "select", "call" }),
            (new ReactorInfo { Username = "friend" }, new[] { "dm", "call" }),
            (new ChannelInfo { Id = "200", GuildId = "100" }, new[] { "open", "select", "read" }),
            (new ChannelInfo { Id = "201", GuildId = "100", IsVoice = true, Kind = "voice" }, new[] { "open", "select", "join" }),
            (new ChannelInfo { Id = "199", GuildId = "100", Kind = "category" }, new[] { "open", "toggle" }),
            (new ServerInfo { Id = "100" }, new[] { "open", "select", "read" }),
            (new PostInfo { Id = "500", GuildId = "100", ChannelId = "202" }, new[] { "open", "select" }),
            (new ReactionInfo { MessageId = "1000", Emoji = "👍" }, new[] { "toggle", "reactors" }),
            (new AttachmentInfo { Url = "https://discord.com/channels/@me/300" }, new[] { "open" }),   // a Discord link: link.open stays inside the plugin, no browser
            (new PollInfo { MessageId = "1005" }, new[] { "vote", "unvote", "results", "back", "voters" }),
            (new PollAnswer { MessageId = "1005", Index = 1 }, new[] { "tick", "voters" }),
            (new DeviceInfo { Kind = DeviceKind.Input, Name = "Mic A" }, new[] { "open", "select" }),
            (new ShareSource { Id = "screen:1", Kind = "screen" }, new[] { "open" }),
            (new EmojiInfo { Char = "👍", Name = "thumbsup" }, new[] { "pick" }),
            (new EmojiCategory { Key = "people" }, new[] { "select" }),
            (new CacheStore.Hit { Row = new CacheStore.Row { Id = "1000", Conversation = "@me/300" } }, new[] { "open" }),
            (new CacheStore.Conversation { Id = "@me/300" }, new[] { "open" }),
        };

        private static ItemVerbs Do(object item) => (ItemVerbs)item.GetType().GetProperty("Do").GetValue(item);

        [Fact]
        public async Task Every_item_verb_is_a_known_command()
        {
            _web.Messages.Add(new MessageInfo { Id = "1005", Author = "friend", Text = "", Poll = new PollInfo { Question = "q", Answers = { new PollAnswer { Index = 1, Text = "a" }, new PollAnswer { Index = 2, Text = "b" } } } });
            await _vm.RunAsync("refresh"); await _vm.RunAsync("friends.list:all"); await _vm.RunAsync("audio.devices"); await _vm.RunAsync("dm.open:300");
            foreach (var (item, verbs) in Items)
                foreach (var verb in verbs)
                {
                    var cmd = Do(item)[verb];
                    Assert.False(cmd == null, item.GetType().Name + " " + verb);
                    if (item is MessageInfo || item is ReactionInfo || item is PollInfo || item is PollAnswer) await _vm.RunAsync("dm.open:300");   // message verbs act on the open conversation
                    await _vm.RunAsync(cmd);
                    Assert.False(_vm.Status.StartsWith("unknown command"), cmd + " → " + _vm.Status);
                    Assert.False(_vm.Status.StartsWith("select a"), cmd + " → " + _vm.Status);
                    if (!cmd.StartsWith("clip.copy:")) Assert.False(_vm.Status.Contains("failed:"), cmd + " → " + _vm.Status);   // no STA clipboard in tests
                }
            Assert.Contains("react:1001|👍", _web.Calls);
        }

        [Fact]
        public void Verbs_share_the_items_own_commands_and_unknown_ones_are_null()
        {
            Assert.Equal(Reply.ReplyCommand, Do(Reply)["reply"]);
            Assert.Equal("msg.react:1001|👍", Do(Reply)["react:👍"]);
            Assert.Equal(new ReactionInfo { MessageId = "1001", Emoji = "👍" }.ToggleCommand, Do(Reply)["react:👍"]);
            Assert.Equal("voice.join:100/201", Do(Items[6].item)["open"]);
            Assert.Equal("category.toggle:100/199", Do(Items[7].item)["open"]);
            foreach (var (item, _) in Items)
                foreach (var bad in new[] { null, "", "nope", "react:", "open:x", "Open" })
                    Assert.Null(Do(item)[bad]);
            Assert.Null(Do(new MessageInfo { Id = "1" })["jump"]);                          // not a reply
            var theirs = new MessageInfo { Id = "1000", Text = "hi" };
            Assert.Null(Do(theirs)["edit"]); Assert.Null(Do(theirs)["delete"]); Assert.NotNull(Do(theirs)["reply"]);
            var system = new MessageInfo { Id = "1002", Text = "pinned a message", IsSystem = true, Mine = true };
            Assert.Equal(new[] { "select", "copy" }, Items[0].verbs.Where(v => Do(system)[v] != null));
            Assert.Null(Do(Reply)["open"]); Assert.Null(Do(Items[2].item)["dm"]); Assert.Null(Do(Items[3].item)["open"]);   // one name per action
            Assert.Null(Do(new ChannelInfo { Id = "200", GuildId = "100" })["join"]);       // not voice
            Assert.Null(Do(new MemberInfo { Kind = "category", Name = "Online" })["call"]); // a group header
            Assert.Null(new AttachmentInfo { Url = "https://cdn.discordapp.com/a.png" }.RemoveCommand);   // a stored row's: no message id
            Assert.False(_vm.Run.CanExecute(null));
        }

        [Fact]
        public void A_theme_binding_on_Do_with_a_colon_and_an_emoji_resolves()
        {
            string text = null; Exception error = null;
            var t = new Thread(() =>
            {
                try
                {
                    var tb = (TextBlock)XamlReader.Parse("<TextBlock xmlns=\"http://schemas.microsoft.com/winfx/2006/xaml/presentation\" Text=\"{Binding Do[react:👍]}\"/>");
                    tb.DataContext = Reply;
                    var frame = new System.Windows.Threading.DispatcherFrame();   // a binding outside a tree attaches on the dispatcher
                    tb.Dispatcher.BeginInvoke(System.Windows.Threading.DispatcherPriority.ContextIdle, new Action(() => frame.Continue = false));
                    System.Windows.Threading.Dispatcher.PushFrame(frame); text = tb.Text;
                }
                catch (Exception ex) { error = ex; }
            });
            t.SetApartmentState(ApartmentState.STA); t.Start(); t.Join();
            Assert.Null(error);
            Assert.Equal("msg.react:1001|👍", text);
        }
    }
}

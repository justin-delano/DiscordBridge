using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Xunit;
using Item = DiscordBridge.QuickReactRead.Item;

namespace DiscordBridge.Tests
{
    /// <summary>Quick-react slots paired with emojis only exactly: a server emoji by the id in its item id, a standard one by Discord's image address.</summary>
    [Collection("ViewModel")]
    public class QuickReactTests : ViewModelTestBase
    {
        private const string Heart = "https://discord.com/assets/aaaa.svg", Goat = "https://discord.com/assets/bbbb.svg";
        private static QuickReactRead Menu(bool submenu) => new QuickReactRead
        {
            Slots = { new Item { Key = "0", Src = Heart }, new Item { Key = "123456789012345678", Src = "https://cdn.discordapp.com/emojis/123456789012345678.webp?size=20" }, new Item { Key = "2", Src = Goat }, new Item { Key = "3", Text = "👍" } },
            Recent = submenu ? new List<Item> { new Item { Key = "❤️", Src = "/assets/aaaa.svg", Label = ":heart:" }, new Item { Key = "123456789012345678", Label = ":wave2:" }, new Item { Key = "other-reactions" } } : new List<Item>(),
        };

        [Fact]
        public void Slots_pair_only_exactly()
        {
            var faces = QuickReact.Faces(Menu(false), new Dictionary<string, string>());
            Assert.Equal(new[] { 1, 3 }, faces.Select(f => f.Slot));                              // standard emojis without a known image stay out
            Assert.Equal("123456789012345678", faces[0].EmojiId); Assert.Equal("👍", faces[1].Char);
            var read = Menu(true); var assets = QuickReact.Assets(read);
            Assert.Equal(new Dictionary<string, string> { ["/assets/aaaa.svg"] = "❤️" }, assets);
            faces = QuickReact.Faces(read, assets);
            Assert.Equal(new[] { 0, 1, 3 }, faces.Select(f => f.Slot));                           // the goat's image never appeared in the submenu
            Assert.Equal(("❤️", "heart"), (faces[0].Char, faces[0].Name)); Assert.Equal("<:wave2:123456789012345678>", faces[1].Text);
            Assert.Equal("msg.quickreact:0", faces[0].Do["react"]);
        }

        [Fact]
        public async Task A_menu_action_teaches_them_they_are_stored_and_pressed_by_slot()
        {
            await _vm.RunAsync("dm.open:300");
            Assert.Empty(_vm.QuickReactions); Assert.False(_vm.HasQuickReactions);
            _web.MenuShows = Menu(true);
            _vm.SelectedMessage = _vm.Messages[0]; await _vm.RunAsync("msg.pin");
            Assert.Equal(new[] { 0, 1, 3 }, _vm.QuickReactions.Select(q => q.Slot)); Assert.True(_vm.HasQuickReactions);
            _web.MenuShows = Menu(false); await _vm.RunAsync("msg.quickreact:2");                // the image address learned before still pairs
            Assert.Contains("quickreact:" + _vm.SelectedMessage.Id + "|2", _web.Calls);
            Assert.Equal(new[] { 0, 1, 3 }, _vm.QuickReactions.Select(q => q.Slot));
            await _vm.CacheWrites;
            Assert.Equal(new[] { 0, 1, 3 }, _cache.List<QuickReaction>("fake", "quickreact").Select(q => q.Slot));   // stored for the web account
            Assert.Equal("❤️", _cache.EmojiAssets()["/assets/aaaa.svg"]);
            var next = new BridgeViewModel(_web, _desktop, _cache, null) { Mode = BridgeViewModel.BackendMode.Web };   // the next run: stored ones at once
            await next.RunAsync("refresh");
            Assert.Equal(new[] { 0, 1, 3 }, next.QuickReactions.Select(q => q.Slot));
        }
    }
}

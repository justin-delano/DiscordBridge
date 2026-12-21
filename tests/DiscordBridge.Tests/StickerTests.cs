using System;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Xunit;

namespace DiscordBridge.Tests
{
    /// <summary>The sticker list and picks: the VM over FakeBackends, the store's facts, Discord's sticker responses.</summary>
    [Collection("ViewModel")]
    public class StickerTests : ViewModelTestBase
    {
        [Fact]
        public async Task Stickers_list_search_usability_and_a_pick_sends_exactly_that_id()
        {
            _cache.PutList("fake", "stickers", _web.StickerRows, s => s.Id);   // a stored list: else the first paint is this machine's Discord HTTP cache (ChromiumCache.Shared), whose other servers' packs a read keeps
            await _vm.RunAsync("refresh"); await _vm.RunAsync("dm.open:300"); await _vm.RunAsync("panel.stickers");
            Assert.True(_vm.StickersShown); Assert.False(_vm.EmojiShown);
            await _vm.RunAsync("stickers.list");
            Assert.Equal(new[] { "700", "701", "702" }, _vm.Stickers.Select(s => s.Id));
            Assert.False(_vm.Stickers[0].Usable); Assert.True(_vm.Stickers[1].Usable && _vm.Stickers[2].Usable);   // a DM, no Nitro: the server's own is dimmed
            Assert.True(_vm.Stickers[2].IsLottie); Assert.Equal("https://discord.com/stickers/702.json", _vm.Stickers[2].Url);   // Lottie: the file the plugin draws
            Assert.Contains("/stickers/701.png", _vm.Stickers[1].Url);

            _vm.StickerSearch = "wum"; _vm.Typed(); Assert.Equal(new[] { "701", "702" }, _vm.Stickers.Select(s => s.Id));   // by pack
            _vm.StickerSearch = "sm"; _vm.Typed(); Assert.Equal("702", _vm.Stickers.Single().Id);                           // by name
            _vm.StickerSearch = ""; Assert.Equal(3, _vm.Stickers.Count);

            await _vm.RunAsync("sticker.pick:700"); Assert.DoesNotContain(_web.Calls, c => c.StartsWith("sticker:")); Assert.Equal("refused", _vm.LastResult);
            await _vm.RunAsync("sticker.pick:70"); Assert.DoesNotContain(_web.Calls, c => c.StartsWith("sticker:")); Assert.Equal("failed", _vm.LastResult);   // no such id: nothing near it
            await _vm.RunAsync("sticker.pick:701"); Assert.Contains("sticker:701", _web.Calls); Assert.Equal("ok", _vm.LastResult);
            Assert.False(_vm.StickersShown);                                                                       // Discord's picker closes on a send

            await _vm.RunAsync("guild.open:100"); await _vm.RunAsync("ch.open:100/200");
            Assert.True(_vm.Stickers[0].Usable);                                                                   // on its own server
            await _vm.RunAsync("sticker.pick:700"); Assert.Contains("sticker:700", _web.Calls);
            await _vm.RunAsync("stickers.list"); Assert.Single(_web.Calls, c => c == "stickers");                 // again within StickersMinutes: no picker read
        }

        [Fact]
        public async Task A_pick_is_a_web_first_action_in_auto_with_one_account_and_the_apps_own_otherwise()
        {
            _desktop.Caps |= Caps.Stickers | Caps.Send;
            _vm.Mode = BridgeViewModel.BackendMode.Desktop;
            await _vm.RunAsync("refresh"); await _vm.RunAsync("dm.open:300"); await _vm.RunAsync("stickers.list");
            Assert.Contains("stickers", _desktop.Calls); Assert.DoesNotContain("stickers", _web.Calls);
            await _vm.RunAsync("sticker.pick:701"); Assert.Contains("sticker:701", _desktop.Calls); Assert.DoesNotContain(_web.Calls, c => c.StartsWith("sticker:"));
        }

        [Fact]
        public void The_store_keeps_sticker_facts_by_id_without_usability()
        {
            var db = Path.Combine(Path.GetTempPath(), "DiscordBridge.Tests", Guid.NewGuid().ToString("N") + ".db");
            using (var c = new CacheStore(db))
            {
                c.PutStickers(new[] { new StickerInfo { Id = "5", Name = "grub", Format = 2, Pack = "Hollow Knight", ServerId = "283", Description = "a grub", Usable = false, Url = StickerInfo.ImageOf("5", 2) } });
                var s = c.Sticker("5");
                Assert.Equal(("grub", 2, "Hollow Knight", "283", "a grub"), (s.Name, s.Format, s.Pack, s.ServerId, s.Description));
                Assert.True(s.Usable); Assert.Equal("https://media.discordapp.net/stickers/5.png?size=160", s.Url);
                Assert.Null(c.Sticker("6"));
                c.Clear(); Assert.Null(c.Sticker("5"));
            }
            try { File.Delete(db); } catch { }
        }

        [Fact]
        public void Discords_sticker_responses_give_packs_in_order_and_server_stickers()
        {
            var packs = ChromiumCache.StickersOf(Newtonsoft.Json.Linq.JToken.Parse(@"{""sticker_packs"":[
                {""id"":""1"",""name"":""Wumpus Beyond"",""stickers"":[
                    {""id"":""11"",""name"":""Cheer"",""format_type"":3,""description"":""jumps"",""sort_value"":2,""pack_id"":""1""},
                    {""id"":""10"",""name"":""Smile"",""format_type"":3,""description"":""smiles"",""sort_value"":1,""pack_id"":""1""}]},
                {""id"":""2"",""name"":""Cheerful Choco"",""stickers"":[{""id"":""20"",""name"":""Wave"",""format_type"":2,""description"":""waves""}]}]}"));
            Assert.Equal(new[] { "10", "11", "20" }, packs.Select(s => s.Id));
            Assert.Equal(new[] { "Wumpus Beyond", "Wumpus Beyond", "Cheerful Choco" }, packs.Select(s => s.Pack));
            Assert.Equal("https://discord.com/stickers/10.json", packs[0].Url); Assert.Equal("https://media.discordapp.net/stickers/20.png?size=160", packs[2].Url);
            Assert.All(packs, s => Assert.False(s.IsServer));

            var one = ChromiumCache.StickersOf(Newtonsoft.Json.Linq.JToken.Parse(@"{""id"":""30"",""name"":""shieldbang"",""format_type"":4,""description"":"""",""guild_id"":""283"",""user"":{""id"":""9""}}")).Single();
            Assert.Equal(("30", "283", 4, null), (one.Id, one.ServerId, one.Format, one.Pack));
            Assert.Equal("https://media.discordapp.net/stickers/30.gif?size=160", one.Url);
        }

        [Fact]
        public void A_picker_sticker_offers_pick_and_a_message_sticker_without_an_id_none()
        {
            Assert.Equal("sticker.pick:701", new StickerInfo { Id = "701" }.Do["pick"]);
            Assert.Null(new StickerInfo { Url = "x.png" }.Do["pick"]);
            Assert.Null(new StickerInfo { Id = "701" }.Do["open"]);
        }
    }
}

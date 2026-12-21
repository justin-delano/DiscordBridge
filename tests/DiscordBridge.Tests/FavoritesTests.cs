using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using Xunit;

namespace DiscordBridge.Tests
{
    /// <summary>Discord's favorites and frequently used (FrecencyUserSettings, `_state["2"]`): the decode and the emoji, sticker and GIF lists that show them.</summary>
    [Collection("ViewModel")]
    public class FavoritesTests : ViewModelTestBase
    {
        private static void Varint(List<byte> o, ulong v) { while (v >= 0x80) { o.Add((byte)(v | 0x80)); v >>= 7; } o.Add((byte)v); }
        private static void Bytes(List<byte> o, int field, List<byte> b) { Varint(o, (ulong)(field << 3 | 2)); Varint(o, (ulong)b.Count); o.AddRange(b); }
        private static void Str(List<byte> o, int field, string s) => Bytes(o, field, Encoding.UTF8.GetBytes(s).ToList());
        private static void Num(List<byte> o, int field, ulong v) { Varint(o, (ulong)(field << 3)); Varint(o, v); }
        private static void Fixed(List<byte> o, int field, ulong v) { Varint(o, (ulong)(field << 3 | 1)); o.AddRange(BitConverter.GetBytes(v)); }
        private static List<byte> Item(ulong uses, ulong score) { var i = new List<byte>(); Num(i, 1, uses); Num(i, 3, ulong.MaxValue); if (score > 0) Num(i, 4, score); return i; }

        /// <summary>The settings as the owner's Discord stored them (layout from a live store; values made up).</summary>
        private static string Json(bool packedStickers = true)
        {
            var s = new List<byte>();
            var gifs = new List<byte>();
            void Gif(string url, int format, string src, int order)
            {
                var v = new List<byte>(); Num(v, 1, (ulong)format); Str(v, 2, src); Num(v, 3, 640); Num(v, 4, 480); Num(v, 5, (ulong)order);
                var e = new List<byte>(); Str(e, 1, url); Bytes(e, 2, v); Bytes(gifs, 1, e);
            }
            Gif("https://tenor.com/view/spin-gif-222", 2, "https://images-ext-1.discordapp.net/external/abc/https/media.tenor.com/r9CXS2kK95cAAAPo/spin.mp4", 2);
            Gif("https://tenor.com/view/jail-gif-111", 2, "https://media.tenor.co/videos/b327bb1a4d87981f0a1b7d5ce071a874/mp4", 1);
            Gif("https://media.discordapp.net/attachments/1/2/cat.gif", 1, "https://media.discordapp.net/attachments/1/2/cat.gif", 3);
            Num(gifs, 2, 1);
            Bytes(s, 2, gifs);
            var favStickers = new List<byte>();
            if (packedStickers) { var run = new List<byte>(); run.AddRange(BitConverter.GetBytes(702UL)); Bytes(favStickers, 1, run); }
            else Fixed(favStickers, 1, 702UL);
            Bytes(s, 3, favStickers);
            var stickers = new List<byte>();
            foreach (var (id, uses, score) in new[] { (700UL, 1UL, 100UL), (701UL, 7UL, 205UL), (702UL, 2UL, 2UL), (999UL, 9UL, 300UL) })
            { var e = new List<byte>(); Fixed(e, 1, id); Bytes(e, 2, Item(uses, score)); Bytes(stickers, 1, e); }
            Bytes(s, 4, stickers);
            var fav = new List<byte>(); Str(fav, 1, "fire"); Str(fav, 1, "900"); Bytes(s, 5, fav);
            var emojis = new List<byte>();
            foreach (var (key, uses, score) in new[] { ("thumbsup", 602UL, 910UL), ("heart", 1502UL, 1000UL), ("901", 3UL, 0UL), ("777", 5UL, 50UL), ("nosuchname", 5UL, 40UL) })
            { var e = new List<byte>(); Str(e, 1, key); Bytes(e, 2, Item(uses, score)); Bytes(emojis, 1, e); }
            Bytes(s, 6, emojis);
            return "{\"_state\":{\"1\":{\"proto\":\"\"},\"2\":{\"proto\":\"" + Convert.ToBase64String(s.ToArray()) + "\"}},\"_version\":0}";
        }

        [Fact]
        public void The_store_decodes_favorites_and_ranks_frequent_by_score_then_uses()
        {
            var f = Frecency.Parse(Json());
            Assert.Equal(new[] { "https://tenor.com/view/jail-gif-111", "https://tenor.com/view/spin-gif-222", "https://media.discordapp.net/attachments/1/2/cat.gif" }, f.FavoriteGifs.Select(g => g.Url));   // Discord's order
            Assert.Equal(new[] { "702" }, f.FavoriteStickers); Assert.Equal(new[] { "702" }, Frecency.Parse(Json(packedStickers: false)).FavoriteStickers);
            Assert.Equal(new[] { "999", "701", "700", "702" }, f.FrequentStickers);
            Assert.Equal(new[] { "fire", "900" }, f.FavoriteEmojis);
            Assert.Equal(new[] { "heart", "thumbsup", "777", "nosuchname", "901" }, f.FrequentEmojis);
            Assert.Null(Frecency.Parse("{\"_state\":{\"1\":{\"proto\":\"\"}}}"));
        }

        /// <summary>One leveldb log record holding one write of `UserSettingsProtoStore-Cache` (as VoiceStoreTests' writer).</summary>
        private static byte[] Record(ulong seq, string json)
        {
            var k = Encoding.GetEncoding(28591).GetBytes("_https://discord.com\0\u0001UserSettingsProtoStore-Cache");
            var v = new byte[] { 1 }.Concat(Encoding.GetEncoding(28591).GetBytes(json)).ToArray();
            var batch = new List<byte>(BitConverter.GetBytes(seq)); batch.AddRange(BitConverter.GetBytes(1)); batch.Add(1);
            Varint(batch, (ulong)k.Length); batch.AddRange(k); Varint(batch, (ulong)v.Length); batch.AddRange(v);
            var rec = new List<byte> { 0, 0, 0, 0, (byte)batch.Count, (byte)(batch.Count >> 8), 1 }; rec.AddRange(batch); return rec.ToArray();
        }

        [Fact]
        public void The_store_follows_the_data_tier_app_or_web_session()
        {
            var root = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "DiscordBridge.Tests", "fr-" + Guid.NewGuid().ToString("N"));
            var app = System.IO.Path.Combine(root, "app"); var web = System.IO.Path.Combine(root, "web");
            System.IO.Directory.CreateDirectory(app); System.IO.Directory.CreateDirectory(web);
            try
            {
                System.IO.File.WriteAllBytes(System.IO.Path.Combine(app, "000003.log"), Record(5, Json()));
                System.IO.File.WriteAllBytes(System.IO.Path.Combine(web, "000003.log"), Record(5, "{\"_state\":{\"2\":{\"proto\":\"\"}}}"));
                var store = new PresenceStore { Desktop = app, Web = web };
                var seen = new System.Collections.Concurrent.BlockingCollection<Frecency>();
                store.FrecencyChanged += f => seen.Add(f);
                store.Follow(true);
                Assert.True(seen.TryTake(out var a, 5000)); Assert.Equal(3, a.FavoriteGifs.Count);                   // Desktop / Auto: the app's account
                store.Follow(false);
                Assert.True(seen.TryTake(out var w, 5000)); Assert.Empty(w.FavoriteGifs); Assert.Empty(w.FrequentEmojis);   // Web mode: the web session's account
                Assert.Same(w, store.CurrentFrecency);
            }
            finally { try { System.IO.Directory.Delete(root, true); } catch { } }
        }


        [Fact]
        public async Task Emoji_and_sticker_toggles_press_discords_control_and_show_at_once()
        {
            await _vm.RunAsync("refresh"); await _vm.RunAsync("dm.open:300"); await _vm.RunAsync("emojis.list"); await _vm.RunAsync("stickers.list");
            _vm.ApplyFrecency(Frecency.Parse(Json()));
            await _vm.RunAsync("emoji.favorite:🦆");
            Assert.Contains("fav:🦆", _web.Calls); Assert.Equal("ok", _vm.LastResult);
            await _vm.RunAsync("emoji.category:favorites");
            Assert.Equal(new[] { "fire", "pog", "duck" }, _vm.EmojiBrowser.Select(e => e.Name));                      // held until the store has it
            Assert.True(EmojiCatalog.ByName("duck").IsFavorite); Assert.Equal("emoji.unfavorite:🦆", EmojiCatalog.ByName("duck").FavoriteCommand);
            _vm.ApplyFrecency(Frecency.Parse(Json()));                                                                  // a store read without it: still held
            Assert.Contains(_vm.EmojiBrowser, e => e.Name == "duck");
            await _vm.RunAsync("emoji.unfavorite:900");
            Assert.Contains("unfav:900", _web.Calls); Assert.DoesNotContain(_vm.EmojiBrowser, e => e.Name == "pog");
            await _vm.RunAsync("sticker.unfavorite:702");
            Assert.Contains("unfav:702", _web.Calls); Assert.NotEqual("Favorites", _vm.Stickers[0].Pack);
            _web.FavoriteReply = "\"not-found\"";
            await _vm.RunAsync("sticker.favorite:701"); Assert.Equal("failed", _vm.LastResult);
            Assert.DoesNotContain(_vm.Stickers, s => s.Pack == "Favorites");                                           // refused: nothing shown
            await _vm.RunAsync("emoji.favorite:nosuch"); Assert.Equal("failed", _vm.LastResult);
        }

        [Fact]
        public async Task Gif_toggles_star_a_messages_gif_and_remove_a_favorite_by_its_stored_src()
        {
            var site = new GifTests.FakeGifSite(); _vm.GifSite = site;
            _web.Messages.Add(new MessageInfo { Id = "1002", Author = "friend", Text = "https://tenor.com/view/dance-gif-333", Embeds = new List<EmbedInfo> { new EmbedInfo { Gifv = true, ImageUrl = "https://media.tenor.com/abcdefghijkAAAAC/dance.gif" } } });
            await _vm.RunAsync("dm.open:300"); _vm.ApplyFrecency(Frecency.Parse(Json()));
            var row = _vm.Messages.First(m => m.Id == "1002");
            Assert.Contains(_vm.ActionsFor(row), a => a.Command == "gif.favorite:1002");                                  // the message's one GIF
            await _vm.RunAsync("gif.favorite:1002");
            Assert.Contains("fav:1002|0", _web.Calls);
            await _vm.RunAsync("panel.gifs"); await _vm.RunAsync("gifs.tab:favorites");
            Assert.Equal("333", _vm.Gifs.First().Id);                                                                  // the lone link Discord stores, held; newest first
            Assert.Contains(_vm.ActionsFor(row), a => a.Command == "gif.unfavorite:1002");
            await _vm.RunAsync("gif.unfavorite:333"); Assert.Contains("unfav:1002|0", _web.Calls);                      // not stored yet: its message's star
            await _vm.RunAsync("gif.unfavorite:222");
            Assert.Contains("unfav:https://images-ext-1.discordapp.net/external/abc/https/media.tenor.com/r9CXS2kK95cAAAPo/spin.mp4", _web.Calls);
            Assert.DoesNotContain(_vm.Gifs, g => g.Id == "222");
            await _vm.RunAsync("gif.unfavorite:nosuch"); Assert.Equal("failed", _vm.LastResult);
        }

        [Fact]
        public async Task A_favorite_stored_with_only_a_video_link_takes_its_tenor_pages_gif()
        {
            var site = new GifTests.FakeGifSite(); _vm.GifSite = site;
            site.Pictures["https://tenor.com/view/jail-gif-111"] = "https://media.tenor.com/atf0H0cQcZ4AAAAM/jail.gif";
            await _vm.RunAsync("panel.gifs"); _vm.ApplyFrecency(Frecency.Parse(Json()));
            await _vm.RunAsync("gifs.tab:favorites");
            await Until(() => _vm.Gifs.FirstOrDefault(g => g.Id == "111")?.Url == "https://media.tenor.com/atf0H0cQcZ4AAAAM/jail.gif", "picture");
            Assert.False(_vm.Gifs.First(g => g.Id == "111").MediaMissing);
            Assert.Equal("https://media.tenor.com/atf0H0cQcZ4AAAAM/jail-righttojail.gif", GifSite.MediumGif("https://media1.tenor.com/m/atf0H0cQcZ4AAAAC/jail-righttojail.gif"));
            Assert.Null(GifSite.MediumGif("https://media.tenor.co/videos/b327bb1a4d87981f0a1b7d5ce071a874/mp4"));
        }

        [Fact]
        public async Task A_search_answering_after_the_favorites_tab_was_chosen_never_replaces_it()
        {
            var site = new GifTests.FakeGifSite(); _vm.GifSite = site; var hold = site.Hold("");
            _vm.ApplyFrecency(Frecency.Parse(Json()));
            var open = _vm.RunAsync("panel.gifs");
            await Until(() => site.Searches.Count == 1, "featured asked");
            await _vm.RunAsync("gifs.tab:favorites"); Assert.Equal(3, _vm.Gifs.Count);
            hold.SetResult(true); await open; await Until(() => !_vm.GifsLoading, "search answered");
            Assert.True(_vm.GifTabFavorites); Assert.Equal(3, _vm.Gifs.Count); Assert.DoesNotContain(_vm.Gifs, g => g.Id == "f1");
            await _vm.RunAsync("gifs.tab:search"); await Until(() => _vm.Gifs.Any(g => g.Id == "f1"), "featured again");
        }
        [Fact]
        public async Task The_list_shown_again_or_a_late_typing_pause_keeps_the_favorites_tab()
        {
            var site = new GifTests.FakeGifSite(); _vm.GifSite = site;
            _vm.ApplyFrecency(Frecency.Parse(Json()));
            await _vm.RunAsync("panel.gifs"); await Until(() => _vm.Gifs.Count == 2, "featured");
            _vm.GifSearch = "cat"; await _vm.RunAsync("gifs.list"); Assert.Equal(2, _vm.Gifs.Count);   // Enter: the typing pause still waits
            var asked = site.Searches.Count;
            await _vm.RunAsync("gifs.tab:favorites"); Assert.Equal(3, _vm.Gifs.Count);
            _vm.Typed(); await _vm.RunAsync("gifs.list"); await _vm.RunAsync("gifs.list:cat");          // the pause ends, the list is shown again
            Assert.True(_vm.GifTabFavorites); Assert.Equal(3, _vm.Gifs.Count); Assert.Equal(asked, site.Searches.Count);
            _vm.GifSearch = "dog"; _vm.Typed(); await Until(() => _vm.GifTabSearch && _vm.Gifs.Any(g => g.Id == "dog1"), "another search leaves");
        }
        [Fact]
        public void A_favorite_gifs_picture_is_its_image_or_tenors_gif_of_the_same_id()
        {
            var g = Frecency.Parse(Json()).FavoriteGifs;
            Assert.Null(Frecency.Picture(g[0]));                                                                     // Tenor's old video link: no picture known
            Assert.Equal("https://media.tenor.com/r9CXS2kK95cAAAAM/spin.gif", Frecency.Picture(g[1]));                // inside Discord's proxy link
            Assert.Equal("https://media.discordapp.net/attachments/1/2/cat.gif", Frecency.Picture(g[2]));
        }

        [Fact]
        public async Task The_emoji_browser_starts_with_favorites_and_frequently_used_of_what_it_can_send()
        {
            await _vm.RunAsync("refresh"); await _vm.RunAsync("dm.open:300"); await _vm.RunAsync("emojis.list");
            Assert.Equal("people", _vm.EmojiCategories[0].Key);                                                       // nothing stored: no personal sections
            _vm.ApplyFrecency(Frecency.Parse(Json()));
            Assert.Equal(new[] { "favorites", "recent", "people" }, _vm.EmojiCategories.Take(3).Select(c => c.Key));
            await _vm.RunAsync("emoji.category:favorites");
            Assert.Equal(new[] { "fire", "pog" }, _vm.EmojiBrowser.Select(e => e.Name));
            await _vm.RunAsync("emoji.category:recent");
            Assert.Equal(new[] { "heart", "thumbsup", "kek" }, _vm.EmojiBrowser.Select(e => e.Name));                 // unknown ids and names left out
            Assert.Equal("Frequently Used", _vm.EmojiSection);
            _vm.EmojiSearch = "pog"; _vm.Typed(); Assert.Single(_vm.EmojiBrowser);                                    // a search lists each emoji once
        }

        [Fact]
        public async Task Stickers_show_favorites_then_frequently_used_above_the_packs_and_picks_still_send_the_id()
        {
            await _vm.RunAsync("refresh"); await _vm.RunAsync("dm.open:300"); await _vm.RunAsync("stickers.list");
            _vm.ApplyFrecency(Frecency.Parse(Json()));
            Assert.Equal(new[] { "702", "701", "700" }, _vm.Stickers.Take(3).Select(s => s.Id));                      // 999 unknown; 702 a favorite, not repeated as frequent
            Assert.Equal(2, _vm.Stickers.Count(s => s.Id == "702"));                                                 // its pack still lists it
            Assert.Equal(new[] { "Favorites", "Frequently Used", "Frequently Used" }, _vm.Stickers.Take(3).Select(s => s.Pack));
            Assert.False(_vm.Stickers[2].Usable);                                                                    // the server's own in a DM, as in its pack
            _vm.StickerSearch = "sm"; _vm.Typed(); Assert.Equal("702", _vm.Stickers.Single().Id);
            await _vm.RunAsync("sticker.pick:701"); Assert.Contains("sticker:701", _web.Calls);
        }

        [Fact]
        public async Task The_gif_favorites_tab_shows_discords_favorites_and_a_search_goes_back()
        {
            var site = new GifTests.FakeGifSite(); _vm.GifSite = site;
            await _vm.RunAsync("dm.open:300"); await _vm.RunAsync("panel.gifs"); await Until(() => _vm.Gifs.Count == 2, "featured");
            await _vm.RunAsync("gifs.tab:favorites");
            Assert.True(_vm.GifTabFavorites); Assert.Empty(_vm.Gifs); Assert.NotNull(_vm.GifsNote);                    // nothing stored yet
            _vm.ApplyFrecency(Frecency.Parse(Json()));
            Assert.Equal(new[] { BridgeViewModel.GifId("https://media.discordapp.net/attachments/1/2/cat.gif"), "222", "111" }, _vm.Gifs.Select(g => g.Id));   // newest first, as Discord
            Assert.True(_vm.Gifs[2].MediaMissing); Assert.True(_vm.GifsDone);
            await _vm.RunAsync("gifs.more"); Assert.Equal(0, site.Mores);
            await _vm.RunAsync("gif.pick:222"); Assert.Contains("send:https://tenor.com/view/spin-gif-222", _web.Calls);
            await _vm.RunAsync("panel.gifs"); Assert.True(_vm.GifTabSearch);                                         // reopened on the search
            await _vm.RunAsync("gifs.tab:favorites"); Assert.Equal(3, _vm.Gifs.Count);
            _vm.GifSearch = "cat"; _vm.Typed();
            await Until(() => _vm.GifTabSearch && site.Searches.LastOrDefault() == "cat", "search");
        }
    }
}

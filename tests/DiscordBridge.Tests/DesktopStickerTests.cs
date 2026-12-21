using System.Collections.Generic;
using System.Linq;
using Xunit;

namespace DiscordBridge.Tests
{
    /// <summary>The desktop picker read (`StickerSections`, passes shaped like Discord Desktop 1.0.9266's UIA, anonymized) and the view-model's merge.</summary>
    public class DesktopStickerTests
    {
        private static StickerSections.Item H(string label) => new StickerSections.Item { Header = label };
        private static StickerSections.Item C(int col, int row, string label) => new StickerSections.Item { Cell = "sticker-picker-grid-" + col + "-" + row, Label = label };

        private static StickerSections Rail() => new StickerSections(new[]
        {
            new StickerSections.RailServer { Id = StickerSections.ServerOfIcon("https://cdn.discordapp.com/icons/111/abc.webp?size=56"), Name = "Alpha" },
            new StickerSections.RailServer { Id = "222", Name = "Beta, Gamma" },
            new StickerSections.RailServer { Id = null, Name = "No Icon" },
        });

        [Fact]
        public void Cells_take_their_section_server_and_a_cached_id_only_on_one_exact_match()
        {
            var g = Rail();
            g.Add(new[] { H("Category, Frequently Used"), C(0, 0, "Sticker, Smile, a smile"), H("Category, Alpha"), C(0, 1, "Sticker, cat,"), C(1, 1, "Sticker, logo, the logo, big") });
            Assert.False(g.PastServers(0));
            // the next key: Alpha's header is sticky (rendered before its later rows), Beta follows
            g.Add(new[] { H("Category, Alpha"), C(0, 2, "Sticker, wave,"), H("Category, Beta, Gamma"), C(0, 3, "Sticker, hi, says hi") });
            g.Add(new[] { H("Category, Beta, Gamma"), C(0, 4, "Sticker, bye,"), H("Category, No Icon"), C(0, 5, "Sticker, x,"), H("Category, Wumpus Beyond"), C(0, 6, "Sticker, Wave, Wumpus waves") });
            Assert.True(g.PastServers(0));

            var known = new[]
            {
                new StickerInfo { Id = "9001", Name = "logo", Description = "the logo, big", ServerId = "111", Format = 1 },   // looked up: name + description
                new StickerInfo { Id = "9002", Name = "wave", Description = null, ServerId = "111", Format = 4 },              // seen in chat: name only
                new StickerInfo { Id = "9003", Name = "hi", Description = null, ServerId = "222", Format = 1 },
                new StickerInfo { Id = "9004", Name = "hi", Description = null, ServerId = "222", Format = 1 },                // two with that name: no id
                new StickerInfo { Id = "9005", Name = "cat", Description = "", ServerId = "333", Format = 1 },                 // another server's
            };
            var list = g.Result(known);
            Assert.Equal(new[] { "label:111/cat,", "9001", "9002", "label:222/hi, says hi", "label:222/bye," }, list.Select(s => s.Id));
            Assert.Equal(new[] { "111", "111", "111", "222", "222" }, list.Select(s => s.ServerId));
            Assert.Equal(("logo", "the logo, big", "Alpha"), (list[1].Name, list[1].Description, list[1].Pack));
            Assert.Equal(("cat", ""), (list[0].Name, list[0].Description));
            Assert.Contains("/stickers/9002.gif", list[2].Url); Assert.Null(list[0].Url);
            Assert.All(list, s => Assert.False(s.Usable));
        }

        [Fact]
        public void An_id_two_cells_could_take_names_neither_two_ids_for_one_cell_name_none_and_cells_alike_are_one()
        {
            var g = Rail();
            g.Add(new[] { H("Category, Alpha"), C(0, 0, "Sticker, wave,"), C(1, 0, "Sticker, wave, again"), C(2, 0, "Sticker, grimm,"), H("Category, Beta, Gamma"), C(0, 1, "Sticker, b,"), C(1, 1, "Sticker, b,") });
            var known = new[]
            {
                new StickerInfo { Id = "1", Name = "wave", Description = null, ServerId = "111" },   // chat: name only, fits both wave cells
                new StickerInfo { Id = "2", Name = "grimm", Description = "", ServerId = "111" },     // an older upload under the same name
                new StickerInfo { Id = "3", Name = "grimm", Description = "", ServerId = "111" },
            };
            Assert.Equal(new[] { "label:111/wave,", "label:111/wave, again", "label:111/grimm,", "label:222/b," }, g.Result(known).Select(s => s.Id));
        }

        [Fact]
        public void A_section_with_a_row_no_pass_saw_is_left_out()
        {
            var g = Rail();
            g.Add(new[] { H("Category, Alpha"), C(0, 0, "Sticker, a,"), H("Category, Beta, Gamma"), C(0, 1, "Sticker, b,") });
            g.Add(new[] { H("Category, Beta, Gamma"), C(0, 3, "Sticker, d,") });   // row 2 never read
            Assert.Equal(new[] { "label:111/a," }, g.Result(new StickerInfo[0]).Select(s => s.Id));
        }

        [Fact]
        public void A_read_replaces_the_servers_it_lists_and_keeps_the_others()
        {
            StickerInfo S(string id, string server) => new StickerInfo { Id = id, Name = id, ServerId = server };
            var stored = new List<StickerInfo> { S("a1", "1"), S("a2", "1"), S("b1", "2"), S("p1", null) };
            var dmRead = new List<StickerInfo> { S("p1", null), S("p2", null) };   // no message box: Discord's packs only
            Assert.Equal(new[] { "a1", "a2", "b1", "p1", "p2" }, BridgeViewModel.MergeStickers(stored, dmRead).Select(s => s.Id).OrderBy(x => x));
            var serverRead = new List<StickerInfo> { S("a3", "1"), S("p1", null) };
            Assert.Equal(new[] { "a3", "b1", "p1" }, BridgeViewModel.MergeStickers(stored, serverRead).Select(s => s.Id));
        }
    }
}

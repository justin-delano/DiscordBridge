using System;
using System.Collections.Generic;
using System.Linq;
using FlaUI.Core.AutomationElements;
using FlaUI.Core.Definitions;

namespace DiscordBridge
{
    public sealed partial class DesktopDiscord
    {
        /// <summary>
        /// The server stickers the message box's picker lists (`StickerSections`), by posted input in one showing; null when there is no editable
        /// message box here (the sticker button lives in it: never navigated to) or the picker does not open. Discord persists no server sticker
        /// list (the discord.com IndexedDB is empty, Local Storage holds only `stickerFrecency` ids) and the HTTP cache has only what a client looked up.
        /// Server ids: the category rail's IA2 (`categoryList_` > `stickerCategory_` items, servers = neither `stickerCategoryGeneric_` nor
        /// `firstPartyCategory_`, each with `img.guildIcon_`). Paging: a posted click on the search box, then posted Down keys: each moves Discord's
        /// inspected cell (`stickerInspected_`) one row and the grid scrolls with it (rows render only in the viewport); every key is read.
        /// Stops below the last server section. The picker lists every server's pack also where it is not sendable (a DM): unsendable cells are
        /// not marked in UIA → Usable false (the view-model decides by the open server).
        /// </summary>
        public List<StickerInfo> ServerStickers(Func<IEnumerable<StickerInfo>> known) => WithShown("desktop stickers", (List<StickerInfo>)null, (h, ghost) =>
        {
            var clock = System.Diagnostics.Stopwatch.StartNew();
            if (!Composer().Editable) { Log?.Invoke("desktop stickers: no editable message box here — not read"); return null; }
            if (!OpenStickerPicker(h, "desktop stickers")) { Log?.Invoke("desktop stickers: the picker did not open"); return null; }
            try
            {
                var rail = StickerRail();
                if (rail == null) { Log?.Invoke("desktop stickers: no category rail in IA2"); return null; }
                var sections = new StickerSections(rail);
                if (rail.Count == 0) return new List<StickerInfo>();
                var search = Settled(StickerSearch, 1500);
                if (search == null || !PostClick(h, search, "desktop sticker search")) return null;
                string Inspected() => ReadStickerPass(sections);
                var at = Inspected(); var keys = 0; var stalls = 0;
                for (var k = 0; k < 400 && !Abort.Requested && !sections.PastServers(0); k++)
                {
                    NoModifier("desktop stickers");   // Chromium ORs the key state into posted keys
                    PostKey(h, VK_DOWN); keys++;
                    var before = at;
                    if (!WaitFor(() => (at = Inspected()) != before, 1000, 20)) { if (++stalls > 1) break; continue; }   // the last row, or a key lost: once more
                    stalls = 0;
                }
                var list = sections.Result(known());
                Log?.Invoke($"desktop stickers: {list.Count} in {list.Select(s => s.ServerId).Distinct().Count()} of {rail.Count} servers, {list.Count(s => !s.Id.StartsWith("label:"))} ids, {keys} keys, rows to {sections.Highest}, {clock.ElapsedMilliseconds} ms");
                return list;
            }
            finally
            {
                Abort.Cleanup(() => { if (StickerGrid() != null) Escape(h, () => StickerGrid() == null, "desktop sticker picker", 2, 1000); });
            }
        });

        /// <summary>One pass over the rendered grid into `sections`; returns the inspected cell's id (progress).</summary>
        private string ReadStickerPass(StickerSections sections)
        {
            var grid = SnapOf(StickerGrid()); if (grid == null) return "";
            sections.Add(StickerPassItems(grid, out var inspected));
            return inspected;
        }

        /// <summary>The rendered grid's headers and cells in document order; `inspected` = the cell carrying `stickerInspected_` ("" when none).</summary>
        internal static List<StickerSections.Item> StickerPassItems(Node grid, out string inspected)
        {
            var items = new List<StickerSections.Item>(); inspected = "";
            foreach (var e in grid.Desc())
            {
                if (e.Type == ControlType.Button && e.Has("header_")) { items.Add(new StickerSections.Item { Header = e.Name }); continue; }
                if (!e.Id.StartsWith("sticker-picker-grid-")) continue;
                var b = e.First(x => x.Type == ControlType.Button) ?? e;
                items.Add(new StickerSections.Item { Cell = e.Id, Label = b.Name });
                if (b.Has("stickerInspected_")) inspected = e.Id;
            }
            return items;
        }

        /// <summary>One rendered state of the open sticker picker without IA2 (no rail: no server ids): every cell with its section (`StickerSections.Cells`).</summary>
        private static List<StickerInfo> ParseStickerGrid(Node grid)
        {
            if (grid == null) return null;
            var sections = new StickerSections(new StickerSections.RailServer[0]);
            sections.Add(StickerPassItems(grid, out _));
            return sections.Cells();
        }
        /// <summary>`StickerGrid()` in a recorded tree; null when no picker is open.</summary>
        private static Node LocateStickerGrid(Node root) => root.First(x => x.Id == "sticker-picker-grid");
        /// <summary>`ParseStickerGrid` over the live picker; null when none is open (never opened here).</summary>
        internal List<StickerInfo> StickerPickerShown() => _win == null ? null : ParseStickerGrid(SnapOf(StickerGrid()));
        internal static List<StickerInfo> StickerPickerIn(Node root) => ParseStickerGrid(LocateStickerGrid(root));

        /// <summary>The rail's server items in order (IA2), null when IA2 has no picker panel.</summary>
        private List<StickerSections.RailServer> StickerRail()
        {
            var ia2 = Ia2Root(); var g = StickerGrid(); if (ia2 == null || g == null) return null;
            var r = g.BoundingRectangle;
            var at = Ia2.HitTest(ia2, (int)(r.X + r.Width / 2), (int)(r.Y + r.Height / 2));
            for (var i = 0; at != null && i < 40; i++, at = Ia2.Parent(at)) if (Ia2.Attributes(at).TryGetValue("id", out var id) && id == "sticker-picker-tab-panel") break;
            if (at == null) return null;
            var rail = new List<StickerSections.RailServer>(); var inRail = false;
            Ia2.Walk(at, (a, x) => !(x.TryGetValue("id", out var id) && id == "sticker-picker-grid"), (a, x) =>
            {
                if (Ia2.HasClass(x, "categoryList_")) inRail = true;
                if (!inRail) return;
                if (Ia2.HasClass(x, "stickerCategory_") && !Ia2.HasClass(x, "stickerCategoryGeneric_") && !Ia2.HasClass(x, "firstPartyCategory_"))
                    rail.Add(new StickerSections.RailServer { Name = Ia2.Name(a) ?? "" });
                else if (Ia2.HasClass(x, "guildIcon_") && rail.Count > 0 && rail[rail.Count - 1].Id == null)
                    rail[rail.Count - 1].Id = StickerSections.ServerOfIcon(Ia2.Src(x));
            }, 3000);
            return rail;
        }
    }
}

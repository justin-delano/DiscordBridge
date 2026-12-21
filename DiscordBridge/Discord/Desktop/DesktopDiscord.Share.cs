using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using FlaUI.Core.AutomationElements;
using FlaUI.Core.Definitions;

namespace DiscordBridge
{
    /// <summary>
    /// Discord Desktop's "share your screen" dialog, read and driven through the ghost (English client, free account): a `Window` holding a
    /// `Tab` of three `TabItem`s in a fixed order — applications, entire screen, devices — and one `Button` per source whose class starts with
    /// `source__` and whose name is the window title (the tile under the pointer gets "&lt;Share Screen&gt; " in front: names are matched against the
    /// real window titles, never the label). Clicking a tile starts the stream at once (the dialog closes). SD/HD toggles and an "Options" gear sit
    /// below; HD needs Nitro. Tiles below the dialog's visible part need a posted wheel scroll first.
    /// </summary>
    public sealed partial class DesktopDiscord
    {
        // The layout varies with the window size: tall → Window > Tab > 3 TabItems + tiles; shorter → Group > 3 TabItems + tiles, no
        // Tab element. The tiles are the anchor: the dialog is the element holding them, the tabs are its first TabItems in document order.
        // Tiles do not share one parent (screens tab: "Screen 2" sat in the grid's scroller, "Screen 1" elsewhere → only one was read):
        // the dialog is the nearest ancestor of a tile that also holds the tabs, and tiles are all its tile descendants.
        private AutomationElement ShareDialog()
        {
            try
            {
                var tile = _win.FindAllDescendants(_cf.ByControlType(ControlType.Button)).FirstOrDefault(IsTile);
                for (var e = tile?.Parent; e != null; e = e.Parent)
                {
                    if (e.FindAllDescendants(_cf.ByControlType(ControlType.TabItem)).Length >= 2) return e;
                    if (e.ControlType == ControlType.Window) return e;
                }
                return null;
            }
            catch { return null; }
        }
        private static bool IsTile(AutomationElement b) => HasClass(b, "source__");
        private AutomationElement[] Tiles(AutomationElement dlg)
        {
            try { return dlg.FindAllDescendants(_cf.ByControlType(ControlType.Button)).Where(IsTile).ToArray(); }
            catch { return new AutomationElement[0]; }
        }
        private AutomationElement[] ShareTabs(AutomationElement dlg)
        {
            for (var e = dlg; e != null; e = e.Parent)
            {
                var tabs = e.FindAllDescendants(_cf.ByControlType(ControlType.TabItem));
                if (tabs.Length >= 2) return tabs.Take(3).ToArray();
                if (e.ControlType == ControlType.Window) break;
            }
            return new AutomationElement[0];
        }

        /// <summary>The dialog, opened with the share button when it is not open; inside WithShown.</summary>
        private AutomationElement OpenShareDialog(IntPtr h)
        {
            var dlg = ShareDialog(); if (dlg != null) return dlg;
            var b = BarShare(); if (b == null) { Log?.Invoke("desktop share: no share button (not in a call?)"); return null; }
            if (!PostClick(h, b, "desktop share")) return null;
            WaitFor(() => (dlg = ShareDialog()) != null, 2500);
            // a press right after a stream stopped was lost: once more, unless a stream runs (the button then opens its menu)
            if (dlg == null && SharingOf(WithToggles(CallBar())) != true && (b = BarShare()) != null && PostClick(h, b, "desktop share again")) WaitFor(() => (dlg = ShareDialog()) != null, 2500);
            if (dlg == null) Log?.Invoke("desktop share: the dialog did not open");
            return dlg;
        }

        /// <summary>Windows (titles) and screens the dialog lists; null when it cannot be opened. The dialog stays open for the choice.</summary>
        public List<ShareSource> ShareSources()
        {
            if (!Ready()) return null;
            return WithShown<List<ShareSource>>("desktop share sources", null, (h, ghost) =>
            {
                var dlg = OpenShareDialog(h); if (dlg == null) return null;
                var tabs = ShareTabs(dlg); if (tabs.Length < 2) return null;
                var titles = WindowTitles(); var list = new List<ShareSource>();
                SelectTab(h, tabs[0], "applications");
                list.AddRange(ShareSourcesOf(0, SettledTiles(dlg).Select(t => N(t)).ToList(), titles));
                SelectTab(h, tabs[1], "screens");
                var screens = SettledTiles(dlg);   // 400 ms after the switch only one of two screens was there
                list.AddRange(ShareSourcesOf(1, screens.Select(t => N(t)).ToList(), titles));   // left on the screens tab: a pick selects its own
                Log?.Invoke($"desktop share: {list.Count(s => !s.IsScreen)} windows, {screens.Length} screens");
                return list;
            });
        }

        /// <summary>
        /// The sources of the tab the open dialog shows, read without opening it, switching tabs or waiting for the grid to settle: what a
        /// recorded tree of that moment replays (`ParseShareSources`). Applications tab → windows, screens tab → screens, devices tab → none;
        /// null when no dialog is open.
        /// </summary>
        internal List<ShareSource> ShownShareSources()
        {
            if (!Ready()) return null;
            var dlg = ShareDialog(); if (dlg == null) return null;
            var tabs = ShareTabs(dlg); if (tabs.Length < 2) return null;
            return ShareSourcesOf(Array.FindIndex(tabs, IsSelected), Tiles(dlg).Select(t => N(t)).ToList(), WindowTitles());
        }
        /// <summary>`ShownShareSources` over a recorded tree (control view and raw parents, as the live searches); titles = the windows open now.</summary>
        internal List<ShareSource> ParseShareSources(Node root)
        {
            var dlg = LocateShareDialog(root); if (dlg == null) return null;
            var tabs = new[] { dlg }.Concat(Ancestors(root, dlg)).Select(e => e.Desc().Where(x => x.Type == ControlType.TabItem).ToList()).FirstOrDefault(t => t.Count >= 2)?.Take(3).ToList();
            if (tabs == null) return null;
            return ShareSourcesOf(tabs.FindIndex(t => t.Picked == true), dlg.Desc().Where(x => x.Type == ControlType.Button && x.Has("source__")).Select(x => x.Name).ToList(), WindowTitles());
        }
        /// <summary>`ShareDialog()` in a recorded tree: the nearest raw ancestor of the first tile holding two TabItems, else the Window.</summary>
        private static Node LocateShareDialog(Node root)
        {
            var tile = root.First(x => x.Type == ControlType.Button && x.Has("source__")); if (tile == null) return null;
            return Ancestors(root, tile).FirstOrDefault(e => e.Desc().Count(x => x.Type == ControlType.TabItem) >= 2 || e.Type == ControlType.Window);
        }
        /// <param name="tab">the selected tab's index: 0 applications, 1 screens (-1 / 2: none listed)</param>
        /// <param name="names">the tiles' names in document order</param>
        private static List<ShareSource> ShareSourcesOf(int tab, List<string> names, HashSet<string> titles)
        {
            var list = new List<ShareSource>();
            if (tab == 0) foreach (var t in names) { var n = TitleOf(t, titles); if (n.Length > 0 && list.All(s => s.Name != n)) list.Add(new ShareSource { Id = "window:" + n, Name = n, Kind = "window" }); }
            if (tab == 1) for (var i = 0; i < names.Count; i++) list.Add(new ShareSource { Id = "screen:" + (i + 1), Name = names[i], Kind = "screen" });
            return list;
        }

        /// <summary>Start streaming one source: its tab, scrolled into the dialog's visible part, then its tile (Discord starts the stream on the click).</summary>
        public bool ShareSource(string id)
        {
            if (!Ready()) return false;
            return WithShown("desktop share " + id, false, (h, ghost) =>
            {
                var dlg = OpenShareDialog(h); if (dlg == null) return false;
                var tabs = ShareTabs(dlg); if (tabs.Length < 2) return false;
                var screen = id.StartsWith("screen:"); var title = screen ? null : id.Substring(id.IndexOf(':') + 1);
                var titles = WindowTitles();
                Func<AutomationElement> find = () =>
                {
                    var tiles = Tiles(ShareDialog() ?? dlg);
                    if (!screen) return tiles.FirstOrDefault(t => TitleOf(N(t), titles) == title);
                    var no = int.TryParse(id.Substring(7), out var k) ? k : 1; return tiles.Length >= no ? tiles[no - 1] : null;
                };
                // already on its tab with the tile drawn (the listing leaves the screens tab up): no switch, no settling (~0.3–0.8 s)
                var tab = tabs[screen ? 1 : 0]; AutomationElement tile = null;
                if (IsSelected(tab) && (!screen || Tiles(ShareDialog() ?? dlg).Length >= LiveCapture.Monitors().Count)) tile = find();   // screens by position: only once all are drawn
                if (tile == null) { SelectTab(h, tab, screen ? "screens" : "applications"); SettledTiles(dlg); tile = find(); }
                if (tile == null) { Log?.Invoke("desktop share: no tile for " + id); return false; }
                // the dialog clips its tile grid: a tile inside the window but outside the dialog's box is not clickable (the click hit
                // something else and the dialog stayed) → wheel until the tile's center is inside the dialog's box
                var scroller = ScrollerOf(tile); var box = scroller?.BoundingRectangle ?? GridBox(ShareDialog() ?? dlg, tabs);
                // in the ghost a posted wheel is lost (Chromium reroutes WM_MOUSEWHEEL to the window under the point, and the click-through ghost is not
                // that window) → first UIA ScrollItem.ScrollIntoView: a scroll request, no press (focus effect measured with the probe)
                if (!InBox(box, tile)) { try { if (tile.Patterns.ScrollItem.IsSupported) { tile.Patterns.ScrollItem.Pattern.ScrollIntoView(); WaitFor(() => InBox(box, tile = find() ?? tile), 800); } } catch { } }
                for (var i = 0; i < 25 && !InBox(box, tile); i++)
                {   // each wheel step: wait for the tile to move
                    var at = tile.BoundingRectangle;
                    WheelOver(h, scroller ?? dlg, CenterY(tile) > box.Y + box.Height ? -360 : 360);
                    WaitFor(() => (tile = find() ?? tile).BoundingRectangle != at, 500);
                }
                if (!PostClick(h, tile, "desktop share: tile " + id)) return false;
                var closed = WaitFor(() => ShareDialog() == null, 2000);
                if (closed) _streaming = true;
                Log?.Invoke($"desktop share: {id} {(closed ? "started" : "clicked, dialog still open")}");
                return closed;
            });
        }

        /// <summary>Close the dialog ShareSources left open (posted Escape, inside WithShown); done when it is gone.</summary>
        public bool CancelShare()
        {
            if (!Ready() || ShareDialog() == null) return true;
            return WithShown("desktop share cancel", false, (h, ghost) =>
            {
                if (ShareDialog() == null) return true;
                PostKey(h, VK_ESCAPE);
                var closed = WaitFor(() => ShareDialog() == null, 1500);
                Log?.Invoke("desktop share: cancel " + (closed ? "closed the dialog" : "left it open"));
                return closed;
            });
        }

        /// <summary>The window title a tile stands for: its name, or the real title its name ends with (the hovered tile carries the button label first).</summary>
        private static string TitleOf(string name, HashSet<string> titles)
        {
            if (titles.Contains(name)) return name;
            return titles.Where(t => t.Length > 0 && name.EndsWith(" " + t)).OrderByDescending(t => t.Length).FirstOrDefault() ?? name;
        }

        /// <summary>The visible part of the tiles' scroller: the nearest ancestor with a Scroll pattern (its rectangle is the viewport).</summary>
        private static AutomationElement ScrollerOf(AutomationElement tile)
        {
            for (var e = tile.Parent; e != null; e = e.Parent) { try { if (e.Patterns.Scroll.IsSupported && e.BoundingRectangle.Height > 0) return e; } catch { } if (e.ControlType == ControlType.Window) break; }   // wheel over it, its rectangle = the viewport
            return null;
        }
        /// <summary>The tile grid's visible part: below the tabs, above the first non-tile element under them (quality row, Nitro banner).</summary>
        private System.Drawing.Rectangle GridBox(AutomationElement dlg, AutomationElement[] tabs)
        {
            var d = dlg.BoundingRectangle; var top = tabs.Length > 0 ? tabs.Max(t => t.BoundingRectangle.Bottom) : d.Top;
            var below = dlg.FindAllChildren().Where(e => !IsTile(e) && e.ControlType != ControlType.TabItem).Select(e => e.BoundingRectangle).Where(r => r.Height > 0 && r.Top > top + 40).Select(r => r.Top).ToList();
            var bottom = below.Count > 0 ? below.Min() : d.Bottom;
            return new System.Drawing.Rectangle(d.Left, top, d.Width, System.Math.Max(0, bottom - top));
        }
        /// <summary>A tab by posted click, confirmed through its SelectionItem state (a read): inside a fresh ghost the first click could be lost and the
        /// grid kept the previous tab's tiles ("1 window, 1 screen").</summary>
        private void SelectTab(IntPtr h, AutomationElement tab, string what)
        {
            for (var i = 0; i < 3; i++)
            {
                if (IsSelected(tab)) return;
                PostClick(h, tab, "desktop share: " + what + " tab");
                if (WaitFor(() => IsSelected(tab), 800)) return;   // the grid then settles in SettledTiles
            }
            Log?.Invoke("desktop share: " + what + " tab did not select");
        }
        private static bool IsSelected(AutomationElement e) { try { return e.Patterns.SelectionItem.IsSupported && e.Patterns.SelectionItem.Pattern.IsSelected.Value; } catch { return false; } }
        /// <summary>The tiles once the grid stopped changing (three equal counts 150 ms apart, ≤ 2.5 s) — read right after a tab switch it is half drawn.</summary>
        private AutomationElement[] SettledTiles(AutomationElement dlg)
        {
            // steady = the same count for 300 ms (the grid draws in bursts), read continuously
            var last = -1; var clock = System.Diagnostics.Stopwatch.StartNew(); long since = 0; AutomationElement[] tiles = new AutomationElement[0];
            WaitFor(() => { tiles = Tiles(ShareDialog() ?? dlg); if (tiles.Length != last) { last = tiles.Length; since = clock.ElapsedMilliseconds; } return tiles.Length > 0 && clock.ElapsedMilliseconds - since >= 300; }, 2500);
            return tiles;
        }
        /// <summary>The call bar's Share toggle as last read (`Voice`); set by a started stream, cleared by stop / leaving: the fallback while no share button is read.</summary>
        private bool _streaming;

        private static double CenterY(AutomationElement e) { var r = e.BoundingRectangle; return r.Y + r.Height / 2; }
        private static bool InBox(System.Drawing.Rectangle box, AutomationElement e) { var r = e.BoundingRectangle; double cx = r.X + r.Width / 2, cy = r.Y + r.Height / 2; return r.Width > 0 && cx > box.X && cx < box.X + box.Width && cy > box.Y + 8 && cy < box.Y + box.Height - 8; }


        /// <summary>WM_MOUSEWHEEL posted over an element (screen coordinates in lParam; negative delta = down).</summary>
        private static void WheelOver(IntPtr h, AutomationElement over, int delta)
        {
            var r = over.BoundingRectangle; int x = (int)(r.X + r.Width / 2), y = (int)(r.Y + r.Height / 2);
            PostMessage(h, 0x020A, (IntPtr)(delta << 16), (IntPtr)((y << 16) | (x & 0xFFFF)));
        }

        private static HashSet<string> WindowTitles()
        {
            var set = new HashSet<string>();
            EnumWindows((h, l) => { if (IsWindowVisible(h)) { var s = new StringBuilder(512); GetWindowText(h, s, 512); if (s.Length > 0) set.Add(s.ToString()); } return true; }, IntPtr.Zero);
            return set;
        }
    }
}

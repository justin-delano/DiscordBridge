using System;
using System.Linq;
using FlaUI.Core.AutomationElements;
using FlaUI.Core.Definitions;

namespace DiscordBridge
{
    public sealed partial class DesktopDiscord
    {
        private const string FavoriteItemId = "expression-picker-favorite", UnfavoriteItemId = "expression-picker-unfavorite";

        /// <summary>
        /// A favorite toggle through Discord's own control (as the web tier, same ids: Scripts.Favorites), by posted input in one showing.
        /// "ok(favorite)", "ok(unfavorite)", "ok(already)", "not-found", "picker-not-open", "no-composer", "unconfirmed".
        /// </summary>
        public string Favorite(FavoriteTarget t, bool on) => WithShown("desktop favorite", "not-shown", (h, ghost) =>
        {
            var r = t.Emoji != null ? FavoriteEmoji(h, t.Emoji, on)
                : t.Sticker != null ? FavoriteSticker(h, t.Sticker, on)
                : t.MessageId != null ? FavoriteRowGif(h, t.MessageId, t.Index, on)
                : !on && !string.IsNullOrEmpty(t.Src) ? UnfavoriteGif(h, t)
                : "not-found";
            Log?.Invoke("desktop " + (on ? "favorite " : "unfavorite ") + t.What + " → " + r);
            return r;
        });

        /// <summary>The cell's right-click menu: the item for `on` pressed; the other item shown = already in that state.</summary>
        private string PressFavoriteItem(IntPtr h, AutomationElement cell, bool on, string what)
        {
            var item = OpenMenuOn(h, cell, id => id == FavoriteItemId || id == UnfavoriteItemId);
            if (item == null) return "not-found";
            if (Id(item) != (on ? FavoriteItemId : UnfavoriteItemId)) { CloseMenu(h); return "ok(already)"; }
            if (!PostClick(h, item, what + " " + Id(item))) { CloseMenu(h); return "not-found"; }
            WaitFor(() => OpenMenu() == null, 1000);   // the press closes the menu
            return on ? "ok(favorite)" : "ok(unfavorite)";
        }

        /// <summary>
        /// The message box's emoji picker, searched by name; the cell = a standard emoji's exact `:name:` among its shortcodes, or (a server
        /// emoji: UIA names it only) the one `:name:` cell whose IA2 image is that emoji id.
        /// </summary>
        private string FavoriteEmoji(IntPtr h, EmojiInfo e, bool on)
        {
            var button = _win.FindAllDescendants(_cf.ByControlType(ControlType.Button)).FirstOrDefault(b => HasClass(b, "emojiButton_") && HasAncestor(b, a => HasClass(a, "channelTextArea_")));
            if (button == null) return "no-composer";
            if (!PostClick(h, button, "desktop favorite emoji button") || !WaitFor(() => PickerGrid() != null, 2000)) return "picker-not-open";
            try
            {
                AutomationElement search = null;
                if (!WaitFor(() => (search = _win.FindFirstDescendant(_cf.ByAutomationId("emoji-picker-tab-panel"))?.FindFirstDescendant(_cf.ByControlType(ControlType.ComboBox))) != null, 1500)) return "picker-not-open";
                if (!TypeInto(h, search, e.Name)) return "picker-not-open";
                var code = ":" + e.Name + ":";
                var cell = Settled(() =>
                {
                    var cells = PickerGrid()?.FindAllDescendants(_cf.ByControlType(ControlType.Button)).Where(b => Id(b.Parent).StartsWith("emoji-picker-grid-") && N(b).Split(new[] { ' ', ',' }, StringSplitOptions.RemoveEmptyEntries).Contains(code)).ToList();   // a favorite's label adds ", <word>" after its codes
                    if (cells == null || cells.Count == 0) return null;
                    if (e.Id == null) return cells[0];   // a search lists each emoji once (as React)
                    var ia2 = Ia2Root(); if (ia2 == null) return null;
                    var hits = cells.Where(b => PickerImage(ia2, b.BoundingRectangle, N(b)).id == e.Id).ToList();
                    return hits.Count == 1 ? hits[0] : null;
                }, 2000);
                if (cell == null)
                {
                    var seen = PickerGrid()?.FindAllDescendants(_cf.ByControlType(ControlType.Button)).Select(N).Take(6);
                    Log?.Invoke("desktop favorite emoji " + (e.Id ?? e.Name) + ": no exact cell; search '" + Value(search) + "' shows " + string.Join(" | ", seen ?? new string[0]));
                    return "not-found";
                }
                return PressFavoriteItem(h, cell, on, "desktop favorite emoji");
            }
            finally { Abort.Cleanup(() => { if (PickerGrid() != null) Escape(h, () => PickerGrid() == null, "desktop emoji picker", 2, 1000); }); }
        }

        /// <summary>The sticker picker searched by the sticker's name; the cell = the one named "…, &lt;name&gt;, &lt;description&gt;" (as the send).</summary>
        private string FavoriteSticker(IntPtr h, StickerInfo s, bool on)
        {
            if (string.IsNullOrEmpty(s?.Name)) return "not-found";
            if (!OpenStickerPicker(h, "desktop favorite sticker")) return "picker-not-open";
            try
            {
                var search = Settled(StickerSearch, 1500);
                if (search == null || !TypeInto(h, search, s.Name)) return "picker-not-open";
                if (!WaitFor(() => Value(StickerSearch()) == s.Name, 1500)) return "picker-not-open";
                var want = (", " + s.Name + ", " + (s.Description ?? "")).TrimEnd();
                var cell = Settled(() =>
                {
                    var hits = StickerGrid()?.FindAllDescendants(_cf.ByControlType(ControlType.Button)).Where(b => N(b).TrimEnd().EndsWith(want, StringComparison.Ordinal)).ToList();
                    return hits != null && hits.Count == 1 ? hits[0] : null;
                }, 2000);
                if (cell == null) { Log?.Invoke("desktop favorite sticker " + s.Id + ": no single cell for '" + want + "'"); return "not-found"; }
                return PressFavoriteItem(h, cell, on, "desktop favorite sticker");
            }
            finally { Abort.Cleanup(() => { if (StickerGrid() != null) Escape(h, () => StickerGrid() == null, "desktop sticker picker", 2, 1000); }); }
        }
    
        private static bool IsStar(AutomationElement b) => HasClass(b, "gifFavoriteButton_");
        private static bool StarOn(AutomationElement b) => HasClass(b, "selected_");

        /// <summary>
        /// A GIF in a message: the row's `index`-th star (UIA lists it without a hover: a Button `gifFavoriteButton_`, `selected_` = a favorite; its
        /// name is a localized phrase, never read); pressed unless already in that state; done = `selected_` follows.
        /// </summary>
        private string FavoriteRowGif(IntPtr h, string mid, int index, bool on)
        {
            AutomationElement Star() { var row = Row(mid); return row?.FindAllDescendants(_cf.ByControlType(ControlType.Button)).Where(IsStar).ElementAtOrDefault(index); }
            var star = Star(); if (star == null) return "not-found";
            if (StarOn(star) == on) return "ok(already)";
            if (!PostClick(h, star, "desktop favorite gif " + mid)) return "not-found";
            return WaitFor(() => Star() is AutomationElement now && StarOn(now) == on, 1500) ? (on ? "ok(favorite)" : "ok(unfavorite)") : "unconfirmed";
        }

        /// <summary>
        /// The GIF picker (the message box's emoji button → `gif-picker-tab`) → its first cell, the Favorites tile (as the web: `categoryFadeBlurple_`)
        /// → the Favorites view's stars. The cell: the one whose IA2 image src is the stored src (images); else (videos have no src in IA2) the
        /// `t.Index`-th star by place: the view lists the stored `order` newest first and renders from its top (live: 6 of 24), so the n-th
        /// rendered star is the n-th favorite while the view is at its top (or shows all `t.Count`). Done = that cell's star is gone.
        /// </summary>
        private string UnfavoriteGif(IntPtr h, FavoriteTarget t)
        {
            var button = _win.FindAllDescendants(_cf.ByControlType(ControlType.Button)).FirstOrDefault(b => HasClass(b, "emojiButton_") && HasAncestor(b, a => HasClass(a, "channelTextArea_")));
            if (button == null) return "no-composer";
            AutomationElement tab = null;
            if (!PostClick(h, button, "desktop gif favorites emoji button") || !WaitFor(() => (tab = _win.FindFirstDescendant(_cf.ByAutomationId("gif-picker-tab"))) != null, 2000)) return "picker-not-open";
            bool InPanel(AutomationElement e) => HasAncestor(e, a => Id(a) == "gif-picker-tab-panel");
            AutomationElement[] Cells() { try { return _win.FindAllDescendants(_cf.ByControlType(ControlType.Button)).Where(b => HasClass(b, "result_") && InPanel(b)).ToArray(); } catch { return new AutomationElement[0]; } }
            AutomationElement[] Stars() { try { return _win.FindAllDescendants(_cf.ByControlType(ControlType.Button)).Where(b => IsStar(b) && InPanel(b)).ToArray(); } catch { return new AutomationElement[0]; } }
            try
            {
                if (!PostClick(h, tab, "desktop gif tab") || !WaitFor(() => Cells().Length > 0, 3000)) return "picker-not-open";
                var tile = Cells().FirstOrDefault();
                if (tile == null || !PostClick(h, tile, "desktop gif favorites tile") || !WaitFor(() => Stars().Length > 0, 3000)) return "picker-not-open";
                Steady(() => Stars().Length, 1500);
                var stars = Stars(); var ia2 = Ia2Root(); var want = FavoriteTarget.SameSrc(t.Src);
                string SrcOf(AutomationElement star)
                {
                    var cell = Raw.GetParent(star); var r = (cell ?? star).BoundingRectangle; if (ia2 == null || r.Width <= 0) return null;
                    foreach (var g in Ia2.Graphics(Ia2.HitTest(ia2, r.X + r.Width / 2, r.Y + r.Height / 2), 3)) { var src = Ia2.Src(Ia2.Attributes(g)); if (!string.IsNullOrEmpty(src)) return src; }
                    return null;
                }
                var byImage = stars.Where(b => FavoriteTarget.SameSrc(SrcOf(b)) == want).ToList();
                AutomationElement target = byImage.Count == 1 ? byImage[0] : null;
                var atTop = stars.Length == t.Count || stars.Length > 0 && ScrollEdges(stars[0]).top == true;
                if (target == null && atTop && t.Index >= 0 && t.Index < stars.Length) target = stars[t.Index];
                if (target == null) { Log?.Invoke($"desktop unfavorite gif: no cell for its src; the view shows {stars.Length} of {t.Count} stored (top {atTop}), it is #{t.Index}"); return "not-found"; }
                var before = stars.Length;
                if (!PostClick(h, target, "desktop unfavorite gif")) return "not-found";
                return WaitFor(() => Stars().Length < before, 2000) ? "ok(unfavorite)" : "unconfirmed";
            }
            finally { Abort.Cleanup(() => { if (_win.FindFirstDescendant(_cf.ByAutomationId("gif-picker-tab")) != null) Escape(h, () => _win.FindFirstDescendant(_cf.ByAutomationId("gif-picker-tab")) == null, "desktop gif picker", 2, 1000); }); }
        }
    }
}

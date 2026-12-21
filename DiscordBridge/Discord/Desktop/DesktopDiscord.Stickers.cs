using System;
using System.Linq;
using FlaUI.Core.AutomationElements;
using FlaUI.Core.Definitions;

namespace DiscordBridge
{
    public sealed partial class DesktopDiscord
    {
        /// <summary>
        /// A sticker through the message box's picker (Scripts.Stickers: same classes and ids), by posted input in one showing: the `stickerButton_`
        /// Button → `#sticker-picker-grid`; its search box (the Edit under the raw `#sticker-picker-tab-panel`) takes the sticker's name; the cells
        /// (`#sticker-picker-grid-&lt;col&gt;-&lt;row&gt;` > Button) carry no id in UIA and their image is aria-hidden (no IA2 node either): the cell is the one
        /// whose name ends with ", &lt;name&gt;, &lt;description&gt;" (data; the word before it is localized and never read) — exactly one, else nothing.
        /// A press sends it at once and closes the picker. Done = a message newer than the last one. A cell Discord will not send here opens its Nitro
        /// offer (a modal): closed, `sticker-not-sendable`.
        /// </summary>
        public string SendSticker(StickerInfo s) => WithShown("desktop sticker", "not-shown", (h, ghost) =>
        {
            if (string.IsNullOrEmpty(s?.Name)) return "sticker-not-found";
            var away = Elsewhere(); if (away != null) return away;
            var box = ComposerEdit(); if (box == null) return "no-composer";
            if (Bare(Value(box)).Length > 0 && !Stray(h, box)) return "composer-has-draft";
            var newest = Messages().LastOrDefault()?.Id ?? "";
            if (!OpenStickerPicker(h, "desktop sticker")) return "picker-not-open";
            var pressed = false;
            try
            {
                var search = Settled(StickerSearch, 1500);
                if (search == null || !TypeInto(h, search, s.Name)) return "picker-not-open";
                if (!WaitFor(() => Value(StickerSearch()) == s.Name, 1500)) { Log?.Invoke("desktop sticker: the search holds '" + Value(StickerSearch()) + "'"); return "typing-unconfirmed"; }
                var want = (", " + s.Name + ", " + (s.Description ?? "")).TrimEnd();
                var cell = Settled(() =>
                {
                    var hits = StickerGrid()?.FindAllDescendants(_cf.ByControlType(ControlType.Button)).Where(b => N(b).TrimEnd().EndsWith(want, StringComparison.Ordinal)).ToList();
                    return hits != null && hits.Count == 1 ? hits[0] : null;
                }, 2000);
                if (cell == null)
                {
                    var seen = StickerGrid()?.FindAllDescendants(_cf.ByControlType(ControlType.Button)).Select(N).Take(6);
                    Log?.Invoke($"desktop sticker {s.Id}: no single cell for '{want}'; the grid shows {string.Join(" | ", seen ?? new string[0])}");
                    return "sticker-not-found";
                }
                var modals = Modals().Length;
                if (!PostClick(h, cell, "desktop sticker " + s.Id)) return "sticker-not-found";
                pressed = true;
                string Outcome() => Modals().Length > modals ? "sticker-not-sendable"
                    : Messages().Any(m => Snowflake.Compare(m.Id, newest) > 0 && ulong.TryParse(m.Id, out var v) && (v & 0x3FFFFF) != 0) ? "ok(sticker)" : null;
                string done = null; WaitFor(() => (done = Outcome()) != null, 4000);
                if (done == "sticker-not-sendable") Escape(h, () => Modals().Length <= modals, "desktop sticker offer", 1, 1000);
                return done ?? "sent-unconfirmed";
            }
            finally
            {
                Abort.Cleanup(() => { if (!pressed || StickerGrid() != null) Escape(h, () => StickerGrid() == null, "desktop sticker picker", 2, 1000); });
            }
        });

        /// <summary>
        /// The sticker grid open: the message box's `stickerButton_`, else (Discord leaves it out of a narrow message box: a server channel with
        /// the member list open, its newer build) the message box's `emojiButton_` → the expression picker's `#sticker-picker-tab`, as the web tier.
        /// </summary>
        private bool OpenStickerPicker(IntPtr h, string what)
        {
            var buttons = _win.FindAllDescendants(_cf.ByControlType(ControlType.Button));
            var sticker = buttons.FirstOrDefault(b => HasClass(b, "stickerButton_"));
            if (sticker != null) return PostClick(h, sticker, what + " button") && WaitFor(() => StickerGrid() != null, 2000);
            var emoji = buttons.FirstOrDefault(b => HasClass(b, "emojiButton_") && HasAncestor(b, a => HasClass(a, "channelTextArea_")));
            if (emoji == null) { Log?.Invoke(what + ": no message box sticker or emoji button"); return false; }
            AutomationElement tab = null;
            if (!PostClick(h, emoji, what + " emoji button") || !WaitFor(() => (tab = _win.FindFirstDescendant(_cf.ByAutomationId("sticker-picker-tab"))) != null, 2000))
            { Log?.Invoke(what + ": the expression picker has no Stickers tab"); CloseMenu(h); return false; }
            if (PostClick(h, tab, what + " Stickers tab") && WaitFor(() => StickerGrid() != null, 2000)) return true;
            Log?.Invoke(what + ": the Stickers tab opened no picker"); CloseMenu(h); return false;
        }
        private AutomationElement StickerGrid() { try { return _win.FindFirstDescendant(_cf.ByAutomationId("sticker-picker-grid")); } catch { return null; } }
        private AutomationElement StickerSearch()
        {
            try
            {
                return _win.FindAllDescendants(_cf.ByControlType(ControlType.Edit)).FirstOrDefault(e =>
                {
                    for (var (p, i) = (Raw.GetParent(e), 0); p != null && i < 15; p = Raw.GetParent(p), i++) if (Id(p) == "sticker-picker-tab-panel") return true;
                    return false;
                });
            }
            catch { return null; }
        }
    }
}

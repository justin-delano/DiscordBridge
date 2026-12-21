using System.Linq;
using FlaUI.Core.AutomationElements;
using FlaUI.Core.Definitions;

namespace DiscordBridge
{
    /// <summary>
    /// Discord's "Remove Message Attachment": every `mosaicItem_` of your own message carries a `removeMosaicItemHoverButton_` Button, present in UIA
    /// without a hover and pressed by a posted click; Discord's confirm = a `Window` (role=dialog) > `footer_` > the confirm Button + `cancelButton_`.
    /// </summary>
    public sealed partial class DesktopDiscord
    {
        /// <summary>
        /// Files only: a file card by its `fileNameLink_` (name, cdn href) or a text preview by its `fileName_`, exactly one match. Images carry no name
        /// or URL in UIA → "attachment-not-found". The k-th mosaic item's button is the k-th remove Button in document order (one per item).
        /// </summary>
        public string RemoveAttachment(string mid, AttachmentInfo a) => WithShown("desktop remove attachment", "not-shown", (h, ghost) =>
        {
            var li = Row(mid); if (li == null) return "message-not-rendered";
            var k = MosaicIndex(li, mid, a); if (k < 0) return "attachment-not-found";
            AutomationElement Button() { var r = Row(mid); return r == null ? null : r.FindAllDescendants(_cf.ByControlType(ControlType.Button)).Where(b => HasClass(b, "removeMosaicItemHoverButton_")).ElementAtOrDefault(k); }
            var buttons = li.FindAllDescendants(_cf.ByControlType(ControlType.Button)).Where(b => HasClass(b, "removeMosaicItemHoverButton_")).ToList();
            if (buttons.Count != MosaicCount(li, mid)) return "remove-not-available (not your message, or its only content)";
            if (!PostClick(h, buttons[k], "desktop remove attachment")) return "remove-not-pressed";
            // a press right after PostClick scrolled the button into view can be lost (no dialog, Discord unchanged) → pressed again, once
            if (!WaitFor(() => Modals().Length > 0, 1500))
            {
                Log?.Invoke("desktop remove attachment: no dialog after the press, pressing again");
                var again = Button(); if (again == null || !PostClick(h, again, "desktop remove attachment")) return "remove-not-pressed";
            }
            if (!ConfirmFooter(h, "desktop remove attachment confirm")) return "confirm-failed";
            return WaitFor(() => Row(mid) is AutomationElement r && MosaicIndex(r, mid, a) < 0, 4000) ? "ok(remove-attachment)" : "remove-unconfirmed";
        });

        private int MosaicCount(AutomationElement li, string mid)
        {
            var acc = RawFirst(SnapOf(li), x => x.Id == "message-accessories-" + mid);
            return acc == null ? 0 : RawAll(acc).Count(x => x.Has("mosaicItem_"));
        }
        /// <summary>The attachment's place among the row's mosaic items; -1 when absent or not exactly one item matches.</summary>
        private int MosaicIndex(AutomationElement li, string mid, AttachmentInfo a)
        {
            var acc = RawFirst(SnapOf(li), x => x.Id == "message-accessories-" + mid); if (acc == null || a == null) return -1;
            var path = MediaUrls.PathOf(a.Url);
            var items = RawAll(acc).Where(x => x.Has("mosaicItem_")).ToList();
            var hits = items.Select((it, i) => (it, i)).Where(p =>
            {
                var link = RawFirst(p.it, x => x.Type == ControlType.Hyperlink && x.Has("fileNameLink_"));
                if (link != null) return path != null && MediaUrls.PathOf(link.Value) == path || path == null && !string.IsNullOrEmpty(a.Name) && TextOf(link) == a.Name;
                var name = RawFirst(p.it, x => x.Has("fileName_"));
                return name != null && !string.IsNullOrEmpty(a.Name) && TextOf(name) == a.Name;
            }).ToList();
            return hits.Count == 1 ? hits[0].i : -1;
        }
    }
}

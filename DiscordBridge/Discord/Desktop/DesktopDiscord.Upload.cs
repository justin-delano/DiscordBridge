using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using FlaUI.Core.AutomationElements;
using FlaUI.Core.Definitions;

namespace DiscordBridge
{
    /// <summary>
    /// Files into the open conversation without a dialog or focus: the owner's clipboard lent for one paste (`ClipboardLoan`, restored at once),
    /// Discord's text-area menu `#textarea-context` > `textarea-context-paste` by posted right-click and click (`PasteFromClipboard`, also how a
    /// multi-line text gets in), its upload tray (`channelAttachmentArea_` List > `upload_` ListItems), then the text and Enter as a typed message.
    /// </summary>
    public sealed partial class DesktopDiscord
    {
        public string SendFiles(string text, IList<string> paths) => WithShown("desktop files", "not-shown", (h, ghost) =>
        {
            text = Lines(text);
            if (paths == null || paths.Count == 0) return "no-files";
            if (paths.Count > 10) return "too-many-files";
            var missing = paths.FirstOrDefault(p => !File.Exists(p)); if (missing != null) return "file-missing:" + Path.GetFileName(missing);
            var why = Elsewhere(); if (why != null) return why;
            var box = ComposerEdit(); if (box == null) return "no-composer";
            if (Bare(Value(box)).Length > 0 && !Stray(h, box)) return "composer-has-draft";
            if (TrayItems().Count > 0) return "upload-tray-not-empty";   // a draft's files would go along
            var newest = Messages().LastOrDefault()?.Id ?? "0";
            var started = DateTime.UtcNow;
            why = PasteFiles(h, box, paths); if (why != null) return why;
            if (!string.IsNullOrWhiteSpace(text)) { why = TypeMessage(h, text); if (why != null) { ClearTray(h); return why; } }
            else if (!TypeInto(h, ComposerEdit(), "")) { ClearTray(h); return "composer-not-focused"; }
            why = Left(h, text); if (why != null) { ClearTray(h); return why; }
            PostKey(h, VK_RETURN);
            if (!string.IsNullOrWhiteSpace(text) && !Taken(h, text)) { ClearTray(h); return NotSent(text); }
            // the upload runs before the row turns real (a nonce id first): a cap that grows with the bytes
            var mb = paths.Sum(p => new FileInfo(p).Length) / (1024.0 * 1024.0); MessageInfo row = null;
            var ok = WaitFor(() => (row = Messages().LastOrDefault()) != null && ulong.TryParse(row.Id, out var v) && (v & 0x3FFFFF) != 0
                                   && string.CompareOrdinal(row.Id.PadLeft(20, '0'), newest.PadLeft(20, '0')) > 0 && row.Attachments.Count >= paths.Count,
                             (int)Math.Min(120000, 15000 + mb * 2000), 150);
            Log?.Invoke("desktop sent " + paths.Count + " file(s) in " + (int)(DateTime.UtcNow - started).TotalMilliseconds + " ms" + (ok ? "" : " (unconfirmed)"));
            return ok ? "ok(files)" : "sent-unconfirmed";
        });

        /// <summary>The files lent to the clipboard, pasted into `box` through its menu, in Discord's tray; null once all are staged, else why (tray emptied).</summary>
        private string PasteFiles(IntPtr h, AutomationElement box, IList<string> paths)
        {
            var dialogs = Dialogs();
            var why = PasteFromClipboard(h, () => box, ClipboardLoan.Files(paths), () => TrayItems().Count >= paths.Count, 5000, dialogs); if (why != null) return why;
            if (Dialogs() > dialogs)
            {   // Discord's refusal (too large, too many): closed, whatever it took out of the tray again
                Log?.Invoke("desktop upload refused by a dialog");
                Escape(h, () => Dialogs() <= dialogs, "upload dialog");
                ClearTray(h); return "upload-refused";
            }
            var staged = TrayItems().Count;
            if (staged != paths.Count) { Log?.Invoke("desktop upload tray: " + staged + " of " + paths.Count); ClearTray(h); return "upload-not-staged"; }
            return null;
        }

        /// <summary>
        /// One paste of the loan into the editor `box` finds, through its text-area menu (`#textarea-context` > `textarea-context-paste`): posted
        /// right-click, the item's click, then `landed()` or a new dialog (≤ `capMs`; `dialogs` = the count before). Discord reads the clipboard in
        /// its paste handler, so the owner's goes back only after that wait — a cut command finishes it first (`Abort.Cleanup`); restored earlier,
        /// Discord pasted the owner's content. A menu still open is closed. Null, or why nothing was pasted.
        /// </summary>
        private string PasteFromClipboard(IntPtr h, Func<AutomationElement> box, ClipboardLoan clip, Func<bool> landed, int capMs, int dialogs)
        {
            using (clip)
            {
                if (clip.Error != null) return clip.Error;
                NoModifier("desktop paste");
                try
                {
                    var paste = OpenMenuOn(h, box(), id => id == "textarea-context-paste");
                    if (paste == null) return "no-paste-item";
                    if (!PostClick(h, paste, "desktop menu textarea-context-paste")) return "paste-failed";
                    Abort.Cleanup(() => WaitFor(() => landed() || Dialogs() > dialogs, capMs));
                }
                finally { if (OpenMenu() != null) CloseMenu(h); }
            }
            return null;
        }

        /// <summary>The upload tray's items: `upload_` ListItems of the composer's `channelAttachmentArea_` List.</summary>
        private List<AutomationElement> TrayItems()
        {
            try
            {
                using (ClassRequest().Activate())
                {
                    var area = _win.FindAllDescendants(_cf.ByControlType(ControlType.List)).FirstOrDefault(x => HasClass(x, "channelAttachmentArea_"));
                    return area == null ? new List<AutomationElement>() : area.FindAllChildren(_cf.ByControlType(ControlType.ListItem)).Where(x => HasClass(x, "upload_")).ToList();
                }
            }
            catch { return new List<AutomationElement>(); }
        }

        /// <summary>Each tray item's Remove (`actionBar_` > the `dangerous_` Button), until the tray is empty.</summary>
        private void ClearTray(IntPtr h)
        {
            for (var i = 0; i < 10; i++)
            {
                var items = TrayItems(); if (items.Count == 0) return;
                AutomationElement remove;
                using (ClassRequest().Activate()) remove = items[0].FindAllDescendants(_cf.ByControlType(ControlType.Button)).FirstOrDefault(x => HasClass(x, "dangerous_"));
                if (remove == null || !PostClick(h, remove, "desktop remove upload") || !WaitFor(() => TrayItems().Count < items.Count, 1500)) break;
            }
            if (TrayItems().Count > 0) Log?.Invoke("desktop upload tray left with files");
        }

        private int Dialogs() { try { return _win.FindAllDescendants(_cf.ByControlType(ControlType.Window)).Length; } catch { return 0; } }
    }
}

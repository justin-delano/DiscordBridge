using System;
using System.Collections.Generic;
using System.Linq;
using FlaUI.Core.AutomationElements;
using FlaUI.Core.Definitions;

namespace DiscordBridge
{
    /// <summary>Discord's message menu by posted right-click: a message row by id, the menu opened on a free spot of it, its item, closed again.</summary>
    public sealed partial class DesktopDiscord
    {
        /// <summary>The rendered message row by id: by its exact AutomationId while the rows' channel is known.</summary>
        private AutomationElement Row(string mid)
        {
            var ch = RowsChannel();
            try
            {
                return ch != null ? _win.FindFirstDescendant(_cf.ByAutomationId("chat-messages-" + ch + "-" + mid))
                                  : _win.FindAllDescendants(_cf.ByControlType(ControlType.ListItem)).FirstOrDefault(x => Id(x).StartsWith("chat-messages-") && Id(x).EndsWith("-" + mid));
            }
            catch { return null; }
        }

        /// <summary>Which one of `ids` the message's menu offers (opened, read, closed; nothing clicked); null when none or the row is absent.
        /// Both ids are looked for: a menu still offering the other one is an answer at once, not a 1.5 s wait for an item that is not there.</summary>
        private string MenuOffers(IntPtr h, string mid, params string[] ids)
        {
            var row = Row(mid); if (row == null) return null;
            var item = MessageMenu(h, row, id => ids.Contains(id));
            var found = item == null ? null : Id(item);
            CloseMenu(h); return found;
        }
        /// <summary>Right-click the message, then its menu item by id. False (menu closed) when the row or the item is absent.</summary>
        private bool MenuItem(IntPtr h, string mid, string itemId)
        {
            var row = Row(mid); if (row == null) { Log?.Invoke("desktop menu " + itemId + ": message " + mid + " not rendered"); return false; }
            var item = MessageMenu(h, row, id => id == itemId);
            if (item != null && PostClick(h, item, "desktop menu " + itemId)) return true;
            CloseMenu(h); return false;
        }

        /// <summary>The message menu: a right-click on the row's body where no link, chip, mention, attachment or button lies (`MenuAim`).</summary>
        private AutomationElement MessageMenu(IntPtr h, AutomationElement row, Func<string, bool> itemId)
        {
            var body = row.FindFirstChild(_cf.ByControlType(ControlType.Group)) ?? row;
            var item = OpenMenuOn(h, body, itemId, MenuAim(body));
            if (item != null) ReadQuick();   // the menu is open anyway: its quick reactions, in passing
            return item;
        }

        private QuickReactRead _quick;
        /// <summary>What the last message menu showed, once (`TakeQuickReactions`).</summary>
        internal QuickReactRead TakeQuickReactions() => System.Threading.Interlocked.Exchange(ref _quick, null);
        /// <summary>
        /// The open message menu's quick reactions (MenuItems `message-quickreact-*`, menu order) and the add-reaction submenu's items when it is open
        /// (`message-add-reaction--*`, named ":name:"); each image's src through IA2 at the item's center (UIA has none; ~4 ms a hit test).
        /// </summary>
        private void ReadQuick()
        {
            try
            {
                var ia2 = Ia2Root();
                var read = QuickOf(SnapWithRects(OpenMenu()), ia2 == null ? (Func<System.Drawing.Rectangle, string>)null : r => Ia2.Src(Ia2.ImageAt(ia2, r.X + r.Width / 2, r.Y + r.Height / 2, n => true)));
                if (read.Slots.Count > 0 || read.Recent.Count > 0) _quick = read;
            }
            catch (Exception ex) { Log?.Invoke("quick reactions: " + ex.Message); }
        }
        /// <summary>`ReadQuick` over the menu node (control-view MenuItems); `src(rect)` gives an item's image address (live: IA2), null leaves it out.</summary>
        private static QuickReactRead QuickOf(Node menu, Func<System.Drawing.Rectangle, string> src)
        {
            var read = new QuickReactRead();
            QuickReactRead.Item Of(Node m, string prefix) => new QuickReactRead.Item { Key = m.Id.Substring(prefix.Length), Src = src?.Invoke(m.Rect) };
            foreach (var m in menu?.Desc().Where(x => x.Type == ControlType.MenuItem) ?? Enumerable.Empty<Node>())
            {
                if (m.Id.StartsWith("message-quickreact-")) read.Slots.Add(Of(m, "message-quickreact-"));
                else if (m.Id.StartsWith("message-add-reaction--")) { var it = Of(m, "message-add-reaction--"); if (System.Text.RegularExpressions.Regex.IsMatch(m.Name, @"^:[\w~-]+:$")) it.Label = m.Name; read.Recent.Add(it); }
            }
            return read;
        }
        /// <summary>The open menu's quick reactions without images (no IA2); empty without a menu.</summary>
        internal QuickReactRead RenderedQuick() => QuickOf(Cached(() => SnapOf(OpenMenu()), null), null);
        /// <summary>`RenderedQuick` over a recorded window tree.</summary>
        internal static QuickReactRead ParseQuick(Node root) => QuickOf(LocateMenu(root), null);
        /// <summary>The open menu's item ids in order (control view; an open submenu's too): what it offers (`MenuOffers`, `MessageMenu`). Empty without a menu.</summary>
        internal List<string> RenderedMenu() => MenuIdsOf(Cached(() => SnapOf(OpenMenu()), null));
        /// <summary>`RenderedMenu` over a recorded window tree.</summary>
        internal static List<string> ParseMenu(Node root) => MenuIdsOf(LocateMenu(root));
        private static List<string> MenuIdsOf(Node menu) => menu?.Desc().Where(x => x.Type == ControlType.MenuItem).Select(x => x.Id).ToList() ?? new List<string>();
        /// <summary>`OpenMenu()` in a recorded tree: the first control-view Menu.</summary>
        private static Node LocateMenu(Node root) => root.First(x => x.Type == ControlType.Menu);
        private static readonly ControlType[] OwnMenus = { ControlType.Hyperlink, ControlType.Button, ControlType.Image, ControlType.CheckBox, ControlType.RadioButton, ControlType.Edit, ControlType.ComboBox, ControlType.SplitButton };
        /// <summary>
        /// Where to right-click `body` for the message menu: a link, a channel-mention chip (`channelMention` Hyperlink), a mention Button, an image or
        /// a file card's link opens its own menu (a chip under the center cost the message menu: "delete-not-available") → of a grid over the part
        /// the scrollers show, the point nearest the center outside every such box and the reply preview (`message-reply-context-`, raw view only)
        /// where the hit test finds the body. The attachments area's empty part is the message's (a row without text: the only place). The boxes
        /// are read once per aim.
        /// </summary>
        private Func<System.Drawing.Rectangle, bool, System.Drawing.Point?> MenuAim(AutomationElement body) => (box, quiet) =>
        {
            var v = VisiblePart(body, box); if (v.IsEmpty || v.Width < 8 || v.Height < 8) return null;
            var avoid = new List<System.Drawing.Rectangle>();
            try
            {
                foreach (var e in body.FindAllDescendants(new FlaUI.Core.Conditions.OrCondition(OwnMenus.Select(t => (FlaUI.Core.Conditions.ConditionBase)_cf.ByControlType(t)))))
                    avoid.Add(System.Drawing.Rectangle.Inflate(e.BoundingRectangle, 3, 3));
                var walker = _uia.TreeWalkerFactory.GetRawViewWalker();
                for (var c = walker.GetFirstChild(body); c != null; c = walker.GetNextSibling(c))
                {
                    if (Id(c).StartsWith("message-reply-context-")) avoid.Add(System.Drawing.Rectangle.Inflate(c.BoundingRectangle, 3, 3));
                }
            }
            catch (Exception ex) { Log?.Invoke("menu aim: " + ex.Message); return null; }
            // boxes widened by 3 px: a point on an edge (fractional layout, rounding) landed on the chip on the web tier
            var cx = v.X + v.Width / 2.0; var cy = v.Y + v.Height / 2.0; var pts = new List<System.Drawing.Point>();
            for (var i = 0; i <= 8; i++) for (var j = 0; j <= 20; j++) pts.Add(new System.Drawing.Point((int)(v.X + 2 + (v.Width - 4) * j / 20.0), (int)(v.Y + 2 + (v.Height - 4) * i / 8.0)));
            var tried = 0;
            foreach (var p in pts.Where(p => !avoid.Any(a => a.Contains(p))).OrderBy(p => Math.Abs(p.X - cx) + 3 * Math.Abs(p.Y - cy)))
            {
                if (UnderPoint(body, p.X, p.Y, quiet: true)) return p;
                if (++tried >= 6) break;   // the body is covered there, not just one point
            }
            if (!quiet) Log?.Invoke("menu aim: no free point on the message (" + avoid.Count + " boxes avoided)");
            return null;
        };

        /// <summary>Posted right-click → Discord's menu (≤ 1.5 s) → the item whose id matches, once the menu stops moving (it animates in); else Escape.</summary>
        private AutomationElement OpenMenuOn(IntPtr h, AutomationElement target, Func<string, bool> itemId, Func<System.Drawing.Rectangle, bool, System.Drawing.Point?> aim = null)
        {
            if (!PostClick(h, target, "desktop context menu", true, aim: aim)) return null;
            // a scroll still settling under a fresh menu closes it (both tiers): no menu → once more, on a page that has stopped moving
            if (!WaitFor(() => OpenMenu() != null, 800)) { Log?.Invoke("desktop context menu: none opened — right-click again"); if (!PostClick(h, target, "desktop context menu", true, aim: aim)) return null; }
            AutomationElement item = null; var r = System.Drawing.Rectangle.Empty;
            var ok = WaitFor(() =>
            {
                item = OpenMenu()?.FindAllDescendants(_cf.ByControlType(ControlType.MenuItem)).FirstOrDefault(m => itemId(Id(m)));
                if (item == null) return false;
                var now = item.BoundingRectangle; var same = now == r; r = now; return same;
            }, 1500);
            if (!ok) { Log?.Invoke("desktop context menu: item not found"); PostKey(h, VK_ESCAPE); return null; }
            return item;
        }

        /// <summary>No action leaves a menu open: it hides the page from UIA (reads, attach) until closed. Posted Escape, then a check.</summary>
        private void CloseMenu(IntPtr h) => Abort.Cleanup(() => CloseMenuNow(h));
        private void CloseMenuNow(IntPtr h)
        {
            // Escape closes a menu with its open submenu, animated (~450 ms); a second Escape queued with it is lost. Count down per Escape.
            for (var n = MenuCount(); n > 0; )
            {
                PostKey(h, VK_ESCAPE);
                var left = n; if (!WaitFor(() => (left = MenuCount()) < n, 600)) break;
                n = left;
            }
            if (OpenMenu() == null) return;
            // Escape reaches the menu only while focus is inside it (after a click on a disabled item it was not): a posted click on one of its
            // separators (inert) moves focus there first
            var sep = OpenMenu()?.FindFirstDescendant(_cf.ByControlType(ControlType.Separator));
            if (sep != null && PostClick(h, sep, "desktop menu focus")) { PostKey(h, VK_ESCAPE); if (WaitFor(() => OpenMenu() == null, 600)) return; }
            Log?.Invoke("desktop: a context menu stayed open after Escape");
        }
        private int MenuCount() { try { return _win.FindAllDescendants(_cf.ByControlType(ControlType.Menu)).Length; } catch { return 0; } }
        /// <summary>A menu left open (an interrupted action): closed on attach, inside a showing (posted keys reach a shown window).</summary>
        private void HealMenu() { if (OpenMenu() != null) WithShown("close a leftover context menu", false, (h, ghost) => { CloseMenu(h); return true; }); }
    }
}

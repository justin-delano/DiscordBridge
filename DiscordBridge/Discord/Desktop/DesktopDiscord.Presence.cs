using System;
using System.Linq;
using FlaUI.Core.AutomationElements;
using FlaUI.Core.Definitions;

namespace DiscordBridge
{
    public sealed partial class DesktopDiscord
    {
        private const int VK_DELETE = 0x2E;

        /// <summary>
        /// Your status through the account popout, the web's hooks (Scripts.Presence): the status item = the popout's `menuItemContent_` Button with
        /// ExpandCollapse ("More Options" beside Switch Accounts has it too, class `submenuIconWrapper_`) → `#set-status-submenu` MenuItems by id; a
        /// click on one sets it with no end. UIA carries no status mask (the item's name is the localized word): "clicked" once it was pressed; the
        /// caller confirms through Discord's stored settings.
        /// </summary>
        public string SetStatus(string status) => WithShown("desktop status", "no-window", (h, ghost) =>
        {
            if (!DiscordActions.KnownStatus(status)) return "unknown-status";
            try
            {
                var why = StatusSubmenu(h, "set-status-submenu-" + status); if (why != null) return why;
                // a posted click on the menu item changed nothing: Down until UIA reports it focused (Discord's active descendant), then Enter
                if (!KeyToFocus(h, () => ById("set-status-submenu-" + status), VK_DOWN, 8)) { Log?.Invoke("desktop status: " + status + " never had the focus — not pressed"); return "no-submenu"; }
                PostKey(h, VK_RETURN); return "clicked";
            }
            finally { CloseAccountLayers(h); }
        });

        /// <summary>Your status as your avatar names it ("&lt;handle&gt;, &lt;Status&gt;", the word pack's status words): online, idle, dnd, else null
        /// (no account, or a word no pack has: invisible). The user panel's avatar is no descendant of the `panels_` element UIA finds: by handle.</summary>
        internal string PanelStatus()
        {
            if (!Ready()) return null;
            try
            {
                var handle = Account()?.Item2; if (string.IsNullOrEmpty(handle)) return null;
                var img = _win.FindAllDescendants(_cf.ByControlType(ControlType.Image)).FirstOrDefault(i => N(i).StartsWith(handle + ", ", StringComparison.Ordinal));
                var w = img == null ? "unknown" : StatusWord(N(img).Substring(N(img).IndexOf(", ") + 2));
                return w == "unknown" ? null : w;
            }
            catch { return null; }
        }

        /// <summary>
        /// Your custom status text ("Don't clear"; its emoji kept) through Discord's dialog, or none (`text` empty: the popout's Clear). The popout's
        /// Edit (ExpandCollapse) and Clear (Invoke) `custom-status_` Buttons show only while the bubble is hovered, and posted hover does not hold →
        /// Tab until UIA reports the one focused, then Enter (`FocusAndEnter`). No status yet: the bubble (`outer_`) is itself the Button.
        /// </summary>
        public string SetCustomStatus(string text) => WithShown("desktop custom status", "no-window", (h, ghost) =>
        {
            text = (text ?? "").Trim();
            try
            {
                if (!OpenAccountPopout(h)) return "no-popout";
                var bubble = AccountPopout()?.FindAllDescendants().FirstOrDefault(e => HasClass(e, "outer_"));
                if (bubble == null) { Log?.Invoke("desktop custom status: no status bubble"); return "no-editor"; }
                var set = bubble.ControlType != ControlType.Button;
                if (text.Length == 0)
                {
                    if (!set) return "ok";
                    var clear = CustomStatusButton(false); if (clear == null || !FocusAndEnter(h, clear)) { Log?.Invoke("desktop custom status: Clear never had the focus — not pressed"); return "no-editor"; }
                    return WaitFor(() => AccountPopout()?.FindAllDescendants().FirstOrDefault(e => HasClass(e, "outer_"))?.ControlType == ControlType.Button, 3000) ? "ok" : "not-saved";
                }
                if (!set) { if (!PostClick(h, bubble, "desktop status bubble")) return "no-editor"; }
                else { var edit = CustomStatusButton(true); if (edit == null || !FocusAndEnter(h, edit)) { Log?.Invoke("desktop custom status: Edit never had the focus — not pressed"); return "no-editor"; } }
                if (!WaitFor(() => StatusInput() != null, 2000)) return "no-editor";
                var input = StatusInput();
                // Ctrl+A cannot be posted and the click leaves the caret where it lands: Backspace and Delete as often as the text is long, then
                // type once the box is empty (Backspace's WM_CHAR joins the end of the queue)
                if (!PostClick(h, input, "desktop custom status input")) return "no-editor";
                NoModifier("desktop custom status");
                var old = Value(input) ?? "";
                for (var i = 0; i < old.Length; i++) { PostKey(h, VK_BACK); PostKey(h, VK_DELETE); }
                if (!WaitFor(() => (Value(StatusInput()) ?? "").Length == 0, 1500)) return "typing-unconfirmed";
                PostChars(h, text);
                if (!WaitFor(() => Value(StatusInput()) == text, 1500)) { Log?.Invoke("desktop custom status: the box holds '" + Value(StatusInput()) + "'"); return "typing-unconfirmed"; }
                var dialog = DialogOf(StatusInput());
                // the footer `actionBar_` is no control element: the expiry select (ExpandCollapse) from the raw view, Save = the dialog's one `primary_` Button
                var select = RawFirst(RawFirst(dialog, e => HasClass(e, "actionBar_")), e => e.ControlType == ControlType.Button && e.Patterns.ExpandCollapse.IsSupported);
                if (select == null || !PostClick(h, select, "desktop custom status expiry")) { Log?.Invoke("desktop custom status: " + (select == null ? "no expiry select" : "expiry select not clicked")); return "no-expiry"; }
                AutomationElement Never() => _win.FindAllDescendants(_cf.ByControlType(ControlType.ListItem)).FirstOrDefault(e => Id(e).EndsWith("___DONT_CLEAR"));
                if (!WaitFor(() => Never() != null, 1500)) { Log?.Invoke("desktop custom status: the expiry list did not open"); return "no-expiry"; }
                if (!PostClick(h, Never(), "desktop custom status don't clear") || !WaitFor(() => Never() == null, 1500)) { Log?.Invoke("desktop custom status: don't clear not taken"); return "no-expiry"; }
                var save = dialog.FindAllDescendants(_cf.ByControlType(ControlType.Button)).FirstOrDefault(b => HasClass(b, "primary_"));
                if (save == null || !PostClick(h, save, "desktop custom status save")) return "not-saved";
                return WaitFor(() => StatusInput() == null, 3000) ? "ok" : "not-saved";
            }
            finally { CloseAccountLayers(h); }
        });

        /// <summary>The account popout and its status submenu, open once `waitId` renders; null, else why (the caller closes the layers).</summary>
        private string StatusSubmenu(IntPtr h, string waitId)
        {
            if (!OpenAccountPopout(h)) return "no-popout";
            var item = AccountPopout()?.FindAllDescendants(_cf.ByControlType(ControlType.Button)).FirstOrDefault(b => HasClass(b, "menuItemContent_") && b.Patterns.ExpandCollapse.IsSupported);
            if (item == null) { Log?.Invoke("desktop status: no status item"); return "no-status-item"; }
            // the submenu opens on hover (posted hover does not hold; a posted click opened nothing) or on Enter with the item focused
            if (!FocusAndEnter(h, item) || !WaitFor(() => ById(waitId) != null, 1500)) { Log?.Invoke("desktop status: no submenu"); return "no-submenu"; }
            return null;
        }

        /// <summary>The open popout's `custom-status_` Button: Edit has ExpandCollapse (it opens a dialog), Clear only Invoke.</summary>
        private AutomationElement CustomStatusButton(bool edit) => AccountPopout()?.FindAllDescendants(_cf.ByControlType(ControlType.Button))
            .FirstOrDefault(b => HasClass(b, "custom-status_") && b.Patterns.ExpandCollapse.IsSupported == edit);

        private AutomationElement ById(string id) => _win.FindFirstDescendant(_cf.ByAutomationId(id));

        /// <summary>Posted `vk` (one per focus change, ≤ `max`) until `target` reports keyboard focus; false when it never does.</summary>
        private bool KeyToFocus(IntPtr h, Func<AutomationElement> target, int vk, int max)
        {
            bool Focused() { try { return target()?.Properties.HasKeyboardFocus.ValueOrDefault == true; } catch { return false; } }
            string Where() { try { return Id(_win.FindFirstDescendant(new FlaUI.Core.Conditions.PropertyCondition(_uia.PropertyLibrary.Element.HasKeyboardFocus, true))); } catch { return ""; } }
            for (var i = 0; i < max && !Focused(); i++) { var was = Where(); PostKey(h, vk); WaitFor(() => Focused() || Where() != was, 400); }
            return Focused();
        }
        /// <summary>Depth-first through the raw view (non-control containers included), ≤ 2000 nodes.</summary>
        private AutomationElement RawFirst(AutomationElement root, Func<AutomationElement, bool> match)
        {
            if (root == null) return null;
            var w = _uia.TreeWalkerFactory.GetRawViewWalker(); var stack = new System.Collections.Generic.Stack<AutomationElement>(); var n = 0;
            for (var c = w.GetFirstChild(root); c != null; c = w.GetNextSibling(c)) stack.Push(c);
            while (stack.Count > 0 && n++ < 2000)
            {
                var e = stack.Pop(); try { if (match(e)) return e; } catch { }
                for (var c = w.GetFirstChild(e); c != null; c = w.GetNextSibling(c)) stack.Push(c);
            }
            return null;
        }
        private AutomationElement DialogOf(AutomationElement e)
        {
            var w = _uia.TreeWalkerFactory.GetRawViewWalker();
            for (var i = 0; i < 12 && e != null && e.ControlType != ControlType.Window; i++) e = w.GetParent(e);
            return e;
        }

        private bool OpenAccountPopout(IntPtr h)
        {
            if (AccountPopout() != null) return true;
            var account = _win.FindAllDescendants(_cf.ByControlType(ControlType.Group)).FirstOrDefault(g => HasClass(g, "accountPopoutButtonWrapper__"));
            if (account == null) { Log?.Invoke("desktop account popout: no account button"); return false; }
            return PostClick(h, account, "desktop account popout") && WaitFor(() => AccountPopout() != null, 2000);
        }

        /// <summary>
        /// Whatever the steps left open, top layer first, each awaited: the expiry list, the submenus and the popout by Escape; the dialog by its
        /// header's Close (`icon-only_` Button): a posted Escape left it open while nothing inside it had the focus.
        /// </summary>
        internal void CloseAccountLayers(IntPtr h) => Abort.Cleanup(() =>
        {
            void Close(Func<bool> open, Action press) { if (!open()) return; press(); if (!WaitFor(() => !open(), 1000)) Log?.Invoke("desktop account layers: one stayed open"); }
            Close(() => _win.FindAllDescendants(_cf.ByControlType(ControlType.ListItem)).Any(e => Id(e).EndsWith("___DONT_CLEAR")), () => PostKey(h, VK_ESCAPE));
            Close(() => StatusInput() != null, () =>
            {
                var close = DialogOf(StatusInput())?.FindAllDescendants(_cf.ByControlType(ControlType.Button)).FirstOrDefault(b => HasClass(b, "icon-only_"));
                if (close != null) PostClick(h, close, "desktop status dialog close");
            });
            Close(() => ById("set-status-submenu") != null, () => PostKey(h, VK_ESCAPE));
            Close(() => AccountPopout() != null, () => PostKey(h, VK_ESCAPE));
        });
    }
}

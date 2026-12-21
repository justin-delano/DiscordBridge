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
        /// Discord's Forward through posted input: the message menu's `message-forward`, then its "Forward To" modal (a UIA Window, the web's classes):
        /// search = Edit `input__` (`bodyControls__`), rows = Groups `destinationRow_` named "&lt;name&gt;, &lt;username | server | parent | members&gt;" (no
        /// ids in UIA: the one exact label, `Forward.Pick`), the optional message = Edit `slateTextArea_` in `actionBar__`, Send = its `primary_` Button
        /// (enabled once a row is selected), Close = the header's `icon-only_` Button. Done = the modal is gone.
        /// </summary>
        public string Forward(string mid, ForwardTarget to, string text) => WithShown("desktop forward", "not-shown", (h, ghost) =>
        {
            if (to == null) return "forward-target-unknown";
            text = Lines(text);
            if (!MenuItem(h, mid, "message-forward")) return "forward-not-available (not forwardable, or not rendered)";
            if (!WaitFor(() => ForwardModal() != null, 2000)) return "forward-modal-not-open";
            string Abort(string why) { Log?.Invoke("desktop forward " + mid + ": " + why + " (rows: " + string.Join(" | ", ForwardRows().Select(N)) + ")"); CloseForward(h); return why; }

            Steady(() => ForwardRows().Count, 1500);   // the recent destinations, listed as the modal opens
            var i = PickForwardRow(to);
            if (i == DiscordBridge.Forward.None && !string.IsNullOrEmpty(to.Query))
            {
                if (!TypeInto(h, ForwardPart("input__", ControlType.Edit), to.Query)) return Abort("search-not-focused");
                if (!WaitFor(() => Bare(Value(ForwardPart("input__", ControlType.Edit))) == Bare(to.Query), 2000)) return Abort("typing-unconfirmed");
                Steady(() => string.Join("|", ForwardRows().Select(N)).GetHashCode(), 2500);   // Discord re-lists after the search settles
                i = PickForwardRow(to);
            }
            if (i == DiscordBridge.Forward.Ambiguous) return Abort("forward-target-ambiguous");
            if (i == DiscordBridge.Forward.None) return Abort("forward-target-not-found");
            var row = ForwardRows().ElementAtOrDefault(i);
            if (row == null || !PostClick(h, row, "desktop forward row")) return Abort("forward-target-not-found");
            if (!WaitFor(() => Enabled(ForwardSend()), 1500)) return Abort("forward-not-selected");

            if (!string.IsNullOrWhiteSpace(text))
            {
                var why = TypeText(h, () => ForwardPart("slateTextArea_", ControlType.Edit), text);
                if (why != null) return Abort(why == "not-focused" ? "message-box-not-focused" : why);
            }
            var send = ForwardSend();
            if (send == null || !PostClick(h, send, "desktop forward send")) return Abort("send-not-enabled");
            return WaitFor(() => ForwardModal() == null, 4000) ? "ok(forward)" : Abort("forward-unconfirmed");
        });

        /// <summary>The forward modal: the Window holding a `bodyList__` List and a `slateTextArea_` message box (the New Message modal has no message box).</summary>
        private AutomationElement ForwardModal() => Modals().FirstOrDefault(w =>
        {
            try { return w.FindAllDescendants(_cf.ByControlType(ControlType.List)).Any(l => HasClass(l, "bodyList__")) && w.FindAllDescendants(_cf.ByControlType(ControlType.Edit)).Any(e => HasClass(e, "slateTextArea_")); }
            catch { return false; }
        });
        private List<AutomationElement> ForwardRows()
        {
            try { return ForwardModal()?.FindAllDescendants(_cf.ByControlType(ControlType.Group)).Where(g => HasClass(g, "destinationRow_")).ToList() ?? new List<AutomationElement>(); }
            catch { return new List<AutomationElement>(); }
        }
        /// <summary>The open forward modal's row labels as `Forward` reads them; null when it is not open (never opened here).</summary>
        internal List<string> ForwardShown() => _win == null || ForwardModal() == null ? null : ForwardRows().Select(N).ToList();
        /// <summary>`ForwardShown` over a recorded tree.</summary>
        internal static List<string> ForwardRowsIn(Node root) =>
            LocateForwardModal(root)?.Desc().Where(g => g.Type == ControlType.Group && g.Has("destinationRow_")).Select(g => g.Name).ToList();
        /// <summary>`ForwardModal()` in a recorded tree (`Modals()` = the window's descendant Windows, control view).</summary>
        private static Node LocateForwardModal(Node root) => root.Desc().FirstOrDefault(w => w.Type == ControlType.Window
            && w.Desc().Any(l => l.Type == ControlType.List && l.Has("bodyList__")) && w.Desc().Any(e => e.Type == ControlType.Edit && e.Has("slateTextArea_")));
        private int PickForwardRow(ForwardTarget to) => DiscordBridge.Forward.Pick(ForwardRows().Select(N).ToList(), null, to);
        private AutomationElement ForwardPart(string cls, ControlType type)
        {
            try { return ForwardModal()?.FindAllDescendants(_cf.ByControlType(type)).FirstOrDefault(e => HasClass(e, cls)); } catch { return null; }
        }
        private AutomationElement ForwardSend()
        {
            try { return ForwardModal()?.FindAllDescendants(_cf.ByControlType(ControlType.Group)).FirstOrDefault(g => HasClass(g, "actionBar__"))?.FindAllDescendants(_cf.ByControlType(ControlType.Button)).FirstOrDefault(b => HasClass(b, "primary_")); }
            catch { return null; }
        }
        private static bool Enabled(AutomationElement e) { try { return e != null && e.IsEnabled; } catch { return false; } }
        /// <summary>Closed by its header's Close button, then gone; a posted Escape only when no button is found (Escape closed it seconds late).</summary>
        private void CloseForward(IntPtr h) => Abort.Cleanup(() =>
        {
            if (ForwardModal() == null) return;
            AutomationElement close = null;
            try { close = ForwardModal()?.FindAllDescendants(_cf.ByControlType(ControlType.Group)).FirstOrDefault(g => HasClass(g, "header__"))?.FindAllDescendants(_cf.ByControlType(ControlType.Button)).FirstOrDefault(b => HasClass(b, "icon-only_")); } catch { }
            if (close == null || !PostClick(h, close, "desktop forward close")) PostKey(h, VK_ESCAPE);
            if (!WaitFor(() => ForwardModal() == null, 3000)) Log?.Invoke("desktop forward: the modal stayed open");
        });
    }
}

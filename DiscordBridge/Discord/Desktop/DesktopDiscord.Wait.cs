using System;
using FlaUI.Core.AutomationElements;

namespace DiscordBridge
{
    /// <summary>States read until they hold, on the worker (`Wait`): a condition, a count that stopped growing, an element at rest.</summary>
    public sealed partial class DesktopDiscord
    {
        private static bool WaitFor(Func<bool> cond, int ms, int pollMs = 50) => Wait.Until(cond, ms, pollMs);

        /// <summary>A list that renders in parts: its count unchanged for `quietMs`, read continuously (not a fixed "let it render" sleep).</summary>
        private static bool Steady(Func<int> count, int capMs, int quietMs = 250) => Wait.Steady(count, capMs, quietMs);

        /// <summary>Posted Escape until `closed` (≤ `presses`, each awaited ≤ `ms`): one layer per Escape, a second queued with the first is lost
        /// (the switcher clears its text on the first, closes on the next).</summary>
        private bool Escape(IntPtr h, Func<bool> closed, string what, int presses = 3, int ms = 600)
        {
            for (var i = 0; i < presses; i++) { if (closed()) return true; PostKey(h, VK_ESCAPE); WaitFor(closed, ms); }
            if (closed()) return true;
            Log?.Invoke(what + ": Escape did not close it"); return false;
        }

        /// <summary>The element once it exists and its rectangle held still over three reads (~100 ms): modals scale in, and one equal read
        /// during the animation let PostClick's own check see it move.</summary>
        private static AutomationElement Settled(Func<AutomationElement> find, int ms)
        {
            AutomationElement el = null; var r = System.Drawing.Rectangle.Empty; var still = 0;
            return WaitFor(() => { el = find(); if (el == null) return false; var now = el.BoundingRectangle; still = now == r && now.Width > 0 ? still + 1 : 0; r = now; return still >= 2; }, ms) ? el : null;
        }
    }
}

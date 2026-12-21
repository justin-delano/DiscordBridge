using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using FlaUI.Core.AutomationElements;
using FlaUI.Core.Definitions;

namespace DiscordBridge
{
    /// <summary>
    /// The quick switcher (`Switcher`) on Discord Desktop. Ctrl+K needs a real Ctrl (posted modifiers do not count), but Home's "Find or start a
    /// conversation" button (a Button in the DM sidebar's `searchBar_` Group) opens the same modal: posted click, posted characters into its
    /// ComboBox (`quickswitcher_`), posted click on the row (`result__` ListItems, ids `quick-switcher-uid_N-item-K`, no snowflakes, IA2 adds nothing).
    /// Escape clears the text first, closes on the next one.
    /// </summary>
    public sealed partial class DesktopDiscord
    {
        /// <summary>Opens `href` through the switcher; true once the page path is `href`. Needs a target the view-model aimed (`Switcher.Aim`).</summary>
        private bool Switch(string href)
        {
            var t = Switcher.TargetOf(href); if (t == null) return false;
            var what = "desktop switcher " + href;
            return WithShown(what, false, (h, ghost) =>
            {
                var sw = Stopwatch.StartNew();
                try
                {
                    if (!TypeInSwitcher(h, t.Query, what)) return false;
                    var rows = SwitcherRows(); var pick = Switcher.Pick(rows.Select(N).ToList(), null, t);
                    if (pick < 0) { Log?.Invoke($"{what}: no single exact row for '{t.Query}' among {rows.Length}"); return false; }
                    if (!PostClick(h, rows[pick], what + " pick")) return false;
                    var ok = WaitFor(() => CurrentPath() == href, 2500);
                    Log?.Invoke($"{what}: {(ok ? "arrived" : "picked, path is " + CurrentPath())} in {sw.ElapsedMilliseconds} ms");
                    return ok;
                }
                finally { if (SwitcherInput() != null) Escape(h, () => SwitcherInput() == null, "desktop switcher"); }
            });
        }
        /// <summary>The switcher open (Home's button), a leftover query cleared, `query` typed and its rows settled; false (logged) otherwise.</summary>
        private bool TypeInSwitcher(IntPtr h, string query, string what)
        {
            if (SwitcherInput() == null)
            {
                if (DmLinks() == 0 && !GoHome()) { Log?.Invoke(what + ": Home not reached"); return false; }   // the button lives on Home
                var btn = _win.FindAllDescendants(_cf.ByControlType(ControlType.Button)).FirstOrDefault(b => HasClass(Raw.GetParent(b), "searchBar_"));
                if (btn == null) { Log?.Invoke(what + ": no search button"); return false; }
                if (!PostClick(h, btn, what + " open") || !WaitFor(() => SwitcherInput() != null, 1500)) { Log?.Invoke(what + ": did not open"); return false; }
            }
            if (!string.IsNullOrEmpty(ValueOf(SwitcherInput())) && !Escape(h, () => string.IsNullOrEmpty(ValueOf(SwitcherInput())), "desktop switcher")) return false;   // a leftover query
            PostChars(h, query);
            if (!WaitFor(() => ValueOf(SwitcherInput()) == query, 1500)) { Log?.Invoke(what + ": typing-unconfirmed"); return false; }
            // rows follow the text: the count held still
            Steady(() => SwitcherRows().Length, 1500);
            return true;
        }
        private AutomationElement SwitcherInput()
        {
            try { return _win.FindAllDescendants(_cf.ByControlType(ControlType.ComboBox)).FirstOrDefault(b => HasClass(Raw.GetParent(b), "quickswitcher_")); }
            catch { return null; }   // the modal closing under the read
        }
        private FlaUI.Core.ITreeWalker Raw => _uia.TreeWalkerFactory.GetRawViewWalker();
        private AutomationElement[] SwitcherRows()
        {
            try { var s = SwitcherInput(); return s == null ? new AutomationElement[0] : Raw.GetParent(s).FindAllDescendants(_cf.ByControlType(ControlType.ListItem)).Where(r => HasClass(r, "result__")).ToArray(); }
            catch { return new AutomationElement[0]; }
        }
        /// <summary>The open switcher's row labels as `Switch` reads them; null when the switcher is not open (never opened here).</summary>
        internal List<string> SwitcherShown() => _win == null || SwitcherInput() == null ? null : SwitcherRows().Select(N).ToList();
        /// <summary>`SwitcherShown` over a recorded tree: the `result__` ListItems under the input's raw parent (control view, as `SwitcherRows`).</summary>
        internal static List<string> SwitcherRowsIn(Node root)
        {
            var box = LocateSwitcher(root);
            return box?.Desc().Where(r => r.Type == ControlType.ListItem && r.Has("result__")).Select(r => r.Name).ToList();
        }
        /// <summary>`SwitcherInput()`'s raw parent in a recorded tree: the `quickswitcher_` holding a ComboBox; null when not open.</summary>
        private static Node LocateSwitcher(Node root) =>
            RawPairs(root).Where(p => p.node.Control && p.node.Type == ControlType.ComboBox && p.parent.Has("quickswitcher_")).Select(p => p.parent).FirstOrDefault();
        private static string ValueOf(AutomationElement e) { try { return e != null && e.Patterns.Value.IsSupported ? e.Patterns.Value.Pattern.Value.Value : null; } catch { return null; } }
    }
}

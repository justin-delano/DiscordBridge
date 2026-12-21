using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using FlaUI.Core.AutomationElements;
using FlaUI.Core.Conditions;
using FlaUI.UIA3;

namespace DiscordBridge
{
    /// <summary>
    /// Chromium's getDisplayMedia picker inside the web session's WebView2, driven hidden (measured, runtime 156):
    /// - it is a views dialog under the web view's host window, reachable through UIA even while the view is parked at -32000, with
    ///   language-neutral class names: `DesktopMediaPickerDialogView` > `TabbedPane` of `TabbedPaneTab`s (Window, Entire Screen…) >
    ///   `DesktopMediaSourceView` buttons named by the window title / "Screen n" > `ShareAudioView` `EdgeToggleButton` (system audio) +
    ///   `MdTextButton`s (share, then cancel);
    /// - UIA Invoke/Select there move the foreground to the host window, so every press is a WM_LBUTTON pair *posted* to the nearest
    ///   HWND ancestor (the picker widget): the stand-in game kept the foreground and Screen 2 was shared with audio.
    /// Runs on a worker thread (UIA into a window of this process from the UI thread can deadlock).
    /// </summary>
    public sealed class SharePicker
    {
        private readonly Func<IntPtr> _root;
        private UIA3Automation _uia; private ConditionFactory _cf;
        public event Action<string> Log;

        public SharePicker(Func<IntPtr> hostHwnd) { _root = hostHwnd; }

        private AutomationElement Dialog()
        {
            var h = _root(); if (h == IntPtr.Zero) return null;
            _uia = _uia ?? new UIA3Automation(); _cf = _cf ?? _uia.ConditionFactory;
            try { return _uia.FromHandle(h).FindFirstDescendant(_cf.ByClassName("DesktopMediaPickerDialogView")); } catch { return null; }
        }
        public bool IsOpen => Dialog() != null;
        public bool WaitOpen(int ms) => Wait.Until(() => IsOpen, ms);
        private static bool Selected(AutomationElement e) { try { return e.Patterns.SelectionItem.IsSupported && e.Patterns.SelectionItem.Pattern.IsSelected.Value; } catch { return false; } }
        /// <summary>A tab by click; done once it is selected (or, without that pattern, once the source list changed).</summary>
        private void SelectTab(AutomationElement d, AutomationElement tab)
        {
            if (Selected(tab)) return;
            var before = string.Join("|", All(d, "DesktopMediaSourceView").Select(N));
            Click(tab);
            Wait.Until(() => Selected(tab) || string.Join("|", All(d, "DesktopMediaSourceView").Select(N)) != before, 1000);
        }

        private AutomationElement[] All(AutomationElement d, string cls) { try { return d.FindAllDescendants(_cf.ByClassName(cls)); } catch { return new AutomationElement[0]; } }
        private static string N(AutomationElement e) { try { return e.Name ?? ""; } catch { return ""; } }
        private static bool Enabled(AutomationElement e) { try { return e.IsEnabled; } catch { return false; } }

        /// <summary>Every tab's sources: windows (named by their title) first, then screens. A tab whose names include a real top-level window title
        /// is a window tab; the others hold screens (their names are Chromium's, localized, shown only).</summary>
        public List<ShareSource> Read()
        {
            var d = Dialog(); if (d == null) { Log?.Invoke("share picker: not open"); return null; }
            var titles = WindowTitles(); var windows = new List<ShareSource>(); var screens = new List<ShareSource>();
            foreach (var tab in All(d, "TabbedPaneTab"))
            {
                SelectTab(d, tab);
                var names = All(d, "DesktopMediaSourceView").Select(N).Where(n => n.Length > 0).ToList();
                if (names.Any(titles.Contains)) windows.AddRange(names.Where(n => !windows.Any(w => w.Name == n)).Select(n => new ShareSource { Id = "window:" + n, Name = n, Kind = "window" }));
                else if (screens.Count == 0) screens.AddRange(names.Select((n, i) => new ShareSource { Id = "screen:" + (i + 1), Name = n, Kind = "screen" }));
            }
            Log?.Invoke($"share picker: {windows.Count} windows, {screens.Count} screens");
            return windows.Concat(screens).ToList();
        }

        /// <summary>Pick a source of <see cref="Read"/>, set the system-audio switch, press share; true once the dialog closed.</summary>
        public bool Choose(string id, bool audio)
        {
            var d = Dialog(); if (d == null) { Log?.Invoke("share picker: not open"); return false; }
            var titles = WindowTitles(); AutomationElement pick = null;
            var screenNo = id.StartsWith("screen:") && int.TryParse(id.Substring(7), out var n) ? n : 0;
            var title = id.StartsWith("window:") ? id.Substring(7) : null;
            foreach (var tab in All(d, "TabbedPaneTab"))
            {
                SelectTab(d, tab);
                var srcs = All(d, "DesktopMediaSourceView");
                var isWindowTab = srcs.Any(s => titles.Contains(N(s)));
                if (title != null && isWindowTab) pick = srcs.FirstOrDefault(s => N(s) == title);
                else if (screenNo > 0 && !isWindowTab && srcs.Length >= screenNo) pick = srcs[screenNo - 1];
                if (pick != null) break;
            }
            if (pick == null) { Log?.Invoke("share picker: no source " + id); return false; }
            var buttons = All(d.Parent ?? d, "MdTextButton"); if (buttons.Length == 0) { Log?.Invoke("share picker: no share button"); return false; }   // siblings of the picker view, under DialogClientView
            ScrollIntoView(d, pick);
            // the first press after Read's tab switches was lost every time (Share stayed disabled, the dialog open): pressed again until Share enables
            Click(pick);
            for (var i = 0; i < 3 && !Wait.Until(() => Enabled(buttons[0]), 700); i++) Click(pick);
            var sw = All(d, "EdgeToggleButton").FirstOrDefault();   // "share system audio" — absent for sources without audio
            if (sw != null) { bool? on = null; try { on = sw.Patterns.Toggle.Pattern.ToggleState.Value != FlaUI.Core.Definitions.ToggleState.Off; } catch { } if (on.HasValue && on.Value != audio) { Click(sw); Wait.Until(() => (sw.Patterns.Toggle.Pattern.ToggleState.Value != FlaUI.Core.Definitions.ToggleState.Off) == audio, 800); } }
            if (!Enabled(buttons[0])) { Log?.Invoke("share picker: " + id + " never enabled Share"); return false; }
            Click(buttons[0]);
            if (!Wait.Until(() => !IsOpen, 1500)) { Click(buttons[0]); Wait.Until(() => !IsOpen, 1500); }   // a lost press: once more
            Log?.Invoke($"share picker: {id} chosen, audio={audio}, closed={!IsOpen}");
            return !IsOpen;
        }

        /// <summary>The source list is a ScrollView (~260 px): a tile outside its viewport is wheeled into it first (posted WM_MOUSEWHEEL over the
        /// viewport; a click outside it would hit nothing — the "Steam" tile, 7th row, was missed and Share stayed disabled).</summary>
        private void ScrollIntoView(AutomationElement d, AutomationElement tile)
        {
            var vp = All(d, "ScrollView::Viewport").FirstOrDefault(v => v.BoundingRectangle.Height > 0); if (vp == null) return;
            for (var i = 0; i < 30; i++)
            {
                var v = vp.BoundingRectangle; var r = tile.BoundingRectangle; double cy = r.Y + r.Height / 2;
                if (cy >= v.Y + 4 && cy <= v.Y + v.Height - 4) return;
                var w = vp; while (w != null && w.Properties.NativeWindowHandle.ValueOrDefault == IntPtr.Zero) w = w.Parent; if (w == null) return;
                int x = (int)(v.X + v.Width / 2), y = (int)(v.Y + v.Height / 2), delta = cy > v.Y + v.Height ? -120 : 120;
                var at = tile.BoundingRectangle;
                PostMessage(w.Properties.NativeWindowHandle.Value, 0x020A, (IntPtr)(delta << 16), (IntPtr)((y << 16) | (x & 0xFFFF)));
                Wait.Until(() => tile.BoundingRectangle != at, 500);   // the step scrolled
            }
        }

        /// <summary>Second dialog button (cancel): Discord's getDisplayMedia call ends without a stream. Done when the dialog is gone.</summary>
        public bool Cancel()
        {
            var d = Dialog(); if (d == null) return true;
            var b = All(d.Parent ?? d, "MdTextButton").Skip(1).FirstOrDefault(); if (b == null) { Log?.Invoke("share picker: no cancel button"); return false; }
            // a press right after the picker listed its sources can be lost, as the first source press is: pressed again while it stays open
            for (var i = 0; i < 3; i++) { Click(b); if (Wait.Until(() => !IsOpen, 1500)) return true; if (i < 2) Log?.Invoke("share picker: cancel pressed, still open — again"); }
            return false;
        }

        // ---------- Win32 ----------
        [DllImport("user32.dll")] private static extern bool PostMessage(IntPtr h, uint msg, IntPtr w, IntPtr l);
        [DllImport("user32.dll")] private static extern bool ScreenToClient(IntPtr h, ref POINT p);
        [DllImport("user32.dll")] private static extern bool EnumWindows(EnumProc cb, IntPtr l);
        [DllImport("user32.dll")] private static extern bool IsWindowVisible(IntPtr h);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern int GetWindowText(IntPtr h, StringBuilder s, int n);
        private delegate bool EnumProc(IntPtr h, IntPtr l);
        [StructLayout(LayoutKind.Sequential)] private struct POINT { public int X, Y; }

        /// <summary>A posted click at the element's center to its nearest HWND ancestor (no cursor move, no activation).</summary>
        private void Click(AutomationElement el)
        {
            var r = el.BoundingRectangle; var w = el;
            while (w != null && w.Properties.NativeWindowHandle.ValueOrDefault == IntPtr.Zero) w = w.Parent;
            if (w == null || r.Width <= 0) { Log?.Invoke("share picker: cannot click " + N(el)); return; }
            var h = w.Properties.NativeWindowHandle.Value;
            var p = new POINT { X = (int)(r.X + r.Width / 2), Y = (int)(r.Y + r.Height / 2) }; ScreenToClient(h, ref p);
            var lp = (IntPtr)((p.Y << 16) | (p.X & 0xFFFF));
            // Chromium's views UI needs the press handled before the release arrives (back-to-back, the Share click did nothing and the dialog
            // stayed): each step waits for the dialog thread to have handled the previous one (WM_NULL round trip) — not a fixed pause
            PostMessage(h, 0x0200, IntPtr.Zero, lp); Handled(h);
            PostMessage(h, 0x0201, (IntPtr)1, lp); Handled(h);
            PostMessage(h, 0x0202, IntPtr.Zero, lp);
        }
        [DllImport("user32.dll")] private static extern IntPtr SendMessageTimeout(IntPtr h, uint msg, IntPtr w, IntPtr l, uint flags, uint timeoutMs, out IntPtr result);
        private static void Handled(IntPtr h) => SendMessageTimeout(h, 0 /*WM_NULL*/, IntPtr.Zero, IntPtr.Zero, 0x2 /*SMTO_ABORTIFHUNG*/, 1000, out _);

        private static HashSet<string> WindowTitles()
        {
            var set = new HashSet<string>();
            EnumWindows((h, l) => { if (IsWindowVisible(h)) { var s = new StringBuilder(512); GetWindowText(h, s, 512); if (s.Length > 0) set.Add(s.ToString()); } return true; }, IntPtr.Zero);
            return set;
        }
    }
}

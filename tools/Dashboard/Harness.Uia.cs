using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using FlaUI.Core.AutomationElements;
using FlaUI.UIA3;
using Newtonsoft.Json;

namespace DiscordBridge.Dashboard
{
    /// <summary>
    /// Focus/UIA test verbs. They run in the dashboard: started via Explorer (tools\focus-probe.ps1 -Dashboard) it holds no foreground right,
    /// like Playnite during a game — a press from a shell in the foreground app's tree can lend that right through the UIA call and proves nothing.
    ///   uia list &lt;process&gt; &lt;regex&gt;                    elements (type, name, patterns) in every top-level window of the process, hidden ones too
    ///   uia press &lt;process&gt; &lt;how&gt; &lt;exact name&gt;       how = invoke|toggle|select|legacy|expand|focus; answers the foreground before/after (5 ms, 1.5 s)
    ///   win &lt;process&gt; [visible|min|tray]              window states; with a state: ShowWindow SHOWNOACTIVATE / SHOWMINNOACTIVE / HIDE (never activates)
    ///   fg                                             the foreground window now
    /// </summary>
    public partial class MainWindow
    {
        [DllImport("user32.dll")] private static extern IntPtr GetForegroundWindow();
        [DllImport("user32.dll")] private static extern bool ShowWindow(IntPtr h, int cmd);
        [DllImport("user32.dll")] private static extern bool IsWindowVisible(IntPtr h);
        [DllImport("user32.dll")] private static extern bool IsIconic(IntPtr h);
        [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(IntPtr h, out uint pid);
        [DllImport("user32.dll")] private static extern IntPtr GetWindow(IntPtr h, uint cmd);
        [DllImport("user32.dll")] private static extern bool EnumWindows(EnumProc cb, IntPtr l);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern int GetWindowText(IntPtr h, StringBuilder s, int n);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern int GetClassName(IntPtr h, StringBuilder s, int n);
        private delegate bool EnumProc(IntPtr h, IntPtr l);
        private UIA3Automation _uia;

        private static string WinTitle(IntPtr h) { var s = new StringBuilder(256); GetWindowText(h, s, 256); return s.ToString(); }
        private static string Cls(IntPtr h) { var s = new StringBuilder(128); GetClassName(h, s, 128); return s.ToString(); }
        private static string Desc(IntPtr h)
        {
            uint p; GetWindowThreadProcessId(h, out p); string n = "?"; try { n = Process.GetProcessById((int)p).ProcessName; } catch { }
            return $"{n} pid={p} [{Cls(h)}] '{WinTitle(h)}'";
        }

        /// <summary>Top-level Chrome_WidgetWin_* windows (Discord / msedgewebview2), hidden ones included, titled first.</summary>
        private static List<IntPtr> Windows(string process)
        {
            var pids = new HashSet<uint>(Process.GetProcessesByName(process).Select(p => (uint)p.Id));
            var l = new List<IntPtr>();
            EnumWindows((h, x) => { uint p; GetWindowThreadProcessId(h, out p); if (pids.Contains(p) && (Cls(h).StartsWith("Chrome_WidgetWin") || WinTitle(h).Length > 0 && Cls(h).StartsWith("HwndWrapper"))) l.Add(h); return true; }, IntPtr.Zero);
            return l.OrderByDescending(h => WinTitle(h).Length).ToList();
        }

        private string Uia(string arg)
        {
            var parts = arg.Split(new[] { ' ' }, 3);
            if (parts.Length < 3) return "{\"error\":\"uia list <process> <regex> | uia press <process> <how> <exact name>\"}";
            _uia = _uia ?? new UIA3Automation();
            var process = parts[1];
            if (parts[0] == "list")
            {
                var rx = new Regex(parts[2], RegexOptions.IgnoreCase); var outp = new List<string>();
                foreach (var h in Windows(process))
                {
                    AutomationElement w; try { w = _uia.FromHandle(h); } catch { continue; }
                    outp.Add("window " + Desc(h) + (IsWindowVisible(h) ? IsIconic(h) ? " minimized" : " visible" : " hidden"));
                    foreach (var e in w.FindAllDescendants())
                    {
                        string n; try { n = e.Name ?? ""; } catch { continue; }
                        if (n.Length == 0 || !rx.IsMatch(n)) continue;
                        string pats = ""; try { pats = string.Join(",", e.GetSupportedPatterns().Select(p => p.Name)); } catch { }
                        outp.Add($"  [{e.ControlType}] '{(n.Length > 90 ? n.Substring(0, 90) + "…" : n)}' {pats}");
                        if (outp.Count > 400) return JsonConvert.SerializeObject(outp);
                    }
                }
                return JsonConvert.SerializeObject(outp);
            }
            if (parts[0] == "tree")   // uia tree <process> <up> <exact name>: subtree of the named element's ancestor <up> levels up (type, name, class, id, rect)
            {
                var ts = parts[2].IndexOf(' '); int up; if (ts < 0 || !int.TryParse(parts[2].Substring(0, ts), out up)) return "{\"error\":\"uia tree <process> <up> <exact name>\"}";
                var anchorName = parts[2].Substring(ts + 1); AutomationElement anchor = null;
                foreach (var h in Windows(process)) { try { anchor = _uia.FromHandle(h).FindFirstDescendant(c => c.ByName(anchorName)); } catch { } if (anchor != null) break; }
                if (anchor == null) return JsonConvert.SerializeObject(new { error = "not found: " + anchorName });
                for (var i = 0; i < up && anchor.Parent != null; i++) anchor = anchor.Parent;
                var lines = new List<string>();
                void Dump(AutomationElement e, int d)
                {
                    if (d > 12 || lines.Count > 300) return;
                    string n = "", cls = "", id = ""; try { n = e.Name ?? ""; cls = e.ClassName ?? ""; id = e.AutomationId ?? ""; } catch { }
                    var r = e.BoundingRectangle;
                    lines.Add($"{new string(' ', d * 2)}[{e.ControlType}] '{(n.Length > 70 ? n.Substring(0, 70) + "…" : n)}' <{(cls.Length > 40 ? cls.Substring(0, 40) : cls)}>{(id.Length > 0 ? " #" + id : "")} {(int)r.X},{(int)r.Y} {(int)r.Width}x{(int)r.Height}");
                    foreach (var c in e.FindAllChildren()) Dump(c, d + 1);
                }
                Dump(anchor, 0);
                return JsonConvert.SerializeObject(lines);
            }
            if (parts[0] != "press") return "{\"error\":\"uia list|press|tree\"}";
            var sp = parts[2].IndexOf(' '); if (sp < 0) return "{\"error\":\"uia press <process> <how> <exact name>\"}";
            var how = parts[2].Substring(0, sp); var name = parts[2].Substring(sp + 1);
            AutomationElement el = null;
            foreach (var h in Windows(process))
            {
                try { var w = _uia.FromHandle(h); el = w.FindFirstDescendant(c => c.ByName(name).And(c.ByControlType(FlaUI.Core.Definitions.ControlType.Button))) ?? w.FindFirstDescendant(c => c.ByName(name)); } catch { }   // a Button first: tooltips are Text with the same name
                if (el != null) break;
            }
            if (el == null) return JsonConvert.SerializeObject(new { error = "not found: " + name });
            var before = GetForegroundWindow();
            // lock-<how>: LockSetForegroundWindow around the press — only the foreground process may lock (the dashboard must be in front,
            // like Playnite when its button is clicked); answers whether the lock stops a UIA press from moving the foreground
            var locked = false;
            if (how.StartsWith("lock-")) { how = how.Substring(5); locked = LockSetForegroundWindow(1); }
            try
            {
                switch (how)
                {
                    case "post": { var why = PostClick(el); if (why != null) return JsonConvert.SerializeObject(new { error = why }); break; }
                    case "postnear": { var why = PostClick(el, true); if (why != null) return JsonConvert.SerializeObject(new { error = why }); break; }
                    case "invoke": el.Patterns.Invoke.Pattern.Invoke(); break;
                    case "toggle": el.Patterns.Toggle.Pattern.Toggle(); break;
                    case "select": el.Patterns.SelectionItem.Pattern.Select(); break;
                    case "legacy": el.Patterns.LegacyIAccessible.Pattern.DoDefaultAction(); break;
                    case "expand": el.Patterns.ExpandCollapse.Pattern.Expand(); break;
                    case "focus": el.Focus(); break;
                    default: return "{\"error\":\"how = invoke|toggle|select|legacy|expand|focus\"}";
                }
            }
            catch (Exception ex) { if (locked) LockSetForegroundWindow(2); return JsonConvert.SerializeObject(new { error = how + " failed: " + ex.Message }); }
            var changes = new List<string>(); var last = before; var sw = Stopwatch.StartNew();
            while (sw.ElapsedMilliseconds < 1500) { var f = GetForegroundWindow(); if (f != last) { changes.Add($"+{sw.ElapsedMilliseconds}ms {Desc(f)}"); last = f; } Thread.Sleep(5); }
            if (locked) LockSetForegroundWindow(2);
            Log($"uia press {process} {how}{(locked ? " (locked)" : "")} '{name}': foreground {(changes.Count == 0 ? "unchanged" : string.Join(" → ", changes))}");
            return JsonConvert.SerializeObject(new { pressed = name, how, locked, before = Desc(before), changes });
        }

        [DllImport("user32.dll")] private static extern bool PostMessage(IntPtr h, uint msg, IntPtr w, IntPtr l);
        [DllImport("user32.dll")] private static extern bool LockSetForegroundWindow(uint code);
        [DllImport("user32.dll")] private static extern int GetWindowLong(IntPtr h, int i);
        private const int GWL_EXSTYLE = -20;
        [DllImport("user32.dll")] private static extern bool ScreenToClient(IntPtr h, ref POINT p);
        [StructLayout(LayoutKind.Sequential)] private struct POINT { public int X, Y; }
        [StructLayout(LayoutKind.Sequential)] private struct RECT { public int L, T, R, B; }
        [DllImport("user32.dll")] private static extern bool GetWindowRect(IntPtr h, out RECT r);
        [DllImport("user32.dll")] private static extern bool SetWindowPos(IntPtr h, IntPtr after, int x, int y, int cx, int cy, uint flags);
        private static RECT _savedRect;

        /// <summary>
        /// WM_MOUSEMOVE/LBUTTONDOWN/LBUTTONUP posted to the element's top-level Chromium window at its center (client coordinates). Not input:
        /// no cursor move, no WM_MOUSEACTIVATE (the system generates that only for hardware input). Whether Chromium acts on it, and whether a
        /// minimized/hidden window still hit-tests, is what this measures.
        /// </summary>
        /// <param name="nearest">post to the nearest ancestor that owns an HWND (Chromium's own dialogs inside a WebView2: the picker widget) instead
        /// of the top-level window (Discord's page: Chromium routes from the top window).</param>
        private static string PostClick(AutomationElement el, bool nearest = false)
        {
            var r = el.BoundingRectangle; if (r.Width <= 0) return "no bounding rectangle (window minimized/hidden?)";
            var top = el;
            if (nearest) { while (top != null && top.Properties.NativeWindowHandle.ValueOrDefault == IntPtr.Zero) top = top.Parent; if (top == null) return "no window handle"; }
            else while (top.Parent != null && top.Parent.Parent != null) top = top.Parent;   // child of the desktop root
            var hwnd = top.Properties.NativeWindowHandle.ValueOrDefault; if (hwnd == IntPtr.Zero) return "no window handle";
            var p = new POINT { X = (int)(r.X + r.Width / 2), Y = (int)(r.Y + r.Height / 2) };
            ScreenToClient(hwnd, ref p);
            var lp = (IntPtr)((p.Y << 16) | (p.X & 0xFFFF));
            PostMessage(hwnd, 0x0200, IntPtr.Zero, lp); Thread.Sleep(30);              // WM_MOUSEMOVE
            PostMessage(hwnd, 0x0201, (IntPtr)1, lp); Thread.Sleep(40);                // WM_LBUTTONDOWN, MK_LBUTTON
            PostMessage(hwnd, 0x0202, IntPtr.Zero, lp);                                // WM_LBUTTONUP
            return null;
        }



        /// <summary>Shown without activation; a minimized window hidden first — un-minimizing it directly let Discord take the foreground (3/5, and once in a test setup step).</summary>
        private static void ShowQuiet(IntPtr h) { if (IsIconic(h)) { ShowWindow(h, 0); Thread.Sleep(60); } ShowWindow(h, 4 /*SW_SHOWNOACTIVATE*/); }

        private static string Win(string arg)
        {
            var parts = arg.Split(' ');
            var hs = Windows(parts[0]).Where(h => WinTitle(h).Length > 0 && Cls(h) == "Chrome_WidgetWin_1").ToList();
            if (parts.Length > 1)
            {
                var main = hs.FirstOrDefault(); if (main == IntPtr.Zero) return "{\"error\":\"no window\"}";
                const uint NOSIZE = 0x1, NOMOVE = 0x2, NOACTIVATE = 0x10;
                switch (parts[1])
                {
                    case "visible": ShowQuiet(main); break;
                    case "min": ShowWindow(main, 7 /*SW_SHOWMINNOACTIVE*/); break;
                    case "tray": if (IsIconic(main)) ShowQuiet(main); ShowWindow(main, 0 /*SW_HIDE*/); break;   // like Discord's close-to-tray: a hidden window that is not also minimized (hidden+minimized made its tray icon show only a taskbar button)
                    case "offscreen":   // shown (not iconic) but parked off every monitor; the rect is kept for "restore"
                        ShowQuiet(main); RECT r; GetWindowRect(main, out r); if (r.L > -20000) _savedRect = r;
                        SetWindowPos(main, (IntPtr)1 /*HWND_BOTTOM*/, -32000, -32000, 0, 0, NOSIZE | NOACTIVATE); break;
                    case "bottom": ShowQuiet(main); SetWindowPos(main, (IntPtr)1, 0, 0, 0, 0, NOSIZE | NOMOVE | NOACTIVATE); break;   // visible, under everything (behind a game)
                    case "restore": ShowQuiet(main); if (_savedRect.R != _savedRect.L) SetWindowPos(main, IntPtr.Zero, _savedRect.L, _savedRect.T, 0, 0, NOSIZE | NOACTIVATE | 0x4 /*NOZORDER*/); break;
                    default: return "{\"error\":\"win <process> [visible|min|tray|offscreen|bottom|restore]\"}";
                }
                Thread.Sleep(300);
            }
            return JsonConvert.SerializeObject(new { fg = Desc(GetForegroundWindow()), windows = hs.Select(h => { RECT wr; GetWindowRect(h, out wr); return Desc(h) + (IsWindowVisible(h) ? IsIconic(h) ? " minimized" : " visible" : " hidden") + $" rect={wr.L},{wr.T},{wr.R - wr.L}x{wr.B - wr.T} ex={GetWindowLong(h, GWL_EXSTYLE):X}"; }) });
        }
    }
}

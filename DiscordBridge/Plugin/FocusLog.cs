using System;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Threading;

namespace DiscordBridge
{
    /// <summary>
    /// "[focus] …" lines: Playnite gaining and losing the foreground, and modal dialogs on its UI thread. A user report: a taskbar click on
    /// Playnite beeps and needs a second click. Windows beeps when the clicked window is disabled (a modal dialog's owner side) — the lines
    /// say whether the main window was enabled, which window was its last active popup, which window of the thread was active, and which of
    /// our window work ran (`DesktopDiscord.FocusState`). Window classes and exe names only, never titles.
    /// </summary>
    internal static class FocusLog
    {
        private static Func<string> _ours;
        private static Func<IntPtr> _host;
        private static DispatcherTimer _after, _shell, _stuck;
        private static bool _front;
        private static WinEventProc _onForeground;   // kept: the hook holds no reference
        private static bool _hooked;

        /// <summary>UI thread. `ours` = the desktop tier's window work right now, `host` = the off-screen web host's window (zero = none).</summary>
        public static void Start(Func<string> ours, Func<IntPtr> host)
        {
            if (_after != null) return;
            _ours = ours; _host = host;
            _after = new DispatcherTimer(DispatcherPriority.Background) { Interval = TimeSpan.FromMilliseconds(250) };
            _after.Tick += (s, e) => { _after.Stop(); if (!_front) Note("lost +250"); };   // who holds the foreground once the switch settled
            ComponentDispatcher.EnterThreadModal += (s, e) => Note("modal on");
            ComponentDispatcher.LeaveThreadModal += (s, e) => Note("modal off");
            // A taskbar click that does not take raises nothing in Playnite. The click itself puts the shell in front: the shell in front with
            // Playnite behind, and Playnite still behind 400 ms later = a click elsewhere on the taskbar, or the one that beeped → its state.
            _shell = new DispatcherTimer(DispatcherPriority.Background) { Interval = TimeSpan.FromMilliseconds(400) };
            _shell.Tick += (s, e) => { _shell.Stop(); if (!_front) Note("shell in front, Playnite not"); };
            // the stuck click: Playnite made active while minimized, and no restore follows (a normal one arrives 1–3 ms after the activation)
            _stuck = new DispatcherTimer(DispatcherPriority.Background) { Interval = TimeSpan.FromMilliseconds(400) };
            _stuck.Tick += (s, e) => { _stuck.Stop(); var w = Application.Current?.MainWindow; if (_front && w != null && IsIconic(new WindowInteropHelper(w).Handle)) Note("STUCK: active, still minimized, no restore"); };
            _onForeground = (hook, ev, w, obj, child, thread, time) =>
            {
                if (_front || w == IntPtr.Zero) return;
                var sb = new StringBuilder(64); GetClassName(w, sb, sb.Capacity); var c = sb.ToString();
                if (c == "Shell_TrayWnd" || c == "Shell_SecondaryTrayWnd" || c == "XamlExplorerHostIslandWindow" || c == "TaskListThumbnailWnd") { _shell.Stop(); _shell.Start(); }
            };
            SetWinEventHook(3 /*EVENT_SYSTEM_FOREGROUND*/, 3, IntPtr.Zero, _onForeground, 0, 0, 0 /*WINEVENT_OUTOFCONTEXT: called on this thread's message loop*/);
        }

        /// <summary>The main window's own messages that decide a taskbar click: restore / minimize asked, enabled / disabled.</summary>
        private static void HookMain()
        {
            if (_hooked) return;
            var w = Application.Current?.MainWindow; var src = w == null ? null : HwndSource.FromHwnd(new WindowInteropHelper(w).Handle); if (src == null) return;
            _hooked = true;
            src.AddHook((IntPtr h, int msg, IntPtr wp, IntPtr lp, ref bool handled) =>
            {
                if (msg == 0x000A /*WM_ENABLE*/) Note(wp == IntPtr.Zero ? "main disabled" : "main enabled");
                else if (msg == 0x0112 /*WM_SYSCOMMAND*/) { var c = (int)wp & 0xFFF0; if (c == 0xF120) Note("restore asked"); else if (c == 0xF020) Note("minimize asked"); }
                return IntPtr.Zero;
            });
        }

        public static void Gained()
        {
            _front = true; _shell?.Stop(); HookMain(); Note("gained");
            var w = Application.Current?.MainWindow; if (w != null && IsIconic(new WindowInteropHelper(w).Handle)) { _stuck?.Stop(); _stuck?.Start(); }
        }
        public static void Lost() { _front = false; Note("lost"); _after?.Stop(); _after?.Start(); }

        private static void Note(string what)
        {
            try
            {   // handles read here (GetActiveWindow is per thread), names off the UI thread
                var w = Application.Current?.MainWindow; var main = w == null ? IntPtr.Zero : new WindowInteropHelper(w).Handle;
                var front = GetForegroundWindow(); var active = GetActiveWindow(); var host = _host?.Invoke() ?? IntPtr.Zero;
                var enabled = main != IntPtr.Zero && IsWindowEnabled(main); var popup = main == IntPtr.Zero ? IntPtr.Zero : GetLastActivePopup(main);
                var ours = _ours?.Invoke(); var playnite = _front;
                var gui = new GUITHREADINFO { cbSize = Marshal.SizeOf(typeof(GUITHREADINFO)) }; GetGUIThreadInfo(GetCurrentThreadId(), ref gui);   // this thread's keyboard focus: a child of which window
                var focus = gui.hwndFocus; var focusTop = focus == IntPtr.Zero ? IntPtr.Zero : GetAncestor(focus, 2 /*GA_ROOT*/);
                var spans = BridgeLog.OpenSpans();
                Task.Run(() => BridgeLog.Instance.Info("[focus] " + what + (playnite ? "" : " (Playnite behind)") + " | front " + Name(front, main, host)
                    + " | main " + (main == IntPtr.Zero ? "none" : (enabled ? "enabled" : "DISABLED") + (IsIconic(main) ? " minimized" : IsWindowVisible(main) ? "" : " hidden"))
                    + " | popup " + (popup == main ? "main" : Name(popup, main, host) + (IsWindowVisible(popup) ? "" : " hidden") + (IsWindowEnabled(popup) ? "" : " disabled"))
                    + " | active " + Name(active, main, host) + " | focus " + (focus == IntPtr.Zero ? "none" : Name(focus, main, host) + (focusTop == focus ? "" : " in " + Name(focusTop, main, host)))
                    // a window of this thread's input queue holding the mouse, or a menu / move loop: Windows refuses a restore then, with its beep
                    + (gui.hwndCapture == IntPtr.Zero ? "" : " | CAPTURE " + Name(gui.hwndCapture, main, host)) + ((gui.flags & 0x1C) == 0 ? "" : " | gui flags 0x" + gui.flags.ToString("x"))
                    + " | " + ours + (spans == "" ? "" : " | during " + spans)));
            }
            catch (Exception e) { BridgeLog.Instance.Info("[focus] " + what + ": " + e.Message); }
        }

        private static string Name(IntPtr h, IntPtr main, IntPtr host)
        {
            if (h == IntPtr.Zero) return "none";
            if (h == main) return "main";
            if (h == host) return "OFF-SCREEN HOST";
            var sb = new StringBuilder(128); GetClassName(h, sb, sb.Capacity);
            var exe = "?";
            try { GetWindowThreadProcessId(h, out var pid); using (var p = Process.GetProcessById((int)pid)) exe = p.ProcessName; } catch { }
            return sb + " " + exe;
        }

        private delegate void WinEventProc(IntPtr hook, uint ev, IntPtr hwnd, int obj, int child, uint thread, uint time);
        [DllImport("user32.dll")] private static extern IntPtr SetWinEventHook(uint min, uint max, IntPtr mod, WinEventProc proc, uint pid, uint tid, uint flags);
        [StructLayout(LayoutKind.Sequential)] private struct GUITHREADINFO { public int cbSize, flags; public IntPtr hwndActive, hwndFocus, hwndCapture, hwndMenuOwner, hwndMoveSize, hwndCaret; public int l, t, r, b; }
        [DllImport("user32.dll")] private static extern bool GetGUIThreadInfo(uint thread, ref GUITHREADINFO info);
        [DllImport("kernel32.dll")] private static extern uint GetCurrentThreadId();
        [DllImport("user32.dll")] private static extern IntPtr GetAncestor(IntPtr h, uint flags);
        [DllImport("user32.dll")] private static extern IntPtr GetForegroundWindow();
        [DllImport("user32.dll")] private static extern IntPtr GetActiveWindow();
        [DllImport("user32.dll")] private static extern IntPtr GetLastActivePopup(IntPtr h);
        [DllImport("user32.dll")] private static extern bool IsWindowEnabled(IntPtr h);
        [DllImport("user32.dll")] private static extern bool IsWindowVisible(IntPtr h);
        [DllImport("user32.dll")] private static extern bool IsIconic(IntPtr h);
        [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(IntPtr h, out uint pid);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern int GetClassName(IntPtr h, StringBuilder s, int max);
    }
}

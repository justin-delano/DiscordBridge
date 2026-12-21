using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;

namespace DiscordBridge
{
    /// <summary>
    /// The windows and screens a share picker would offer, read from Windows at once (~1 ms): the picker popout shows them before Discord's own
    /// list arrives, then takes Discord's (<see cref="Attach"/> gives its entries their window, monitor and icon). Rules as Chromium's window list:
    /// visible, titled, unowned, no tool window, not cloaked (other virtual desktops, suspended UWP), not the desktop.
    /// </summary>
    public static class ShareWindows
    {
        private sealed class Win { public IntPtr H; public string Title, Exe; public bool Min; }

        public static List<ShareSource> Local(Func<int, string> screenName)
        {
            var wins = Windows();
            var list = wins.GroupBy(w => w.Title).Select(g => g.First()).Select(w => new ShareSource { Id = "window:" + w.Title, Name = w.Title, Kind = "window" }).ToList();
            var screens = LiveCapture.Monitors();
            for (var i = 0; i < screens.Count; i++) list.Add(new ShareSource { Id = "screen:" + (i + 1), Name = screenName(i + 1), Kind = "screen" });   // until the picker's own names arrive
            return Attach(list, wins, screens);
        }

        /// <summary>Each window entry gets the one window with its title (none when titles repeat: no thumbnail, never a guess), its exe and
        /// minimized state; each screen its monitor by number.</summary>
        public static List<ShareSource> Attach(List<ShareSource> list) => Attach(list, Windows(), LiveCapture.Monitors());
        private static List<ShareSource> Attach(List<ShareSource> list, List<Win> wins, List<IntPtr> screens)
        {
            var byTitle = wins.GroupBy(w => w.Title).ToDictionary(g => g.Key, g => g.ToList());
            foreach (var s in list)
            {
                if (s.IsScreen) { var n = int.TryParse(s.Id.Substring(7), out var k) ? k : 0; s.Monitor = n >= 1 && n <= screens.Count ? screens[n - 1] : IntPtr.Zero; continue; }
                if (!byTitle.TryGetValue(s.Name, out var ws)) continue;
                s.ExePath = ws.Select(w => w.Exe).Distinct().Count() == 1 ? ws[0].Exe : null;
                if (ws.Count == 1) { s.Hwnd = ws[0].H; s.Minimized = ws[0].Min; }
            }
            return list;
        }

        private static List<Win> Windows()
        {
            var own = System.Diagnostics.Process.GetCurrentProcess().Id; var list = new List<Win>(); var exes = new Dictionary<uint, string>();
            EnumWindows((h, l) =>
            {
                if (!IsWindowVisible(h) || GetWindow(h, 4) != IntPtr.Zero) return true;   // GW_OWNER
                if ((GetWindowLong(h, -20) & 0x80) != 0) return true;   // WS_EX_TOOLWINDOW
                if (DwmGetWindowAttribute(h, 14, out int cloaked, 4) == 0 && cloaked != 0) return true;   // DWMWA_CLOAKED
                var len = GetWindowTextLength(h); if (len == 0) return true;
                var sb = new StringBuilder(len + 1); GetWindowText(h, sb, sb.Capacity); var title = sb.ToString();
                var cls = new StringBuilder(64); GetClassName(h, cls, 64); if (cls.ToString() == "Progman") return true;
                GetWindowThreadProcessId(h, out var pid); if (pid == own) return true;   // Playnite itself: Discord lists it, nobody shares it from Playnite
                if (!exes.TryGetValue(pid, out var exe)) exes[pid] = exe = ExeOf(pid);
                list.Add(new Win { H = h, Title = title, Exe = exe, Min = IsIconic(h) });
                return true;
            }, IntPtr.Zero);
            return list;
        }

        internal static string ExeOf(uint pid)
        {
            var p = OpenProcess(0x1000, false, pid); if (p == IntPtr.Zero) return null;   // PROCESS_QUERY_LIMITED_INFORMATION
            try { var sb = new StringBuilder(1024); var n = sb.Capacity; return QueryFullProcessImageName(p, 0, sb, ref n) ? sb.ToString() : null; }
            finally { CloseHandle(p); }
        }

        private delegate bool EnumProc(IntPtr h, IntPtr l);
        [DllImport("user32.dll")] private static extern bool EnumWindows(EnumProc f, IntPtr l);
        [DllImport("user32.dll")] private static extern bool IsWindowVisible(IntPtr h);
        [DllImport("user32.dll")] private static extern bool IsIconic(IntPtr h);
        [DllImport("user32.dll")] private static extern IntPtr GetWindow(IntPtr h, uint cmd);
        [DllImport("user32.dll")] private static extern int GetWindowLong(IntPtr h, int i);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern int GetWindowTextLength(IntPtr h);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern int GetWindowText(IntPtr h, StringBuilder s, int n);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern int GetClassName(IntPtr h, StringBuilder s, int n);
        [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(IntPtr h, out uint pid);
        [DllImport("dwmapi.dll")] private static extern int DwmGetWindowAttribute(IntPtr h, int attr, out int v, int size);
        [DllImport("kernel32.dll")] private static extern IntPtr OpenProcess(uint access, bool inherit, uint pid);
        [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] private static extern bool QueryFullProcessImageName(IntPtr p, int flags, StringBuilder s, ref int n);
        [DllImport("kernel32.dll")] private static extern bool CloseHandle(IntPtr h);
    }
}

using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using FlaUI.Core.Definitions;

namespace DiscordBridge
{
    public partial class DesktopDiscord
    {
        /// <summary>Where a launched Discord ends up: the tray, minimized to the taskbar, or shown (inactive) as the user had it.</summary>
        public enum LaunchEnd { Tray, Taskbar, Shown }

        /// <summary>
        /// Start Discord readable without focus. `--start-minimized` skips Electron's own show() of the main window, and a window Electron never
        /// showed stays empty in UIA (the page ends at `appMount`) even when shown from outside. Discord's autostart flag `--start-inactive` shows it
        /// by `showInactive()` instead (no activation); a 5 ms watcher gives every titled window of Discord's processes alpha 0 + click-through +
        /// noactivate + toolwindow while it is still hidden (the main window exists ~1.3 s before Discord shows it; Discord keeps the styles), so
        /// nothing appears. Once a hyperlink answers (~3 s) the main window is hidden and its style put back (hide first, then the style: minimizing
        /// with noactivate/toolwindow set leaves a caption bar bottom-left), then minimized for `Taskbar`; `Shown` puts it back in its place
        /// once readable. Settings `IS_MINIMIZED`/`IS_MAXIMIZED` go false first: Electron's minimize()/maximize() of a hidden window
        /// activates it (took the foreground 877 ms in).
        /// </summary>
        private bool LaunchReadable(string update, LaunchEnd end, int timeoutMs)
        {
            NoStartupWindowState();
            var styled = new Dictionary<IntPtr, int>();   // window → its extended style before the watcher's
            var stop = false; var watch = true;   // Shown too: Discord's own show puts it on top of every window; it appears only once put back in its place
            var watcher = new Thread(() =>
            {
                while (!Volatile.Read(ref stop))
                {
                    foreach (var h in TitledDiscordWindows())
                        lock (styled)
                        {
                            if (styled.ContainsKey(h)) continue;
                            var ex = GetWindowLong(h, GWL_EXSTYLE); styled[h] = ex;
                            if (!watch || IsWindowVisible(h)) continue;   // shown before the watcher saw it: still inactive, hidden after the read
                            SetWindowLong(h, GWL_EXSTYLE, ex | WS_EX_LAYERED | WS_EX_TRANSPARENT | WS_EX_NOACTIVATE | WS_EX_TOOLWINDOW);
                            SetLayeredWindowAttributes(h, 0, 0, 0x2 /*LWA_ALPHA*/);
                        }
                    Thread.Sleep(5);
                }
            }) { IsBackground = true, Name = "DiscordBridge launch watcher" };
            watcher.Start();
            IntPtr main = IntPtr.Zero;
            try
            {
                Log?.Invoke("starting Discord (--start-inactive, " + end + ")");
                _startedAt = DateTime.UtcNow;
                Process.Start(new ProcessStartInfo(update, "--processStart Discord.exe --process-start-args --start-inactive") { UseShellExecute = false, CreateNoWindow = true, WindowStyle = ProcessWindowStyle.Hidden });
                _uia = _uia ?? new FlaUI.UIA3.UIA3Automation(); _cf = _cf ?? new FlaUI.Core.Conditions.ConditionFactory(new FlaUI.UIA3.UIA3PropertyLibrary());
                bool Answers()
                {
                    IntPtr[] seen; lock (styled) seen = styled.Keys.ToArray();
                    foreach (var h in seen.Where(IsWindowVisible))
                        try { if (_uia.FromHandle(h).FindFirstDescendant(_cf.ByControlType(ControlType.Hyperlink)) != null) { main = h; return true; } } catch { }
                    return false;
                }
                if (!WaitFor(Answers, timeoutMs, 100)) Log?.Invoke("Discord started but its page answered nothing within " + timeoutMs + " ms");
            }
            finally { Volatile.Write(ref stop, true); watcher.Join(500); }
            if (main == IntPtr.Zero && watch)
            {   // a slow start (an update, a cold disk): the windows the watcher made invisible stayed so for good → styles back, shown inactive as
                // Discord put them (hidden before its page rendered, a tree may never answer)
                lock (styled) foreach (var kv in styled)
                    if (IsWindow(kv.Key) && GetWindowLong(kv.Key, GWL_EXSTYLE) != kv.Value) { Behind(kv.Key); SetWindowLong(kv.Key, GWL_EXSTYLE, kv.Value); }
                Log?.Invoke("Discord still starting: its windows shown as Discord put them, behind the others");
            }
            if (main == IntPtr.Zero) return false;
            // every other window the watcher styled (a splash, a second titled window): its own styles back, or it stays invisible and click-through
            lock (styled) foreach (var kv in styled)
                if (kv.Key != main && IsWindow(kv.Key) && GetWindowLong(kv.Key, GWL_EXSTYLE) != kv.Value) SetWindowLong(kv.Key, GWL_EXSTYLE, kv.Value);
            if (end == LaunchEnd.Shown)
            {
                Behind(main);
                lock (styled) SetWindowLong(main, GWL_EXSTYLE, styled[main]);
                Log?.Invoke("Discord started readable, shown in its place");
                return true;
            }
            ShowWindow(main, 0);
            lock (styled) SetWindowLong(main, GWL_EXSTYLE, styled[main]);
            if (end == LaunchEnd.Taskbar) ShowWindow(main, SW_SHOWMINNOACTIVE);
            Log?.Invoke("Discord started readable, " + (end == LaunchEnd.Taskbar ? "minimized" : "in the tray"));
            return true;
        }

        /// <summary>Where a Shown restart puts Discord in the z-order: under the window that was above it (`SlotAbove` before the kill), else
        /// at the bottom. Never on top of the user's windows.</summary>
        private IntPtr _launchBelow;
        private void Behind(IntPtr h)
        {
            var after = _launchBelow != IntPtr.Zero && IsWindow(_launchBelow) ? _launchBelow : (IntPtr)1 /*HWND_BOTTOM*/;
            SetWindowPos(h, after, 0, 0, 0, 0, NOSIZE | NOMOVE | NOACTIVATE);
        }

        [System.Runtime.InteropServices.DllImport("user32.dll")] private static extern int GetWindowTextLength(IntPtr h);
        private static List<IntPtr> TitledDiscordWindows()
        {
            var pids = new HashSet<uint>(Process.GetProcessesByName("Discord").Select(p => (uint)p.Id));
            var found = new List<IntPtr>(); if (pids.Count == 0) return found;
            EnumWindows((h, l) =>
            {
                GetWindowThreadProcessId(h, out var p); if (!pids.Contains(p)) return true;
                var c = new StringBuilder(64); GetClassName(h, c, 64); if (c.ToString() != "Chrome_WidgetWin_1") return true;
                if (GetWindowTextLength(h) > 0) found.Add(h);
                return true;
            }, IntPtr.Zero);
            return found;
        }

        /// <summary>
        /// settings.json `IS_MINIMIZED`/`IS_MAXIMIZED` false while Discord is not running (it writes its own copy back while it runs), and a
        /// `WINDOW_BOUNDS` lying mostly off every monitor moved onto the nearest: Discord saves its bounds as they are, so one that quit,
        /// updated or crashed while parked started as the sliver, off the right edge.
        /// </summary>
        private void NoStartupWindowState()
        {
            lock (SettingsFile)
            try
            {
                var f = DiscordSettingsPath; if (!File.Exists(f)) return;
                var j = Newtonsoft.Json.Linq.JObject.Parse(File.ReadAllText(f));
                var moved = OnScreenBounds(j);
                if (j.Value<bool?>("IS_MINIMIZED") != true && j.Value<bool?>("IS_MAXIMIZED") != true && !moved) return;
                j["IS_MINIMIZED"] = false; j["IS_MAXIMIZED"] = false;
                File.WriteAllText(f, j.ToString(Newtonsoft.Json.Formatting.Indented));
            }
            catch (Exception ex) { Log?.Invoke("settings.json: " + ex.Message); }
        }

        /// <summary>`WINDOW_BOUNDS` {x, y, width, height} put onto a monitor when mostly off them (`OnAMonitor`); true when it changed.</summary>
        internal bool OnScreenBounds(Newtonsoft.Json.Linq.JObject j, System.Collections.Generic.List<RECT> monitors = null)
        {
            if (!(j["WINDOW_BOUNDS"] is Newtonsoft.Json.Linq.JObject b)) return false;
            int? x = b.Value<int?>("x"), y = b.Value<int?>("y"), w = b.Value<int?>("width"), h = b.Value<int?>("height");
            if (x == null || y == null || w == null || h == null || w <= 0 || h <= 0) return false;
            var was = new RECT { L = x.Value, T = y.Value, R = x.Value + w.Value, B = y.Value + h.Value };
            var now = OnAMonitor(was, monitors ?? Monitors());
            if (now.L == was.L && now.T == was.T && now.R == was.R && now.B == was.B) return false;
            b["x"] = now.L; b["y"] = now.T; b["width"] = now.R - now.L; b["height"] = now.B - now.T;
            Log?.Invoke("settings.json: Discord's saved window lay off every monitor, moved onto the nearest");
            return true;
        }

        /// <summary>How the user had the attached window: shown, minimized, or in the tray (a parked sliver / ghost leftover counts as the tray).</summary>
        private LaunchEnd StateOfAttached()
        {
            var h = _attachedHwnd; if (h == IntPtr.Zero || !IsWindow(h)) return LaunchEnd.Tray;
            if (h == _parked) return _parkedFromTray ? LaunchEnd.Tray : LaunchEnd.Taskbar;   // parked from the taskbar: back on the taskbar
            if ((GetWindowLong(h, GWL_EXSTYLE) & (WS_EX_LAYERED | WS_EX_TRANSPARENT)) == (WS_EX_LAYERED | WS_EX_TRANSPARENT)) return LaunchEnd.Tray;
            return !IsWindowVisible(h) ? LaunchEnd.Tray : IsIconic(h) ? LaunchEnd.Taskbar : LaunchEnd.Shown;
        }
    }
}

using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using FlaUI.Core.AutomationElements;
using FlaUI.Core.Conditions;
using FlaUI.Core.Definitions;
using FlaUI.UIA3;

namespace DiscordBridge
{
    /// <summary>Win32 side of DesktopDiscord: finding/launching/minimizing Discord's window without ever activating it.</summary>
    public sealed partial class DesktopDiscord
    {
        // ---------- window management: never steal focus if we can help it ----------
        [DllImport("user32.dll")] private static extern bool ShowWindow(IntPtr hWnd, int nCmdShow);
        [DllImport("user32.dll")] private static extern bool IsIconic(IntPtr hWnd);
        [DllImport("user32.dll")] private static extern bool IsWindowVisible(IntPtr hWnd);
        [DllImport("user32.dll")] private static extern bool IsWindow(IntPtr hWnd);
        [DllImport("user32.dll")] private static extern IntPtr GetForegroundWindow();
        [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(IntPtr hWnd, out uint pid);
        [DllImport("user32.dll")] private static extern bool EnumWindows(EnumWindowsProc cb, IntPtr lParam);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern int GetClassName(IntPtr hWnd, StringBuilder sb, int max);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern int GetWindowText(IntPtr hWnd, StringBuilder sb, int max);
        [DllImport("kernel32.dll")] private static extern uint GetCurrentThreadId();
        private delegate bool EnumWindowsProc(IntPtr hWnd, IntPtr lParam);
        private const int SW_RESTORE = 9, SW_SHOWMINNOACTIVE = 7;

        /// <summary>
        /// Discord's top-level Chromium windows across ALL of its processes (Discord runs several "Discord" processes; the one owning the
        /// window has MainWindowHandle 0 while hidden to the tray, so picking a process first found a helper and nothing —).
        /// Visible first, then the longest title ("#chat | Server - Discord" beats the helper windows' empty titles).
        /// </summary>
        private static System.Collections.Generic.List<IntPtr> DiscordHwnds(bool includeHidden)
        {
            var pids = new System.Collections.Generic.HashSet<uint>(Process.GetProcessesByName("Discord").Select(p => (uint)p.Id));
            var found = new System.Collections.Generic.List<Tuple<IntPtr, bool, int>>();
            EnumWindows((h, l) =>
            {
                uint wp; GetWindowThreadProcessId(h, out wp); if (!pids.Contains(wp)) return true;
                var sb = new StringBuilder(64); GetClassName(h, sb, 64);
                if (sb.ToString() != "Chrome_WidgetWin_1") return true;
                var vis = IsWindowVisible(h); if (!includeHidden && !vis) return true;
                var t = new StringBuilder(256); GetWindowText(h, t, 256);
                found.Add(Tuple.Create(h, vis, t.Length)); return true;
            }, IntPtr.Zero);
            return found.OrderByDescending(x => x.Item2).ThenByDescending(x => x.Item3).Select(x => x.Item1).ToList();
        }
        private static IntPtr FindDiscordHwnd(int pid, bool includeHidden) => DiscordHwnds(includeHidden).FirstOrDefault();
        private static int PidOf(IntPtr h) { uint p; GetWindowThreadProcessId(h, out p); return (int)p; }

        private static Process DiscordProcess() => Process.GetProcessesByName("Discord").OrderByDescending(p => p.MainWindowHandle != IntPtr.Zero).FirstOrDefault();

        /// <summary>
        /// Attach WITHOUT showing anything: point UIA at Discord's window handle, hidden (tray) or not, trying every candidate window until
        /// one answers. Measured: the tree answers in every window state (visible, minimized, SW_HIDE) and no state change moves
        /// the foreground; `KeepReachable` is the fallback for a window that still answers nothing (shown minimized, never activated).
        /// </summary>
        private bool TryAttachHidden(Process p)
        {
            try
            {
                var candidates = DiscordHwnds(includeHidden: true);
                if (candidates.Count == 0) return false;
                _uia = _uia ?? new UIA3Automation(); _cf = _cf ?? new ConditionFactory(new UIA3PropertyLibrary());
                // an open context menu hides the rest of the page from UIA: it answers too (and is closed right after attaching)
                var probeCond = _cf.ByControlType(ControlType.Edit).Or(_cf.ByControlType(ControlType.Hyperlink)).Or(_cf.ByControlType(ControlType.Menu));
                foreach (var h in candidates)
                {
                    var el = _uia.FromHandle(h);
                    var probe = el.FindFirstDescendant(probeCond);
                    if (probe == null) continue;
                    _win = el.AsWindow(); _attachedPid = PidOf(h); _attachedHwnd = h; HealPark(h); HealGhost(h); HealMenu(); WatchChanges();
                    Log?.Invoke("attached to Discord's " + (IsWindowVisible(h) ? (IsIconic(h) ? "minimized" : "visible") : "HIDDEN (tray)") + " window — no focus change");
                    return true;
                }
                Log?.Invoke("no Discord window answers UIA yet (" + candidates.Count + " candidate windows)");
                return false;
            }
            catch (Exception ex) { Log?.Invoke("hidden attach failed: " + ex.Message); return false; }
        }

        /// <summary>
        /// Make Discord reachable for UIA without touching its window: running (visible, minimized or in the tray) → attach to the HWND;
        /// not running → start it readable and invisible into the tray (`LaunchReadable`; a `--start-minimized` start never answers UIA) and attach
        /// the same way. Measured (25 ms state sampler): a running client's tree answers in every state within ~90 ms and nothing changes
        /// visibility, minimize state, foreground, z-order or topmost. There is no restore/refocus fallback any more: it was only ever reached because the window search looked at the
        /// wrong Discord process, and it violated the no-activation rule.
        /// </summary>
        public bool EnsureWindow(bool minimizeAfter = true, int timeoutMs = 15000)
        {
            try
            {
                var p = DiscordProcess();
                if (p == null)
                {
                    var update = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Discord", "Update.exe");
                    if (!File.Exists(update)) { Log?.Invoke("Discord not installed (Update.exe missing)"); return false; }
                    var end = _launchEnd; _launchEnd = LaunchEnd.Tray;
                    if (end != LaunchEnd.Shown) _launchBelow = IntPtr.Zero;
                    var withSwitch = WriteSwitch();
                    LaunchReadable(update, end, 30000);
                    if (withSwitch) RecordLaunch();   // readable or still slow: a late answer is no "outside" start
                    else { WaitFor(() => DiscordMainPid() != 0, 5000); _futilePid = DiscordMainPid(); Log?.Invoke("Discord started without the occlusion switch (settings.json could not take it): not restarted for it"); }
                    if ((p = DiscordProcess()) == null) { Log?.Invoke("Discord did not start"); return false; }
                    if (WaitFor(() => TryAttachHidden(p), 5000)) return true;
                }
                else if (WaitFor(() => TryAttachHidden(p), 5000)) return true;   // the tree builds on first query
                Log?.Invoke("Discord runs but no window answers UIA; nothing is shown or focused — retried on the next poll");
                return false;
            }
            catch (Exception ex) { Log?.Invoke("EnsureWindow: " + ex.Message); return false; }
        }

        private const string OcclusionSwitch = "disable-backgrounding-occluded-windows";
        private static readonly object SettingsFile = new object();   // every read-modify-write of Discord's settings.json
        private static string DiscordSettingsPath => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "discord", "settings.json");

        /// <summary>
        /// Chromium stops drawing a window other windows cover completely, and its UIA tree freezes with it (a message sent to the open
        /// DM never showed while Discord sat behind other windows; posted clicks are dropped there too). Chromium's switch
        /// `--disable-backgrounding-occluded-windows` keeps a covered window live; Discord passes `chromiumSwitches` from its own settings.json to
        /// Chromium at startup (Discord's files and code stay unmodified). It does not persist: once connected, Discord's web app replaces the whole
        /// object with its GPU experiments' flags (`gpuSettings.setChromiumSwitches`, usually `{}`) ~3 s after every start. So the switch is
        /// written right before the plugin's own launch (`LaunchReadable`) and when Discord exits (`SwitchAfterExit`). Always on (owner: required,
        /// no setting, no frozen-window fallback). Measured cost: ~0.7 % of one core while covered (idle DM).
        /// Whether a running Discord has it is seen, not guessed (`SwitchSeen`): no process's command line carries it (Electron's `appendSwitch`
        /// is in memory only), and settings.json's write time said "missing" for every Discord the plugin had not launched (Discord rewrites the
        /// file seconds after it starts) — those were killed and restarted (users: "Discord randomly closes").
        /// </summary>
        private void EnsureLiveWhenCovered()
        {
            var pid = DiscordMainPid(); if (pid == 0 || pid == _switchPid) return;   // the same process: what was seen of it stands
            _switchPid = pid; _switchSeen = LaunchedWithSwitch(pid) ? true : (bool?)null;
            Log?.Invoke(_switchSeen == true ? "restart check: launched by the plugin with " + OcclusionSwitch : "restart check: not known until the window is covered or parked");
            RestartNeededChanged?.Invoke(false);
        }

        /// <summary>
        /// The occlusion switch as seen in this Discord process: true = live while covered, false = frozen while covered (restart needed), null =
        /// not covered yet. Chromium hides the page's `Chrome_RenderWidgetHostHWND` child the moment it counts the window occluded and stops
        /// drawing it; with the switch it never does. Spike (Discord 1.0.9267, a DM, a message sent while covered): without the switch the
        /// child went within 55–62 ms of a move to -32000 (6 of 6) and under an opaque window over every monitor, and the message reached UIA only
        /// once uncovered; with it the child stayed for 8 s (3 of 3) and the message arrived covered. A minimized or tray window has no child in
        /// either case (never asked).
        /// </summary>
        private bool? _switchSeen; private int _switchPid;
        private bool _liveCovered => _switchSeen == true;
        private void SwitchLearned(bool live, string how)
        {
            if (_switchSeen == live) return;
            _switchSeen = live;
            Log?.Invoke("restart check: " + (live ? "live" : "frozen") + " (" + how + ")");
            RestartNeededChanged?.Invoke(!live);
        }
        /// <summary>The page's render widget window is shown: Chromium draws the page (and keeps its UIA tree current).</summary>
        private static bool RenderShown(IntPtr top)
        {
            var shown = false;
            EnumChildWindows(top, (h, l) => { var c = new StringBuilder(64); GetClassName(h, c, 64); if (c.ToString() == "Chrome_RenderWidgetHostHWND" && IsWindowVisible(h)) { shown = true; return false; } return true; }, IntPtr.Zero);
            return shown;
        }
        /// <summary>Shown, not minimized, yet its page is not drawn (and does not come back within 300 ms): covered without the switch.</summary>
        private bool FrozenNow()
        {
            var h = _attachedHwnd;
            return h != IntPtr.Zero && IsWindowVisible(h) && !IsIconic(h) && !RenderShown(h) && !WaitFor(() => RenderShown(h), 300);
        }
        /// <summary>
        /// The park's probe for a Discord whose switch is not known yet: off-screen (the park spot with the switch) — the page drawn and still
        /// drawn 400 ms on = the switch; never drawn within 1 s, or gone again = without it (then the sliver). Runs while it is alpha 0 and
        /// click-through: nothing shows.
        /// </summary>
        private void ProbeSwitch(IntPtr h)
        {
            SetWindowPos(h, (IntPtr)1 /*HWND_BOTTOM*/, OffScreen, OffScreen, 0, 0, NOSIZE | NOACTIVATE);
            var live = WaitFor(() => RenderShown(h), 1000, 20) && !WaitFor(() => !RenderShown(h), 400, 20);
            SwitchLearned(live, "parked off-screen, page " + (live ? "drawn" : "not drawn"));
        }

        /// <summary>Where the plugin records the Discord it launched with the switch (`{"Pid", "StartUtcTicks"}`); null = no record (tests).</summary>
        public string LaunchRecordPath { get; set; }
        private sealed class LaunchRecord { public int Pid { get; set; } public long StartUtcTicks { get; set; } }

        /// <summary>The pid owning Discord's top window (the browser process), 0 when not running.</summary>
        private int DiscordMainPid() { var h = _attachedHwnd != IntPtr.Zero && IsWindow(_attachedHwnd) ? _attachedHwnd : DiscordHwnds(includeHidden: true).FirstOrDefault(); return h == IntPtr.Zero ? 0 : PidOf(h); }
        private static DateTime StartOf(int pid) { try { return Process.GetProcessById(pid).StartTime.ToUniversalTime(); } catch { return DateTime.MinValue; } }

        /// <summary>This process is the one the plugin launched after writing the switch (its record: pid + start time).</summary>
        private bool LaunchedWithSwitch(int pid)
        {
            var start = StartOf(pid); if (start == DateTime.MinValue || LaunchRecordPath == null || !File.Exists(LaunchRecordPath)) return false;
            try
            {
                var r = Newtonsoft.Json.JsonConvert.DeserializeObject<LaunchRecord>(File.ReadAllText(LaunchRecordPath));
                return r != null && r.Pid == pid && Math.Abs(r.StartUtcTicks - start.Ticks) < TimeSpan.TicksPerSecond;
            }
            catch (Exception ex) { Log?.Invoke("launch record: " + ex.Message); return false; }
        }

        /// <summary>Right before the plugin starts Discord (it is not running: nothing writes the file back over it). true = the next start has the
        /// switch. A Discord that never ran has no settings.json yet: created with the switch alone (Discord fills the rest).</summary>
        private bool WriteSwitch()
        {
            // the exit watcher (thread pool) and a poll's relaunch (worker) wrote it in the same millisecond: the relaunch read a half-written
            // file and started Discord as if the switch could not be written
            lock (SettingsFile)
            try
            {
                var f = DiscordSettingsPath;
                var j = File.Exists(f) ? Newtonsoft.Json.Linq.JObject.Parse(File.ReadAllText(f)) : new Newtonsoft.Json.Linq.JObject();
                var sw = j["chromiumSwitches"] as Newtonsoft.Json.Linq.JObject ?? new Newtonsoft.Json.Linq.JObject();
                if (sw[OcclusionSwitch] != null) return true;
                sw[OcclusionSwitch] = ""; j["chromiumSwitches"] = sw;
                Directory.CreateDirectory(Path.GetDirectoryName(f));
                File.WriteAllText(f, j.ToString(Newtonsoft.Json.Formatting.Indented));
                Log?.Invoke("added Chromium's " + OcclusionSwitch + " to Discord's settings.json");
                return true;
            }
            catch (Exception ex) { Log?.Invoke("settings.json: " + ex.Message); return false; }
        }

        /// <summary>After a launch with the switch: this Discord process is live while covered for as long as it runs.</summary>
        private void RecordLaunch()
        {
            WaitFor(() => DiscordMainPid() != 0, 5000);   // a slow start may show its window late: without the pid nothing is known, and it is probed
            var pid = DiscordMainPid(); var start = StartOf(pid); if (pid == 0 || start == DateTime.MinValue) return;
            try { if (LaunchRecordPath != null) File.WriteAllText(LaunchRecordPath, Newtonsoft.Json.JsonConvert.SerializeObject(new LaunchRecord { Pid = pid, StartUtcTicks = start.Ticks })); }
            catch (Exception ex) { Log?.Invoke("launch record: " + ex.Message); }
            _switchPid = pid; _switchSeen = true; RestartNeededChanged?.Invoke(false);
        }
        /// <summary>A Discord the plugin started without being able to write the switch: restarting it again changes nothing (it restarted every
        /// 60 s) → never restarted for the switch.</summary>
        private int _futilePid;

        /// <summary>Playnite start: the same as any user action (`EnsureAttached(launch: true)`), on the worker before the first poll.</summary>
        public bool AttachAtStart() => EnsureAttached(launch: true);

        /// <summary>
        /// Close Discord and start it again readable, with the occlusion switch, as the user had it (shown, minimized or tray: `StateOfAttached`;
        /// unattached = tray unless a window shows). Never in a call; at most once per `RestartCooldown`, so a launch that keeps failing does
        /// not loop. Nothing is activated (`LaunchReadable`). A command running meanwhile carries on against the new window.
        /// </summary>
        private bool RestartReadable(string why)
        {
            // in use: a window in front renders anyway, and a restart under the user's hands is not normal Discord. Asked again on the next read
            // (no cooldown): the restart comes the moment Discord leaves the front, before a minimize freezes it (a user's log: "in front: not
            // now" every minute for hours, then a call began and the restart never could)
            if (DiscordOwnsForeground())
            {
                if (_inFrontToldPid != _attachedPid) { _inFrontToldPid = _attachedPid; Log?.Invoke("Discord needs a restart (" + why + ") but is in front: once it leaves the front"); }
                return _win != null;
            }
            _lastRestart = DateTime.UtcNow;
            if (_win != null && ConnectedPath(out _) != null) { Log?.Invoke("Discord needs a restart (" + why + ") but is in a call: not now"); return true; }
            // unattached: its visible window decides (a minimized one is "visible" too: back minimized, never on screen)
            var shown = _win != null ? _attachedHwnd : DiscordHwnds(includeHidden: false).FirstOrDefault();
            _launchEnd = _win != null ? StateOfAttached() : shown == IntPtr.Zero ? LaunchEnd.Tray : IsIconic(shown) ? LaunchEnd.Taskbar : LaunchEnd.Shown;
            _launchBelow = _launchEnd == LaunchEnd.Shown && shown != IntPtr.Zero ? SlotAbove(shown) : IntPtr.Zero;
            Log?.Invoke("restarting Discord: " + why + " (was " + _launchEnd + ")");
            // Discord keeps its window's bounds in settings.json: killed parked, it came back as the sliver, off the right edge
            if (_parked != IntPtr.Zero) lock (_ghostLock) Unpark(true);
            _win = null; _attachedHwnd = IntPtr.Zero; _attachedPid = 0;
            var all = Process.GetProcessesByName("Discord");
            foreach (var p in all) { try { p.Kill(); } catch { } }
            if (!WaitFor(() => all.All(p => { try { return p.HasExited; } catch { return true; } }) && DiscordProcess() == null, 10000)) { Log?.Invoke("Discord did not exit"); return EnsureAttached(launch: false); }
            _lastLaunch = DateTime.MinValue;
            return EnsureAttached(launch: true);   // EnsureWindow writes the switch, then starts Discord as it was (LaunchReadable)
        }
        private DateTime _lastRestart = DateTime.MinValue; private int _inFrontToldPid;
        private static bool DiscordOwnsForeground()
        {
            var f = GetForegroundWindow(); if (f == IntPtr.Zero) return false;
            GetWindowThreadProcessId(f, out var pid);
            try { using (var p = Process.GetProcessById((int)pid)) return string.Equals(p.ProcessName, "Discord", StringComparison.OrdinalIgnoreCase); } catch { return false; }
        }
        private static readonly TimeSpan RestartCooldown = TimeSpan.FromSeconds(60);
        private LaunchEnd _launchEnd = LaunchEnd.Tray;

        /// <summary>For the support report: the switch's state and the park's, in words (no titles, no rects beyond the window's own).</summary>
        public string WindowReport()
        {
            var h = _attachedHwnd; var parked = _parked != IntPtr.Zero;
            var state = h == IntPtr.Zero || !IsWindow(h) ? "not attached" : parked ? "parked from the " + (_parkedFromTray ? "tray" : "taskbar")
                      : !IsWindowVisible(h) ? "tray" : IsIconic(h) ? "minimized" : "shown";
            var at = h != IntPtr.Zero && GetWindowRect(h, out var r) ? $" at {r.L},{r.T} {r.R - r.L}x{r.B - r.T}" : "";
            return $"occlusion switch {(_switchSeen == true ? "in effect" : _switchSeen == false ? "missing" : "not known yet")}, window {state}{at}, monitors {string.Join(" ", Monitors().Select(m => $"{m.L},{m.T},{m.R - m.L}x{m.B - m.T}"))}";
        }
        /// <summary>true: this Discord was seen frozen while covered (no occlusion switch; restarted when allowed); false: live, or not known yet.</summary>
        public event Action<bool> RestartNeededChanged;

        /// <summary>The attached window is on screen for the user: shown, not minimized, not parked. Window-manager reads only (any thread).</summary>
        /// <summary>The window's height in screen pixels as the user sized it: its own place while parked, minimized or in the tray; 0 when not attached.</summary>
        public int WindowHeight()
        {
            var h = _attachedHwnd; if (h == IntPtr.Zero || !IsWindow(h)) return 0;
            if (h == _parked) return _parkedFrom.normal.B - _parkedFrom.normal.T;
            if (IsIconic(h) || !IsWindowVisible(h)) { var wp = Placement(h); return wp.normal.B - wp.normal.T; }
            return GetWindowRect(h, out var r) ? r.B - r.T : 0;
        }
        public bool OnScreen { get { var h = _attachedHwnd; return h != IntPtr.Zero && h != _parked && IsWindow(h) && IsWindowVisible(h) && !IsIconic(h); } }

        /// <summary>desktop.hide: minimized without activating anything (the next poll parks it, reads stay live); a parked window is hidden already.</summary>
        public void Minimize()
        {
            var h = Ready() ? MainHwnd() : FindDiscordHwnd(0, true); if (h == IntPtr.Zero) return;
            lock (_ghostLock) { if (_parked != h && IsWindowVisible(h) && !IsIconic(h)) ShowWindow(h, SW_SHOWMINNOACTIVE); }
        }
        /// <summary>
        /// desktop.show (the user asked to see it): a parked window back where it was, shown; minimized or in the tray → restored. The process's
        /// MainWindowHandle is 0 while in the tray and a parked window is alpha 0, so the old SW_RESTORE on it showed nothing.
        /// </summary>
        public void Restore()
        {
            var h = Ready() ? MainHwnd() : FindDiscordHwnd(0, true); if (h == IntPtr.Zero) return;
            lock (_ghostLock)
            {
                if (_parked == h) { Unpark(false); return; }
                if (!IsWindowVisible(h) || IsIconic(h)) ShowWindow(h, SW_RESTORE);
            }
        }

        // Typing: posted keyboard messages (WM_KEYDOWN/WM_CHAR to Chrome_RenderWidgetHostHWND or the top window) are discarded by Chromium — measured
        // on a DM: neither characters nor Enter reached the composer, focused or not. See DesktopDiscord.Composer for the UIA side.
    }
}

using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading;

namespace DiscordBridge
{
    /// <summary>
    /// Discord pushes a signal when its page changes: Chromium raises WinEvents (show, hide, reorder, name, state, location) on the page's
    /// accessibility objects, `OBJID_CLIENT` (-4). Measured: idle (with or without our UIA reads) none; one new message 16; UIA
    /// events: none (Chromium speaks MSAA/IA2 here). So the poll runs when Discord changed, not on a clock (`Changed` → BridgeViewModel), with a
    /// slow heartbeat. Window-level events (`OBJID_WINDOW`: the park's and the ghost's moves) are not page changes and are dropped.
    /// Out-of-context hooks per Discord process, on an own thread with a message loop (like the foreground hook); re-hooked on every attach.
    /// </summary>
    public sealed partial class DesktopDiscord
    {
        public event Action Changed;
        /// <summary>The hook is running: the VM may poll on change instead of on its clock.</summary>
        public bool ChangeEvents => _changeThread != null && IsRunning;   // gone (quit, crash): the base clock, so the poll relaunches it at once
        private Thread _changeThread; private uint _changeTid; private WinEventProc _onChange; private HashSet<int> _changePids = new HashSet<int>();

        private void WatchChanges()
        {
            var pids = new HashSet<int>(Process.GetProcessesByName("Discord").Select(p => p.Id));
            if (_changeThread != null && pids.SetEquals(_changePids)) return;
            StopWatchingChanges();
            _changePids = pids;
            // page changes (OBJID_CLIENT), and the window's own state changes — minimized/restored, hidden to the tray/shown — so the next poll parks
            // it at once (a minimized window is frozen: no page events until the park; the 30 s heartbeat left it so). Window moves (the park's
            // sliver checks, the ghost) are not changes.
            _onChange = (hook, ev, w, obj, child, thread, time) =>
            {
                if (obj == -4 /*OBJID_CLIENT*/ || ev == 0x0016 || ev == 0x0017 /*MINIMIZESTART/END*/ || obj == 0 && (ev == 0x8002 || ev == 0x8003) && w == _attachedHwnd && !Ours(time))
                    Changed?.Invoke();
            };
            _changeThread = new Thread(() =>
            {
                _changeTid = GetCurrentThreadId();
                var hooks = pids.SelectMany(pid => new[]
                {
                    SetWinEventHook(0x8002 /*EVENT_OBJECT_SHOW*/, 0x800E /*EVENT_OBJECT_VALUECHANGE*/, IntPtr.Zero, _onChange, (uint)pid, 0, 0 /*WINEVENT_OUTOFCONTEXT*/),
                    SetWinEventHook(0x0016 /*EVENT_SYSTEM_MINIMIZESTART*/, 0x0017 /*EVENT_SYSTEM_MINIMIZEEND*/, IntPtr.Zero, _onChange, (uint)pid, 0, 0)
                }).ToList();
                while (GetMessage(out _, IntPtr.Zero, 0, 0) > 0) { }
                foreach (var hk in hooks) UnhookWinEvent(hk);
            }) { IsBackground = true, Name = "DiscordBridge change hook" };
            _changeThread.Start();
            WatchExit(pids);
            Log?.Invoke($"watching Discord for changes ({pids.Count} processes)");
        }

        /// <summary>
        /// Discord gone (quit, update, crash, the user's own restart) → the occlusion switch back into settings.json at once, so whoever starts it
        /// next — the user, Discord's updater, Windows at sign-in — starts it live while covered. Discord drops the switch from the file ~3 s
        /// after each start and the restart that adds it never runs in a call: a single monitor under a fullscreen game leaves no free pixel,
        /// so only the switch keeps Discord drawing there (spike: live wholly off-screen with it, through other windows opening and closing).
        /// Managed only (Web mode / --unmanaged: the app is the user's own).
        /// </summary>
        private void WatchExit(HashSet<int> pids)
        {
            foreach (var pid in pids)
            {
                lock (_exitWatched) if (!_exitWatched.Add(pid)) continue;
                try
                {
                    var p = Process.GetProcessById(pid); p.EnableRaisingEvents = true;
                    p.Exited += (s, e) => { (s as Process)?.Dispose(); if (Managed) ThreadPool.QueueUserWorkItem(_ => SwitchAfterExit()); };
                }
                catch { }   // exited meanwhile: the next attach watches the new set
            }
        }
        private readonly HashSet<int> _exitWatched = new HashSet<int>(); private int _switchAfterExit;
        private void SwitchAfterExit()
        {
            if (Interlocked.Exchange(ref _switchAfterExit, 1) == 1) return;
            try
            {   // all of Discord's processes gone: it wrote its own settings.json last
                var deadline = DateTime.UtcNow.AddSeconds(15);
                while (Process.GetProcessesByName("Discord").Length > 0) { if (DateTime.UtcNow > deadline) return; Thread.Sleep(50); }
                if (WriteSwitch()) Log?.Invoke("Discord exited: its next start has the occlusion switch");
                // quit parked (tray Quit, an update): Discord saved the park spot as its window place, and the user's own next start opened there
                lock (SettingsFile)
                try
                {
                    var f = DiscordSettingsPath; if (!File.Exists(f)) return;
                    var j = Newtonsoft.Json.Linq.JObject.Parse(File.ReadAllText(f));
                    if (OnScreenBounds(j)) File.WriteAllText(f, j.ToString(Newtonsoft.Json.Formatting.Indented));
                }
                catch (Exception ex) { Log?.Invoke("settings.json: " + ex.Message); }
            }
            finally { Interlocked.Exchange(ref _switchAfterExit, 0); }
        }

        private void StopWatchingChanges()
        {
            if (_changeThread != null && _changeTid != 0) PostThreadMessage(_changeTid, 0x12 /*WM_QUIT*/, IntPtr.Zero, IntPtr.Zero);
            _changeThread = null; _changeTid = 0;
        }
    }
}

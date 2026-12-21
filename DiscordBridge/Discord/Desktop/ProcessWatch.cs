using System;
using System.Diagnostics;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;
using Microsoft.Win32.SafeHandles;

namespace DiscordBridge
{
    /// <summary>
    /// "Does a process of this name run", asked from the UI thread many times a second. A process enumeration costs 150–200 ms from Playnite
    /// (x86, ~430 processes; a Toolhelp snapshot 300–360 ms): on the caller it was most of the plugin's UI-thread time, one per second.
    /// So: one known process's handle answers while it lives (a wait of 0 ms, no enumeration); without one the last answer stands and one
    /// enumeration runs in the background, at most every `StaleMs`. Only the very first ask enumerates on its caller.
    /// A start is seen ≤ `StaleMs` + one pass late; the known process's exit at once, the others' by the pass it starts.
    /// </summary>
    internal sealed class ProcessWatch
    {
        public const int StaleMs = 1000;
        private static readonly Stopwatch Clock = Stopwatch.StartNew();
        private readonly Func<long> _now;
        private readonly Func<int[]> _pids; private readonly Func<int, WaitHandle> _open; private readonly Action<Action> _queue;
        private readonly object _lock = new object();
        private WaitHandle _known; private bool _running, _seeded; private long _readAt; private int _reading;

        /// <param name="pids">the enumeration (slow)</param>
        /// <param name="open">a handle signaled when that process exits; null = not to be opened</param>
        /// <param name="queue">runs the background pass (tests: by hand)</param>
        public ProcessWatch(Func<int[]> pids, Func<int, WaitHandle> open, Action<Action> queue = null, Func<long> now = null)
        {
            _pids = pids; _open = open; _queue = queue ?? (a => ThreadPool.QueueUserWorkItem(_ => a())); _now = now ?? (() => Clock.ElapsedMilliseconds);
        }

        public static ProcessWatch Named(string name) => new ProcessWatch(() =>
        {
            var all = Process.GetProcessesByName(name);
            try { return all.Select(p => p.Id).ToArray(); } finally { foreach (var p in all) p.Dispose(); }
        }, Open);

        public bool Running
        {
            get
            {
                lock (_lock)
                {
                    if (!_seeded) { Apply(_pids()); return _running; }
                    if (_known != null)
                    {
                        if (!Exited(_known)) return true;
                        _known.Dispose(); _known = null; Refresh();   // a helper process may have gone alone: the pass decides, the answer stands until then
                    }
                    else if (_now() - _readAt >= StaleMs) Refresh();
                    return _running;
                }
            }
        }

        private void Refresh()
        {
            if (Interlocked.Exchange(ref _reading, 1) == 1) return;
            _queue(() =>
            {
                try { Apply(_pids()); }
                catch { lock (_lock) _readAt = _now(); }
                finally { Volatile.Write(ref _reading, 0); }
            });
        }

        private void Apply(int[] pids)
        {
            WaitHandle known = null;
            foreach (var pid in pids)
            {
                try { known = _open(pid); } catch { known = null; }
                if (known != null && !Exited(known)) break;
                known?.Dispose(); known = null;
            }
            lock (_lock) { _known?.Dispose(); _known = known; _running = pids.Length > 0; _readAt = _now(); _seeded = true; }
        }

        /// <summary>
        /// Not `WaitOne(0)`: on Playnite's UI thread that is a pumping wait (DispatcherSynchronizationContext → the CLR's COM modal loop),
        /// which looked into the UI thread's queue on every ask. A taskbar click's SC_RESTORE sat there, peeked by it again and again, and
        /// Playnite came to the front still minimized until the next click (users: "a click on Playnite beeps and needs a second").
        /// </summary>
        private static bool Exited(WaitHandle h) => WaitForSingleObject(h.SafeWaitHandle, 0) == 0 /*WAIT_OBJECT_0*/;
        [DllImport("kernel32.dll")] private static extern uint WaitForSingleObject(SafeWaitHandle h, uint ms);
        [DllImport("kernel32.dll", SetLastError = true)] private static extern IntPtr OpenProcess(uint access, bool inherit, int pid);
        private static WaitHandle Open(int pid)
        {
            var h = OpenProcess(0x00100000 /*SYNCHRONIZE*/, false, pid);
            return h == IntPtr.Zero ? null : new Exit(h);
        }
        private sealed class Exit : WaitHandle { public Exit(IntPtr h) { SafeWaitHandle = new SafeWaitHandle(h, true); } }
    }
}

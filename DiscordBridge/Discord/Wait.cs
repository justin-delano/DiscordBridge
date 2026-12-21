using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Threading;
using System.Threading.Tasks;

namespace DiscordBridge
{
    /// <summary>
    /// No fixed waits (owner): a state read every `pollMs`, capped. A read that throws counts as "not yet"; the running command's
    /// cancellation (<see cref="Abort"/>) is checked outside that catch. Sync forms block (desktop worker, Chromium's picker), async forms await.
    /// </summary>
    internal static class Wait
    {
        public static bool Until(Func<bool> cond, int capMs, int pollMs = 50)
        {
            var sw = Stopwatch.StartNew();
            while (true)
            {
                Abort.Check();
                try { if (cond()) return true; } catch { }
                if (sw.ElapsedMilliseconds >= capMs) return false;
                Thread.Sleep(pollMs);
            }
        }

        public static async Task<bool> UntilAsync(Func<Task<bool>> cond, int capMs, int pollMs = 50)
        {
            var sw = Stopwatch.StartNew();
            while (true)
            {
                Abort.Check();
                try { if (await cond()) return true; } catch { }
                if (sw.ElapsedMilliseconds >= capMs) return false;
                await Task.Delay(pollMs);
            }
        }

        /// <summary>A view that renders in parts: its read unchanged for `quietMs`, read continuously (not a "let it render" sleep).</summary>
        public static bool Steady<T>(Func<T> read, int capMs, int quietMs = 250)
        {
            var q = new Quiet<T>(quietMs);
            return Until(() => q.Held(read()), capMs);
        }

        public static Task<bool> SteadyAsync<T>(Func<Task<T>> read, int capMs, int quietMs = 250)
        {
            var q = new Quiet<T>(quietMs);
            return UntilAsync(async () => q.Held(await read()), capMs);
        }

        private sealed class Quiet<T>
        {
            private readonly int _quietMs; private readonly Stopwatch _clock = Stopwatch.StartNew();
            private bool _any; private T _last; private long _since;
            public Quiet(int quietMs) { _quietMs = quietMs; }
            public bool Held(T now)
            {
                if (!_any || !EqualityComparer<T>.Default.Equals(now, _last)) { _any = true; _last = now; _since = _clock.ElapsedMilliseconds; }
                return _clock.ElapsedMilliseconds - _since >= _quietMs;
            }
        }
    }
}

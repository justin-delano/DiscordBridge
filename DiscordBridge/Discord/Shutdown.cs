using System;
using System.Diagnostics;
using System.Threading.Tasks;

namespace DiscordBridge
{
    internal static class Shutdown
    {
        // A stuck native UIA call cannot be interrupted safely. Its resources stay alive until it returns.
        internal static async Task RunAsync(Task drain, Action closeUi, Func<Task> release, Action<Exception> error, Action fallback = null,
            int timeoutMs = DiscordBridgePlugin.Consts.ShutdownMaxMs)
        {
            var clock = Stopwatch.StartNew();
            var finished = false;
            try { finished = await TaskDeadline.Completes(drain, timeoutMs); }
            catch { finished = true; }   // ReleaseAsync reports the drain's error after every operation has finished.
            try { closeUi(); } catch (Exception ex) { error(ex); }
            if (!finished && fallback != null) TaskDeadline.Observe(Task.Run(fallback));
            var cleanup = ReleaseAsync(drain, release, error);
            await TaskDeadline.Completes(cleanup, Math.Max(0, timeoutMs - (int)clock.ElapsedMilliseconds));
        }

        private static async Task ReleaseAsync(Task drain, Func<Task> release, Action<Exception> error)
        {
            try { await drain.ConfigureAwait(false); } catch (Exception ex) { error(ex); }
            try { await Task.Run(release).ConfigureAwait(false); } catch (Exception ex) { error(ex); }
        }
    }
}

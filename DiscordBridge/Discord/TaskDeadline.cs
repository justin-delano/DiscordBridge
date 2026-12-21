using System;
using System.Threading;
using System.Threading.Tasks;

namespace DiscordBridge
{
    internal static class TaskDeadline
    {
        public static Task Within(Task task, int timeoutMs, CancellationToken cancellation = default) => Within(AsResult(task), timeoutMs, cancellation);
        private static async Task<bool> AsResult(Task task) { await task.ConfigureAwait(false); return true; }
        public static async Task<T> Within<T>(Task<T> task, int timeoutMs, CancellationToken cancellation = default)
        {
            using (var timer = CancellationTokenSource.CreateLinkedTokenSource(cancellation))
            {
                if (await Task.WhenAny(task, Task.Delay(timeoutMs, timer.Token)).ConfigureAwait(false) != task)
                {
                    Observe(task);
                    cancellation.ThrowIfCancellationRequested();
                    throw new TimeoutException("backend-timeout");
                }
                timer.Cancel();
                return await task.ConfigureAwait(false);
            }
        }

        public static async Task<bool> Completes(Task task, int timeoutMs)
        {
            using (var timer = new CancellationTokenSource())
            {
                if (await Task.WhenAny(task, Task.Delay(Math.Max(0, timeoutMs), timer.Token)).ConfigureAwait(false) != task) { Observe(task); return false; }
                timer.Cancel();
                await task.ConfigureAwait(false);
                return true;
            }
        }

        public static void Observe(Task task) => task.ContinueWith(t => { var error = t.Exception; }, CancellationToken.None, TaskContinuationOptions.OnlyOnFaulted | TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
    }
}

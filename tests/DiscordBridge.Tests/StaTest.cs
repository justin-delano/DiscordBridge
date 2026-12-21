using System;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Threading;
using Xunit;

namespace DiscordBridge.Tests
{
    // Browser tests share process resources; pure reader/view-model tests can still run in parallel.
    [CollectionDefinition("WebView2")]
    public sealed class WebViewTestCollection { }

    internal static class StaTest
    {
        public static async Task Run(Func<Task> body, int timeoutMs = 90000)
        {
            var done = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            Dispatcher dispatcher = null;
            var timedOut = 0;
            var thread = new Thread(() =>
            {
                Exception error = null;
                try
                {
                    dispatcher = Dispatcher.CurrentDispatcher;
                    SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext(dispatcher));
                    dispatcher.UnhandledException += (s, e) => { error = e.Exception; e.Handled = true; dispatcher.BeginInvokeShutdown(DispatcherPriority.Send); };
                    dispatcher.BeginInvoke(new Action(async () =>
                    {
                        try { if (Volatile.Read(ref timedOut) == 0) await body(); }
                        catch (Exception ex) { error = ex; }
                        finally { dispatcher.InvokeShutdown(); }
                    }));
                    if (Volatile.Read(ref timedOut) != 0) dispatcher.BeginInvokeShutdown(DispatcherPriority.Send);
                    Dispatcher.Run();
                }
                catch (Exception ex) { error = ex; }
                // Signal only after the dispatcher exits; the next test must not overlap its teardown.
                finally { if (error == null) done.TrySetResult(true); else done.TrySetException(error); }
            }) { IsBackground = true, Name = "DiscordBridge test STA" };
            thread.SetApartmentState(ApartmentState.STA); thread.Start();
            using (var timeout = new CancellationTokenSource())
            {
                if (await Task.WhenAny(done.Task, Task.Delay(timeoutMs, timeout.Token)) != done.Task)
                {
                    Interlocked.Exchange(ref timedOut, 1);
                    dispatcher?.BeginInvokeShutdown(DispatcherPriority.Send);
                    throw new TimeoutException("STA test did not finish within " + timeoutMs + " ms");
                }
                timeout.Cancel();
                await done.Task;
            }
        }
    }
}

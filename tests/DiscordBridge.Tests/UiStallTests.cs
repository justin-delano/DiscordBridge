using System;
using System.Collections.Concurrent;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Threading;
using System.Windows.Threading;
using Xunit;

namespace DiscordBridge.Tests
{
    public class UiStallTests
    {
        /// <summary>A UI thread blocked past 5 s logs its stack, naming the method that blocks (a 122 s stall after a click logged nothing that named it).</summary>
        [Fact]
        public void A_long_stall_logs_the_blocking_method()
        {
            var lines = new ConcurrentQueue<string>(); Action<string> capture = lines.Enqueue; BridgeLog.Instance.Line += capture;
            Dispatcher ui = null; var ready = new ManualResetEventSlim();
            var th = new Thread(() => { ui = Dispatcher.CurrentDispatcher; ready.Set(); Dispatcher.Run(); }) { IsBackground = true };
            th.SetApartmentState(ApartmentState.STA); th.Start(); ready.Wait();
            try
            {
                UiStalls.Start(ui);
                ui.Invoke(BlockingClick);
                var deadline = DateTime.UtcNow.AddSeconds(3);
                while (DateTime.UtcNow < deadline && !lines.Any(l => l.Contains("ui stall stack"))) Thread.Sleep(20);   // the watcher's line after the stall
                var stack = lines.FirstOrDefault(l => l.Contains("ui stall stack"));
                Assert.NotNull(stack);
                Assert.Contains(nameof(BlockingClick), stack);
            }
            finally { BridgeLog.Instance.Line -= capture; ui.InvokeShutdown(); }
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        private static void BlockingClick() => Thread.Sleep(5600);   // the stall under test
    }
}

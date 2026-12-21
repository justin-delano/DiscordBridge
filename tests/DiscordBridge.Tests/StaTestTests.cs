using System;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Threading;
using Xunit;

namespace DiscordBridge.Tests
{
    public class StaTestTests
    {
        [Fact]
        public async Task Completion_waits_for_dispatcher_shutdown()
        {
            Dispatcher dispatcher = null;
            await StaTest.Run(async () =>
            {
                dispatcher = Dispatcher.CurrentDispatcher;
                Assert.Equal(ApartmentState.STA, Thread.CurrentThread.GetApartmentState());
                Assert.IsType<DispatcherSynchronizationContext>(SynchronizationContext.Current);
                await Dispatcher.Yield();
                Assert.True(dispatcher.CheckAccess());
            });
            Assert.True(dispatcher.HasShutdownFinished);
        }

        [Fact]
        public async Task Failed_tasks_are_reported_after_dispatcher_shutdown()
        {
            Dispatcher dispatcher = null;
            var failure = new InvalidOperationException("test failure");
            var actual = await Assert.ThrowsAsync<InvalidOperationException>(() => StaTest.Run(() =>
            {
                dispatcher = Dispatcher.CurrentDispatcher;
                return Task.FromException(failure);
            }));
            Assert.Same(failure, actual); Assert.True(dispatcher.HasShutdownFinished);
        }

        [Fact]
        public async Task Dispatcher_callback_failures_reach_the_test_instead_of_crashing_the_runner()
        {
            var failure = new InvalidOperationException("dispatcher failure");
            var actual = await Assert.ThrowsAsync<InvalidOperationException>(() => StaTest.Run(() =>
            {
                Dispatcher.CurrentDispatcher.BeginInvoke(new Action(() => throw failure));
                return new TaskCompletionSource<bool>().Task;
            }));
            Assert.Same(failure, actual);
        }
    }
}

using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Threading;
using System.Threading.Tasks;
using Xunit;

namespace DiscordBridge.Tests
{
    public class HardeningTests
    {
        private static TaskCompletionSource<T> Gate<T>() => new TaskCompletionSource<T>(TaskCreationOptions.RunContinuationsAsynchronously);

        [Fact]
        public async Task Native_deadlines_preserve_results_errors_and_cancellation()
        {
            Assert.Equal(42, await TaskDeadline.Within(Task.FromResult(42), 1000));
            await Assert.ThrowsAsync<InvalidOperationException>(() => TaskDeadline.Within(Task.FromException<int>(new InvalidOperationException()), 1000));
            var late = Gate<int>();
            await Assert.ThrowsAsync<TimeoutException>(() => TaskDeadline.Within(late.Task, 20));
            late.SetException(new InvalidOperationException("late native error"));
            using (var cancellation = new CancellationTokenSource())
            {
                var pending = Gate<int>();
                var waiting = TaskDeadline.Within(pending.Task, 10000, cancellation.Token);
                cancellation.Cancel();
                await Assert.ThrowsAnyAsync<OperationCanceledException>(() => waiting);
                pending.SetResult(7);
            }
        }

        [Fact]
        public async Task Shutdown_returns_at_its_deadline_and_defers_resource_release_until_work_finishes()
        {
            var drain = Gate<bool>(); var released = Gate<bool>(); var closed = false;
            var errors = new List<Exception>();
            await TaskDeadline.Within(Shutdown.RunAsync(drain.Task, () => closed = true,
                () => { released.SetResult(true); return Task.CompletedTask; }, errors.Add, timeoutMs: 20), 5000);
            Assert.True(closed); Assert.False(released.Task.IsCompleted);
            drain.SetResult(true);
            await TaskDeadline.Within(released.Task, 5000);
            Assert.Empty(errors);
        }

        [Fact]
        public async Task Shutdown_also_bounds_worker_disposal_and_still_releases_after_a_drain_error()
        {
            var release = Gate<bool>(); var started = Gate<bool>(); var closed = false;
            var errors = new List<Exception>();
            await TaskDeadline.Within(Shutdown.RunAsync(Task.FromException(new InvalidOperationException()), () => closed = true,
                () => { started.SetResult(true); return release.Task; }, errors.Add, timeoutMs: 20), 5000);
            await TaskDeadline.Within(started.Task, 5000);
            Assert.True(closed); Assert.NotEmpty(errors);
            release.SetResult(true);
        }

        [Fact]
        public async Task Synchronous_resource_cleanup_cannot_block_the_shutdown_caller()
        {
            var started = Gate<bool>(); var finished = Gate<bool>();
            using (var release = new ManualResetEventSlim())
            {
                try
                {
                    var shutdown = Shutdown.RunAsync(Task.CompletedTask, () => { }, () =>
                    {
                        started.SetResult(true);
                        if (!release.Wait(5000)) throw new TimeoutException("test cleanup gate");
                        finished.SetResult(true); return Task.CompletedTask;
                    }, ex => finished.TrySetException(ex), timeoutMs: 20);
                    await TaskDeadline.Within(started.Task, 5000);
                    await TaskDeadline.Within(shutdown, 2000);
                    Assert.False(finished.Task.IsCompleted);
                }
                finally { release.Set(); }
                await TaskDeadline.Within(finished.Task, 5000);
            }
        }

        [Fact]
        public async Task Read_cache_is_scoped_expires_and_limits_both_entries_and_text()
        {
            var now = TimeSpan.Zero; var calls = 0;
            var cache = new ReadCache(2, 6, () => now);
            Func<Task<string>> read = () => Task.FromResult((++calls).ToString());
            Assert.Equal("1", await cache.Read(1, "a", read));
            Assert.Equal("1", await cache.Read(1, "a", read));
            Assert.Equal("2", await new ReadCache().Read(1, "a", read));
            now += Guard.MinReadInterval;
            Assert.Equal("3", await cache.Read(1, "a", read));
            Assert.Equal("4", await cache.Read(1, "a", read, force: true));
            Assert.Equal("5", await cache.Read(2, "a", read));
            now += TimeSpan.FromMilliseconds(1);
            await cache.Read(2, "b", () => Task.FromResult("bb"));
            now += TimeSpan.FromMilliseconds(1);
            await cache.Read(2, "c", () => Task.FromResult("ccc"));
            Assert.Equal(2, cache.Count); Assert.Equal(5, cache.Characters);
            await cache.Read(2, "huge", () => Task.FromResult("oversized"));
            Assert.Equal(2, cache.Count); Assert.Equal(5, cache.Characters);
            now += TimeSpan.FromMilliseconds(1);
            await cache.Read(2, "d", () => Task.FromResult("dddd"));
            Assert.Equal(1, cache.Count); Assert.Equal(4, cache.Characters);
        }

        [Fact]
        public async Task A_late_read_cannot_replace_a_new_session_or_a_forced_refresh()
        {
            var cache = new ReadCache(); var late = Gate<string>();
            var old = cache.Read(1, "key", () => late.Task);
            Assert.Equal("new", await cache.Read(2, "key", () => Task.FromResult("new")));
            late.SetResult("old"); await old;
            Assert.Equal("new", await cache.Read(2, "key", () => throw new Exception("cache miss")));
            var refresh = Gate<string>();
            var older = cache.Read(2, "key", () => refresh.Task, force: true);
            await cache.Read(2, "key", () => Task.FromResult("latest"), force: true);
            refresh.SetResult("older"); await older;
            Assert.Equal("latest", await cache.Read(2, "key", () => throw new Exception("cache miss")));
        }

        [Fact]
        public async Task Independent_inflight_reads_can_both_populate_the_cache()
        {
            var cache = new ReadCache(); var a = Gate<string>(); var b = Gate<string>();
            var first = cache.Read(1, "a", () => a.Task); var second = cache.Read(1, "b", () => b.Task);
            a.SetResult("a"); b.SetResult("b"); await Task.WhenAll(first, second);
            Assert.Equal("a", await cache.Read(1, "a", () => throw new Exception("cache miss")));
            Assert.Equal("b", await cache.Read(1, "b", () => throw new Exception("cache miss")));
        }

        [Fact]
        public async Task Actions_keep_their_minimum_spacing_and_canceled_queued_actions_never_run()
        {
            var watch = Stopwatch.StartNew(); var first = TimeSpan.Zero;
            await Guard.Act(UserGesture.FromUi("test"), () => { first = watch.Elapsed; return Task.FromResult(true); });
            await Guard.Act(UserGesture.FromUi("test"), () =>
            {
                Assert.True(watch.Elapsed - first >= Guard.MinActionInterval);
                return Task.FromResult(true);
            });
            using (var cancellation = new CancellationTokenSource())
            {
                Abort.Current = cancellation.Token;
                try
                {
                    var called = false;
                    var action = Guard.Act(UserGesture.FromUi("test"), () => { called = true; return Task.FromResult(true); });
                    cancellation.Cancel();
                    await Assert.ThrowsAnyAsync<OperationCanceledException>(() => action);
                    Assert.False(called);
                }
                finally { Abort.Current = default; }
            }
        }
    }
}

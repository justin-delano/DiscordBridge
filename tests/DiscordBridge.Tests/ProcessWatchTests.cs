using System;
using System.Collections.Generic;
using System.Threading;
using Xunit;

namespace DiscordBridge.Tests
{
    public class ProcessWatchTests
    {
        private int[] _pids = new int[0]; private int _reads; private long _clock;
        private readonly Dictionary<int, ManualResetEvent> _exits = new Dictionary<int, ManualResetEvent>();
        private readonly List<Action> _queued = new List<Action>();
        private ProcessWatch Watch(bool openable = true) => new ProcessWatch(
            () => { _reads++; return _pids; },
            pid => openable ? _exits[pid] = new ManualResetEvent(false) : null,
            _queued.Add, () => _clock);
        private void Pass() { var run = _queued.ToArray(); _queued.Clear(); foreach (var a in run) a(); }
        private void Stale() => _clock += ProcessWatch.StaleMs;

        [Fact]
        public void A_living_known_process_answers_without_an_enumeration()
        {
            _pids = new[] { 7, 8 }; var w = Watch();
            Assert.True(w.Running); Assert.Equal(1, _reads);
            Stale();
            for (var i = 0; i < 1000; i++) Assert.True(w.Running);
            Assert.Equal(1, _reads); Assert.Empty(_queued);
        }

        [Fact]
        public void Not_running_is_answered_from_the_last_pass_and_one_pass_is_queued()
        {
            var w = Watch();
            Assert.False(w.Running); Assert.Equal(1, _reads);
            for (var i = 0; i < 100; i++) Assert.False(w.Running);
            Assert.Empty(_queued);   // fresh
            Stale();
            for (var i = 0; i < 100; i++) Assert.False(w.Running);
            Assert.Single(_queued); Assert.Equal(1, _reads);   // one pass, none on the caller
            _pids = new[] { 7 }; Pass();
            Assert.True(w.Running); Assert.Equal(2, _reads);
        }

        [Fact]
        public void The_known_process_exit_starts_a_pass_at_once()
        {
            _pids = new[] { 7, 8 }; var w = Watch();
            Assert.True(w.Running);
            _exits[7].Set(); _pids = new[] { 8 };
            Assert.True(w.Running); Assert.Single(_queued);   // the answer stands until the pass
            Pass();
            Assert.True(w.Running); Assert.Empty(_queued);    // a sibling is known now
            _exits[8].Set(); _pids = new int[0];
            Assert.True(w.Running); Pass();
            Assert.False(w.Running);
        }

        [Fact]
        public void A_process_that_cannot_be_opened_is_read_again_in_the_background()
        {
            _pids = new[] { 7 }; var w = Watch(openable: false);
            Assert.True(w.Running); Assert.Empty(_queued);
            Stale();
            Assert.True(w.Running); Assert.Single(_queued);
            _pids = new int[0]; Pass();
            Assert.False(w.Running);
        }

        [Fact]
        public void A_failed_pass_keeps_the_answer_and_is_asked_again_later()
        {
            var fail = false; var pids = new[] { 7 };
            var w = new ProcessWatch(() => { if (fail) throw new InvalidOperationException(); return pids; }, pid => null, _queued.Add, () => _clock);
            Assert.True(w.Running);
            Stale(); fail = true;
            Assert.True(w.Running); Pass();
            Assert.True(w.Running); Assert.Empty(_queued);   // not asked again at once
            Stale();
            Assert.True(w.Running); Assert.Single(_queued);
        }
    }
}

using System;
using System.Diagnostics;
using System.Threading;
using System.Threading.Tasks;

namespace DiscordBridge
{
    /// <summary>
    /// Proof that an action originated from a user gesture (button press, controller input).
    /// Actions refuse to run without one, so nothing in this library can act "on its own".
    /// Construct it in your UI event handler, nowhere else.
    /// </summary>
    public sealed class UserGesture
    {
        public DateTime At { get; } = DateTime.UtcNow;
        public string Source { get; }
        private UserGesture(string source) { Source = source; }
        public static UserGesture FromUi(string source = "ui") => new UserGesture(source);
    }

    /// <summary>
    /// Human-cadence limits. One action at a time, spaced out; reads cached per kind.
    /// These are deliberately conservative — a person cannot click 20 things a second either.
    /// </summary>
    public static class Guard
    {
        public static TimeSpan MinActionInterval { get; set; } = TimeSpan.FromMilliseconds(700);
        public static TimeSpan MinReadInterval { get; set; } = TimeSpan.FromMilliseconds(750);

        private static readonly SemaphoreSlim ActLock = new SemaphoreSlim(1, 1);
        private static readonly Stopwatch Clock = Stopwatch.StartNew();
        private static TimeSpan? _lastAction;

        public static async Task<T> Act<T>(UserGesture gesture, Func<Task<T>> action)
        {
            if (gesture == null) throw new InvalidOperationException("Discord actions require a UserGesture.");
            var ct = Abort.Current;   // a cut command's action that has not started never runs; the spacing is never shortened
            await ActLock.WaitAsync(ct).ConfigureAwait(false);
            try
            {
                while (_lastAction.HasValue)
                {
                    var wait = MinActionInterval - (Clock.Elapsed - _lastAction.Value);
                    if (wait <= TimeSpan.Zero) break;
                    await Task.Delay(TimeSpan.FromMilliseconds(Math.Ceiling(wait.TotalMilliseconds)), ct).ConfigureAwait(false);
                }
                ct.ThrowIfCancellationRequested();
                _lastAction = Clock.Elapsed;
                return await action().ConfigureAwait(false);
            }
            finally { ActLock.Release(); }
        }

    }
}

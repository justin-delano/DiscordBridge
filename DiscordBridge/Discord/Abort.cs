using System;
using System.Threading;
using System.Threading.Tasks;

namespace DiscordBridge
{
    /// <summary>
    /// The running command's cancellation, ambient: set by the VM for a command a newer one may cut short (an open, a list page, a device
    /// read), seen by every wait loop under it on both tiers without a token through each backend signature. Async flows carry it
    /// (AsyncLocal); the desktop worker installs the one its queued item was enqueued with. Polls carry only the host's shutdown token.
    /// Checks sit outside the loops' `catch { }`, so the cancellation is not swallowed as a failed read.
    /// </summary>
    public static class Abort
    {
        private static readonly AsyncLocal<CancellationToken> Token = new AsyncLocal<CancellationToken>();
        private static readonly AsyncLocal<bool> Poll = new AsyncLocal<bool>();
        public static CancellationToken Current { get => Token.Value; set => Token.Value = value; }
        internal static bool IsPoll { get => Poll.Value; set => Poll.Value = value; }
        public static bool Requested => Token.Value.IsCancellationRequested;
        public static void Check() => Token.Value.ThrowIfCancellationRequested();
        /// <summary>Cleanup a cut command must still finish (a menu or the settings layer closed: left open, it hides the page).</summary>
        public static void Cleanup(Action a)
        {
            var t = Current; var was = InCleanup; Current = default; InCleanup = true;
            try { a(); } finally { Current = t; InCleanup = was; }
        }
        /// <summary>Inside `Cleanup` on this thread: a press there waits longer for held keys and ignores an earlier refusal (`DesktopDiscord.NoModifier`).</summary>
        [ThreadStatic] public static bool InCleanup;
        /// <summary>Async form: an async method's AsyncLocal change stays inside it.</summary>
        public static async Task CleanupAsync(Func<Task> a) { Current = default; await a(); }
        public static async Task<T> CleanupAsync<T>(Func<Task<T>> a) { Current = default; return await a(); }
        public static bool Is(Exception e) => e is OperationCanceledException || e is AggregateException a && a.InnerException is OperationCanceledException;
    }
}

using System;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Web.WebView2.Core;

namespace DiscordBridge
{
    public sealed partial class DiscordHost
    {
        private long _readVersion;
        private bool _disposed;
        internal long ReadVersion => Interlocked.Read(ref _readVersion);
        internal int CallTimeoutMs { get; set; } = DiscordBridgePlugin.Consts.WebCallMaxMs;
        private void InvalidateReads() => Interlocked.Increment(ref _readVersion);

        private async Task<string> CallAsync(Func<CoreWebView2, Task<string>> call, bool requireReady = true)
        {
            if (_disposed) throw new ObjectDisposedException(nameof(DiscordHost));
            if (requireReady && (!IsReady || IsSuspended)) throw new InvalidOperationException("web-session-unavailable");
            var view = View; var cancellation = Abort.Current;
            var pending = view.Dispatcher.InvokeAsync(() =>
            {
                cancellation.ThrowIfCancellationRequested();
                if (_disposed || !ReferenceEquals(view, View) || requireReady && (!IsReady || IsSuspended)) throw new OperationCanceledException("web-session-changed");
                return call(view.CoreWebView2);
            });
            try { return await TaskDeadline.Within(pending.Task.Unwrap(), CallTimeoutMs, cancellation); }
            catch (TimeoutException)
            {
                pending.Abort();
                if (ReferenceEquals(view, View) && IsReady)
                {
                    IsReady = false; InvalidateReads();
                    Log?.Invoke("web operation timed out; session unavailable");
                    Crashed?.Invoke("operation-timeout");
                }
                throw;
            }
            catch (OperationCanceledException) { pending.Abort(); throw; }
        }
    }
}

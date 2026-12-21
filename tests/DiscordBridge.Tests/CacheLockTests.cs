using System;
using System.IO;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows.Interop;
using Xunit;

namespace DiscordBridge.Tests
{
    /// <summary>The store's lock on a UI thread: a contended wait must dispatch nothing (the CLR's STA wait delivered sent messages: late clicks).</summary>
    public sealed class CacheLockTests : IDisposable
    {
        private const int Probe = 0x8000 + 77, SendTimeoutMs = 50, RefusedSends = 5;
        private readonly string _path = Path.Combine(Path.GetTempPath(), "DiscordBridge.Tests", Guid.NewGuid().ToString("N") + ".db");
        private readonly CacheStore _cache;
        public CacheLockTests() { _cache = new CacheStore(_path); }
        public void Dispose() { _cache.Dispose(); File.Delete(_path); }

        [DllImport("user32.dll")] private static extern IntPtr SendMessageTimeout(IntPtr hwnd, int msg, IntPtr w, IntPtr l, int flags, int timeoutMs, out IntPtr result);

        [Fact]
        public void A_contended_read_on_a_ui_thread_dispatches_nothing_while_it_waits()
        {
            var gate = typeof(CacheStore).GetField("_lock", BindingFlags.Instance | BindingFlags.NonPublic).GetValue(_cache);
            var held = new ManualResetEventSlim(); var release = new ManualResetEventSlim(); var done = new ManualResetEventSlim();
            var reading = false; var handledWhileReading = false; var refused = 0; Exception failure = null; var hwnd = IntPtr.Zero;
            var holder = new Thread(() => { lock (gate) { held.Set(); release.Wait(10000); } }) { IsBackground = true };
            var sender = new Thread(() =>
            {   // sends until the reader has refused several in a row (it blocks) or handled one (it pumps)
                while (!done.IsSet && !release.IsSet)
                {
                    if (!Volatile.Read(ref reading)) { Thread.Yield(); continue; }
                    if (SendMessageTimeout(hwnd, Probe, IntPtr.Zero, IntPtr.Zero, 0, SendTimeoutMs, out _) == IntPtr.Zero && ++refused >= RefusedSends) release.Set();
                    if (Volatile.Read(ref handledWhileReading)) release.Set();
                }
            }) { IsBackground = true };
            var ui = new Thread(() =>
            {
                try
                {
                    using (var source = new HwndSource(new HwndSourceParameters("cache lock probe") { Width = 1, Height = 1, WindowStyle = 0 }))
                    {
                        source.AddHook((IntPtr h, int msg, IntPtr w, IntPtr l, ref bool handled) => { if (msg == Probe && Volatile.Read(ref reading)) handledWhileReading = true; return IntPtr.Zero; });
                        hwnd = source.Handle;
                        holder.Start(); held.Wait(); sender.Start();
                        Volatile.Write(ref reading, true);
                        _cache.Servers();
                        Volatile.Write(ref reading, false);
                    }
                }
                catch (Exception ex) { failure = ex; }
                finally { done.Set(); release.Set(); }
            });
            ui.SetApartmentState(ApartmentState.STA); ui.IsBackground = true; ui.Start();
            Assert.True(ui.Join(20000), "the read never ended");
            Assert.Null(failure);
            Assert.False(handledWhileReading, "a sent message was dispatched inside the store's lock wait");
            Assert.True(refused >= RefusedSends, "the reader never blocked");
        }
    }
}

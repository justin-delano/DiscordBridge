using System;
using System.Threading;
using Windows.Foundation;
using Windows.Graphics.Capture;

namespace DiscordBridge
{
    public sealed partial class LiveCapture
    {
        /// <summary>
        /// Session options newer than the contract compiled against (19041), reached by reflection so older Windows capture as before
        /// (PlayniteAchievements' WgcCaptureBorder): no yellow border around a captured window (Windows 11, after a Borderless access request),
        /// no cursor composited in (it would ride composition at frame cadence), a producer rate cap (24H2+).
        /// </summary>
        private static class WgcOptions
        {
            private static int _asked;
            public static void NoCursor(GraphicsCaptureSession s) => Set(s, "IsCursorCaptureEnabled", false);
            public static void NoBorder(GraphicsCaptureSession s) => Set(s, "IsBorderRequired", false);
            public static void MinInterval(GraphicsCaptureSession s, TimeSpan t) => Set(s, "MinUpdateInterval", t);
            private static void Set(object s, string name, object v)
            {
                try { var p = s.GetType().GetProperty(name); if (p != null && p.CanWrite && p.PropertyType == v.GetType()) p.SetValue(s, v); } catch { }
            }
            /// <summary>Once per process; waits ≤ 2 s for the answer (granted without a prompt for desktop apps).</summary>
            public static void Borderless()
            {
                if (Interlocked.Exchange(ref _asked, 1) != 0) return;
                try
                {
                    var access = WinRt("Windows.Graphics.Capture.GraphicsCaptureAccess"); var kind = WinRt("Windows.Graphics.Capture.GraphicsCaptureAccessKind");
                    var m = kind == null ? null : access?.GetMethod("RequestAccessAsync", new[] { kind }); if (m == null) return;
                    if (m.Invoke(null, new[] { Enum.Parse(kind, "Borderless") }) is IAsyncInfo info)
                        for (var i = 0; info.Status == AsyncStatus.Started && i < 200; i++) Thread.Sleep(10);   // an async answer polled: no WinRT await on net462
                }
                catch { }
            }
            private static Type WinRt(string name) =>
                Type.GetType(name + ", Windows.Foundation.UniversalApiContract, ContentType=WindowsRuntime") ?? Type.GetType(name + ", Windows, ContentType=WindowsRuntime");
        }
    }
}

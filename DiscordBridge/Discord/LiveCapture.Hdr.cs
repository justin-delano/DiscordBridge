using System;
using System.Collections.Concurrent;
using System.Runtime.InteropServices;

namespace DiscordBridge
{
    public sealed partial class LiveCapture
    {
        /// <summary>
        /// HDR desktops (PlayniteAchievements' HdrDisplayDetector / HdrToneMap): a monitor with Windows' "Use HDR" on composes in scRGB (linear,
        /// BT.709, 1.0 = 80 nits) with SDR content lifted to its SDR white level; an 8-bit capture of it came out blown out. Such a source is
        /// captured as R16G16B16A16 float and mapped back: ÷ SDR white (SDR content → 1.0), a soft shoulder above 0.9 (highlights roll off),
        /// the sRGB curve. The GPU path does it in the shader, the bitmap path per pixel here.
        /// </summary>
        internal static class Hdr
        {
            private struct Entry { public bool On; public float White; public DateTime At; }
            private static readonly ConcurrentDictionary<string, Entry> Cache = new ConcurrentDictionary<string, Entry>(StringComparer.OrdinalIgnoreCase);

            /// <summary>Whether the monitor shows HDR and its SDR white as an scRGB value (≥ 1); 10 s cache (HDR toggles around games).</summary>
            public static bool Of(IntPtr monitor, out float white)
            {
                white = 1f;
                try
                {
                    var mi = new MONITORINFOEX { cbSize = Marshal.SizeOf(typeof(MONITORINFOEX)) };
                    if (monitor == IntPtr.Zero || !GetMonitorInfoW(monitor, ref mi) || string.IsNullOrEmpty(mi.szDevice)) return false;
                    if (Cache.TryGetValue(mi.szDevice, out var e) && DateTime.UtcNow - e.At < TimeSpan.FromSeconds(10)) { white = e.White; return e.On; }
                    var on = Query(mi.szDevice, out white);
                    Cache[mi.szDevice] = new Entry { On = on, White = white, At = DateTime.UtcNow };
                    return on;
                }
                catch { return false; }
            }
            public static IntPtr MonitorOf(IntPtr hwnd) => MonitorFromWindow(hwnd, 2);   // MONITOR_DEFAULTTONEAREST

            private static bool Query(string gdi, out float white)
            {
                white = 1f;
                if (GetDisplayConfigBufferSizes(2, out var pc, out var mc) != 0) return false;   // QDC_ONLY_ACTIVE_PATHS
                var paths = new PATH[pc]; var modes = new MODE[mc];
                if (QueryDisplayConfig(2, ref pc, paths, ref mc, modes, IntPtr.Zero) != 0) return false;
                for (var i = 0; i < pc; i++)
                {
                    var src = new SOURCE_NAME { h = new HEADER { type = 1, size = Marshal.SizeOf(typeof(SOURCE_NAME)), adapter = paths[i].srcAdapter, id = paths[i].srcId } };
                    if (DisplayConfigGetDeviceInfo(ref src) != 0 || !string.Equals(src.name, gdi, StringComparison.OrdinalIgnoreCase)) continue;
                    var color = new COLOR_INFO { h = new HEADER { type = 9, size = Marshal.SizeOf(typeof(COLOR_INFO)), adapter = paths[i].tgtAdapter, id = paths[i].tgtId } };
                    var on = DisplayConfigGetDeviceInfo(ref color) == 0 && (color.value & 2) != 0;   // advancedColorEnabled
                    var w = new SDR_WHITE { h = new HEADER { type = 11, size = Marshal.SizeOf(typeof(SDR_WHITE)), adapter = paths[i].tgtAdapter, id = paths[i].tgtId } };
                    if (DisplayConfigGetDeviceInfo(ref w) == 0 && w.level > 0) white = Math.Max(1f, w.level / 1000f);   // scRGB white = level / 1000
                    return on;
                }
                return false;
            }

            /// <summary>One row of scRGB half floats → opaque BGRA bytes (the bitmap path): one copy of the row, then a table lookup per channel
            /// (every half value's byte for this white, built once: per-pixel math took 64 ms a 740×416 frame).</summary>
            public static void Row(IntPtr src, int width, float white, byte[] dest, int at)
            {
                var lut = Table(white); var row = _row; if (row == null || row.Length < width * 4) _row = row = new short[width * 4];
                Marshal.Copy(src, row, 0, width * 4);
                for (int x = 0, i = 0, o = at; x < width; x++, i += 4, o += 4)
                { dest[o] = lut[(ushort)row[i + 2]]; dest[o + 1] = lut[(ushort)row[i + 1]]; dest[o + 2] = lut[(ushort)row[i]]; dest[o + 3] = 255; }
            }
            [ThreadStatic] private static short[] _row;
            private static byte[] _lut; private static float _lutWhite;
            private static byte[] Table(float white)
            {
                var t = _lut; if (t != null && _lutWhite == white) return t;
                var inv = 1f / Math.Max(0.001f, white); t = new byte[65536];
                for (var h = 0; h < 65536; h++) t[h] = Byte(Half((short)h) * inv);
                _lutWhite = white; return _lut = t;
            }
            private static byte Byte(float n)
            {
                if (n <= 0f) return 0;
                if (n > 0.9f) n = 0.9f + 0.1f * (1f - (float)Math.Exp(-(n - 0.9f) / 0.1f));   // the shoulder: highlights roll off, never clip
                var s = n <= 0.0031308f ? n * 12.92f : 1.055f * (float)Math.Pow(n, 1 / 2.4) - 0.055f;
                return (byte)Math.Max(0, Math.Min(255, (int)(s * 255f + 0.5f)));
            }
            private static float Half(short raw)
            {
                int h = (ushort)raw, sign = (h >> 15) & 1, exp = (h >> 10) & 31, mant = h & 1023;
                float v = exp == 0 ? mant / 1024f * (float)Math.Pow(2, -14) : exp == 31 ? float.PositiveInfinity : (1 + mant / 1024f) * (float)Math.Pow(2, exp - 15);
                return sign == 1 ? -v : v;
            }

            [StructLayout(LayoutKind.Sequential)] private struct LUID { public uint low; public int high; }
            [StructLayout(LayoutKind.Sequential)] private struct HEADER { public int type, size; public LUID adapter; public uint id; }
            [StructLayout(LayoutKind.Sequential)]
            private struct PATH
            {
                public LUID srcAdapter; public uint srcId, srcMode, srcFlags;
                public LUID tgtAdapter; public uint tgtId, tgtMode; public int tech, rotation, scaling; public uint refreshNum, refreshDen; public int scanline; public int available; public uint tgtFlags;
                public uint flags;
            }
            [StructLayout(LayoutKind.Sequential, Size = 64)] private struct MODE { public int type; }
            [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)] private struct SOURCE_NAME { public HEADER h; [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)] public string name; }
            [StructLayout(LayoutKind.Sequential)] private struct COLOR_INFO { public HEADER h; public uint value; public int encoding, bits; }
            [StructLayout(LayoutKind.Sequential)] private struct SDR_WHITE { public HEADER h; public uint level; }
            [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
            private struct MONITORINFOEX { public int cbSize; public int l, t, r, b, wl, wt, wr, wb; public uint dwFlags; [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)] public string szDevice; }
            [DllImport("user32.dll")] private static extern int GetDisplayConfigBufferSizes(uint flags, out uint paths, out uint modes);
            [DllImport("user32.dll")] private static extern int QueryDisplayConfig(uint flags, ref uint pc, [Out] PATH[] paths, ref uint mc, [Out] MODE[] modes, IntPtr topology);
            [DllImport("user32.dll")] private static extern int DisplayConfigGetDeviceInfo(ref SOURCE_NAME r);
            [DllImport("user32.dll")] private static extern int DisplayConfigGetDeviceInfo(ref COLOR_INFO r);
            [DllImport("user32.dll")] private static extern int DisplayConfigGetDeviceInfo(ref SDR_WHITE r);
            [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern bool GetMonitorInfoW(IntPtr m, ref MONITORINFOEX mi);
            [DllImport("user32.dll")] private static extern IntPtr MonitorFromWindow(IntPtr h, uint flags);
        }
    }
}

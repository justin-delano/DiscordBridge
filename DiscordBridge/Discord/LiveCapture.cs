using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using Windows.Graphics;
using Windows.Graphics.Capture;
using Windows.Graphics.DirectX;
using D3D11 = SharpDX.Direct3D11;
using D3D9 = SharpDX.Direct3D9;
using DXGI = SharpDX.DXGI;
using WinRtDevice = Windows.Graphics.DirectX.Direct3D11.IDirect3DDevice;

namespace DiscordBridge
{
    /// <summary>
    /// Live pixels of a window or monitor through Windows.Graphics.Capture (PlayniteAchievements' LiveRegionCapture without the blur): one capture
    /// session per window/monitor, shared by every <see cref="Crop"/> on it. Per frame each due crop is copied out on the GPU, shrunk there by mip
    /// generation to the size it is drawn at, and only that level is read back — a thumbnail costs kilobytes whatever the source's size. WGC reads
    /// the window's composited surface: no input, no focus, works covered; a minimized window delivers nothing.
    /// </summary>
    public sealed partial class LiveCapture
    {
        public static Action<string> Log;
        public static bool IsSupported { get { try { return GraphicsCaptureSession.IsSupported(); } catch { return false; } } }
        /// <summary>Frames WGC delivered, crops read back, and the ticks spent on the GPU copy + readback (under Gate), since start.</summary>
        public static long Delivered, ReadBack, ReadTicks;

        /// <summary>A shrunk BGRA copy of one crop (alpha meaningless: draw as Bgr32). Rows packed at Width*4.</summary>
        public sealed class Frame { public byte[] Bgra; public int Width, Height; }

        /// <summary>
        /// One consumer's view of a source: `Rect` relative to the window's top-left (GetWindowRect) or the monitor's; empty = the client area / the
        /// whole monitor. `Width` = the drawn width in px (0 = native); `Fps` caps how often it is read back. Thread-safe; dispose to release.
        /// </summary>
        public sealed class Crop : IDisposable
        {
            internal Source Owner; internal long Interval, Last; internal Frame Latest, Spare;
            internal D3D11.Texture2D Region, Staging; internal D3D11.ShaderResourceView View; internal int Level;
            private Rectangle _rect; private int _width;
            public Rectangle Rect { get { lock (this) return _rect; } set { lock (this) { if (_rect == value) return; _rect = value; Out?.Ready.Clear(); var f = Interlocked.Exchange(ref Latest, null); if (f != null) Interlocked.Exchange(ref Spare, f); } } }   // frames of the old place are dropped
            public int Width { get { lock (this) return _width; } set { lock (this) _width = value; } }
            public int Fps { set => Interval = Stopwatch.Frequency / Math.Max(1, value); }
            /// <summary>Drawn on the GPU into shared surfaces (<see cref="TakeSurface"/>; needs <see cref="GpuAvailable"/>) instead of read back as bytes.</summary>
            public bool Gpu;
            internal GpuOut Out; internal bool Drew;
            public bool HasNewSurface { get { lock (this) return Out != null && Out.Ready.Count > 0; } }
            /// <summary>The newest drawn surface copied (GPU, D3D9 StretchRect) into the view's back buffer, which `backFor(width, height)` returns;
            /// false when none is new. Under this crop's lock: the producer never replaces or disposes a surface mid-copy, and never draws into
            /// the one taken last.</summary>
            public bool CopyNewest(Func<int, int, D3D9.Surface> backFor)
            {
                lock (this)
                {
                    if (Out == null || Out.Ready.Count == 0) return false;
                    Out.Shown = Out.Ready[0]; Out.Ready.RemoveAt(0);
                    var back = backFor(Out.W, Out.H); if (back == null) return false;
                    _dev9.StretchRectangle(Out.Surf9[Out.Shown], back, D3D9.TextureFilter.None);
                    return true;
                }
            }
            /// <summary>The newest frame since the last call, or null. Hand it back with <see cref="Return"/> once drawn (frames are pooled).</summary>
            public Frame TakeLatest() => Interlocked.Exchange(ref Latest, null);
            public void Return(Frame f) { if (f != null) Interlocked.Exchange(ref Spare, f); }
            public void Dispose() => Owner?.Remove(this);
        }

        private static readonly object Gate = new object();   // the one D3D11 device's immediate context is not thread-safe; free-threaded pools call on their own threads
        private static D3D11.Device _device; private static WinRtDevice _winrt;
        private static readonly Dictionary<IntPtr, Source> Sources = new Dictionary<IntPtr, Source>();

        /// <summary>While Discord re-lays out a call, a crop's old rectangle shows another part of the new layout (a corner, a neighbor's picture):
        /// held, crops that showed a frame draw nothing new (the last frame stays) until released with their new rectangles, or 2 s after the
        /// last hold. Called by a backend the moment its press reached Discord (not at the click: a parked Discord's press takes 0.3–0.6 s to
        /// land, the picture kept moving meanwhile).</summary>
        public static void HoldAll(bool on)
        {
            var until = on ? Stopwatch.GetTimestamp() + 2 * Stopwatch.Frequency : 0;
            lock (Gate) foreach (var s in Sources.Values) s.HeldUntil = until;
        }

        /// <summary>A crop on a window (`monitor` false) or a monitor handle; the session starts on the thread pool (the first borderless-access
        /// request can block). Null when this Windows has no capture.</summary>
        public static Crop Open(IntPtr handle, bool monitor, Rectangle rect, int width, int fps, bool gpu = false)
        {
            if (handle == IntPtr.Zero || !IsSupported) return null;
            var c = new Crop { Rect = rect, Width = width, Fps = fps, Gpu = gpu && GpuAvailable };
            lock (Gate)
            {
                if (!Sources.TryGetValue(handle, out var s) || s.Dead) { s = new Source(handle, monitor); Sources[handle] = s; var start = s; Task.Run(() => start.Start()); }
                c.Owner = s; s.Crops.Add(c); s.Rate();
            }
            return c;
        }

        internal sealed class Source
        {
            public readonly IntPtr Handle; public readonly bool Monitor; public readonly List<Crop> Crops = new List<Crop>(); public bool Dead; public long HeldUntil;
            private Direct3D11CaptureFramePool _pool; private GraphicsCaptureSession _session; private SizeInt32 _size;
            /// <summary>The source sits on an HDR monitor: captured as scRGB float, mapped to SDR by `White` (LiveCapture.Hdr).</summary>
            public bool HdrOn; public float White = 1f; private DirectXPixelFormat _fmt = DirectXPixelFormat.B8G8R8A8UIntNormalized;
            public Source(IntPtr h, bool monitor) { Handle = h; Monitor = monitor; }

            public void Start()
            {
                GraphicsCaptureItem item = null;
                try { item = CreateItem(Handle, Monitor); } catch (Exception e) { Log?.Invoke($"[capture] item {Handle}: {e.Message}"); }
                if (item == null || item.Size.Width <= 0) { lock (Gate) Kill(); return; }
                if (!Monitor) WgcOptions.Borderless();   // outside Gate: the access request can wait up to 2 s
                lock (Gate)
                {
                    if (Dead || Crops.Count == 0) { Kill(); return; }
                    try
                    {
                        EnsureDevice(); _size = item.Size;
                        HdrOn = Hdr.Of(Monitor ? Handle : Hdr.MonitorOf(Handle), out White);
                        _fmt = HdrOn ? DirectXPixelFormat.R16G16B16A16Float : DirectXPixelFormat.B8G8R8A8UIntNormalized;
                        if (HdrOn) Log?.Invoke($"[capture] {Handle}: HDR monitor, SDR white {White:0.##}");
                        _pool = Direct3D11CaptureFramePool.CreateFreeThreaded(_winrt, _fmt, 2, _size);
                        _session = _pool.CreateCaptureSession(item);
                        WgcOptions.NoCursor(_session); WgcOptions.NoBorder(_session); Rate();
                        item.Closed += (s, a) => { lock (Gate) Kill(); };
                        _pool.FrameArrived += OnFrame; _session.StartCapture();
                    }
                    catch (Exception e) { Log?.Invoke($"[capture] start {Handle}: {e.Message}"); Kill(); }
                }
            }

            /// <summary>The producer's rate = the fastest crop's (Windows 11 MinUpdateInterval; older systems capture at the source's rate).</summary>
            public void Rate() { if (_session != null && Crops.Count > 0) WgcOptions.MinInterval(_session, TimeSpan.FromTicks(Crops.Min(c => c.Interval) * TimeSpan.TicksPerSecond / Stopwatch.Frequency)); }

            public void Remove(Crop c)
            {
                lock (Gate) { if (!Crops.Remove(c)) return; Release(c); if (Crops.Count == 0) Kill(); else Rate(); }
            }

            private void OnFrame(Direct3D11CaptureFramePool pool, object _)
            {
                lock (Gate)
                {
                    Direct3D11CaptureFrame f = null;
                    try
                    {
                        if (Dead) return;   // a frame event queued before Kill closed the pool
                        f = pool.TryGetNextFrame(); if (f == null) return;
                        if (f.ContentSize.Width != _size.Width || f.ContentSize.Height != _size.Height)
                        { _size = f.ContentSize; pool.Recreate(_winrt, _fmt, 2, _size); return; }   // frames follow a resize only after the pool does
                        Interlocked.Increment(ref Delivered);
                        var now = Stopwatch.GetTimestamp(); var due = Crops.Where(c => now - c.Last >= c.Interval).ToList(); if (due.Count == 0) return;
                        var iid = TextureIid;
                        using (var tex = new D3D11.Texture2D(((IDirect3DDxgiInterfaceAccess)(object)f.Surface).GetInterface(ref iid)))
                        {
                            var d = tex.Description; Point origin; double scale; Rectangle client;
                            if (Monitor) { var m = MonitorRect(Handle); origin = m.Location; scale = m.Width > 0 ? (double)d.Width / m.Width : 0; client = m; }
                            else if (!Measure(Handle, out client, out var frame, out var outer) || !Mapping(d.Width, d.Height, frame, outer, out origin, out scale)) return;
                            foreach (var c in due)
                            {
                                c.Last = now;
                                if (c.Drew && now < Interlocked.Read(ref HeldUntil)) continue;
                                var rel = c.Rect; var corner = Monitor ? client.Location : WindowCorner(Handle);
                                var screen = rel.IsEmpty ? client : new Rectangle(corner.X + rel.X, corner.Y + rel.Y, rel.Width, rel.Height);
                                var src = Project(screen, origin, scale, d.Width, d.Height);
                                if (src.IsEmpty) continue;
                                var t0 = Stopwatch.GetTimestamp(); if (c.Gpu) Draw(tex, src, rel, d.Format, c, HdrOn, White); else Read(tex, src, d.Format, c); c.Drew = true;
                                Interlocked.Increment(ref ReadBack); Interlocked.Add(ref ReadTicks, Stopwatch.GetTimestamp() - t0);
                            }
                        }
                    }
                    catch (SharpDX.SharpDXException e) when (e.ResultCode == DXGI.ResultCode.DeviceRemoved || e.ResultCode == DXGI.ResultCode.DeviceReset)
                    { Log?.Invoke("[capture] device lost: " + e.Message); ResetDevice(); }
                    catch (Exception e) { Log?.Invoke($"[capture] frame {Handle}: {e.Message}"); }
                    finally { f?.Dispose(); }
                }
            }

            /// <summary>The crop's region → its mip level → staging → a pooled frame. Level 0 copies straight into staging (no region texture).</summary>
            private void Read(D3D11.Texture2D tex, Rectangle src, DXGI.Format fmt, Crop c)
            {
                var want = c.Width; var level = 0;
                while (want > 0 && src.Width >> (level + 1) >= want && src.Height >> (level + 1) >= 16) level++;
                int w = Math.Max(1, src.Width >> level), h = Math.Max(1, src.Height >> level);
                if (c.Staging == null || c.Level != level || c.Staging.Description.Width != w || c.Staging.Description.Height != h || c.Staging.Description.Format != fmt
                    || level > 0 && (c.Region.Description.Width != src.Width || c.Region.Description.Height != src.Height))
                {
                    Release(c); c.Level = level;
                    if (level > 0)
                    {
                        c.Region = new D3D11.Texture2D(_device, new D3D11.Texture2DDescription { Width = src.Width, Height = src.Height, MipLevels = level + 1, ArraySize = 1, Format = fmt,
                            SampleDescription = new DXGI.SampleDescription(1, 0), Usage = D3D11.ResourceUsage.Default,
                            BindFlags = D3D11.BindFlags.ShaderResource | D3D11.BindFlags.RenderTarget, OptionFlags = D3D11.ResourceOptionFlags.GenerateMipMaps });
                        c.View = new D3D11.ShaderResourceView(_device, c.Region);
                    }
                    c.Staging = new D3D11.Texture2D(_device, new D3D11.Texture2DDescription { Width = w, Height = h, MipLevels = 1, ArraySize = 1, Format = fmt,
                        SampleDescription = new DXGI.SampleDescription(1, 0), Usage = D3D11.ResourceUsage.Staging, CpuAccessFlags = D3D11.CpuAccessFlags.Read });
                }
                var ctx = _device.ImmediateContext; var box = new D3D11.ResourceRegion(src.Left, src.Top, 0, src.Right, src.Bottom, 1);
                if (level == 0) ctx.CopySubresourceRegion(tex, 0, box, c.Staging, 0);
                else { ctx.CopySubresourceRegion(tex, 0, box, c.Region, 0); ctx.GenerateMips(c.View); ctx.CopySubresourceRegion(c.Region, level, null, c.Staging, 0); }
                var fr = Interlocked.Exchange(ref c.Spare, null) ?? Interlocked.Exchange(ref c.Latest, null);   // the consumer's returned frame, else the one it never took
                if (fr == null || fr.Bgra.Length != w * h * 4) fr = new Frame { Bgra = new byte[w * h * 4] };
                fr.Width = w; fr.Height = h;
                var map = ctx.MapSubresource(c.Staging, 0, D3D11.MapMode.Read, D3D11.MapFlags.None);
                try
                {
                    if (HdrOn) for (var y = 0; y < h; y++) Hdr.Row(map.DataPointer + y * map.RowPitch, w, White, fr.Bgra, y * w * 4);   // scRGB half floats, 8 bytes a pixel
                    else if (map.RowPitch == w * 4) Marshal.Copy(map.DataPointer, fr.Bgra, 0, w * h * 4);
                    else for (var y = 0; y < h; y++) Marshal.Copy(map.DataPointer + y * map.RowPitch, fr.Bgra, y * w * 4, w * 4);
                }
                finally { ctx.UnmapSubresource(c.Staging, 0); }
                var old = Interlocked.Exchange(ref c.Latest, fr); if (old != null) Interlocked.CompareExchange(ref c.Spare, old, null);
            }

            private static void Release(Crop c)
            {
                c.View?.Dispose(); c.Region?.Dispose(); c.Staging?.Dispose(); c.View = null; c.Region = null; c.Staging = null;
                lock (c) { c.Out?.Dispose(); c.Out = null; }
            }
            /// <summary>Under Gate.</summary>
            public void Kill()
            {
                Dead = true; foreach (var c in Crops) Release(c);
                try { if (_pool != null) _pool.FrameArrived -= OnFrame; _session?.Dispose(); _pool?.Dispose(); } catch { }
                _session = null; _pool = null;
                if (Sources.TryGetValue(Handle, out var s) && s == this) Sources.Remove(Handle);
            }
        }

        private static Point WindowCorner(IntPtr h) => Measure(h, out _, out _, out var outer) ? outer.Location : Point.Empty;

        private static void EnsureDevice()
        {
            if (_device != null) return;
            _device = new D3D11.Device(SharpDX.Direct3D.DriverType.Hardware, D3D11.DeviceCreationFlags.BgraSupport);   // BGRA: WGC interop, mip render targets
            using (var dxgi = _device.QueryInterface<DXGI.Device>())
            {
                Marshal.ThrowExceptionForHR(CreateDirect3D11DeviceFromDXGIDevice(dxgi.NativePointer, out var insp));
                try { _winrt = (WinRtDevice)Marshal.GetObjectForIUnknown(insp); } finally { Marshal.Release(insp); }
            }
        }
        /// <summary>Under Gate: every session dies with the device; consumers reopen (a crop's frames just stop until then).</summary>
        private static void ResetDevice()
        {
            foreach (var s in Sources.Values.ToList()) s.Kill();
            try { _vs?.Dispose(); _ps?.Dispose(); _sampler?.Dispose(); _cb?.Dispose(); _fence?.Dispose(); _device?.Dispose(); } catch { }
            _vs = null; _ps = null; _sampler = null; _cb = null; _fence = null;
            _device = null; _winrt = null;
        }

        private static GraphicsCaptureItem CreateItem(IntPtr h, bool monitor)
        {
            var interop = (IGraphicsCaptureItemInterop)System.Runtime.InteropServices.WindowsRuntime.WindowsRuntimeMarshal.GetActivationFactory(typeof(GraphicsCaptureItem));
            var iid = ItemIid; var p = monitor ? interop.CreateForMonitor(h, ref iid) : interop.CreateForWindow(h, ref iid);
            try { return (GraphicsCaptureItem)Marshal.GetObjectForIUnknown(p); } finally { Marshal.Release(p); }
        }

        [ComImport, Guid("3628E81B-3CAC-4C60-B7F4-23CE0E0C3356"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface IGraphicsCaptureItemInterop { IntPtr CreateForWindow([In] IntPtr window, [In] ref Guid iid); IntPtr CreateForMonitor([In] IntPtr monitor, [In] ref Guid iid); }
        [ComImport, Guid("A9B3D012-3DF2-4EE3-B8D1-8695F457D3C1"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface IDirect3DDxgiInterfaceAccess { IntPtr GetInterface([In] ref Guid iid); }
        private static readonly Guid TextureIid = new Guid("6F15AAF2-D208-4E89-9AB4-489535D34F9C"), ItemIid = new Guid("79C3F95B-31F7-4EC2-A464-632EF5D30760");
        [DllImport("d3d11.dll")] private static extern int CreateDirect3D11DeviceFromDXGIDevice(IntPtr dxgiDevice, out IntPtr graphicsDevice);
    }
}

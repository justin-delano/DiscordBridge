using System;
using System.Collections.Generic;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace DiscordBridge
{
    public static partial class BridgeElements
    {
        /// <summary>
        /// Live pixels: `db:BridgeElements.LiveSource="{Binding}"` on an Image, the value an <see cref="ILive"/> item or a <see cref="LiveTarget"/>
        /// (share picker thumbnails, video feeds). Captured (<see cref="LiveCapture"/>) at the element's own pixel width while it is visible, inside
        /// its scroll viewer's viewport and `AnimationsPaused` is false; one WriteableBitmap per element, written once per WPF frame when a new
        /// capture frame is there (PlayniteAchievements' ToastLiveBackdrop). Stopped, the last frame stays.
        /// </summary>
        public static readonly DependencyProperty LiveSourceProperty = DependencyProperty.RegisterAttached("LiveSource", typeof(object), typeof(BridgeElements), new PropertyMetadata(null, OnLive));
        public static object GetLiveSource(DependencyObject d) => d.GetValue(LiveSourceProperty);
        public static void SetLiveSource(DependencyObject d, object v) => d.SetValue(LiveSourceProperty, v);

        private sealed class LiveState { public LiveTarget Target; public LiveCapture.Crop Crop; public WriteableBitmap Bitmap; public bool Hooked; public int Width;
            /// <summary>The GPU path: WPF composes `Back`, a D3D9 surface each new frame is copied into on the GPU.</summary>
            public D3DImage D3d; public SharpDX.Direct3D9.Surface Back; }
        private static readonly DependencyProperty LiveStateProperty = DependencyProperty.RegisterAttached("LiveState", typeof(LiveState), typeof(BridgeElements));
        private static readonly List<WeakReference> Lives = new List<WeakReference>();
        private static readonly List<Image> Running = new List<Image>();

        private static void OnLive(DependencyObject d, DependencyPropertyChangedEventArgs e)
        {
            if (!(d is Image img)) return;
            var st = (LiveState)img.GetValue(LiveStateProperty);
            if (st == null) { st = new LiveState(); img.SetValue(LiveStateProperty, st); }
            var t = (e.NewValue as ILive)?.Live ?? e.NewValue as LiveTarget;
            if (st.Crop != null && t != null && st.Target != null && t.Handle == st.Target.Handle && t.IsMonitor == st.Target.IsMonitor && !Same(st.Target, t))
            {   // the same window, another rectangle (Discord re-laid out the call): the running crop moves, the picture keeps going
                st.Target = t; st.Crop.Rect = t.Width > 0 ? new System.Drawing.Rectangle(t.X, t.Y, t.Width, t.Height) : System.Drawing.Rectangle.Empty;
            }
            if (!Same(st.Target, t)) { StopLive(img, st); st.Target = t; st.Bitmap = null; st.D3d = null; st.Back?.Dispose(); st.Back = null; img.Source = null; }
            if (!st.Hooked)
            {
                st.Hooked = true; Lives.Add(new WeakReference(img));
                img.IsVisibleChanged += (s, a) => ApplyLive(img); img.Loaded += (s, a) => { Watch(img); ApplyLive(img); };
                img.Unloaded += (s, a) => ApplyLive(img); img.SizeChanged += (s, a) => ApplyLive(img);
            }
            ApplyLive(img);
        }
        private static bool Same(LiveTarget a, LiveTarget b) =>
            a == null ? b == null : b != null && a.Handle == b.Handle && a.IsMonitor == b.IsMonitor && a.X == b.X && a.Y == b.Y && a.Width == b.Width && a.Height == b.Height;

        /// <summary>Every live element re-checked (pause changes, scrolls).</summary>
        private static void ApplyLives()
        {
            Lives.RemoveAll(w => !w.IsAlive);
            foreach (var w in Lives.ToArray()) if (w.Target is Image img) { if (img.CheckAccess()) ApplyLive(img); else img.Dispatcher.BeginInvoke((Action)(() => ApplyLive(img))); }
        }

        private static void ApplyLive(Image img)
        {
            var st = (LiveState)img.GetValue(LiveStateProperty); if (st == null) return;
            var dip = DrawnWidth(img);
            var run = st.Target != null && img.IsLoaded && img.IsVisible && !_paused && InView(img) && dip > 0;
            if (!run) { StopLive(img, st); return; }
            var px = (int)Math.Ceiling(dip * (PresentationSource.FromVisual(img)?.CompositionTarget?.TransformToDevice.M11 ?? 1));
            if (st.Crop != null && Math.Abs(px - st.Width) < 2) return;
            st.Width = px; var t = st.Target;
            if (st.Crop != null) { st.Crop.Width = px; return; }
            st.Crop = LiveCapture.Open(t.Handle, t.IsMonitor, t.Width > 0 ? new System.Drawing.Rectangle(t.X, t.Y, t.Width, t.Height) : System.Drawing.Rectangle.Empty, px, t.Fps, gpu: (RenderCapability.Tier >> 16) >= 2);   // tier 2 = full hardware rendering (not RDP / software)
            if (st.Crop == null) return;
            if (Running.Count == 0) CompositionTarget.Rendering += DrawLive;
            Running.Add(img);
        }
        /// <summary>The width the frames will be drawn at: an Image without a Source arranges to 0 whatever its Width, so before the first frame its
        /// own Width, else the room its parent gives it (a tile's 16:9 box).</summary>
        private static double DrawnWidth(Image img)
        {
            if (img.ActualWidth > 0) return img.ActualWidth;
            if (!double.IsNaN(img.Width) && img.Width > 0) return img.Width;
            var slot = System.Windows.Controls.Primitives.LayoutInformation.GetLayoutSlot(img).Width - img.Margin.Left - img.Margin.Right;
            return double.IsInfinity(slot) || double.IsNaN(slot) ? 0 : Math.Min(slot, double.IsInfinity(img.MaxWidth) ? slot : img.MaxWidth);
        }
        private static void StopLive(Image img, LiveState st)
        {
            if (st.Crop == null) return;
            st.Crop.Dispose(); st.Crop = null;
            Running.Remove(img); if (Running.Count == 0) CompositionTarget.Rendering -= DrawLive;
        }

        /// <summary>The GPU path: the newest frame copied into the back buffer the D3DImage composes (GPU only; the UI thread queues the copy).</summary>
        private static void DrawSurface(Image img, LiveState st)
        {
            if (!st.Crop.HasNewSurface) return;
            if (st.D3d == null)
            {
                st.D3d = new D3DImage(); var d3d = st.D3d;
                d3d.IsFrontBufferAvailableChanged += (s, a) => { if (d3d.IsFrontBufferAvailable) { st.Back?.Dispose(); st.Back = null; } };   // a lost device (lock screen, driver reset): set again on the next frame
                img.Source = d3d;
            }
            if (!st.D3d.IsFrontBufferAvailable) return;
            var t0 = System.Diagnostics.Stopwatch.GetTimestamp(); int w = 0, h = 0;
            st.D3d.Lock();
            try
            {
                var copied = st.Crop.CopyNewest((cw, ch) =>
                {
                    if (st.Back == null || st.Back.Description.Width != cw || st.Back.Description.Height != ch)
                    {
                        st.Back?.Dispose();
                        st.Back = SharpDX.Direct3D9.Surface.CreateRenderTarget(LiveCapture.Device9, cw, ch, SharpDX.Direct3D9.Format.A8R8G8B8, SharpDX.Direct3D9.MultisampleType.None, 0, false);
                        st.D3d.SetBackBuffer(D3DResourceType.IDirect3DSurface9, st.Back.NativePointer);
                    }
                    w = cw; h = ch; return st.Back;
                });
                if (copied) { st.D3d.AddDirtyRect(new Int32Rect(0, 0, w, h)); LiveDrawn++; LiveDrawTicks += System.Diagnostics.Stopwatch.GetTimestamp() - t0; }
            }
            finally { st.D3d.Unlock(); }
        }

        /// <summary>Frames written into live images since start, and the ticks WritePixels took (UI thread).</summary>
        public static long LiveDrawn, LiveDrawTicks;
        private static void DrawLive(object sender, EventArgs e)
        {
            foreach (var img in Running.ToArray())
            {
                var st = (LiveState)img.GetValue(LiveStateProperty); if (st?.Crop == null) continue;
                if (st.Crop.Gpu) { DrawSurface(img, st); continue; }
                var f = st.Crop.TakeLatest(); if (f == null) continue;
                try
                {
                    var t0 = System.Diagnostics.Stopwatch.GetTimestamp();
                    if (st.Bitmap == null || st.Bitmap.PixelWidth != f.Width || st.Bitmap.PixelHeight != f.Height)
                    { st.Bitmap = new WriteableBitmap(f.Width, f.Height, 96, 96, PixelFormats.Bgr32, null); img.Source = st.Bitmap; }
                    st.Bitmap.WritePixels(new Int32Rect(0, 0, f.Width, f.Height), f.Bgra, f.Width * 4, 0);
                    LiveDrawn++; LiveDrawTicks += System.Diagnostics.Stopwatch.GetTimestamp() - t0;
                }
                finally { st.Crop?.Return(f); }
            }
        }
    }
}

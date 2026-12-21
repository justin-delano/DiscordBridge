using System;
using System.Drawing;
using System.Runtime.InteropServices;
using System.Threading;
using D3D11 = SharpDX.Direct3D11;
using D3D9 = SharpDX.Direct3D9;
using DXGI = SharpDX.DXGI;

namespace DiscordBridge
{
    /// <summary>
    /// The zero-copy path: a crop is drawn on the GPU straight into D3D9Ex textures shared with the capture's D3D11 device, at exactly the size
    /// it is shown (a shader samples the crop's mip chain trilinearly: sharp when shrunk, smooth when grown), and WPF composes them through a
    /// D3DImage. No readback, no WritePixels, no second upload. Three shared textures per crop: the one the view showed last and up to two
    /// waiting (the view takes the oldest: paced) — the producer never writes what WPF may still read.
    /// </summary>
    public sealed partial class LiveCapture
    {
        private static D3D9.Direct3DEx _d3d9; private static D3D9.DeviceEx _dev9; private static bool _gpuFailed;
        private static D3D11.VertexShader _vs; private static D3D11.PixelShader _ps; private static D3D11.SamplerState _sampler;

        /// <summary>The D3D9Ex device WPF's D3DImage composes from (created once; null when this machine cannot: software rendering, RDP).</summary>
        public static bool GpuAvailable
        {
            get
            {
                lock (Gate)
                {
                    if (_dev9 != null || _gpuFailed) return _dev9 != null;
                    try
                    {
                        _d3d9 = new D3D9.Direct3DEx();
                        var pp = new D3D9.PresentParameters { Windowed = true, SwapEffect = D3D9.SwapEffect.Discard, DeviceWindowHandle = GetDesktopWindow(), PresentationInterval = D3D9.PresentInterval.Immediate, BackBufferWidth = 1, BackBufferHeight = 1 };
                        _dev9 = new D3D9.DeviceEx(_d3d9, 0, D3D9.DeviceType.Hardware, IntPtr.Zero,
                            D3D9.CreateFlags.HardwareVertexProcessing | D3D9.CreateFlags.Multithreaded | D3D9.CreateFlags.FpuPreserve, pp);
                    }
                    catch (Exception e) { _gpuFailed = true; Log?.Invoke("[capture] no D3D9Ex device (bitmap path): " + e.Message); }
                    return _dev9 != null;
                }
            }
        }
        public static D3D9.DeviceEx Device9 => _dev9;

        /// <summary>A crop's three shared textures; the view copies the oldest waiting one with <see cref="Crop.CopyNewest"/>.</summary>
        internal sealed class GpuOut
        {
            public int W, H; public D3D9.Texture[] Tex9 = new D3D9.Texture[3]; public D3D9.Surface[] Surf9 = new D3D9.Surface[3];
            public D3D11.Texture2D[] Tex11 = new D3D11.Texture2D[3]; public D3D11.RenderTargetView[] Rtv = new D3D11.RenderTargetView[3];
            /// <summary>Drawn frames waiting, oldest first (≤ 2): the view takes the oldest each WPF frame, so two captures landing within one
            /// WPF frame both show (newest-only skipped ~1 in 6 at 50 fps); a third drops the oldest. Shown = the one the view copied last.</summary>
            public readonly System.Collections.Generic.List<int> Ready = new System.Collections.Generic.List<int>(); public int Shown = -1;
            public GpuOut(int w, int h)
            {
                W = w; H = h;
                for (var i = 0; i < 3; i++)
                {
                    var shared = IntPtr.Zero;
                    Tex9[i] = new D3D9.Texture(_dev9, w, h, 1, D3D9.Usage.RenderTarget, D3D9.Format.A8R8G8B8, D3D9.Pool.Default, ref shared);
                    Surf9[i] = Tex9[i].GetSurfaceLevel(0);
                    Tex11[i] = _device.OpenSharedResource<D3D11.Texture2D>(shared);
                    Rtv[i] = new D3D11.RenderTargetView(_device, Tex11[i]);
                }
            }
            public void Dispose() { for (var i = 0; i < 3; i++) { Rtv[i]?.Dispose(); Tex11[i]?.Dispose(); Surf9[i]?.Dispose(); Tex9[i]?.Dispose(); } }
        }

        private static void EnsureShaders()
        {
            if (_vs != null) return;
            // one triangle covering the target; alpha 1 (capture alpha means nothing). hdr: scRGB ÷ SDR white, the shoulder above 0.9, sRGB (LiveCapture.Hdr)
            const string hlsl = @"
Texture2D t : register(t0); SamplerState s : register(s0); cbuffer C : register(b0) { float hdr; float inv; float2 pad; };
struct V { float4 p : SV_Position; float2 uv : TEXCOORD0; };
V vs(uint id : SV_VertexID) { V o; float2 q = float2((id << 1) & 2, id & 2); o.p = float4(q * float2(2, -2) + float2(-1, 1), 0, 1); o.uv = q; return o; }
float4 ps(V i) : SV_Target {
  float3 c = t.Sample(s, i.uv).rgb;
  if (hdr > 0.5) {
    c = max(c * inv, 0);
    c = c <= 0.9 ? c : 0.9 + 0.1 * (1 - exp(-(c - 0.9) / 0.1));
    c = c <= 0.0031308 ? c * 12.92 : 1.055 * pow(c, 1 / 2.4) - 0.055;
  }
  return float4(c, 1); }";
            using (var v = SharpDX.D3DCompiler.ShaderBytecode.Compile(hlsl, "vs", "vs_4_0")) _vs = new D3D11.VertexShader(_device, v);
            using (var p = SharpDX.D3DCompiler.ShaderBytecode.Compile(hlsl, "ps", "ps_4_0")) _ps = new D3D11.PixelShader(_device, p);
            _sampler = new D3D11.SamplerState(_device, new D3D11.SamplerStateDescription
            {
                Filter = D3D11.Filter.MinMagMipLinear, AddressU = D3D11.TextureAddressMode.Clamp, AddressV = D3D11.TextureAddressMode.Clamp, AddressW = D3D11.TextureAddressMode.Clamp,
                MaximumLod = float.MaxValue, MaximumAnisotropy = 1, ComparisonFunction = D3D11.Comparison.Never
            });
            _cb = new D3D11.Buffer(_device, 16, D3D11.ResourceUsage.Default, D3D11.BindFlags.ConstantBuffer, D3D11.CpuAccessFlags.None, D3D11.ResourceOptionFlags.None, 0);
        }
        private static D3D11.Buffer _cb;

        /// <summary>Under Gate: the crop region → its mip chain (when shrunk) → drawn at the view's size into a free shared texture; done on the
        /// GPU before it is published (event query), so the view never composes a half-drawn frame.</summary>
        private static void Draw(D3D11.Texture2D tex, Rectangle src, Rectangle rel, DXGI.Format fmt, Crop c, bool hdr, float white)
        {
            EnsureShaders();
            int tw = c.Width > 0 ? c.Width : src.Width, th = Math.Max(1, (int)Math.Round((double)tw * src.Height / src.Width));
            var levels = 1; while (tw < src.Width >> (levels - 1) && src.Width >> levels >= 1) levels++;
            if (c.Region == null || c.Region.Description.Width != src.Width || c.Region.Description.Height != src.Height || c.Region.Description.MipLevels != levels || c.Region.Description.Format != fmt)
            {
                c.View?.Dispose(); c.Region?.Dispose();
                c.Region = new D3D11.Texture2D(_device, new D3D11.Texture2DDescription { Width = src.Width, Height = src.Height, MipLevels = levels, ArraySize = 1, Format = fmt,
                    SampleDescription = new DXGI.SampleDescription(1, 0), Usage = D3D11.ResourceUsage.Default,
                    BindFlags = D3D11.BindFlags.ShaderResource | D3D11.BindFlags.RenderTarget, OptionFlags = levels > 1 ? D3D11.ResourceOptionFlags.GenerateMipMaps : D3D11.ResourceOptionFlags.None });
                c.View = new D3D11.ShaderResourceView(_device, c.Region);
            }
            if (c.Out == null || c.Out.W != tw || c.Out.H != th) lock (c) { c.Out?.Dispose(); c.Out = new GpuOut(tw, th); }
            int i; lock (c) { i = 0; while (i < 3 && (i == c.Out.Shown || c.Out.Ready.Contains(i))) i++; if (i == 3) { i = c.Out.Ready[0]; c.Out.Ready.RemoveAt(0); } }

            var ctx = _device.ImmediateContext;
            ctx.CopySubresourceRegion(tex, 0, new D3D11.ResourceRegion(src.Left, src.Top, 0, src.Right, src.Bottom, 1), c.Region, 0);
            if (levels > 1) ctx.GenerateMips(c.View);
            ctx.OutputMerger.SetRenderTargets(c.Out.Rtv[i]);
            ctx.Rasterizer.SetViewport(0, 0, tw, th);
            ctx.InputAssembler.InputLayout = null; ctx.InputAssembler.PrimitiveTopology = SharpDX.Direct3D.PrimitiveTopology.TriangleList;
            ctx.UpdateSubresource(new[] { hdr ? 1f : 0f, 1f / Math.Max(0.001f, white), 0f, 0f }, _cb);
            ctx.VertexShader.Set(_vs); ctx.PixelShader.Set(_ps); ctx.PixelShader.SetShaderResource(0, c.View); ctx.PixelShader.SetSampler(0, _sampler); ctx.PixelShader.SetConstantBuffer(0, _cb);
            ctx.Draw(3, 0);
            ctx.PixelShader.SetShaderResource(0, null); ctx.OutputMerger.SetRenderTargets((D3D11.RenderTargetView)null);
            WaitGpu(ctx);
            lock (c) if (c.Rect == rel) c.Out.Ready.Add(i);   // moved meanwhile: a frame of the old place is never shown
        }

        /// <summary>How draws wait for the GPU: fence | query (diagnostics).</summary>
        public static string GpuWait => _fence != null ? "fence" : _noFence ? "query" : "-";
        private static D3D11.Fence _fence; private static long _fenceValue; private static readonly AutoResetEvent FenceDone = new AutoResetEvent(false); private static bool _noFence;
        /// <summary>Until the GPU finished what was queued (≤ 50 ms): a D3D11.4 fence signals an event (Windows 10 1703+; no CPU while waiting);
        /// older systems poll an event query with short spins.</summary>
        private static void WaitGpu(D3D11.DeviceContext ctx)
        {
            if (_fence == null && !_noFence)
            {
                try { using (var d5 = _device.QueryInterface<D3D11.Device5>()) _fence = new D3D11.Fence(d5, 0, D3D11.FenceFlags.None); }
                catch { _noFence = true; }
            }
            if (_fence != null)
            {
                try
                {
                    using (var c4 = ctx.QueryInterface<D3D11.DeviceContext4>()) c4.Signal(_fence, ++_fenceValue);
                    _fence.SetEventOnCompletion(_fenceValue, FenceDone.SafeWaitHandle.DangerousGetHandle());
                    ctx.Flush(); FenceDone.WaitOne(50); return;
                }
                catch { _fence.Dispose(); _fence = null; _noFence = true; }
            }
            using (var q = new D3D11.Query(_device, new D3D11.QueryDescription { Type = D3D11.QueryType.Event }))
            {
                ctx.End(q); ctx.Flush();
                for (var spins = 0; !ctx.IsDataAvailable(q) && spins < 2000; spins++) Thread.SpinWait(50);
            }
        }

        [DllImport("user32.dll")] private static extern IntPtr GetDesktopWindow();
    }
}

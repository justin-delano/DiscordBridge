using System;
using System.Collections.Generic;
using System.IO;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace DiscordBridge
{
    /// <summary>
    /// Animated PNG (Discord's APNG stickers; WIC's PNG codec reads only the default image). Chunks: `acTL` (frame count), per frame `fcTL`
    /// (size, offset, delay, dispose, blend) then its data (`IDAT` for a first frame that is the default image, else `fdAT` = sequence number +
    /// IDAT data). Each frame is decoded by WIC as a PNG of its own (the IHDR with the frame's size, the palette/transparency chunks, its data) and
    /// composed over the canvas: blend 0 = replace, 1 = over; dispose 0 = keep, 1 = clear, 2 = restore the canvas as it was before the frame.
    /// </summary>
    internal static class Apng
    {
        private static readonly byte[] Signature = { 137, 80, 78, 71, 13, 10, 26, 10 };

        internal static bool Is(byte[] b)
        {
            if (b == null || b.Length < 16) return false;
            for (var i = 0; i < 8; i++) if (b[i] != Signature[i]) return false;
            foreach (var c in Chunks(b)) { if (c.type == "acTL") return true; if (c.type == "IDAT") return false; }
            return false;
        }

        private sealed class Frame { public int W, H, X, Y, Dispose, Blend; public double Delay; public List<byte[]> Data = new List<byte[]>(); }

        /// <summary>Composed frames `width` px wide (0 = own size); null when there are fewer than two.</summary>
        internal static AnimatedImage.Clip Decode(byte[] bytes, int width)
        {
            byte[] ihdr = null; var extra = new List<(string type, byte[] data)>(); var frames = new List<Frame>(); Frame cur = null;
            foreach (var c in Chunks(bytes))
            {
                switch (c.type)
                {
                    case "IHDR": ihdr = c.data; break;
                    case "PLTE": case "tRNS": case "gAMA": case "cHRM": case "sRGB": case "iCCP": if (frames.Count == 0) extra.Add(c); break;
                    case "fcTL":
                        if (c.data.Length < 26) return null;
                        cur = new Frame { W = Be(c.data, 4), H = Be(c.data, 8), X = Be(c.data, 12), Y = Be(c.data, 16), Dispose = c.data[24], Blend = c.data[25] };
                        int num = (c.data[20] << 8) | c.data[21], den = (c.data[22] << 8) | c.data[23];
                        cur.Delay = num / (double)(den == 0 ? 100 : den);
                        frames.Add(cur); break;
                    case "IDAT": if (cur != null) cur.Data.Add(c.data); break;   // IDAT before any fcTL: a default image outside the animation
                    case "fdAT": if (cur != null && c.data.Length > 4) { var d = new byte[c.data.Length - 4]; Buffer.BlockCopy(c.data, 4, d, 0, d.Length); cur.Data.Add(d); } break;
                }
            }
            frames.RemoveAll(f => f.Data.Count == 0 || f.W <= 0 || f.H <= 0);
            if (ihdr == null || frames.Count < 2) return null;
            int cw = Be(ihdr, 0), ch = Be(ihdr, 4); if (cw <= 0 || ch <= 0) return null;
            var n = Math.Min(frames.Count, AnimatedImage.MaxFrames);
            var scale = width > 0 && width < cw ? width / (double)cw : 1.0;
            int tw = Math.Max(1, (int)Math.Round(cw * scale)), th = Math.Max(1, (int)Math.Round(ch * scale));
            if ((long)tw * th * 4 * n > AnimatedImage.MaxBytes) { BridgeLog.Instance.Warn("[image] apng: " + n + " frames of " + cw + "×" + ch + " exceed the budget: still"); return null; }
            var clip = new AnimatedImage.Clip { Frames = new BitmapSource[n], Delays = new TimeSpan[n], Bytes = (long)tw * th * 4 * n };
            var canvas = new byte[cw * ch * 4];
            for (var i = 0; i < n; i++)
            {
                var f = frames[i];
                var dispose = i == 0 && f.Dispose == 2 ? 1 : f.Dispose;   // the spec: a first frame's "previous" is "background"
                var before = dispose == 2 ? (byte[])canvas.Clone() : null;
                var px = Pixels(ihdr, extra, f);
                if (px != null) Compose(canvas, cw, ch, px, f);
                clip.Frames[i] = AnimatedImage.Snapshot(canvas, cw, ch, cw * 4, scale);
                clip.Delays[i] = TimeSpan.FromTicks((long)Math.Round((f.Delay < 0.01 ? 0.1 : f.Delay) * TimeSpan.TicksPerSecond));   // 0 delay plays at 100 ms, like browsers
                if (dispose == 1) for (var y = f.Y; y < Math.Min(ch, f.Y + f.H); y++) Array.Clear(canvas, (y * cw + f.X) * 4, Math.Max(0, Math.Min(f.W, cw - f.X)) * 4);
                else if (before != null) canvas = before;
            }
            return AnimatedImage.Finish(clip);
        }

        /// <summary>The frame's straight-alpha BGRA pixels, decoded by WIC as a PNG of its own.</summary>
        private static byte[] Pixels(byte[] ihdr, List<(string type, byte[] data)> extra, Frame f)
        {
            using (var ms = new MemoryStream())
            {
                ms.Write(Signature, 0, 8);
                var h = (byte[])ihdr.Clone(); Put(h, 0, f.W); Put(h, 4, f.H); Write(ms, "IHDR", h);
                foreach (var c in extra) Write(ms, c.type, c.data);
                foreach (var d in f.Data) Write(ms, "IDAT", d);
                Write(ms, "IEND", new byte[0]);
                ms.Position = 0;
                try
                {
                    var dec = new PngBitmapDecoder(ms, BitmapCreateOptions.PreservePixelFormat, BitmapCacheOption.OnLoad);
                    var conv = new FormatConvertedBitmap(dec.Frames[0], PixelFormats.Bgra32, null, 0);
                    var px = new byte[f.W * f.H * 4]; conv.CopyPixels(px, f.W * 4, 0); return px;
                }
                catch (Exception) { return null; }
            }
        }

        private static void Compose(byte[] canvas, int cw, int ch, byte[] px, Frame f)
        {
            for (var y = 0; y < f.H; y++)
            {
                var cy = f.Y + y; if (cy < 0 || cy >= ch) continue;
                for (var x = 0; x < f.W; x++)
                {
                    var cx = f.X + x; if (cx < 0 || cx >= cw) continue;
                    int s = (y * f.W + x) * 4, d = (cy * cw + cx) * 4;
                    if (f.Blend == 0) { Buffer.BlockCopy(px, s, canvas, d, 4); continue; }
                    int sa = px[s + 3]; if (sa == 0) continue;
                    if (sa == 255) { Buffer.BlockCopy(px, s, canvas, d, 4); continue; }
                    // straight alpha "over"
                    int da = canvas[d + 3], oa = sa + da * (255 - sa) / 255; if (oa == 0) continue;
                    for (var k = 0; k < 3; k++) canvas[d + k] = (byte)((px[s + k] * sa + canvas[d + k] * da * (255 - sa) / 255) / oa);
                    canvas[d + 3] = (byte)oa;
                }
            }
        }

        private static IEnumerable<(string type, byte[] data)> Chunks(byte[] b)
        {
            var at = 8;
            while (at + 8 <= b.Length)
            {
                var len = Be(b, at); var type = System.Text.Encoding.ASCII.GetString(b, at + 4, 4);
                if (len < 0 || at + 12 + len > b.Length) yield break;
                var data = new byte[len]; Buffer.BlockCopy(b, at + 8, data, 0, len);
                yield return (type, data);
                if (type == "IEND") yield break;
                at += 12 + len;
            }
        }

        private static int Be(byte[] b, int at) => (b[at] << 24) | (b[at + 1] << 16) | (b[at + 2] << 8) | b[at + 3];
        private static void Put(byte[] b, int at, int v) { b[at] = (byte)(v >> 24); b[at + 1] = (byte)(v >> 16); b[at + 2] = (byte)(v >> 8); b[at + 3] = (byte)v; }

        private static void Write(Stream s, string type, byte[] data)
        {
            var len = new byte[4]; Put(len, 0, data.Length); s.Write(len, 0, 4);
            var t = System.Text.Encoding.ASCII.GetBytes(type); s.Write(t, 0, 4); s.Write(data, 0, data.Length);
            var crc = Crc(Crc(0xFFFFFFFFu, t), data) ^ 0xFFFFFFFFu;
            var c = new byte[4]; Put(c, 0, (int)crc); s.Write(c, 0, 4);
        }

        private static readonly uint[] Table = MakeTable();
        private static uint[] MakeTable()
        {
            var t = new uint[256];
            for (uint n = 0; n < 256; n++) { var c = n; for (var k = 0; k < 8; k++) c = (c & 1) != 0 ? 0xEDB88320u ^ (c >> 1) : c >> 1; t[n] = c; }
            return t;
        }
        private static uint Crc(uint c, byte[] data) { foreach (var b in data) c = Table[(c ^ b) & 0xFF] ^ (c >> 8); return c; }
    }
}

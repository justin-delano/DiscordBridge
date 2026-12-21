using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Cache;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Imaging;

namespace DiscordBridge
{
    /// <summary>
    /// Animated GIF / WebP / APNG (`Apng`) / Lottie (`Lottie`) → frames composed once, frozen, shared by every element showing the same URL at the same width (`BridgeElements.AnimatedSource`).
    /// GIF frames are sub-rectangles (`/imgdesc/Left|Top`) drawn over the canvas with their disposal; Windows' WebP codec hands out whole composed
    /// frames with `/ANMF/FrameDuration` (ms). One frame, more than `MaxFrames`, or more than `MaxBytes` of pixels → null: the static image stays.
    /// </summary>
    internal static class AnimatedImage
    {
        internal const int MaxFrames = 200;
        internal const long MaxBytes = 48L << 20, CacheBytes = 96L << 20;   // Playnite is x86: 192 MB of frames plus their copies took it past 700 MB
        /// <summary>Decodes at once: every cell of a GIF grid shown together started its own (~15), each allocating all its frames.</summary>
        private static readonly System.Threading.SemaphoreSlim Decoders = new System.Threading.SemaphoreSlim(2);
        internal sealed class Clip
        {
            public BitmapSource[] Frames; public TimeSpan[] Delays; public long Bytes;
            public ObjectAnimationUsingKeyFrames Animation;
        }

        /// <summary>Composed frames of an animated image, decoded `width` px wide (0 or wider than the image = its own size); null when it does not animate.</summary>
        internal static Clip Decode(byte[] bytes, int width)
        {
            if (Apng.Is(bytes)) return Apng.Decode(bytes, width);
            if (Lottie.IsJson(bytes)) return Lottie.OnSta(() => Lottie.Clip(Lottie.Parse(bytes), width));
            var dec = BitmapDecoder.Create(new MemoryStream(bytes), BitmapCreateOptions.PreservePixelFormat, BitmapCacheOption.OnLoad);
            var n = dec.Frames.Count; if (n < 2) return null;
            if (n > MaxFrames) { BridgeLog.Instance.Warn("[image] animated: " + n + " frames, more than " + MaxFrames + ": still"); return null; }
            var gif = dec is GifBitmapDecoder;
            int cw = gif ? Num(dec.Metadata, "/logscrdesc/Width") ?? dec.Frames[0].PixelWidth : dec.Frames[0].PixelWidth;
            int ch = gif ? Num(dec.Metadata, "/logscrdesc/Height") ?? dec.Frames[0].PixelHeight : dec.Frames[0].PixelHeight;
            if (cw <= 0 || ch <= 0) return null;
            var scale = width > 0 && width < cw ? width / (double)cw : 1.0;
            int tw = Math.Max(1, (int)Math.Round(cw * scale)), th = Math.Max(1, (int)Math.Round(ch * scale));
            if ((long)tw * th * 4 * n > MaxBytes)
            {
                // a long Tenor GIF (193 frames of 498×280 at 400 px = 69 MB): decoded smaller to fit, down to half the asked size; below that it stays still
                var fit = Math.Sqrt(MaxBytes / (4.0 * n * cw * ch));
                if (fit < scale / 2) { BridgeLog.Instance.Warn("[image] animated: " + n + " frames of " + cw + "×" + ch + " exceed " + (MaxBytes >> 20) + " MB: still"); return null; }
                scale = fit; tw = Math.Max(1, (int)Math.Floor(cw * scale)); th = Math.Max(1, (int)Math.Floor(ch * scale));
            }
            var clip = new Clip { Frames = new BitmapSource[n], Delays = new TimeSpan[n], Bytes = (long)tw * th * 4 * n };
            var canvas = new byte[cw * ch * 4]; var stride = cw * 4;
            for (var i = 0; i < n; i++)
            {
                var f = dec.Frames[i]; var meta = f.Metadata as BitmapMetadata;
                int delayMs;
                if (gif)
                {
                    int left = Num(meta, "/imgdesc/Left") ?? 0, top = Num(meta, "/imgdesc/Top") ?? 0, disposal = Num(meta, "/grctlext/Disposal") ?? 0;
                    delayMs = (Num(meta, "/grctlext/Delay") ?? 0) * 10;
                    var before = disposal == 3 ? (byte[])canvas.Clone() : null;
                    Draw(canvas, cw, ch, f, left, top);
                    clip.Frames[i] = Snapshot(canvas, cw, ch, stride, scale);
                    if (disposal == 2) Clear(canvas, cw, ch, left, top, f.PixelWidth, f.PixelHeight);
                    else if (before != null) canvas = before;
                }
                else
                {
                    delayMs = Num(meta, "/ANMF/FrameDuration") ?? 0;
                    var full = new FormatConvertedBitmap(f, PixelFormats.Bgra32, null, 0);
                    var px = new byte[full.PixelWidth * full.PixelHeight * 4]; full.CopyPixels(px, full.PixelWidth * 4, 0);
                    clip.Frames[i] = Snapshot(px, full.PixelWidth, full.PixelHeight, full.PixelWidth * 4, scale);
                }
                clip.Delays[i] = TimeSpan.FromMilliseconds(delayMs < 20 ? 100 : delayMs);   // browsers draw 0/10 ms frames at 100 ms
            }
            return Finish(clip);
        }

        /// <summary>The clip's looping animation from its frames and delays.</summary>
        internal static Clip Finish(Clip clip)
        {
            var anim = new ObjectAnimationUsingKeyFrames { RepeatBehavior = RepeatBehavior.Forever };
            var at = TimeSpan.Zero;
            for (var i = 0; i < clip.Frames.Length; i++) { anim.KeyFrames.Add(new DiscreteObjectKeyFrame(clip.Frames[i], KeyTime.FromTimeSpan(at))); at += clip.Delays[i]; }
            anim.Duration = at; anim.Freeze();
            clip.Animation = anim;
            return clip;
        }

        private static int? Num(BitmapMetadata m, string query)
        {
            try { var v = m?.GetQuery(query); return v == null ? (int?)null : Convert.ToInt32(v); } catch { return null; }
        }
        private static int? Num(ImageMetadata m, string query) => Num(m as BitmapMetadata, query);

        /// <summary>One GIF frame over the canvas: its transparent index (and alpha 0 in any other format) leaves the canvas as it was.</summary>
        private static void Draw(byte[] canvas, int cw, int ch, BitmapFrame f, int left, int top)
        {
            int fw = f.PixelWidth, fh = f.PixelHeight;
            if (f.Format == PixelFormats.Indexed8 && f.Palette != null)
            {
                var idx = new byte[fw * fh]; f.CopyPixels(idx, fw, 0);
                var meta = f.Metadata as BitmapMetadata;
                var transparent = (Num(meta, "/grctlext/TransparencyFlag") ?? 0) != 0 ? Num(meta, "/grctlext/TransparentColorIndex") ?? -1 : -1;
                var colors = f.Palette.Colors;
                for (var y = 0; y < fh; y++)
                    for (var x = 0; x < fw; x++)
                    {
                        int cx = left + x, cy = top + y; if (cx >= cw || cy >= ch) continue;
                        int k = idx[y * fw + x]; if (k == transparent || k >= colors.Count) continue;
                        var c = colors[k]; if (c.A == 0) continue;
                        var o = (cy * cw + cx) * 4; canvas[o] = c.B; canvas[o + 1] = c.G; canvas[o + 2] = c.R; canvas[o + 3] = 255;
                    }
                return;
            }
            var conv = new FormatConvertedBitmap(f, PixelFormats.Bgra32, null, 0);
            var px = new byte[fw * fh * 4]; conv.CopyPixels(px, fw * 4, 0);
            for (var y = 0; y < fh; y++)
                for (var x = 0; x < fw; x++)
                {
                    int cx = left + x, cy = top + y; if (cx >= cw || cy >= ch) continue;
                    var s = (y * fw + x) * 4; if (px[s + 3] == 0) continue;
                    Buffer.BlockCopy(px, s, canvas, (cy * cw + cx) * 4, 4);
                }
        }
        private static void Clear(byte[] canvas, int cw, int ch, int left, int top, int fw, int fh)
        {
            for (var y = top; y < Math.Min(ch, top + fh); y++)
                for (var x = left; x < Math.Min(cw, left + fw); x++) Array.Clear(canvas, (y * cw + x) * 4, 4);
        }
        internal static BitmapSource Snapshot(byte[] px, int w, int h, int stride, double scale)
        {
            BitmapSource b = BitmapSource.Create(w, h, 96, 96, PixelFormats.Bgra32, null, px, stride);
            if (scale < 1) b = new WriteableBitmap(new TransformedBitmap(b, new ScaleTransform(scale, scale)));
            b.Freeze();
            return b;
        }

        // ---------- loading: Discord's HTTP caches first, the network after ----------
        private static readonly Dictionary<string, LinkedListNode<KeyValuePair<string, Clip>>> Cache = new Dictionary<string, LinkedListNode<KeyValuePair<string, Clip>>>();
        private static readonly LinkedList<KeyValuePair<string, Clip>> Order = new LinkedList<KeyValuePair<string, Clip>>();
        private static readonly Dictionary<string, List<Action<Clip>>> Loading = new Dictionary<string, List<Action<Clip>>>();
        private static long _bytes;
        /// <summary>Clips being downloaded or decoded / the decoded bytes and clips kept (tests, diagnostics).</summary>
        internal static int Decoding { get { lock (Cache) return Loading.Count; } }
        internal static long CachedBytes { get { lock (Cache) return _bytes; } }
        internal static int CachedCount { get { lock (Cache) return Cache.Count; } }
        /// <summary>
        /// Whether the URL can be animated: a custom emoji known to move (`.gif`, `animated=true`, `Emoji.IsAnimated`), an avatar or icon with an `a_` hash, a `.gif` or
        /// `.webp` attachment. Everything else never reaches the decoder.
        /// </summary>
        internal static bool Candidate(string url) => !string.IsNullOrEmpty(url) && (KnownAnimated(url) || Sticker(url) || Klipy(url) || Regex.IsMatch(url, @"/attachments/[^?]+\.webp(\?|$)", RegexOptions.IgnoreCase));
        /// <summary>Klipy's GIF media (its search shows animated WebP: `static*.klipy.com/ii/&lt;hash&gt;/…`).</summary>
        internal static bool Klipy(string url) => Regex.IsMatch(url ?? "", @"^https://static\d*\.klipy\.com/ii/", RegexOptions.IgnoreCase);
        /// <summary>A sticker's image (APNG, GIF, PNG) or Lottie file: whether it moves shows only in its bytes.</summary>
        internal static bool Sticker(string url) => Regex.IsMatch(url ?? "", @"/stickers/\d+\.(png|gif|json)(\?|$)", RegexOptions.IgnoreCase);
        // focus-independent signals only: Discord hands out still srcs while unfocused, but the `.gif` file name, the `a_` hash prefix and the
        // emoji ids known to move (`Emoji.IsAnimated`) stay
        private static bool KnownAnimated(string url) => Regex.IsMatch(url, @"(\.gif(\?|$)|[?&]animated=true|/a_[0-9a-f]+\.)", RegexOptions.IgnoreCase)
            || (Emoji.CustomId(url, out var animated) != null && animated);

        /// <summary>
        /// The address asked over the network: Discord serves every animated emoji and `a_` avatar/icon as GIF (no WebP codec needed), an attachment
        /// as its original file (Discord's `format=webp` preview transcode and size parameters dropped, the signature kept), proxied external media
        /// (a gifv poster) as animated WebP at Discord's size.
        /// </summary>
        internal static string NetUrl(string url)
        {
            if (!Uri.TryCreate(url, UriKind.Absolute, out var u)) return url;
            var path = u.AbsolutePath; var q = u.Query.TrimStart('?').Split(new[] { '&' }, StringSplitOptions.RemoveEmptyEntries);
            if (Proxied(u))
            {
                // the external-media proxy: `format=webp` alone is one still frame, `+animated=true` an animated WebP; `format=gif` without the WebP codec.
                // Tenor's proxied original GIF runs to megabytes: the proxy scales it (width/height kept)
                q = Array.FindAll(q, p => !Regex.IsMatch(p, "^(format|animated|quality)="));
                q = new[] { _noWebp ? "format=gif" : "format=webp", "animated=true" }.Concat(q).ToArray();
            }
            else if (Regex.IsMatch(path, @"^/(emojis|avatars|icons|guilds)/") && KnownAnimated(url))
            {
                path = Regex.Replace(path, @"\.(webp|png|jpe?g)$", ".gif", RegexOptions.IgnoreCase);
                q = Array.FindAll(q, p => p.StartsWith("size="));
            }
            else q = Array.FindAll(q, p => !Regex.IsMatch(p, "^(format|width|height|quality)="));
            return u.Scheme + "://" + u.Host + path + (q.Length > 0 ? "?" + string.Join("&", q) : "");
        }

        private static bool Proxied(Uri u) => Regex.IsMatch(u.Host, @"^images-ext-\d+\.discordapp\.net$", RegexOptions.IgnoreCase) && u.AbsolutePath.StartsWith("/external/");
        /// <summary>
        /// A "GIF" embed's poster (Tenor/Giphy/Klipy `gifv`, its MP4 not played): the proxied image marked `animated=true`, which `Candidate` accepts and
        /// `NetUrl` asks as animated WebP; any other address unchanged.
        /// </summary>
        internal static string Gifv(string url)
        {
            if (!Uri.TryCreate(url, UriKind.Absolute, out var u) || !Proxied(u) || Regex.IsMatch(u.Query, @"[?&]animated=true")) return url;
            return url + (u.Query.Length > 1 ? "&" : u.Query.Length == 1 ? "" : "?") + "animated=true";
        }
        /// <summary>Set once a WebP failed to decode (Windows without the WebP codec): proxied media is then asked as GIF.</summary>
        private static volatile bool _noWebp;

        /// <summary>The URL's clip (`done(null)` = it does not animate), decoded off the UI thread once per URL and width; `done` runs on the caller's thread.</summary>
        internal static void Load(string url, int width, Action<Clip> done)
        {
            var key = width + "|" + url;
            var ui = System.Windows.Threading.Dispatcher.CurrentDispatcher;   // the element's thread (one per test, one UI thread in Playnite)
            Action<Clip> later = c => ui.BeginInvoke((Action)(() => done(c)));
            lock (Cache)
            {
                if (Cache.TryGetValue(key, out var hit)) { Order.Remove(hit); Order.AddFirst(hit); done(hit.Value.Value); return; }
                if (Loading.TryGetValue(key, out var waiting)) { waiting.Add(later); return; }
                Loading[key] = new List<Action<Clip>> { later };
            }
            Task.Run(() =>
            {
                Clip clip = null; var tried = false;
                try
                {
                    var discord = url.Contains("discordapp.") || url.Contains("discord.com");
                    var cached = discord ? ChromiumCache.Shared.Image(url) : null;
                    if (cached != null) { tried = true; clip = Try(cached, width, url); }
                    // the cache may hold only a still copy (Discord asks animated images on hover): the network for what is known to move
                    // a cached sticker may be Discord's still copy (`passthrough=false`)
                    if (clip == null && (cached == null || KnownAnimated(url) || Sticker(url)))
                    {
                        tried = true; var noWebp = _noWebp; clip = Try(Download(NetUrl(url)), width, url);
                        if (clip == null && !noWebp && _noWebp && Uri.TryCreate(url, UriKind.Absolute, out var u) && Proxied(u)) clip = Try(Download(NetUrl(url)), width, url);
                    }
                }
                catch (Exception ex) { BridgeLog.Instance.Warn("[image] animated " + BridgeLog.Url(url) + ": " + ex.Message); }
                List<Action<Clip>> callbacks;
                lock (Cache)
                {
                    callbacks = Loading[key]; Loading.Remove(key);
                    if (tried) Keep(key, clip);
                }
                foreach (var c in callbacks) c(clip);
            });
        }
        // ---------- a Lottie sticker's still frame (no codec reads it): drawn off the UI thread into a bitmap the converter already handed out ----------
        private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<WriteableBitmap, StillState> Stills = new System.Runtime.CompilerServices.ConditionalWeakTable<WriteableBitmap, StillState>();
        private sealed class StillState { public bool Failed; public Action OnFail; }

        /// <summary>
        /// A transparent `width`² bitmap at once, the Lottie file's first frame drawn into it once downloaded (centered when not square); a failed
        /// download or file marks the URL failed (`MediaUrls.Fail`) and runs the callbacks `OnStillFailed` registered. Called on the UI thread.
        /// </summary>
        internal static BitmapSource LottieStill(string url, int width)
        {
            var size = width > 0 ? width : Lottie.DefaultWidth;
            var bmp = new WriteableBitmap(size, size, 96, 96, PixelFormats.Pbgra32, null); var st = new StillState(); Stills.Add(bmp, st);
            var ui = System.Windows.Threading.Dispatcher.CurrentDispatcher;
            Task.Run(() =>
            {
                byte[] px = null; int w = 0, h = 0;
                try
                {
                    var bytes = Download(url);
                    var still = Lottie.IsJson(bytes) ? Lottie.OnSta(() => Lottie.Still(Lottie.Parse(bytes), size)) : null;
                    if (still != null) { w = Math.Min(size, still.PixelWidth); h = Math.Min(size, still.PixelHeight); px = new byte[w * h * 4]; still.CopyPixels(new System.Windows.Int32Rect(0, 0, w, h), px, w * 4, 0); }
                }
                catch (Exception ex) { BridgeLog.Instance.Warn("[image] lottie " + BridgeLog.Url(url) + ": " + ex.Message); }
                ui.BeginInvoke((Action)(() =>
                {
                    if (px != null) { bmp.WritePixels(new System.Windows.Int32Rect((size - w) / 2, (size - h) / 2, w, h), px, w * 4, 0); return; }
                    if (MediaUrls.Fail(url)) BridgeLog.Instance.Warn("[image] " + BridgeLog.Url(url) + ": no Lottie file (not asked again)");
                    st.Failed = true; st.OnFail?.Invoke(); st.OnFail = null;
                }));
            });
            return bmp;
        }

        /// <summary>For a `LottieStill` bitmap: `failed` runs once its file failed (now when it already has); false for any other image.</summary>
        internal static bool OnStillFailed(ImageSource still, Action failed)
        {
            if (!(still is WriteableBitmap w) || !Stills.TryGetValue(w, out var st)) return false;
            if (st.Failed) failed(); else st.OnFail += failed;
            return true;
        }

        private static Clip Try(byte[] bytes, int width, string url)
        {
            if (bytes == null) return null;
            Decoders.Wait();
            try { return Decode(bytes, width); }
            catch (Exception ex)
            {
                // WIC without a WebP codec (Windows 10 without the extension) throws NotSupportedException for WebP bytes
                if (ex is NotSupportedException && bytes.Length > 12 && bytes[8] == 'W' && bytes[9] == 'E' && bytes[10] == 'B' && bytes[11] == 'P') _noWebp = true;
                BridgeLog.Instance.Warn("[image] animated decode " + BridgeLog.Url(url) + ": " + ex.Message); return null;
            }
            finally { Decoders.Release(); }
        }

        /// <summary>Forgets every kept clip whose address matches (the GIF picker closed: Tenor's previews are not shown anywhere else).</summary>
        internal static void Drop(Func<string, bool> url)
        {
            lock (Cache)
                foreach (var key in Cache.Keys.Where(k => url(k.Substring(k.IndexOf('|') + 1))).ToList())
                {
                    var node = Cache[key]; _bytes -= node.Value.Value?.Bytes ?? 0; Order.Remove(node); Cache.Remove(key);
                }
        }
        private static byte[] Download(string url)
        {
            using (var wc = new WebClient { CachePolicy = new RequestCachePolicy(RequestCacheLevel.CacheIfAvailable) }) return wc.DownloadData(url);
        }
        private static void Keep(string key, Clip clip)
        {
            if (Cache.TryGetValue(key, out var had)) { _bytes -= had.Value.Value?.Bytes ?? 0; Order.Remove(had); }
            Cache[key] = Order.AddFirst(new KeyValuePair<string, Clip>(key, clip)); _bytes += clip?.Bytes ?? 0;
            while ((_bytes > CacheBytes || Cache.Count > 1500) && Order.Last != Order.First)
            {
                var last = Order.Last.Value; _bytes -= last.Value?.Bytes ?? 0; Cache.Remove(last.Key); Order.RemoveLast();
            }
        }
    }
}

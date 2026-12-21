using System;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Xunit;
using Xunit.Abstractions;

namespace DiscordBridge.Tests
{
    /// <summary>
    /// Spike (DISCORDBRIDGE_AVATARSPIKE=&lt;output dir&gt;): every avatar in Discord Desktop's HTTP cache decoded the way the plugin draws it (still and
    /// animated), frames written as PNG with a flag when a large flat grey block sits inside the picture (users: grey squares over avatars).
    /// </summary>
    public class AvatarDecodeSpikeTests
    {
        private readonly ITestOutputHelper _out;
        public AvatarDecodeSpikeTests(ITestOutputHelper o) { _out = o; }

        [Fact]
        public void Cached_avatars_decode_without_grey_blocks()
        {
            var dir = Environment.GetEnvironmentVariable("DISCORDBRIDGE_AVATARSPIKE"); if (string.IsNullOrEmpty(dir)) return;
            Directory.CreateDirectory(dir);
            var cache = new ChromiumCache(ChromiumCache.DiscordDesktopDir);
            var entries = cache.Entries(TimeSpan.FromDays(3650)).Where(e => e.Url.Contains("/avatars/")).ToList();
            var still = typeof(ImageConverter).GetMethod("WebP", BindingFlags.NonPublic | BindingFlags.Static);
            int n = 0, flagged = 0, animated = 0;
            foreach (var e in entries)
            {
                byte[] b; try { b = cache.Body(e); } catch { continue; }
                if (b == null || b.Length < 16) continue;
                n++;
                var name = n.ToString("D4") + "_" + Path.GetFileName(new Uri(e.Url).AbsolutePath).Replace(".", "_");
                try
                {
                    var webp = b[8] == 'W' && b[9] == 'E' && b[10] == 'B' && b[11] == 'P';
                    BitmapSource first = webp ? (BitmapSource)still.Invoke(null, new object[] { b, 64 }) : Decode(b);
                    var clip = AnimatedImage.Decode(b, 64);
                    if (clip != null) animated++;
                    var frames = clip == null ? new[] { first } : new[] { first, clip.Frames[0], clip.Frames[clip.Frames.Length / 2], clip.Frames[clip.Frames.Length - 1] };
                    var report = string.Join(" ", frames.Select(Grey));
                    var bad = frames.Any(f => Grey(f) >= 0.15);
                    if (bad) flagged++;
                    if (bad || clip != null)
                        for (var i = 0; i < frames.Length; i++) Save(frames[i], Path.Combine(dir, name + "_" + i + (bad ? "_GREY" : "") + ".png"));
                    if (bad || clip != null) _out.WriteLine($"{name} {b.Length} B webp={webp} frames={(clip?.Frames.Length ?? 1)} grey={report}");
                }
                catch (Exception ex) { _out.WriteLine($"{name}: {ex.GetType().Name} {ex.Message}"); }
            }
            _out.WriteLine($"{n} avatars, {animated} animated, {flagged} with a grey block");
        }

        private static BitmapSource Decode(byte[] b)
        {
            var bi = new BitmapImage(); bi.BeginInit(); bi.StreamSource = new MemoryStream(b); bi.CacheOption = BitmapCacheOption.OnLoad; bi.DecodePixelWidth = 64; bi.EndInit(); bi.Freeze(); return bi;
        }
        /// <summary>Share of the inner circle's pixels that are one flat grey (R=G=B ±3, 60–200, opaque) — the most common such value.</summary>
        private static double Grey(BitmapSource s)
        {
            var c = new FormatConvertedBitmap(s, PixelFormats.Bgra32, null, 0);
            int w = c.PixelWidth, h = c.PixelHeight; var px = new byte[w * h * 4]; c.CopyPixels(px, w * 4, 0);
            var counts = new int[256]; var inside = 0;
            for (var y = 0; y < h; y++)
                for (var x = 0; x < w; x++)
                {
                    double dx = x - w / 2.0, dy = y - h / 2.0; if (dx * dx + dy * dy > w * w / 4.0 * 0.8) continue;
                    inside++; int i = (y * w + x) * 4; int bl = px[i], g = px[i + 1], r = px[i + 2], a = px[i + 3];
                    if (a > 250 && Math.Abs(r - g) <= 3 && Math.Abs(g - bl) <= 3 && r >= 60 && r <= 200) counts[r]++;
                }
            return inside == 0 ? 0 : Math.Round(counts.Max() / (double)inside, 2);
        }
        private static void Save(BitmapSource s, string path)
        {
            var enc = new PngBitmapEncoder(); enc.Frames.Add(BitmapFrame.Create(s));
            using (var f = File.Create(path)) enc.Save(f);
        }
    }
}

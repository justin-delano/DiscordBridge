using System;
using System.IO;
using System.Linq;
using System.Text;
using System.Windows.Media.Imaging;
using Xunit;

namespace DiscordBridge.Tests
{
    /// <summary>The Lottie renderer on hand-made 100×100 files (bodymovin 5 shapes, colors 0–1): fills, eased keyframes, trim, alpha matte, frame rate.</summary>
    public class LottieTests
    {
        private static Lottie.Anim Anim(string layers, double fr = 60, double op = 60, string assets = "[]") =>
            Lottie.Parse(Encoding.UTF8.GetBytes("{\"v\":\"5.6.2\",\"fr\":" + fr + ",\"ip\":0,\"op\":" + op + ",\"w\":100,\"h\":100,\"assets\":" + assets + ",\"layers\":[" + layers + "]}"));
        private const string Still = "{\"o\":{\"a\":0,\"k\":100},\"r\":{\"a\":0,\"k\":0},\"p\":{\"a\":0,\"k\":[0,0]},\"a\":{\"a\":0,\"k\":[0,0]},\"s\":{\"a\":0,\"k\":[100,100]}}";
        private static string Layer(string shapes, int ind = 1, string ks = Still, string extra = "") =>
            "{\"ty\":4,\"ind\":" + ind + ",\"ip\":0,\"op\":600,\"st\":0,\"ks\":" + ks + ",\"shapes\":[" + shapes + "]" + extra + "}";
        private static string Group(params string[] items) => "{\"ty\":\"gr\",\"it\":[" + string.Join(",", items) + ",{\"ty\":\"tr\",\"p\":{\"a\":0,\"k\":[0,0]},\"a\":{\"a\":0,\"k\":[0,0]},\"s\":{\"a\":0,\"k\":[100,100]},\"r\":{\"a\":0,\"k\":0},\"o\":{\"a\":0,\"k\":100}}]}";
        private static string Rect(double x, double y, double w, double h) => "{\"ty\":\"rc\",\"p\":{\"a\":0,\"k\":[" + x + "," + y + "]},\"s\":{\"a\":0,\"k\":[" + w + "," + h + "]},\"r\":{\"a\":0,\"k\":0}}";
        private static string Fill(string rgb) => "{\"ty\":\"fl\",\"c\":{\"a\":0,\"k\":[" + rgb + ",1]},\"o\":{\"a\":0,\"k\":100},\"r\":1}";
        private const string Red = "1,0,0", Blue = "0,0,1";

        private static uint[] Pixels(BitmapSource b) { var px = new uint[b.PixelWidth * b.PixelHeight]; b.CopyPixels(px, b.PixelWidth * 4, 0); return px; }
        private static uint At(BitmapSource b, int x, int y) => Pixels(b)[y * b.PixelWidth + x];
        private static BitmapSource Still0(Lottie.Anim a) => Lottie.OnSta(() => Lottie.Still(a, 100));

        [Fact]
        public void A_filled_rectangle_draws_in_its_place()
        {
            var b = Still0(Anim(Layer(Group(Rect(25, 50, 50, 100), Fill(Red)))));
            Assert.Equal(0xFFFF0000u, At(b, 10, 50)); Assert.Equal(0u, At(b, 90, 50));
        }

        [Fact]
        public void Easing_follows_the_keyframes_bezier()
        {
            Assert.Equal(0.5, Lottie.Bezier(0.42, 0, 0.58, 1, 0.5), 3);
            Assert.Equal(0.3, Lottie.Bezier(0.5, 0.5, 0.5, 0.5, 0.3), 6);
            Assert.True(Lottie.Bezier(0.42, 0, 1, 1, 0.25) < 0.25);   // ease-in starts slow
            // the layer moves 0 → 80 px across frames 0–60, linear
            var ks = Still.Replace("\"p\":{\"a\":0,\"k\":[0,0]}", "\"p\":{\"a\":1,\"k\":[{\"t\":0,\"s\":[0,0],\"o\":{\"x\":[0],\"y\":[0]},\"i\":{\"x\":[1],\"y\":[1]}},{\"t\":60,\"s\":[80,0]}]}");
            var a = Anim(Layer(Group(Rect(10, 50, 20, 100), Fill(Red)), ks: ks), op: 61);
            var clip = Lottie.OnSta(() => Lottie.Clip(a, 100));
            Assert.Equal(0xFFFF0000u, At(clip.Frames[0], 5, 50)); Assert.Equal(0u, At(clip.Frames[0], 50, 50));
            Assert.Equal(0xFFFF0000u, At(clip.Frames[15], 50, 50));   // frame 30 = 40 px over
        }

        [Fact]
        public void Sixty_fps_plays_at_thirty_with_the_same_duration()
        {
            var clip = Lottie.OnSta(() => Lottie.Clip(Anim(Layer(Group(Rect(50, 50, 10, 10), Fill(Red))), op: 120), 50));
            Assert.Equal(60, clip.Frames.Length);
            Assert.Equal(TimeSpan.FromSeconds(2), clip.Animation.Duration.TimeSpan);
            Assert.Equal(50, clip.Frames[0].PixelWidth);
        }

        [Fact]
        public void Trim_keeps_the_stroke_between_its_start_and_end()
        {
            const string line = "{\"ty\":\"sh\",\"ks\":{\"a\":0,\"k\":{\"c\":false,\"v\":[[0,50],[100,50]],\"i\":[[0,0],[0,0]],\"o\":[[0,0],[0,0]]}}}";
            const string stroke = "{\"ty\":\"st\",\"c\":{\"a\":0,\"k\":[1,0,0,1]},\"o\":{\"a\":0,\"k\":100},\"w\":{\"a\":0,\"k\":10},\"lc\":1,\"lj\":1}";
            const string trim = "{\"ty\":\"tm\",\"s\":{\"a\":0,\"k\":0},\"e\":{\"a\":0,\"k\":50},\"o\":{\"a\":0,\"k\":0},\"m\":1}";
            var b = Still0(Anim(Layer(Group(line, stroke, trim))));
            Assert.Equal(0xFFFF0000u, At(b, 20, 50)); Assert.Equal(0u, At(b, 80, 50));
        }

        [Fact]
        public void An_alpha_matte_shows_the_layer_below_it_only_where_the_matte_draws()
        {
            var matte = Layer(Group(Rect(50, 50, 20, 20), Fill(Red)), ind: 1, extra: ",\"td\":1");
            var shown = Layer(Group(Rect(50, 50, 100, 100), Fill(Blue)), ind: 2, extra: ",\"tt\":1");
            var b = Still0(Anim(matte + "," + shown));
            Assert.Equal(0xFF0000FFu, At(b, 50, 50));   // blue through the matte, the matte itself not drawn
            Assert.Equal(0u, At(b, 10, 10));
        }

        [Fact]
        public void A_precomp_draws_its_layers_at_its_own_time()
        {
            var inner = "{\"id\":\"c\",\"layers\":[" + Layer(Group(Rect(50, 50, 100, 100), Fill(Red)), extra: "").Replace("\"op\":600", "\"op\":10") + "]}";
            var pre = "{\"ty\":0,\"ind\":1,\"refId\":\"c\",\"w\":100,\"h\":100,\"ip\":0,\"op\":600,\"st\":-5,\"ks\":" + Still + "}";
            var a = Anim(pre, assets: "[" + inner + "]");
            Assert.Equal(0xFFFF0000u, At(Still0(a), 50, 50));   // comp frame 0 = precomp frame 5: inside its 0–10
            var clip = Lottie.OnSta(() => Lottie.Clip(a, 100));
            Assert.Equal(0u, At(clip.Frames[10], 50, 50));         // comp frame 20 = precomp frame 25: past its layer
        }

        /// <summary>DISCORDBRIDGE_LOTTIE = a folder of Discord sticker .json files → %TEMP%\DiscordBridge.Tests\lottie-&lt;name&gt;.png (frames side by side) to look at.</summary>
        [Fact]
        public void Discord_stickers_render_to_sheets()
        {
            var dir = Environment.GetEnvironmentVariable("DISCORDBRIDGE_LOTTIE"); if (string.IsNullOrEmpty(dir) || !Directory.Exists(dir)) return;
            var outDir = Path.Combine(Path.GetTempPath(), "DiscordBridge.Tests"); Directory.CreateDirectory(outDir);
            foreach (var f in Directory.GetFiles(dir, "*.json"))
            {
                var a = Lottie.Parse(File.ReadAllBytes(f));
                var sw = System.Diagnostics.Stopwatch.StartNew();
                var clip = Lottie.OnSta(() => Lottie.Clip(a, 160)); Assert.NotNull(clip);
                var ms = sw.ElapsedMilliseconds;
                Lottie.OnSta(() =>
                {
                    var picks = new[] { 0, clip.Frames.Length / 4, clip.Frames.Length / 2, clip.Frames.Length * 3 / 4 };
                    var dv = new System.Windows.Media.DrawingVisual();
                    using (var dc = dv.RenderOpen())
                        for (var i = 0; i < picks.Length; i++) dc.DrawImage(clip.Frames[picks[i]], new System.Windows.Rect(i * 160, 0, 160, 160));
                    var sheet = new RenderTargetBitmap(640, 160, 96, 96, System.Windows.Media.PixelFormats.Pbgra32); sheet.Render(dv);
                    var enc = new PngBitmapEncoder(); enc.Frames.Add(BitmapFrame.Create(sheet));
                    using (var s = File.Create(Path.Combine(outDir, "lottie-" + Path.GetFileNameWithoutExtension(f) + ".png"))) enc.Save(s);
                    File.AppendAllText(Path.Combine(outDir, "lottie.log"), Path.GetFileName(f) + ": " + clip.Frames.Length + " frames, " + ms + " ms, skipped: " + string.Join(", ", a.Skipped) + Environment.NewLine);
                    return 0;
                });
            }
        }
    }
}

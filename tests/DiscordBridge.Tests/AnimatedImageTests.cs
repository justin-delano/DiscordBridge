using System;
using System.IO;
using System.Linq;
using System.Threading;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Xunit;

namespace DiscordBridge.Tests
{
    /// <summary>The GIF composer on two hand-made GIFs (`media\`, written with literal LZW codes): offsets, disposal 1/2/3, transparency, delays.</summary>
    public class AnimatedImageTests
    {
        private static byte[] Media(string name) => File.ReadAllBytes(Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "media", name));
        private static uint[] Pixels(BitmapSource b)
        {
            var px = new uint[b.PixelWidth * b.PixelHeight]; b.CopyPixels(px, b.PixelWidth * 4, 0); return px;
        }
        private const uint T = 0, R = 0xFFFF0000, G = 0xFF00FF00, B = 0xFF0000FF;

        [Fact]
        public void Gif_frames_are_composed_with_offsets_and_disposal()
        {
            var clip = AnimatedImage.Decode(Media("disposal.gif"), 0);
            Assert.NotNull(clip);
            Assert.Equal(4, clip.Frames.Length);
            Assert.Equal(new[] { 100, 100, 40, 50 }, clip.Delays.Select(d => (int)d.TotalMilliseconds));   // a 0 delay plays at 100 ms, like browsers
            Assert.Equal(TimeSpan.FromMilliseconds(290), clip.Animation.Duration.TimeSpan);
            Assert.All(Pixels(clip.Frames[0]), p => Assert.Equal(R, p));
            var f1 = Pixels(clip.Frames[1]);
            Assert.Equal(G, f1[2 * 4 + 2]); Assert.Equal(G, f1[3 * 4 + 3]); Assert.Equal(R, f1[0]); Assert.Equal(R, f1[1 * 4 + 3]);
            var f2 = Pixels(clip.Frames[2]);   // frame 1 restored its rectangle to the background (transparent); blue drawn at 0,0
            Assert.Equal(B, f2[0]); Assert.Equal(T, f2[2 * 4 + 2]); Assert.Equal(T, f2[3 * 4 + 3]); Assert.Equal(R, f2[1]);
            var f3 = Pixels(clip.Frames[3]);   // frame 2 restored the canvas as it was before it: 0,0 red again
            Assert.Equal(R, f3[0]); Assert.Equal(B, f3[3]); Assert.Equal(T, f3[3 * 4 + 3]);
        }

        [Fact]
        public void A_transparent_index_keeps_the_pixel_below_and_frames_scale_to_the_width()
        {
            var clip = AnimatedImage.Decode(Media("transparent.gif"), 0);
            Assert.Equal(new[] { R, G }, Pixels(clip.Frames[1]));
            var half = AnimatedImage.Decode(Media("disposal.gif"), 2);
            Assert.Equal(2, half.Frames[0].PixelWidth); Assert.Equal(2, half.Frames[0].PixelHeight);
            Assert.True(half.Frames.All(f => f.IsFrozen));
        }

        /// <summary>
        /// A window shown without activation (another app keeps the foreground, as Playnite behind a browser): the GIF moves; collapsed or paused it
        /// shows its still frame; shown again it moves again.
        /// </summary>
        [Fact]
        public void Frames_move_while_shown_unfocused_and_stand_still_while_hidden_or_paused()
        {
            Exception error = null;
            var t = new Thread(() =>
            {
                try
                {
                    // a GIF, and an animated WebP (WIC's codec, Windows 11) as Discord's gifv posters arrive; one thread: the animated list is static
                    foreach (var file in new[] { "disposal.gif", "attachments/anim.webp" })
                    {
                        var url = new Uri(Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "media", file)).AbsoluteUri;
                        var img = new Image { Width = 4, Height = 4 };
                        var w = new Window { Content = img, ShowActivated = false, ShowInTaskbar = false, WindowStyle = WindowStyle.None, Left = 0, Top = 0, Width = 20, Height = 20 };
                        w.Show();
                        Assert.False(w.IsActive);
                        BridgeElements.SetAnimatedSource(img, url);
                        var still = img.Source;
                        bool Moves() => Until(() => img.Source != still && img.Source is BitmapSource);
                        Assert.True(Moves(), "no frame change while shown: " + file);
                        var seen = new System.Collections.Generic.HashSet<ImageSource>();
                        Until(() => { seen.Add(img.Source); return seen.Count >= 3; });
                        Assert.True(seen.Count >= 3, "frames keep changing: " + file);
                        img.Visibility = Visibility.Collapsed;
                        Assert.True(Until(() => img.Source == still), "still frame while collapsed");
                        img.Visibility = Visibility.Visible;
                        Assert.True(Moves(), "moves again when shown");
                        BridgeElements.AnimationsPaused = true;
                        Assert.True(Until(() => img.Source == still), "still frame while paused");
                        BridgeElements.AnimationsPaused = false;
                        Assert.True(Moves(), "moves again after the pause");
                        w.Close();
                    }
                }
                catch (Exception ex) { error = ex; }
                finally { BridgeElements.AnimationsPaused = false; }
            });
            t.SetApartmentState(ApartmentState.STA); t.Start(); t.Join();
            if (error != null) throw new Exception(error.Message, error);
        }
        [Fact]
        public void An_image_animated_on_hover_stands_still_until_hovered()
        {
            Exception error = null;
            var t = new Thread(() =>
            {
                try
                {
                    // a file no other window test shows: the converter's images belong to the thread that first decoded them
                    var url = new Uri(Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "media", "transparent.gif")).AbsoluteUri;
                    var img = new Image { Width = 6, Height = 6 };
                    var w = new Window { Content = img, ShowActivated = false, ShowInTaskbar = false, WindowStyle = WindowStyle.None, Left = -20000, Top = -20000, Width = 20, Height = 20 };
                    w.Show();
                    BridgeElements.SetAnimateOnHover(img, true);
                    BridgeElements.SetAnimatedSource(img, url);
                    var still = img.Source;
                    Assert.NotNull(still);
                    Assert.False(Until(() => img.Source != still, 800), "an unhovered cell moved");
                    BridgeElements.SetAnimateOnHover(img, false);
                    Assert.True(Until(() => img.Source != still), "moves once hover is no longer asked");
                    w.Close();
                }
                catch (Exception ex) { error = ex; }
            });
            t.SetApartmentState(ApartmentState.STA); t.Start(); t.Join();
            if (error != null) throw new Exception(error.Message, error);
        }

        /// <summary>Pumps the thread's dispatcher until `ok` holds, ≤ 3 s.</summary>
        private static bool Until(Func<bool> ok, int ms = 3000)
        {
            var clock = System.Diagnostics.Stopwatch.StartNew();
            while (clock.ElapsedMilliseconds < ms)
            {
                if (ok()) return true;
                var frame = new DispatcherFrame();
                Dispatcher.CurrentDispatcher.BeginInvoke(DispatcherPriority.Background, (Action)(() => frame.Continue = false));
                Dispatcher.PushFrame(frame); Thread.Sleep(10);
            }
            return ok();
        }

        [Fact]
        public void An_animated_webp_decodes_whole_frames_with_their_durations()
        {
            var clip = AnimatedImage.Decode(Media("attachments/anim.webp"), 0);
            Assert.NotNull(clip);
            Assert.Equal(new[] { 100, 50, 200 }, clip.Delays.Select(d => (int)d.TotalMilliseconds));
            Assert.Equal(new[] { R, G, B }, clip.Frames.Select(f => Pixels(f)[0]));
        }

        /// <summary>
        /// A gifv poster (Tenor `.gif?format=webp`, Klipy `.webp`) through Discord's external proxy: `format=webp` alone is one still frame, so the
        /// network asks `format=webp&amp;animated=true` at Discord's size. A Klipy poster is no candidate until the embed marks it (`Gifv`).
        /// </summary>
        [Fact]
        public void A_gifv_poster_is_asked_as_animated_webp_from_the_proxy()
        {
            const string tenor = "https://images-ext-1.discordapp.net/external/abc/https/media1.tenor.com/m/x/cute.gif?format=webp&width=330&height=330";
            const string klipy = "https://images-ext-1.discordapp.net/external/def/https/static.klipy.com/ii/a/d3/35/MvdVijYo.webp";
            Assert.True(AnimatedImage.Candidate(tenor));
            Assert.Equal("https://images-ext-1.discordapp.net/external/abc/https/media1.tenor.com/m/x/cute.gif?format=webp&animated=true&width=330&height=330", AnimatedImage.NetUrl(tenor));
            Assert.False(AnimatedImage.Candidate(klipy));
            Assert.Equal(klipy + "?animated=true", AnimatedImage.Gifv(klipy));
            Assert.True(AnimatedImage.Candidate(AnimatedImage.Gifv(klipy)));
            Assert.Equal(klipy + "?format=webp&animated=true", AnimatedImage.NetUrl(AnimatedImage.Gifv(klipy)));
            Assert.Equal(tenor + "&animated=true", AnimatedImage.Gifv(tenor));
            Assert.Equal("https://cdn.discordapp.com/attachments/1/2/cat.png", AnimatedImage.Gifv("https://cdn.discordapp.com/attachments/1/2/cat.png"));
        }

        /// <summary>
        /// A "GIF" embed filled in place on a shown row (the pager's Keep, the web fill) raises ImageUrl before VideoUrl: the poster must turn
        /// animated once VideoUrl arrives, and again when the template's DataContext moves to an embed with the same poster and a video.
        /// Nothing is shown, so nothing is downloaded.
        /// </summary>
        [Fact]
        public void A_gifv_poster_filled_in_place_animates_once_its_video_arrives()
        {
            const string klipy = "https://images-ext-1.discordapp.net/external/def/https/static.klipy.com/ii/a/d3/35/MvdVijYo.webp";
            const string mp4 = "https://images-ext-1.discordapp.net/external/ghi/https/static.klipy.com/ii/a/d3/35/fu275ONtWmRB0V.mp4";
            Exception error = null;
            var t = new Thread(() =>
            {
                try
                {
                    var em = new EmbedInfo();
                    var img = new Image { MaxWidth = 400, DataContext = em };
                    img.SetBinding(BridgeElements.AnimatedSourceProperty, new System.Windows.Data.Binding(nameof(EmbedInfo.ImageUrl)));
                    Assert.Null(BridgeElements.AnimatingUrl(img));
                    em.ImageUrl = klipy;
                    Assert.Null(BridgeElements.AnimatingUrl(img));   // a Klipy poster alone is no candidate
                    em.VideoUrl = mp4;
                    Assert.Equal(AnimatedImage.Gifv(klipy), BridgeElements.AnimatingUrl(img));

                    img.DataContext = new EmbedInfo { ImageUrl = klipy };
                    Assert.Null(BridgeElements.AnimatingUrl(img));
                    em.VideoUrl = null;   // the old embed is no longer followed
                    img.DataContext = new EmbedInfo { ImageUrl = klipy, VideoUrl = mp4 };
                    Assert.Equal(AnimatedImage.Gifv(klipy), BridgeElements.AnimatingUrl(img));
                }
                catch (Exception ex) { error = ex; }
            });
            t.SetApartmentState(ApartmentState.STA); t.Start(); t.Join();
            if (error != null) throw new Exception(error.Message, error);
        }

        /// <summary>
        /// Live check of the proxy (opt-in: DISCORDBRIDGE_NET=1): each variant of a Tenor and a Klipy poster, its frame count after `Decode`. Writes
        /// the table to the test output; asserts only that the variant `NetUrl` picks animates.
        /// </summary>
        [Fact]
        public void Proxy_variants_frame_counts()
        {
            if (Environment.GetEnvironmentVariable("DISCORDBRIDGE_NET") != "1") return;
            var bases = new[]
            {
                "https://images-ext-1.discordapp.net/external/JwwZsVl70zQKB2BWCBe6cjm5dXBtn05exZ6woMHiRnc/https/media1.tenor.com/m/WnaAWKQvejUAAAAC/cute-asteroid.gif",
                "https://images-ext-1.discordapp.net/external/I1jdZltDKBRtIsespHDm190xTxJBWctjGPM8ylnWR5Q/https/static.klipy.com/ii/39f2394ae36df6e199be9eb7c9fa1012/d3/35/MvdVijYo.webp",
            };
            var variants = new[] { "", "?format=webp", "?format=webp&width=330&height=330", "?format=webp&animated=true", "?format=webp&animated=true&width=330&height=330", "?format=gif&width=330&height=330" };
            var lines = new System.Collections.Generic.List<string>();
            foreach (var b in bases)
            {
                foreach (var v in variants)
                {
                    byte[] bytes; using (var wc = new System.Net.WebClient()) bytes = wc.DownloadData(b + v);
                    var frames = BitmapDecoder.Create(new MemoryStream(bytes), BitmapCreateOptions.None, BitmapCacheOption.OnLoad).Frames.Count;
                    lines.Add($"{frames,4} frames {bytes.Length,9} B  {b.Substring(b.LastIndexOf('/') + 1)}{v}");
                }
                byte[] picked; using (var wc = new System.Net.WebClient()) picked = wc.DownloadData(AnimatedImage.NetUrl(AnimatedImage.Gifv(b)));
                Assert.NotNull(AnimatedImage.Decode(picked, 400));
            }
            var dir = Directory.CreateDirectory(Path.Combine(Path.GetTempPath(), "DiscordBridge.Tests")).FullName;
            File.WriteAllLines(Path.Combine(dir, "proxy-variants.txt"), lines);
        }

        /// <summary>The owner's Klipy "GIF" row as the default template binds it (opt-in network: DISCORDBRIDGE_NET=1): the poster moves in a shown window.</summary>
        [Fact]
        public void A_gifv_embed_poster_moves_in_a_window()
        {
            if (Environment.GetEnvironmentVariable("DISCORDBRIDGE_NET") != "1") return;
            Exception error = null;
            var t = new Thread(() =>
            {
                try
                {
                    var em = new EmbedInfo
                    {
                        ImageUrl = "https://images-ext-1.discordapp.net/external/I1jdZltDKBRtIsespHDm190xTxJBWctjGPM8ylnWR5Q/https/static.klipy.com/ii/39f2394ae36df6e199be9eb7c9fa1012/d3/35/MvdVijYo.webp",
                        VideoUrl = "https://images-ext-1.discordapp.net/external/RvxR-PT0TvH7Q7v5syJR_86I1PSYoFOkrA0QtdNt64A/https/static.klipy.com/ii/39f2394ae36df6e199be9eb7c9fa1012/d3/35/fu275ONtWmRB0V.mp4",
                    };
                    var img = new Image { MaxWidth = 400, MaxHeight = 300, DataContext = em };
                    var w = new Window { Content = img, ShowActivated = false, ShowInTaskbar = false, WindowStyle = WindowStyle.None, Left = 0, Top = 0, Width = 420, Height = 320 };
                    w.Show();
                    img.SetBinding(BridgeElements.AnimatedSourceProperty, new System.Windows.Data.Binding(nameof(EmbedInfo.ImageUrl)));
                    var seen = new System.Collections.Generic.HashSet<ImageSource>();
                    var clock = System.Diagnostics.Stopwatch.StartNew();
                    while (clock.ElapsedMilliseconds < 15000 && seen.Count < 4) Until(() => { seen.Add(img.Source); return seen.Count >= 4; });
                    Assert.True(seen.Count >= 4, "gifv poster frames seen: " + seen.Count);
                    w.Close();
                }
                catch (Exception ex) { error = ex; }
            });
            t.SetApartmentState(ApartmentState.STA); t.Start(); t.Join();
            if (error != null) throw new Exception(error.Message, error);
        }

        /// <summary>
        /// A long GIF over the pixel budget (the owner's Tenor "GIF": 193 frames of 498×280, asked 400 wide = 69 MB) decodes smaller instead of
        /// staying still; far over it (below half the asked size) it stays still.
        /// </summary>
        [Fact]
        public void A_gif_over_the_budget_decodes_smaller_down_to_half_the_asked_width()
        {
            byte[] Gif(int w, int h, int n)
            {
                var enc = new GifBitmapEncoder(); var px = new byte[w * h];
                for (var i = 0; i < n; i++)
                {
                    px[i % px.Length] = (byte)(i % 2);   // frames differ, so the encoder keeps each
                    enc.Frames.Add(BitmapFrame.Create(BitmapSource.Create(w, h, 96, 96, PixelFormats.Indexed8, BitmapPalettes.Gray256, px, w)));
                }
                using (var ms = new MemoryStream()) { enc.Save(ms); return ms.ToArray(); }
            }
            var tenor = AnimatedImage.Decode(Gif(498, 280, 193), 400);
            Assert.NotNull(tenor);
            Assert.Equal(193, tenor.Frames.Length);
            Assert.InRange(tenor.Frames[0].PixelWidth, 200, 399);
            Assert.True(tenor.Bytes <= AnimatedImage.MaxBytes, "bytes " + tenor.Bytes);
            Assert.True((long)tenor.Frames[0].PixelWidth * tenor.Frames[0].PixelHeight * 4 * 193 <= AnimatedImage.MaxBytes);
            Assert.Equal(100, AnimatedImage.Decode(Gif(498, 280, 193), 100).Frames[0].PixelWidth);   // within the budget: the asked width
            Assert.Null(AnimatedImage.Decode(Gif(1000, 600, 150), 0));   // 360 MB at its own size: fit 0.37 < half
        }

        [Fact]
        public void An_emoji_known_to_move_animates_from_a_still_src()
        {
            const string id = "990000000000000001";   // Discord unfocused hands out `…/emojis/<id>.webp?size=56` without animated=true
            var still = "https://cdn.discordapp.com/emojis/" + id + ".webp?size=56";
            Assert.False(AnimatedImage.Candidate(still));
            Emoji.MarkAnimated(new[] { id });
            Assert.True(AnimatedImage.Candidate(still));
            Assert.Equal("https://cdn.discordapp.com/emojis/" + id + ".gif?size=56", AnimatedImage.NetUrl(still));
            Assert.EndsWith("&animated=true", Emoji.CustomUrl(id, false));
        }

        [Fact]
        public void Only_possibly_animated_urls_are_decoded_and_the_network_asks_gif()
        {
            Assert.True(AnimatedImage.Candidate(Emoji.CustomUrl("123", true)));
            Assert.False(AnimatedImage.Candidate(Emoji.CustomUrl("123", false)));
            Assert.True(AnimatedImage.Candidate("https://cdn.discordapp.com/avatars/1/a_0123abcd.webp?size=40"));
            Assert.False(AnimatedImage.Candidate("https://cdn.discordapp.com/avatars/1/0123abcd.webp?size=40"));
            Assert.True(AnimatedImage.Candidate("https://cdn.discordapp.com/attachments/1/2/cat.gif?ex=1&is=2&hm=3"));
            Assert.False(AnimatedImage.Candidate("https://cdn.discordapp.com/attachments/1/2/cat.png?ex=1"));
            Assert.Equal("https://cdn.discordapp.com/emojis/123.gif?size=48", AnimatedImage.NetUrl(Emoji.CustomUrl("123", true)));
            Assert.Equal("https://cdn.discordapp.com/avatars/1/a_0123abcd.gif?size=40", AnimatedImage.NetUrl("https://cdn.discordapp.com/avatars/1/a_0123abcd.webp?size=40&animated=true"));
            Assert.Equal("https://media.discordapp.net/attachments/1/2/cat.gif?ex=1&is=2&hm=3&=",
                AnimatedImage.NetUrl("https://media.discordapp.net/attachments/1/2/cat.gif?ex=1&is=2&hm=3&=&format=webp&width=242&height=242"));
        }
    
        /// <summary>A 4×4 APNG of three frames from WPF-encoded PNGs: red, a green 2×2 at (2,2) blended over and cleared after, a blue row at (0,0) replacing.</summary>
        private static byte[] Apng()
        {
            byte[] Png(int w, int h, uint argb)
            {
                var px = Enumerable.Repeat(argb, w * h).ToArray();
                var enc = new PngBitmapEncoder(); enc.Frames.Add(BitmapFrame.Create(BitmapSource.Create(w, h, 96, 96, PixelFormats.Bgra32, null, px, w * 4)));
                using (var ms = new MemoryStream()) { enc.Save(ms); return ms.ToArray(); }
            }
            System.Collections.Generic.List<(string t, byte[] d)> Chunks(byte[] b)
            {
                var l = new System.Collections.Generic.List<(string, byte[])>(); var at = 8;
                while (at + 8 <= b.Length) { var n = (b[at] << 24) | (b[at + 1] << 16) | (b[at + 2] << 8) | b[at + 3]; var t = System.Text.Encoding.ASCII.GetString(b, at + 4, 4); l.Add((t, b.Skip(at + 8).Take(n).ToArray())); at += 12 + n; }
                return l;
            }
            byte[] Be(int v) => new[] { (byte)(v >> 24), (byte)(v >> 16), (byte)(v >> 8), (byte)v };
            byte[] Fc(int seq, int w, int h, int x, int y, int delayMs, byte dispose, byte blend) =>
                Be(seq).Concat(Be(w)).Concat(Be(h)).Concat(Be(x)).Concat(Be(y)).Concat(new[] { (byte)(delayMs >> 8), (byte)delayMs, (byte)0x03, (byte)0xE8, dispose, blend }).ToArray();
            var red = Chunks(Png(4, 4, R)); var green = Chunks(Png(2, 2, G)); var blue = Chunks(Png(4, 1, B));
            var outp = new MemoryStream(); outp.Write(new byte[] { 137, 80, 78, 71, 13, 10, 26, 10 }, 0, 8);
            void W(string t, byte[] d)
            {
                outp.Write(Be(d.Length), 0, 4); var tb = System.Text.Encoding.ASCII.GetBytes(t); outp.Write(tb, 0, 4); outp.Write(d, 0, d.Length);
                uint c = 0xFFFFFFFF; foreach (var x in tb.Concat(d)) { c ^= x; for (var k = 0; k < 8; k++) c = (c & 1) != 0 ? 0xEDB88320u ^ (c >> 1) : c >> 1; }
                outp.Write(Be((int)~c), 0, 4);
            }
            W("IHDR", red.First(c => c.t == "IHDR").d);
            W("acTL", Be(3).Concat(Be(0)).ToArray());
            W("fcTL", Fc(0, 4, 4, 0, 0, 100, 0, 0)); foreach (var c in red.Where(c => c.t == "IDAT")) W("IDAT", c.d);
            W("fcTL", Fc(1, 2, 2, 2, 2, 40, 1, 1)); var seq = 2; foreach (var c in green.Where(c => c.t == "IDAT")) W("fdAT", Be(seq++).Concat(c.d).ToArray());
            W("fcTL", Fc(seq++, 4, 1, 0, 0, 0, 0, 0)); foreach (var c in blue.Where(c => c.t == "IDAT")) W("fdAT", Be(seq++).Concat(c.d).ToArray());
            W("IEND", new byte[0]);
            return outp.ToArray();
        }

        [Fact]
        public void Apng_frames_are_composed_with_offsets_blend_and_disposal()
        {
            var bytes = Apng(); Assert.True(DiscordBridge.Apng.Is(bytes));
            var clip = AnimatedImage.Decode(bytes, 0);
            Assert.NotNull(clip); Assert.Equal(3, clip.Frames.Length);
            Assert.Equal(new[] { 100, 40, 100 }, clip.Delays.Select(d => (int)d.TotalMilliseconds));   // a 0 delay plays at 100 ms
            Assert.All(Pixels(clip.Frames[0]), p => Assert.Equal(R, p));
            var f1 = Pixels(clip.Frames[1]); Assert.Equal(G, f1[2 * 4 + 2]); Assert.Equal(G, f1[3 * 4 + 3]); Assert.Equal(R, f1[0]);
            var f2 = Pixels(clip.Frames[2]);   // the green square cleared to transparent after its frame; the blue row replaced row 0
            Assert.Equal(B, f2[0]); Assert.Equal(B, f2[3]); Assert.Equal(T, f2[2 * 4 + 2]); Assert.Equal(R, f2[1 * 4 + 1]);
        }

        [Fact]
        public void Sticker_files_are_animation_candidates_and_lottie_ones_point_at_their_json()
        {
            Assert.True(AnimatedImage.Candidate(StickerInfo.ImageOf("5", 2)));
            Assert.True(AnimatedImage.Candidate(StickerInfo.ImageOf("5", 3)));
            Assert.Equal("https://discord.com/stickers/5.json", StickerInfo.ImageOf("5", 3));
            Assert.True(Lottie.IsUrl(StickerInfo.ImageOf("5", 3))); Assert.False(Lottie.IsUrl(StickerInfo.ImageOf("5", 1)));
            var row = Newtonsoft.Json.JsonConvert.DeserializeObject<StickerInfo>("{\"url\":\"\",\"name\":\"Smile\",\"id\":\"77\",\"format\":3}");
            Assert.Equal("https://discord.com/stickers/77.json", row.Url);   // the web's Lottie canvas has no src
            Assert.Null(Newtonsoft.Json.JsonConvert.DeserializeObject<StickerInfo>("{\"name\":\"x\",\"id\":\"label:1/x,\"}").Url);
        }
    }
}

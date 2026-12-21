using System;
using System.IO;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Xunit;

namespace DiscordBridge.Tests
{
    /// <summary>The plugin's mark and logo (Brand): the path data parses, icon.png sits beside the plugin, the pieces lay out. DISCORDBRIDGE_SHOTS=1 saves brand.png.</summary>
    public class BrandTests
    {
        [Fact]
        public void Mark_fills_the_box_the_icon_is_cut_to()
        {
            var b = Geometry.Parse(Brand.Mark).Bounds;
            Assert.True(Math.Abs(b.X - Brand.MarkBox.X) < 1 && Math.Abs(b.Y - Brand.MarkBox.Y) < 1, b.ToString());
            Assert.True(Math.Abs(b.Right - Brand.MarkBox.Right) < 1 && Math.Abs(b.Bottom - Brand.MarkBox.Bottom) < 1, b.ToString());
            var w = Geometry.Parse(Brand.Wordmark).Bounds;
            Assert.True(w.X > 175 + 464 && w.Right < 175 + 1885, w.ToString());   // right of the mark, inside Logo's canvas
        }

        [Fact]
        public Task Small_mark_keeps_the_outline_and_its_five_holes_apart() => StaTest.Run(() =>
        {
            var g = Brand.SmallMark;
            var b = g.Bounds;
            Assert.True(Math.Abs(b.X - Brand.MarkBox.X) < 1 && Math.Abs(b.Right - Brand.MarkBox.Right) < 1 && Math.Abs(b.Y - Brand.MarkBox.Y) < 1 && Math.Abs(b.Bottom - Brand.MarkBox.Bottom) < 1, b.ToString());
            Assert.True(g.FillContains(new Point(512, 320)));    // the body
            Assert.False(g.FillContains(new Point(364, 468)));   // the eye
            foreach (var hole in new[] { new Point(664, 381), new Point(744, 461), new Point(664, 541), new Point(584, 461) }) Assert.False(g.FillContains(hole), hole.ToString());
            Assert.True(g.FillContains(new Point(664, 461)));    // the middle of the buttons
            Assert.True(g.FillContains(new Point(624, 421)));    // between two neighbors
            Assert.True(g.FillContains(new Point(480, 461)));    // between the eye and the buttons

            // in a theme's 20 px Viewbox the icon is drawn a fifth larger than the square
            var icon = Brand.SidebarIcon(20);
            var box = new Viewbox { Width = 20, Height = 20, Child = icon };
            box.Measure(new Size(20, 20)); box.Arrange(new Rect(0, 0, 20, 20)); box.UpdateLayout();
            var drawn = icon.TransformToAncestor(box).TransformBounds(new Rect(0, 0, icon.ActualWidth, icon.ActualHeight));
            Assert.Equal(24, drawn.Width, 1);
            Assert.Equal(-2, drawn.X, 1);

            // its color is the sidebar item's Foreground, which themes change per state (idle, hover, selected)
            var item = new ContentControl { Foreground = Brushes.Gray, Content = Brand.SidebarIcon(20) };
            item.Resources["TextBrush"] = Brushes.Red;
            item.Measure(new Size(40, 40)); item.Arrange(new Rect(0, 0, 40, 40)); item.UpdateLayout();
            var shape = (System.Windows.Shapes.Path)item.Content;
            Assert.Same(Brushes.Gray, shape.Fill);
            item.Foreground = Brushes.White;
            Assert.Same(Brushes.White, shape.Fill);
            return Task.CompletedTask;
        });

        [Fact]
        public void Icon_png_is_beside_the_plugin_with_room_for_the_mark()
        {
            var icon = Brand.IconImage;
            Assert.NotNull(icon);
            Assert.Equal(icon.PixelWidth, icon.PixelHeight);
            Assert.True(icon.PixelWidth >= 256);
            // the corners are empty, the mark's middle is not: the padded icon of the brand package, not a full-bleed picture
            var px = new byte[4];
            icon.CopyPixels(new Int32Rect(2, 2, 1, 1), px, 4, 0); Assert.Equal(0, px[3]);
            icon.CopyPixels(new Int32Rect(icon.PixelWidth / 2, icon.PixelHeight * 3 / 10, 1, 1), px, 4, 0); Assert.Equal(255, px[3]);
        }

        [Fact]
        public Task Logo_and_sidebar_mark_lay_out() => StaTest.Run(() =>
        {
            var row = new StackPanel { Margin = new Thickness(16) };
            foreach (var dark in new[] { true, false })
            {
                var logo = Brand.Logo(40);
                var mark = Brand.MarkIcon(20); mark.HorizontalAlignment = HorizontalAlignment.Left; mark.Margin = new Thickness(0, 12, 0, 0);
                var sp = new StackPanel { Margin = new Thickness(16) }; sp.Children.Add(logo); sp.Children.Add(mark);
                var card = new Border { Background = new SolidColorBrush(dark ? Color.FromRgb(0x1E, 0x1F, 0x22) : Colors.White), Child = sp };
                card.Resources["TextBrush"] = new SolidColorBrush(dark ? Colors.White : Color.FromRgb(0x09, 0x0D, 0x48));
                row.Children.Add(card);
                if (!dark) continue;
                row.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity)); row.Arrange(new Rect(row.DesiredSize)); row.UpdateLayout();
                Assert.Equal(40, logo.ActualHeight, 1);
                Assert.InRange(logo.ActualWidth, 200, 240);   // 1885 : 343.5 at 40 px
                Assert.Equal(20, mark.ActualWidth, 1);
                Assert.IsType<Image>(((Canvas)logo.Child).Children[0]);   // the gradient mark, not the one-color stand-in
            }
            if (Environment.GetEnvironmentVariable("DISCORDBRIDGE_SHOTS") != null)
            {
                row.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity)); row.Arrange(new Rect(row.DesiredSize)); row.UpdateLayout();
                var rtb = new RenderTargetBitmap((int)Math.Ceiling(row.DesiredSize.Width) * 2, (int)Math.Ceiling(row.DesiredSize.Height) * 2, 192, 192, PixelFormats.Pbgra32); rtb.Render(row);
                var enc = new PngBitmapEncoder(); enc.Frames.Add(BitmapFrame.Create(rtb));
                Directory.CreateDirectory(Path.Combine(Path.GetTempPath(), "DiscordBridge.Tests"));
                using (var f = File.Create(Path.Combine(Path.GetTempPath(), "DiscordBridge.Tests", "brand.png"))) enc.Save(f);
            }
            return Task.CompletedTask;
        });
    }
}

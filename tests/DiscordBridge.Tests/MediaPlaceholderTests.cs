using System;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Markup;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Xunit;

namespace DiscordBridge.Tests
{
    /// <summary>The default cards' media placeholders, in a window without an Application (the opt-in SidebarRender run owns one on its own thread).</summary>
    public class MediaPlaceholderTests
    {
        /// <summary>
        /// The default cards draw `DiscordBridge_MediaPlaceholderStyle` for media the row has but cannot draw — a "GIF" and an image slot without
        /// URL, a video without a poster, an image whose file does not load — naming the kind; a URL filled in place replaces it with the image on the same card.
        /// </summary>
        [Fact]
        public Task Media_placeholders_stand_in_until_the_media_loads() => Sta(async () =>
        {
            var dir = Path.Combine(Path.GetTempPath(), "DiscordBridge.Tests"); Directory.CreateDirectory(dir);
            var png = Path.Combine(dir, Guid.NewGuid().ToString("N") + ".png");
            var bmp = BitmapSource.Create(2, 2, 96, 96, PixelFormats.Bgra32, null, new byte[16], 8);
            using (var f = File.Create(png)) { var enc = new PngBitmapEncoder(); enc.Frames.Add(BitmapFrame.Create(bmp)); enc.Save(f); }
            var d = BridgeElements.LoadTheme(BridgeElements.ThemeFile);
            using (var s = File.OpenRead(EnglishResources.EnUs)) d.MergedDictionaries.Add((ResourceDictionary)XamlReader.Load(s));
            var gif = new EmbedInfo { Inline = true, Gifv = true };
            var slot = new AttachmentInfo { Type = "image", Url = "" };
            var video = new AttachmentInfo { Type = "video", Url = "https://example.invalid/a.mp4" };                // no poster (not a Discord link)
            var broken = new AttachmentInfo { Type = "image", Url = new Uri(Path.Combine(dir, "missing-" + Guid.NewGuid().ToString("N") + ".png")).AbsoluteUri };
            var link = new EmbedInfo();                                                                          // unmarked, nothing to draw: no placeholder, no gap
            var panel = new StackPanel { Resources = d };
            foreach (var item in new object[] { gif, slot, video, broken, link })
                panel.Children.Add(new ContentControl { Content = item, ContentTemplate = (DataTemplate)d[item is EmbedInfo ? "DiscordBridge_EmbedCard" : "DiscordBridge_AttachmentCard"] });
            var w = new Window { Content = panel, Width = 600, Height = 800, Left = -20000, Top = -20000, ShowActivated = false, ShowInTaskbar = false, WindowStyle = WindowStyle.None };
            w.Show(); await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
            var style = d["DiscordBridge_MediaPlaceholderStyle"];
            ContentControl Card(object item) => panel.Children.Cast<ContentControl>().Single(c => c.Content == item);
            ContentControl Placeholder(object item) => Visuals(Card(item)).OfType<ContentControl>().Single(c => c.Style == style);
            string Word(object item) { var p = Placeholder(item); return p.IsVisible ? ((TextBlock)p.Template.FindName("kind", p)).Text : null; }
            Assert.Equal("GIF", Word(gif)); Assert.Equal("Image", Word(slot)); Assert.Equal("Video", Word(video));
            Assert.True(broken.MediaMissing, "a file that does not load reports itself"); Assert.Equal("Image", Word(broken));
            Assert.Null(Word(link));
            Image Drawn(object item) => Visuals(Card(item)).OfType<Image>().First(i => BridgeElements.GetAnimatedSource(i) != null);

            var url = new Uri(png).AbsoluteUri;
            gif.ImageUrl = url; slot.Url = url; await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
            Assert.Null(Word(gif)); Assert.Null(Word(slot));
            Assert.NotNull(Drawn(gif).Source); Assert.NotNull(Drawn(slot).Source);
            Assert.Equal("Video", Word(video));                                                                  // no poster: the placeholder stays (a click on it plays)
            w.Close();
            try { File.Delete(png); } catch { }
        });

        /// <summary>The default player's bar binds the playing video's state (its DataContext is `Playback`, not the attachment): every button
        /// carries its media verb, the time reads, and a YouTube card (by its thumbnail alone) offers play.</summary>
        [Fact]
        public Task Player_bar_binds_the_playback() => Sta(async () =>
        {
            var d = BridgeElements.LoadTheme(BridgeElements.ThemeFile);
            using (var s = File.OpenRead(EnglishResources.EnUs)) d.MergedDictionaries.Add((ResourceDictionary)XamlReader.Load(s));
            var video = new AttachmentInfo { Type = "video", Url = "https://example.invalid/a.mp4", MessageId = "1500" };
            var tube = new EmbedInfo { Title = "t", Url = "https://www.youtube.com/", ImageUrl = "https://example.invalid/none.jpg" };
            var panel = new StackPanel { Resources = d };
            panel.Children.Add(new ContentControl { Content = video, ContentTemplate = (DataTemplate)d["DiscordBridge_AttachmentCard"] });
            panel.Children.Add(new ContentControl { Content = tube, ContentTemplate = (DataTemplate)d["DiscordBridge_EmbedCard"] });
            var w = new Window { Content = panel, Width = 600, Height = 800, Left = -20000, Top = -20000, ShowActivated = false, ShowInTaskbar = false, WindowStyle = WindowStyle.None };
            w.Show(); await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
            var pb = new MediaPlayback { Duration = 200, Position = 65 };
            video.Playback = pb; pb.Paused = true; await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
            var buttons = Visuals(panel).OfType<Button>().Select(b => b.CommandParameter as string).Where(c => c != null).ToList();
            Assert.Contains("media.toggle", buttons); Assert.Contains("media.mute", buttons); Assert.Contains("media.fullscreen", buttons);
            Assert.Contains(Visuals(panel).OfType<TextBlock>(), t => t.Text == "1:05 / 3:20");
            Assert.Contains(Visuals(panel).OfType<Slider>(), s => s.Maximum == 200 && s.Value == 65);
            Assert.DoesNotContain("media.play:1500|e0", buttons);
            tube.ImageUrl = "https://i.ytimg.com/vi/aqz-KE-bpKQ/maxresdefault.jpg"; tube.MessageId = "1500"; await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
            Assert.Contains("media.play:1500|e0", Visuals(panel).OfType<Button>().Select(b => b.CommandParameter as string));
            w.Close();
        });

        /// <summary>A press on the seek bar's track (Slider marks it handled itself), a player report before the release, then the release: one
        /// seek to where the bar was let go, and the report did not move it meanwhile.</summary>
        [Fact]
        public Task A_click_on_the_seek_bars_track_seeks_even_when_the_player_reports_between_press_and_release() => Sta(async () =>
        {
            var seeks = new System.Collections.Generic.List<double>();
            var pb = new MediaPlayback { Duration = 200, Position = 10, Seeker = s => seeks.Add(s) };
            var bar = new Slider { Minimum = 0, Maximum = 200, Width = 400, DataContext = pb };
            bar.SetBinding(RangeBase.ValueProperty, new System.Windows.Data.Binding(nameof(MediaPlayback.SeekPosition)) { Mode = System.Windows.Data.BindingMode.OneWay });
            BridgeElements.SetSeekBar(bar, true);
            var w = new Window { Content = bar, Width = 500, Height = 100, Left = -20000, Top = -20000, ShowActivated = false, ShowInTaskbar = false, WindowStyle = WindowStyle.None };
            w.Show(); await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
            MouseButtonEventArgs Press(RoutedEvent ev) => new MouseButtonEventArgs(Mouse.PrimaryDevice, 0, MouseButton.Left) { RoutedEvent = ev, Handled = true };   // Slider's class handler marked it
            bar.RaiseEvent(Press(UIElement.PreviewMouseLeftButtonDownEvent));
            bar.SetCurrentValue(RangeBase.ValueProperty, 150.0);                                                // move-to-point
            pb.Position = 11;                                                                                    // the player's report
            Assert.Equal(150.0, bar.Value);
            bar.RaiseEvent(Press(UIElement.PreviewMouseLeftButtonUpEvent));
            Assert.Equal(new[] { 150.0 }, seeks);
            w.Close();
        });

        private static System.Collections.Generic.IEnumerable<DependencyObject> Visuals(DependencyObject d)
        {
            for (var i = 0; i < VisualTreeHelper.GetChildrenCount(d); i++)
            {
                var c = VisualTreeHelper.GetChild(d, i); yield return c;
                foreach (var x in Visuals(c)) yield return x;
            }
        }

        private static Task Sta(Func<Task> body)
        {
            var tcs = new TaskCompletionSource<bool>();
            var t = new Thread(() =>
            {
                var d = Dispatcher.CurrentDispatcher;
                SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext(d));
                d.InvokeAsync(async () => { try { await body(); tcs.SetResult(true); } catch (Exception ex) { tcs.SetException(ex); } finally { d.InvokeShutdown(); } });
                Dispatcher.Run();
            });
            t.SetApartmentState(ApartmentState.STA); t.IsBackground = true; t.Start();
            return tcs.Task;
        }
    }
}

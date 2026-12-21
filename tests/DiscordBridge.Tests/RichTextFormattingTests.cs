using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Xunit;

namespace DiscordBridge.Tests
{
    /// <summary>The one renderer draws Discord's formatting: styled runs, list bullets, spoilers hidden until clicked, quote and code boxes, no raw markers.</summary>
    [Collection("Wpf")]   // one WPF Application per AppDomain: the classes that draw run one after the other
    public class RichTextFormattingTests
    {
        private const string Md = "# Heading\n**bold** *it* __under__ ~~gone~~ `code` ||secret|| <t:1793451600:t>\n> quoted **line**\n> two\n- one\n- two\n  - nested\n1. first\n```cs\nvar x = 1;\n```\n-# small print";

        private static IEnumerable<Inline> All(InlineCollection c)
        {
            foreach (var i in c) { yield return i; if (i is Span s) foreach (var x in All(s.Inlines)) yield return x; }
        }
        private static IEnumerable<TextBlock> Boxes(TextBlock tb) =>
            All(tb.Inlines).OfType<InlineUIContainer>().Select(u => (u.Child as Border)?.Child as TextBlock).Where(x => x != null);

        [Fact]
        public Task Raw_markdown_renders_styled_without_markers() => Sta(async () =>
        {
            // the default keys on a host of its own (one Application per AppDomain: the sidebar render test owns it)
            var parts = Markdown.Stylize(Emoji.Split(Md, null), Markdown.Parse(Md), "m1");
            var tb = new TextBlock { TextWrapping = TextWrapping.Wrap, FontSize = 16, Width = 480, Foreground = Brushes.White };
            var host = new Border { Background = new SolidColorBrush(Color.FromRgb(0x31, 0x33, 0x38)), Padding = new Thickness(12), Child = tb };
            host.Resources.MergedDictionaries.Add(BridgeElements.LoadTheme("DefaultTemplates.xaml"));
            BridgeElements.SetRichText(tb, parts);
            var runs = All(tb.Inlines).OfType<Run>().ToList();
            var text = string.Concat(runs.Select(r => r.Text));
            Assert.DoesNotContain("**", text); Assert.DoesNotContain("```", text); Assert.DoesNotContain("||", text); Assert.DoesNotContain("<t:", text);
            Assert.Equal(FontWeights.Bold, runs.Single(r => r.Text == "bold").FontWeight);
            Assert.Equal(FontStyles.Italic, runs.Single(r => r.Text == "it").FontStyle);
            Assert.Contains(TextDecorations.Underline[0], runs.Single(r => r.Text == "under").TextDecorations);
            Assert.Contains(TextDecorations.Strikethrough[0], runs.Single(r => r.Text == "gone").TextDecorations);
            Assert.True(runs.Single(r => r.Text == "Heading").FontSize > 16);
            Assert.True(runs.Single(r => r.Text == "small print").FontSize < 16);
            Assert.Equal(Markdown.TimeText(1793451600, "t"), runs.Single(r => r.ToolTip is string).Text);
            Assert.Equal(new[] { "• ", "• ", "    • ", "1. " }, runs.Where(r => r.Text.Trim() == "•" || r.Text.Trim() == "1.").Select(r => r.Text));
            var boxes = Boxes(tb).ToList();
            Assert.Equal(2, boxes.Count);   // the quote (two raw lines, one box) and the code block
            Assert.Equal("quoted line\ntwo", string.Concat(All(boxes[0].Inlines).OfType<Run>().Select(r => r.Text)).Replace("\r", ""));
            Assert.Equal("var x = 1;", string.Concat(All(boxes[1].Inlines).OfType<Run>().Select(r => r.Text)));
            // a spoiler: hidden (its own style), a click reveals it, the redraw keeps it revealed
            var secret = runs.Single(r => r.Text == "secret");
            Assert.Equal(tb.FindResource("DiscordBridge_SpoilerStyle"), secret.Style);
            secret.RaiseEvent(new System.Windows.Input.MouseButtonEventArgs(System.Windows.Input.Mouse.PrimaryDevice, 0, System.Windows.Input.MouseButton.Left) { RoutedEvent = UIElement.MouseLeftButtonDownEvent });
            var again = All(tb.Inlines).OfType<Run>().Single(r => r.Text == "secret");
            Assert.NotSame(secret, again); Assert.NotEqual(tb.FindResource("DiscordBridge_SpoilerStyle"), again.Style);
            // a spoiler Discord Desktop keeps hidden (no text anywhere yet): the message is its hidden box, never nothing
            var hidden = new TextBlock { FontSize = 16 }; var hostH = new Border { Child = hidden }; hostH.Resources.MergedDictionaries.Add(BridgeElements.LoadTheme("DefaultTemplates.xaml"));
            BridgeElements.SetRichText(hidden, Markdown.Stylize(Emoji.Split("", null), new List<FormatSpan> { new FormatSpan { At = 0, Length = 0, Kind = "spoiler" } }, "m2"));
            var box = All(hidden.Inlines).OfType<Run>().Single();
            Assert.True(box.Text.Length > 0 && box.Text.Trim().Length == 0); Assert.Equal(hidden.FindResource("DiscordBridge_SpoilerStyle"), box.Style);
            if (Environment.GetEnvironmentVariable("DISCORDBRIDGE_SHOTS") != null)
            {
                var w = new Window { Content = host, SizeToContent = SizeToContent.WidthAndHeight, Left = -20000, Top = -20000, ShowActivated = false, ShowInTaskbar = false, WindowStyle = WindowStyle.None };
                w.Show(); await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
                var rtb = new RenderTargetBitmap((int)w.ActualWidth, (int)w.ActualHeight, 96, 96, PixelFormats.Pbgra32); rtb.Render(w);
                var enc = new PngBitmapEncoder(); enc.Frames.Add(BitmapFrame.Create(rtb));
                Directory.CreateDirectory(Path.Combine(Path.GetTempPath(), "DiscordBridge.Tests"));
                using (var f = File.Create(Path.Combine(Path.GetTempPath(), "DiscordBridge.Tests", "richtext-formatting.png"))) enc.Save(f);
                w.Close();
            }
        });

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

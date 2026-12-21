using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace DiscordBridge
{
    public static partial class BridgeElements
    {
        /// <summary>
        /// Discord text with its emoji as images (WPF on .NET Framework draws color emoji white): `db:BridgeElements.RichText="{Binding Name}"` on a
        /// TextBlock; themes use DiscordBridge_RichTextStyle with the text in Tag. A string: standard emoji (Twemoji) and Discord's `&lt;:name:id&gt;` /
        /// `&lt;a:name:id&gt;` markup; a `:name:` stays text — names (servers, channels, threads, people, tags) hold Unicode emoji only, and a name is
        /// no proof of a custom emoji's id. Parts the view-model resolved (`MessageInfo.Parts`, `ReplyParts`) or a MessageInfo draw as they are;
        /// anything else as its ToString(). Emoji are 1.25 em, centered on the line; trimming and wrapping work as on plain text.
        /// </summary>
        public static readonly DependencyProperty RichTextProperty = DependencyProperty.RegisterAttached("RichText", typeof(object), typeof(BridgeElements), new PropertyMetadata(null, (d, e) =>
        {
            if (d is TextBlock tb) Render(tb, Linked(PartsOf(e.NewValue), GetLinkTo(tb)), 1.25);
        }));
        public static object GetRichText(DependencyObject d) => d.GetValue(RichTextProperty);
        public static void SetRichText(DependencyObject d, object v) => d.SetValue(RichTextProperty, v);

        /// <summary>Beside RichText: the whole text is one link to this URL (an embed's title, DiscordBridge_EmbedTitleStyle); a click runs link.open.</summary>
        public static readonly DependencyProperty LinkToProperty = DependencyProperty.RegisterAttached("LinkTo", typeof(string), typeof(BridgeElements), new PropertyMetadata(null, (d, e) =>
        {
            if (d is TextBlock tb) Render(tb, Linked(PartsOf(GetRichText(tb)), e.NewValue as string), 1.25);
        }));
        public static string GetLinkTo(DependencyObject d) => (string)d.GetValue(LinkToProperty);
        public static void SetLinkTo(DependencyObject d, string v) => d.SetValue(LinkToProperty, v);
        private static IList<TextPart> Linked(IList<TextPart> parts, string url) =>
            string.IsNullOrEmpty(url) || parts == null ? parts
            : parts.Select(p => new TextPart { Text = p.Text, ImageUrl = p.ImageUrl, LinkUrl = url, OpenCommand = "link.open:" + url }).ToList();

        private static IList<TextPart> PartsOf(object v) =>
            v == null ? null : v is IList<TextPart> parts ? parts : v is MessageInfo m ? m.Parts ?? Emoji.SplitMarkup(m.Text) : Emoji.SplitMarkup(v as string ?? v.ToString());

        /// <summary>
        /// Message text as runs and inline emoji images (`MessageInfo.Parts`, else `Text`): `db:BridgeElements.MessageBody="{Binding}"` on a TextBlock.
        /// A message of emoji only (≤ 27, like Discord) draws them large; links (`TextPart.LinkUrl`) are Hyperlinks. The RichText renderer at 1.375 em.
        /// </summary>
        public static readonly DependencyProperty MessageBodyProperty = DependencyProperty.RegisterAttached("MessageBody", typeof(MessageInfo), typeof(BridgeElements), new PropertyMetadata(null, (d, e) =>
        {
            if (!(d is TextBlock tb)) return;
            // the view-model re-sets Parts on a shown row (the web fill's custom emoji): a binding to it redraws; the row's instance stays the same
            var before = tb.GetValue(BodyPartsProperty);
            if (e.NewValue is MessageInfo m) BindingOperations.SetBinding(tb, BodyPartsProperty, new Binding(nameof(MessageInfo.Parts)) { Source = m, Mode = BindingMode.OneWay });
            else BindingOperations.ClearBinding(tb, BodyPartsProperty);
            if (ReferenceEquals(before, tb.GetValue(BodyPartsProperty))) RenderBody(tb);   // else BodyParts' change drew it
        }));
        private static readonly DependencyProperty BodyPartsProperty = DependencyProperty.RegisterAttached("BodyParts", typeof(object), typeof(BridgeElements), new PropertyMetadata(null, (d, e) =>
        {
            if (d is TextBlock tb) RenderBody(tb);
        }));
        private static void RenderBody(TextBlock tb)
        {
            var parts = PartsOf(tb.GetValue(MessageBodyProperty));
            var emojiOnly = parts != null && parts.Count(x => x.IsEmoji) is int n && n > 0 && n <= 27 && parts.All(x => x.IsEmoji || string.IsNullOrWhiteSpace(x.Text));
            Render(tb, parts, 1.375, emojiOnly ? 48 : 0);
        }
        public static MessageInfo GetMessageBody(DependencyObject d) => (MessageInfo)d.GetValue(MessageBodyProperty);
        public static void SetMessageBody(DependencyObject d, MessageInfo v) => d.SetValue(MessageBodyProperty, v);

        /// <summary>
        /// The one emoji renderer: runs, emoji images sized `em` × the font (or `fixedSize`), links as Hyperlinks in DiscordBridge_LinkBrush (the URL
        /// as tooltip; a click runs `link.open` on the view-model), and Discord's formatting (`TextPart.Style`): bold, italic, underline, strike,
        /// inline code (DiscordBridge_CodeStyle), headings, subtext (DiscordBridge_SubtextStyle), list items with Discord's bullet or number, spoilers
        /// (hidden until clicked, DiscordBridge_SpoilerStyle; plugin state), timestamps in local time (DiscordBridge_TimestampStyle), quotes and code
        /// blocks as boxes of their own (DiscordBridge_QuoteStyle, DiscordBridge_CodeBlockStyle). Raw Markdown markers are not drawn. An emoji whose
        /// image fails falls back to its characters. Text without any of these stays a plain Text.
        /// </summary>
        internal static void Render(TextBlock tb, IList<TextPart> parts, double em, double fixedSize = 0)
        {
            if (parts == null || !parts.Any(p => p.IsEmoji || p.IsLink || p.IsMention || p.Style != TextStyle.None)) { tb.Text = parts == null ? "" : string.Concat(parts.Select(p => p.Text)); return; }
            tb.Inlines.Clear();
            Fill(tb, tb, tb.Inlines, parts, em, fixedSize, () => Render(tb, parts, em, fixedSize));
        }

        /// <summary>Spoilers the user revealed (`TextPart.SpoilerKey`): plugin state, kept while the plugin runs, never sent to Discord.</summary>
        private static readonly HashSet<string> Revealed = new HashSet<string>();
        internal static bool IsRevealed(TextPart p) { lock (Revealed) return p.SpoilerKey != null && Revealed.Contains(p.SpoilerKey); }

        /// <summary>`parts` into `target` (the text block `tb`'s inlines, or a quote / code box's own); `top` = the outer block (font size, view-model).</summary>
        private static void Fill(TextBlock top, TextBlock tb, InlineCollection target, IList<TextPart> parts, double em, double fixedSize, Action redraw)
        {
            var px = fixedSize > 0 ? fixedSize : tb.FontSize * em;
            var decode = (int)Math.Max(32, px * 2);
            Hyperlink link = null; string linkCmd = null; var lineStart = true; var afterBlock = false;
            InlineCollection Into(TextPart part)
            {
                if (!part.IsLink) { link = null; linkCmd = null; return target; }
                if (link != null && linkCmd == part.OpenCommand) return link.Inlines;   // one Hyperlink over a link's runs and emoji
                link = new Hyperlink { ToolTip = part.LinkUrl, Cursor = Cursors.Hand }; linkCmd = part.OpenCommand;
                if (part.IsMention) Chip(link);   // a channel chip
                else link.SetResourceReference(TextElement.ForegroundProperty, ResourcePrefix + "LinkBrush");
                var cmd = part.OpenCommand; link.Click += (s, a) => { a.Handled = true; if (VmFor(top) is BridgeViewModel vm && vm.Run.CanExecute(cmd)) vm.Run.Execute(cmd); };
                target.Add(link); return link.Inlines;
            }
            for (var i = 0; i < parts.Count; i++)
            {
                var part = parts[i];
                // a quote or a code block: one box over the run of parts that carry it (a code block inside a quote: the quote's box draws it)
                var block = part.Has(TextStyle.Quote) ? TextStyle.Quote : part.Has(TextStyle.CodeBlock) ? TextStyle.CodeBlock : TextStyle.None;
                if (block != TextStyle.None && !part.Has(TextStyle.Marker))
                {
                    var run = new List<TextPart>();
                    for (; i < parts.Count; i++)
                    {
                        if (!parts[i].Has(block))
                        {   // raw Markdown's next "> " between two quoted lines: the same box
                            var j = i; while (j < parts.Count && parts[j].Has(TextStyle.Marker) && !parts[j].Has(block)) j++;
                            if (j == i || j >= parts.Count || !parts[j].Has(block)) break;
                            for (; i < j; i++) run.Add(parts[i]);
                        }
                        var q = parts[i].With(parts[i].Text); q.Style &= ~block; run.Add(q);
                    }
                    i--;
                    var last = run[run.Count - 1]; if (!last.IsEmoji && last.Text.EndsWith("\n")) run[run.Count - 1] = last.With(last.Text.TrimEnd('\n'));
                    link = null; linkCmd = null;
                    if (!lineStart) target.Add(new LineBreak());
                    target.Add(Box(top, block, run, em, redraw));
                    lineStart = false; afterBlock = true;
                    continue;
                }
                if (part.ListMarker != null)
                {
                    if (!lineStart) target.Add(new LineBreak());
                    target.Add(new Run(new string(' ', 4 * Math.Max(0, part.ListDepth - 1)) + part.ListMarker + " "));
                    lineStart = false; afterBlock = false;
                }
                if (part.Has(TextStyle.Marker)) continue;   // raw Markdown (a message as Discord's HTTP cache holds it): Discord draws no markers
                var text = part.Text ?? "";
                if (afterBlock && (text.Length > 0 || part.IsEmoji)) { afterBlock = false; if (!text.StartsWith("\n")) target.Add(new LineBreak()); }   // the box ended its line
                var into = Into(part);
                if (part.IsMention && !part.IsLink) { var chip = MentionChip(part); Styled(chip, part, top, em, false, redraw); into.Add(chip); lineStart = false; continue; }
                if (!part.IsEmoji && text.Length == 0 && part.Has(TextStyle.Spoiler))
                {   // a spoiler whose text this tier cannot read (Discord Desktop keeps it out of UIA and IA2): its hidden box; a click reveals it in
                    // Discord (msg.spoiler), whose next read carries the text, shown revealed
                    var box = new Run(new string('\u2007', 6)); box.SetResourceReference(FrameworkContentElement.StyleProperty, ResourcePrefix + "SpoilerStyle");
                    var key = part.SpoilerKey;
                    if (key != null && !key.StartsWith("|"))
                    {
                        box.Cursor = Cursors.Hand; var cmd = "msg.spoiler:" + key;
                        box.MouseLeftButtonDown += (s, a) => { a.Handled = true; lock (Revealed) Revealed.Add(key); if (VmFor(top) is BridgeViewModel vm && vm.Run.CanExecute(cmd)) vm.Run.Execute(cmd); };
                    }
                    into.Add(box); lineStart = false; continue;
                }
                if (!part.IsEmoji)
                {
                    var shown = part.Has(TextStyle.Timestamp) && part.Epoch is long epoch ? Markdown.TimeText(epoch, part.TimeFormat) ?? text : text;
                    var r = new Run(shown); Styled(r, part, top, em, false, redraw);
                    if (part.Has(TextStyle.Timestamp) && part.Epoch is long at) r.ToolTip = Markdown.TimeText(at, "F");
                    into.Add(r); if (shown.Length > 0) lineStart = shown.EndsWith("\n");
                    continue;
                }
                var fallback = part.Text;
                var src = UrlToImage.Convert(part.ImageUrl, typeof(ImageSource), decode, CultureInfo.InvariantCulture) as ImageSource;
                if (src == null) { var fr = new Run(fallback); Styled(fr, part, top, em, false, redraw); into.Add(fr); lineStart = false; continue; }
                var img = new Image { Stretch = Stretch.Uniform, ToolTip = fallback, Source = src };
                var scale = part.Has(TextStyle.Heading) ? HeadingScale(part.HeadingLevel) : part.Has(TextStyle.Subtext) ? SubtextScale : 1;
                if (fixedSize > 0) img.Width = img.Height = fixedSize;
                else { var size = new Binding("FontSize") { Source = top, Converter = Em, ConverterParameter = em * scale }; img.SetBinding(FrameworkElement.WidthProperty, size); img.SetBinding(FrameworkElement.HeightProperty, size); }
                if (part.Has(TextStyle.Spoiler) && !IsRevealed(part)) img.Opacity = 0;
                RenderOptions.SetBitmapScalingMode(img, BitmapScalingMode.HighQuality);
                var c = new InlineUIContainer(img) { BaselineAlignment = BaselineAlignment.Center };
                void Fail() { if (c.Parent == null) return; into.InsertBefore(c, new Run(fallback)); into.Remove(c); }
                img.ImageFailed += (s, a) => Fail();
                if (src is BitmapImage bi && bi.IsDownloading) bi.DownloadFailed += (s, a) => tb.Dispatcher.BeginInvoke((Action)Fail);
                Animate(img, part.ImageUrl, decode);
                into.Add(c); lineStart = false;
            }
        }

        private const double SubtextScale = 0.8125;   // Discord: 13 px under 16 px text
        private static double HeadingScale(int level) => level == 1 ? 1.5 : level == 2 ? 1.25 : 1.0;   // Discord: 24 / 20 / 16 px over 16 px text, bold

        /// <summary>
        /// A part's formatting on its inline (the message renderer and ComposeBox share it). `composer`: Markdown markers dimmed
        /// (DiscordBridge_MarkdownMarkerStyle), spoilers tinted instead of hidden, no timestamp chip.
        /// </summary>
        internal static void Styled(System.Windows.Documents.TextElement inl, TextPart p, FrameworkElement sizeSource, double em, bool composer, Action redraw = null)
        {
            if (p.Style == TextStyle.None) return;
            if (composer && p.Has(TextStyle.Marker)) { inl.SetResourceReference(FrameworkContentElement.StyleProperty, ResourcePrefix + "MarkdownMarkerStyle"); return; }
            if (p.Has(TextStyle.Code) || p.Has(TextStyle.CodeBlock) && composer) { if (!p.IsMention) inl.SetResourceReference(FrameworkContentElement.StyleProperty, ResourcePrefix + "CodeStyle"); }
            else if (p.Has(TextStyle.Timestamp) && !composer) inl.SetResourceReference(FrameworkContentElement.StyleProperty, ResourcePrefix + "TimestampStyle");
            else if (p.Has(TextStyle.Subtext)) inl.SetResourceReference(FrameworkContentElement.StyleProperty, ResourcePrefix + "SubtextStyle");
            if (p.Has(TextStyle.Bold) || p.Has(TextStyle.Heading)) inl.FontWeight = FontWeights.Bold;
            if (p.Has(TextStyle.Italic)) inl.FontStyle = FontStyles.Italic;
            var scale = p.Has(TextStyle.Heading) ? HeadingScale(p.HeadingLevel) : p.Has(TextStyle.Subtext) ? SubtextScale : 1;
            if (scale != 1 && sizeSource != null) inl.SetBinding(System.Windows.Documents.TextElement.FontSizeProperty, new Binding("FontSize") { Source = sizeSource, Converter = Em, ConverterParameter = scale });
            if (inl is Inline line && (p.Has(TextStyle.Underline) || p.Has(TextStyle.Strike)))
            {
                var d = new TextDecorationCollection();
                if (p.Has(TextStyle.Underline)) d.Add(TextDecorations.Underline);
                if (p.Has(TextStyle.Strike)) d.Add(TextDecorations.Strikethrough);
                line.TextDecorations = d;
            }
            if (!p.Has(TextStyle.Spoiler)) return;
            if (composer || IsRevealed(p)) { inl.SetResourceReference(System.Windows.Documents.TextElement.BackgroundProperty, ResourcePrefix + "SpoilerRevealedBrush"); return; }
            // hidden: the text in the spoiler's own color on it; a click reveals every part of this spoiler (Discord's), here only
            inl.SetResourceReference(FrameworkContentElement.StyleProperty, ResourcePrefix + "SpoilerStyle");
            inl.Cursor = Cursors.Hand;
            var key = p.SpoilerKey;
            inl.MouseLeftButtonDown += (s, a) => { a.Handled = true; lock (Revealed) Revealed.Add(key); redraw?.Invoke(); };
        }

        /// <summary>A quote (DiscordBridge_QuoteStyle: Discord's bar on the left) or a code block (DiscordBridge_CodeBlockStyle) as a box on its own
        /// line, its parts drawn by the same renderer inside; as wide as the text block at most.</summary>
        private static InlineUIContainer Box(TextBlock top, TextStyle kind, List<TextPart> parts, double em, Action redraw)
        {
            var inner = new TextBlock { TextWrapping = TextWrapping.Wrap };
            inner.SetBinding(TextBlock.FontSizeProperty, new Binding("FontSize") { Source = top });
            inner.SetBinding(TextBlock.ForegroundProperty, new Binding("Foreground") { Source = top });
            if (kind == TextStyle.CodeBlock) inner.SetResourceReference(FrameworkElement.StyleProperty, ResourcePrefix + "CodeBlockTextStyle");   // its font
            else inner.SetBinding(TextBlock.FontFamilyProperty, new Binding("FontFamily") { Source = top });
            var box = new Border { Child = inner };
            box.SetResourceReference(FrameworkElement.StyleProperty, ResourcePrefix + (kind == TextStyle.Quote ? "QuoteStyle" : "CodeBlockStyle"));
            box.SetBinding(FrameworkElement.MaxWidthProperty, new Binding("ActualWidth") { Source = top, Converter = BoxWidth });
            Fill(top, inner, inner.Inlines, parts, em, 0, redraw);
            return new InlineUIContainer(box) { BaselineAlignment = BaselineAlignment.Bottom };
        }
        private static readonly WidthLeft BoxWidth = new WidthLeft();
        /// <summary>The text block's width as a box's MaxWidth; none while the block has no width yet.</summary>
        private sealed class WidthLeft : IValueConverter
        {
            public object Convert(object value, Type t, object p, CultureInfo c) => value is double d && d > 40 ? d - 4 : double.PositiveInfinity;
            public object ConvertBack(object value, Type t, object p, CultureInfo c) => throw new NotSupportedException();
        }

        /// <summary>A user or role mention as Discord's chip (DiscordBridge_MentionStyle); a colored role: its color on a tint of it.</summary>
        private static Run MentionChip(TextPart part)
        {
            var run = new Run(part.Text); Chip(run);
            Color c;
            try { c = string.IsNullOrEmpty(part.MentionColor) ? default(Color) : (Color)ColorConverter.ConvertFromString(part.MentionColor); }
            catch (FormatException) { c = default(Color); }
            if (c.A != 0) { run.Foreground = new SolidColorBrush(c); run.Background = new SolidColorBrush(Color.FromArgb(0x26, c.R, c.G, c.B)); }
            return run;
        }
        /// <summary>Every mention chip's look, one key (`DiscordBridge_MentionStyle`, an Inline style).</summary>
        private static void Chip(System.Windows.Documents.Inline e) => e.SetResourceReference(FrameworkContentElement.StyleProperty, ResourcePrefix + "MentionStyle");

        private static readonly EmScale Em = new EmScale();
        private sealed class EmScale : IValueConverter
        {
            public object Convert(object value, Type t, object p, CultureInfo c) => Math.Round((value is double d ? d : 12) * (p is double k ? k : 1));
            public object ConvertBack(object value, Type t, object p, CultureInfo c) => throw new NotSupportedException();
        }

        /// <summary>
        /// The plugin's view-model, for pieces outside its lists and views (a theme's own ItemsControl over `{PluginSettings Path=…}`): set once by
        /// the plugin. The dashboard and tests find theirs through the DataContext chain.
        /// </summary>
        public static BridgeViewModel Host { get; set; }

        /// <summary>
        /// The view-model an element works for: the nearest DataContext up the tree that is one (a list's, the sidebar's), else `Host`. A context
        /// menu continues at the element it opened on (its popup is no child of the row).
        /// </summary>
        internal static BridgeViewModel VmFor(DependencyObject d)
        {
            for (; d != null; d = d is ContextMenu cm && cm.PlacementTarget != null ? cm.PlacementTarget
                    : d is Visual || d is System.Windows.Media.Media3D.Visual3D ? VisualTreeHelper.GetParent(d) : LogicalTreeHelper.GetParent(d))
                if (d is FrameworkElement f && f.DataContext is BridgeViewModel vm) return vm;
                else if (d is FrameworkContentElement fc && fc.DataContext is BridgeViewModel cvm) return cvm;
            return Host;
        }

        /// <summary>
        /// `Command="{x:Static db:BridgeElements.RunCommand}" CommandParameter="{Binding VoteCommand}"` in a piece: the view-model's Run (`VmFor`),
        /// enabled as Run is. Works inside DiscordBridge_ lists and inside a theme's own ItemsControl alike.
        /// </summary>
        public static readonly RoutedCommand RunCommand = NewRunCommand();
        /// <summary>
        /// A button asks CanExecute when its Command arrives, not when its CommandParameter does (WPF asks again only on input): one whose
        /// parameter was not set yet (written after Command) or not bound yet, or not in the tree yet (no view-model above it), stayed
        /// disabled. Such a source asks again once its attributes and bindings are in, and whenever its parameter changes (an item template's
        /// button gets its item later than its command); hooked once per element.
        /// </summary>
        private static void AskAgain(DependencyObject d)
        {
            if (d == null || d.GetValue(AskedProperty) is bool asked && asked) return;
            var p = d is System.Windows.Controls.Primitives.ButtonBase ? System.Windows.Controls.Primitives.ButtonBase.CommandParameterProperty
                : d is Hyperlink ? Hyperlink.CommandParameterProperty : d is MenuItem ? MenuItem.CommandParameterProperty : null;
            if (p == null) return;
            d.SetValue(AskedProperty, true);
            // after the element's other attributes (a CommandParameter written after Command is not set yet): the parameter's own binding once
            // more, on a property that asks again whenever it changes (the element holds it: nothing leaks)
            d.Dispatcher.BeginInvoke(System.Windows.Threading.DispatcherPriority.Loaded, (Action)(() =>
            {
                if (BindingOperations.GetBindingBase(d, p) is BindingBase bound) BindingOperations.SetBinding(d, ParameterProperty, bound);
                CommandManager.InvalidateRequerySuggested();
            }));
        }
        private static readonly DependencyProperty AskedProperty = DependencyProperty.RegisterAttached("Asked", typeof(bool), typeof(BridgeElements));
        private static readonly DependencyProperty ParameterProperty = DependencyProperty.RegisterAttached("Parameter", typeof(object), typeof(BridgeElements), new PropertyMetadata(null, (d, e) =>
        {
            if (e.NewValue != null) d.Dispatcher.BeginInvoke(System.Windows.Threading.DispatcherPriority.Loaded, (Action)CommandManager.InvalidateRequerySuggested);
        }));

        private static RoutedCommand NewRunCommand()
        {
            var cmd = new RoutedCommand("Run", typeof(BridgeElements));
            var binding = new CommandBinding(cmd,
                (s, a) => { a.Handled = true; if (VmFor(s as DependencyObject) is BridgeViewModel vm && vm.Run.CanExecute(a.Parameter)) vm.Run.Execute(a.Parameter); },
                (s, a) =>
                {
                    a.Handled = true; var vm = VmFor(s as DependencyObject);
                    a.CanExecute = vm?.Run.CanExecute(a.Parameter) == true;
                    if (a.Parameter == null || vm == null) AskAgain(s as DependencyObject);   // asked too early: no parameter yet, or not in the tree yet
                });
            // class bindings answer at the source itself (a Button, a Hyperlink): no ancestor needs a CommandBinding
            CommandManager.RegisterClassCommandBinding(typeof(UIElement), binding);
            CommandManager.RegisterClassCommandBinding(typeof(ContentElement), binding);
            return cmd;
        }
    }
}

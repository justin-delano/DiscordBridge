using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Documents;
using System.Windows.Markup;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace DiscordBridge
{
    /// <summary>
    /// Ready-made rendering next to the raw data, as loose XAML in the plugin folder that theme authors can read and copy:
    /// Themes\DefaultTemplates.xaml (row / icon-button styles, image styles, converters, brushes, the icon font), Rows.xaml (list rows),
    /// Messages.xaml (the message row and its pieces) and Themes\Sidebar.xaml
    /// (Discord's pieces as DiscordBridge_Composite_&lt;Name&gt; templates, written with the same ContentControl x:Name="DiscordBridge_…" markup a
    /// theme uses). Loaded once into the lowest-priority merged dictionary: a theme's own key always wins. Colors are the theme's brushes
    /// (owner) plus a few translucent tints laid over them.
    /// </summary>
    public static partial class BridgeElements
    {
        public const string ResourcePrefix = "DiscordBridge_";
        internal const string ThemeFile = "Sidebar.xaml";   // merges DefaultTemplates.xaml, Rows.xaml and Messages.xaml itself
        public static readonly ImageConverter UrlToImage = new ImageConverter();
        internal static readonly BoolToVisibility HiddenWhenTrue = new BoolToVisibility { VisibleWhen = false }, VisibleWhenTrue = new BoolToVisibility();
        internal static readonly EmptyToCollapsed HiddenWhenEmpty = new EmptyToCollapsed(), VisibleWhenEmpty = new EmptyToCollapsed { Invert = true };
        private static bool _registered;

        /// <summary>Called once by the plugin (before any theme view instantiates). A direct Application entry would beat the theme's own key; a merged dictionary at index 0 loses to it.</summary>
        public static void RegisterResources()
        {
            var app = Application.Current; if (app == null || _registered) return; _registered = true;
            app.Resources.MergedDictionaries.Insert(0, Glyphs());
            try { app.Resources.MergedDictionaries.Insert(0, LoadTheme(ThemeFile)); }
            catch (Exception ex) { BridgeLog.Instance.Error(ex, "[ui] " + ThemeFile + " not loaded"); }   // the elements still work, with the theme's plain look
        }

        /// <summary>The glyph of every catalog element: DiscordBridge_Glyph_&lt;Name&gt;.</summary>
        internal static ResourceDictionary Glyphs()
        {
            var d = new ResourceDictionary();
            foreach (var e in ElementCatalog.All.Where(x => x.Glyph != 0)) d[ResourcePrefix + "Glyph_" + e.Name] = char.ConvertFromUtf32(e.Glyph);
            return d;
        }

        // CodeBase, not Location: a shadow-copying host (the test runner) loads the DLL from a temp copy without the files beside it
        internal static string ThemeDir => Path.Combine(Path.GetDirectoryName(new Uri(typeof(BridgeElements).Assembly.CodeBase).LocalPath) ?? "", "Themes");

        internal static ResourceDictionary LoadTheme(string file)
        {
            var path = Path.Combine(ThemeDir, file);
            using (var s = File.OpenRead(path))   // the base URI resolves Source="DefaultTemplates.xaml" next to it
                return (ResourceDictionary)XamlReader.Load(s, new ParserContext { BaseUri = new Uri(path, UriKind.Absolute) });
        }

        private static object Res(string key) => Application.Current?.TryFindResource(key);

        /// <summary>The built-in row of a list (DiscordBridge_DefaultTemplate_&lt;List&gt;); null = ToString() text.</summary>
        internal static DataTemplate DefaultTemplate(string list) => Res(ResourcePrefix + "DefaultTemplate_" + list) as DataTemplate;

        /// <summary>The built-in row container of a list (DiscordBridge_DefaultItemStyle_&lt;List&gt;): Discord's rounded hover / selected rows.</summary>
        private static Style RowStyleFor(string list) => Res(ResourcePrefix + "DefaultItemStyle_" + list) as Style;

        /// <summary>A flat icon button: the theme's DiscordBridge_IconButtonStyle, else the default one (`alert`: the mention red while checked, as Discord's muted mic).</summary>
        private static Style IconStyle(bool toggle, bool alert) =>
            Res(ResourcePrefix + "IconButtonStyle") as Style ?? Res(ResourcePrefix + (alert ? "DefaultIconAlertStyle" : toggle ? "DefaultIconToggleStyle" : "DefaultIconButtonStyle")) as Style;

        /// <summary>A menu-row button (the &lt;Name&gt;Row faces): the theme's DiscordBridge_RowButtonStyle, else the default one.</summary>
        private static Style RowStyle() => Res(ResourcePrefix + "RowButtonStyle") as Style ?? Res(ResourcePrefix + "DefaultRowButtonStyle") as Style;

        /// <summary>The face of a menu row: the glyph in a fixed-width column, then the label.</summary>
        private static StackPanel RowFace(FrameworkElement owner, TextBlock label)
        {
            var glyph = IconFace(owner); glyph.Width = 28; glyph.FontSize = 16; glyph.HorizontalAlignment = HorizontalAlignment.Left;
            label.VerticalAlignment = VerticalAlignment.Center; label.TextTrimming = TextTrimming.CharacterEllipsis;
            var sp = new StackPanel { Orientation = Orientation.Horizontal }; sp.Children.Add(glyph); sp.Children.Add(label);
            return sp;
        }

        private static string GlyphText(int glyph) => glyph == 0 ? null : char.ConvertFromUtf32(glyph);

        /// <summary>The element's icon (one glyph in DiscordBridge_IconFont) on every Button / ToggleButton the catalog creates, the state's own on a
        /// toggle: a theme's button style can draw it instead of the text ({Binding (db:BridgeElements.Glyph), RelativeSource={RelativeSource Self}}).</summary>
        public static readonly DependencyProperty GlyphProperty = DependencyProperty.RegisterAttached("Glyph", typeof(string), typeof(BridgeElements), new PropertyMetadata(null));
        public static string GetGlyph(DependencyObject d) => (string)d.GetValue(GlyphProperty);
        public static void SetGlyph(DependencyObject d, string v) => d.SetValue(GlyphProperty, v);

        /// <summary>The face of an icon-only button: its glyph in DiscordBridge_IconFont.</summary>
        private static TextBlock IconFace(FrameworkElement owner)
        {
            var t = new TextBlock { HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
            t.SetResourceReference(TextBlock.FontFamilyProperty, ResourcePrefix + "IconFont");
            t.SetBinding(TextBlock.TextProperty, new System.Windows.Data.Binding { Path = new PropertyPath(GlyphProperty), Source = owner });
            return t;
        }

        /// <summary>A reaction pill's emoji image failed: its characters instead (`db:BridgeElements.FallBackToText="True"` on the Image; the first TextBlock beside it).</summary>
        public static readonly DependencyProperty FallBackToTextProperty = DependencyProperty.RegisterAttached("FallBackToText", typeof(bool), typeof(BridgeElements), new PropertyMetadata(false, (d, e) =>
        {
            if (d is Image img && (bool)e.NewValue) img.ImageFailed += (s, a) =>
            {
                img.Visibility = Visibility.Collapsed;
                if (VisualTreeHelper.GetParent(img) is Panel p) foreach (var t in p.Children.OfType<TextBlock>().Take(1)) t.Visibility = Visibility.Visible;
            };
        }));
        public static bool GetFallBackToText(DependencyObject d) => (bool)d.GetValue(FallBackToTextProperty);
        public static void SetFallBackToText(DependencyObject d, bool v) => d.SetValue(FallBackToTextProperty, v);

        /// <summary>`db:BridgeElements.OpensMenu="True"` on a button inside a list row: a click opens that row's actions menu under it (the message hover bar's "more").</summary>
        public static readonly DependencyProperty OpensMenuProperty = DependencyProperty.RegisterAttached("OpensMenu", typeof(bool), typeof(BridgeElements), new PropertyMetadata(false, (d, e) =>
        {
            if (d is ButtonBase b && (bool)e.NewValue) b.Click += (s, a) => ListElement.ShowMenu(b);
        }));
        public static bool GetOpensMenu(DependencyObject d) => (bool)d.GetValue(OpensMenuProperty);
        public static void SetOpensMenu(DependencyObject d, bool v) => d.SetValue(OpensMenuProperty, v);

        /// <summary>
        /// `db:BridgeElements.RowTemplate="Posts"` (DiscordBridge_RowStyle / _RowsStyle, the list's name in Tag): a ContentControl's ContentTemplate or
        /// an ItemsControl's ItemTemplate is the theme's DiscordBridge_Template_&lt;List&gt;, else the built-in DiscordBridge_DefaultTemplate_&lt;List&gt;,
        /// as the list elements pick their rows (a forum card outside Posts, a voice channel's people inside a channel row).
        /// </summary>
        public static readonly DependencyProperty RowTemplateProperty = DependencyProperty.RegisterAttached("RowTemplate", typeof(string), typeof(BridgeElements), new PropertyMetadata(null, (d, e) =>
        {
            if (!(d is FrameworkElement el) || !(e.NewValue is string list) || list == "") return;
            var dp = el is ItemsControl ? ItemsControl.ItemTemplateProperty : el is ContentControl ? ContentControl.ContentTemplateProperty : null;
            if (dp == null) return;
            var own = ResourcePrefix + "Template_" + list;
            el.SetResourceReference(dp, (el.TryFindResource(own) ?? Res(own)) != null ? own : ResourcePrefix + "DefaultTemplate_" + list);
        }));
        public static string GetRowTemplate(DependencyObject d) => (string)d.GetValue(RowTemplateProperty);
        public static void SetRowTemplate(DependencyObject d, string v) => d.SetValue(RowTemplateProperty, v);
    }
}

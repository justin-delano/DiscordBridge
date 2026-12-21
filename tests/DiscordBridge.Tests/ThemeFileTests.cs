using System;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading;
using System.Windows;
using Xunit;

namespace DiscordBridge.Tests
{
    /// <summary>The loose XAML of Themes\ (the built-in view and the default rows): it parses, every slot names an element, every template builds.</summary>
    public class ThemeFileTests
    {
        private static void Sta(Action body)
        {
            Exception error = null;
            var t = new Thread(() => { try { body(); } catch (Exception ex) { error = ex; } });
            t.SetApartmentState(ApartmentState.STA); t.Start(); t.Join();
            if (error != null) throw new Exception(error.Message, error);
        }

        [Fact]
        public void Theme_files_load_and_every_template_builds() => Sta(() =>
        {
            var d = BridgeElements.LoadTheme(BridgeElements.ThemeFile);
            foreach (var c in ElementCatalog.All.Where(e => e.Kind == ElementCatalog.Kind.Composite && e.Name != "Panel"))
                Assert.True(d.Contains("DiscordBridge_Composite_" + c.Name), "no template for composite " + c.Name);
            foreach (var list in new[] { "Servers", "ServerRail", "Channels", "Dms", "Friends", "Members", "VoiceUsers", "Messages", "Pinned", "Reactors", "EmojiBrowser",
                                         "Notifications", "SearchResults", "HistoryConversations", "ShareSources", "SelectedActions", "ReactorsTabs", "Posts" })
                Assert.True(d["DiscordBridge_DefaultTemplate_" + list] is DataTemplate, "no default row for " + list);
            foreach (var key in d.MergedDictionaries.SelectMany(m => m.Keys.Cast<object>()).Concat(d.Keys.Cast<object>()))
                if (d[key] is DataTemplate dt) Assert.NotNull(dt.LoadContent());   // StaticResource and type errors surface here
        });

        /// <summary>The pieces THEME-GUIDE.md offers by key: a theme reaches every attached property through these, never through the assembly.</summary>
        [Fact]
        public void Theme_pieces_are_registered_by_key() => Sta(() =>
        {
            var d = BridgeElements.LoadTheme(BridgeElements.ThemeFile);
            foreach (var k in new[] { "AttachmentCard", "EmbedCard", "PollCard", "ReactionPill", "SystemCard", "SystemPerson", "StickerCard" })
                Assert.True(d["DiscordBridge_" + k] is DataTemplate, "no template DiscordBridge_" + k);
            foreach (var k in new[] { "AnimatedImageStyle", "HoverAnimatedImageStyle", "AvatarStyle", "MessageBodyStyle", "MenuButtonStyle", "AttachmentsStyle", "EmbedsStyle",
                                      "PollStyle", "ReactionsStyle", "PopoutStyle", "ReactionPillStyle", "SystemIconStyle", "SystemStyle", "SystemPeopleStyle", "MediaPlaceholderStyle",
                                      "AvatarInitialStyle", "ServerIconStyle", "ImageBorderStyle", "EmojiImageStyle", "StatusDotStyle", "UpperTextStyle", "ChannelIconStyle", "ChipStyle",
                                      "HoverBarButtonStyle", "FlatButtonStyle", "ActionButtonStyle", "ActionIconStyle", "QuickActionsStyle", "PopoutHeaderStyle", "SeparatorStyle",
                                      "RowStyle", "RowsStyle", "StickersStyle", "FileIconStyle", "FileTextStyle", "EmbedTitleStyle", "AuthorNameStyle", "NameColorStyle" })
                Assert.True(d["DiscordBridge_" + k] is Style, "no style DiscordBridge_" + k);
        });

        /// <summary>
        /// Every block of the files a theme is told to copy from pastes as it is: the plugin's assembly (`db:` attached properties, `x:Static db:`,
        /// its converters, any `Converter=`) appears only inside a keyed piece, a top-level `&lt;Style x:Key="DiscordBridge_…"&gt;`, which a theme
        /// reaches by key. DefaultTemplates.xaml declares the converters and is exempt. ThemeSample.xaml (comments included) uses no `db:` and no
        /// converter but Playnite's BooleanToVisibilityConverter.
        /// </summary>
        [Fact]
        public void Copied_blocks_need_no_plugin_assembly()
        {
            const string wpf = "http://schemas.microsoft.com/winfx/2006/xaml/presentation", xaml = "http://schemas.microsoft.com/winfx/2006/xaml";
            foreach (var name in new[] { "Pieces.xaml", "Cards.xaml", "Messages.xaml", "Rows.xaml", "Sidebar.xaml" })
            {
                var root = System.Xml.Linq.XDocument.Load(Path.Combine(BridgeElements.ThemeDir, name)).Root;
                bool Keyed(System.Xml.Linq.XElement e) => e.AncestorsAndSelf().Any(a => a.Name == System.Xml.Linq.XName.Get("Style", wpf) && a.Parent == root
                    && ((string)a.Attribute(System.Xml.Linq.XName.Get("Key", xaml)) ?? "").StartsWith("DiscordBridge_"));
                foreach (var e in root.Descendants().Where(e => !Keyed(e)))
                {
                    Assert.False(e.Name.NamespaceName.StartsWith("clr-namespace:DiscordBridge"), name + ": " + e.Name.LocalName + " outside a keyed piece");
                    foreach (var a in e.Attributes().Where(a => !a.IsNamespaceDeclaration))
                        Assert.False(a.Name.NamespaceName.StartsWith("clr-namespace:DiscordBridge") || a.Value.Contains("db:") || a.Value.Contains("Converter="),
                            name + ": " + e.Name.LocalName + " " + a.Name.LocalName + "=\"" + a.Value + "\" outside a keyed piece");
                }
            }
            var sample = File.ReadAllText(SamplePath);
            Assert.DoesNotContain("db:", sample);
            Assert.Empty(Regex.Matches(sample, @"Converter=\{StaticResource (\w+)\}").Cast<Match>().Select(m => m.Groups[1].Value).Where(c => c != "BooleanToVisibilityConverter"));
        }

        private static string SamplePath => Path.Combine(BridgeElements.ThemeDir, "..", "ThemeSample.xaml");
        /// <summary>Playnite's markup extensions as plain bindings: XamlReader outside Playnite knows neither.</summary>
        private static string Plain(string x) =>
            Regex.Replace(Regex.Replace(x, @"\{PluginStatus [^}]*\}", "Visible"), @"\{PluginSettings Plugin=DiscordBridge, Path=([\w.]+)(?:[^{}]|\{[^}]*\})*\}", "{Binding $1}");

        /// <summary>ThemeSample.xaml parses, and so does every commented block in it: its own rows (templates that build) and its alternative layouts.</summary>
        [Fact]
        public void Theme_sample_and_its_commented_blocks_load() => Sta(() =>
        {
            var text = File.ReadAllText(SamplePath);
            var d = BridgeElements.LoadTheme(BridgeElements.ThemeFile);
            using (var s = File.OpenRead(EnglishResources.EnUs)) d.MergedDictionaries.Add((ResourceDictionary)System.Windows.Markup.XamlReader.Load(s));
            d["BooleanToVisibilityConverter"] = new System.Windows.Controls.BooleanToVisibilityConverter();   // Playnite's, in a theme
            var view = (FrameworkElement)System.Windows.Markup.XamlReader.Parse(Plain(text));
            view.Resources.MergedDictionaries.Add(d);
            var blocks = 0;
            foreach (Match c in Regex.Matches(text, "<!--(.*?)-->", RegexOptions.Singleline))
            {
                var lines = c.Groups[1].Value.Split('\n'); var first = Array.FindIndex(lines, l => l.TrimStart().StartsWith("<"));
                if (first < 0) continue;
                var body = Plain(string.Join("\n", lines.Skip(first)));
                var ns = " xmlns=\"http://schemas.microsoft.com/winfx/2006/xaml/presentation\" xmlns:x=\"http://schemas.microsoft.com/winfx/2006/xaml\"";
                if (body.Contains("x:Key="))
                {
                    var rd = (ResourceDictionary)System.Windows.Markup.XamlReader.Parse("<ResourceDictionary" + ns + ">" + body + "</ResourceDictionary>");
                    rd.MergedDictionaries.Add(d);
                    foreach (var k in rd.Keys) if (rd[k] is DataTemplate dt) Assert.NotNull(dt.LoadContent());
                }
                else
                {
                    var g = new System.Windows.Controls.Grid(); g.Resources.MergedDictionaries.Add(d);
                    g.Children.Add((UIElement)System.Windows.Markup.XamlReader.Parse("<Grid" + ns + ">" + body + "</Grid>"));
                }
                blocks++;
            }
            Assert.True(blocks >= 2, "the sample's commented blocks: " + blocks);
        });

        [Fact]
        public void Every_slot_in_the_theme_files_is_a_catalog_element()
        {
            foreach (var f in Directory.GetFiles(BridgeElements.ThemeDir, "*.xaml"))
                foreach (Match m in Regex.Matches(File.ReadAllText(f), "x:Name=\"DiscordBridge_(\\w+)\""))
                    Assert.True(ElementCatalog.Resolve(m.Groups[1].Value, out _) != null, Path.GetFileName(f) + ": no element " + m.Groups[1].Value);
        }
    }
}

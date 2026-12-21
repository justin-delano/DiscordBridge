using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Data;
using Playnite.SDK;
using Playnite.SDK.Data;

namespace DiscordBridge
{
    /// <summary>Persisted settings. Polling/health/memory limits are hardcoded in the plugin (see DiscordBridgePlugin.Consts).</summary>
    public class DiscordBridgeSettings : ObservableObject
    {
        private BridgeViewModel.BackendMode _mode = BridgeViewModel.BackendMode.Auto;
        private bool _webSignedIn;
        private bool _notifyOnUnread = true;
        private bool _notifyOnProblems = true;
        private bool _shareSystemAudio = true;
        /// <summary>Auto = Discord Desktop reads and carries voice; a web session logged in as the same account sends and fills images.</summary>
        public BridgeViewModel.BackendMode Mode { get { return _mode; } set { SetValue(ref _mode, value); } }
        /// <summary>The web session was seen logged in (cleared by Log out): Auto starts it at Playnite start only then.</summary>
        public bool WebSignedIn { get { return _webSignedIn; } set { SetValue(ref _webSignedIn, value); } }
        public bool NotifyOnUnread { get { return _notifyOnUnread; } set { SetValue(ref _notifyOnUnread, value); } }
        public bool NotifyOnProblems { get { return _notifyOnProblems; } set { SetValue(ref _notifyOnProblems, value); } }
        /// <summary>Web screen share carries system audio; set by the share picker's toggle (`voice.shareaudio`), not on the settings page.</summary>
        public bool ShareSystemAudio { get { return _shareSystemAudio; } set { SetValue(ref _shareSystemAudio, value); } }
    }

    public class DiscordBridgeSettingsViewModel : ObservableObject, ISettings
    {
        private readonly DiscordBridgePlugin _plugin;
        private DiscordBridgeSettings _editing, _settings;
        public DiscordBridgeSettings Settings { get { return _settings; } set { _settings = value; OnPropertyChanged(); } }
        public DiscordBridgeSettingsViewModel(DiscordBridgePlugin plugin) { _plugin = plugin; Settings = plugin.LoadPluginSettings<DiscordBridgeSettings>() ?? new DiscordBridgeSettings(); }
        public void BeginEdit() { _editing = Serialization.GetClone(Settings); }
        public void CancelEdit() { Settings = _editing; }
        public void EndEdit() { _plugin.SavePluginSettings(Settings); _plugin.ApplySettings(); }
        public bool VerifySettings(out List<string> errors) { errors = new List<string>(); return true; }
    }

    /// <summary>
    /// Settings page (built in code; text = LOCDiscordBridge_Settings_* resources): mode, notifications, the recommended web login, how it keeps to
    /// Discord's rules, the project's links. A card per section,
    /// the theme's brushes, the plugin's tints. Buttons act immediately; checkboxes and the mode save with OK.
    /// </summary>
    public class DiscordBridgeSettingsView : UserControl
    {
        public DiscordBridgeSettingsView(DiscordBridgePlugin plugin)
        {
            var p = new StackPanel { Margin = new Thickness(20, 16, 24, 20), MaxWidth = 860, HorizontalAlignment = HorizontalAlignment.Left };

            var logo = Brand.Logo(40); logo.Margin = new Thickness(0, 0, 0, 10);
            System.Windows.Automation.AutomationProperties.SetName(logo, S("Title"));
            p.Children.Add(logo);
            p.Children.Add(Dim(Text("Intro", 12, false)));

            var mode = new ComboBox { Width = 120, Margin = new Thickness(0, 0, 12, 0), VerticalAlignment = VerticalAlignment.Center, SelectedValuePath = "Tag" };
            var modes = new Dictionary<BridgeViewModel.BackendMode, string[]>
            {
                [BridgeViewModel.BackendMode.Auto] = new[] { S("ModeNameAuto"), S("ModeAuto") },
                [BridgeViewModel.BackendMode.Web] = new[] { S("ModeNameWeb"), S("ModeWeb") },
                [BridgeViewModel.BackendMode.Desktop] = new[] { S("ModeNameDesktop"), S("ModeDesktop") },
            };
            foreach (var m in modes) mode.Items.Add(new ComboBoxItem { Content = m.Value[0], Tag = m.Key });
            var webItem = mode.Items.Cast<ComboBoxItem>().First(i => (BridgeViewModel.BackendMode)i.Tag == BridgeViewModel.BackendMode.Web);
            ToolTipService.SetShowOnDisabled(webItem, true);
            var modeHelp = Dim(Plain("", 11));
            mode.SelectionChanged += (s, e) => modeHelp.Text = mode.SelectedValue is BridgeViewModel.BackendMode m ? modes[m][1] : "";
            mode.SetBinding(Selector.SelectedValueProperty, new Binding("Settings.Mode"));
            p.Children.Add(Card("ModeHeader", Line(mode, modeHelp)));

            p.Children.Add(Card("NotificationsHeader",
                Check("NotifyUnread", "Settings.NotifyOnUnread"),
                Check("NotifyProblems", "Settings.NotifyOnProblems")));

            // the web login: one line of state and the buttons that state allows
            var web = Dim(Plain("", 12));
            var logIn = Btn("LogIn", () => plugin.OpenDiscordWindow());
            var discordSettings = Btn("OpenDiscordSettings", () => plugin.OpenDiscordSettings());
            var logOut = Btn("ClearSession", () => plugin.ClearWebSession());
            void ShowWeb()
            {
                var b = plugin.Bridge; var name = b.MyName;
                web.Text = b.LoggedIn ? string.Format(S("WebLoggedIn"), string.IsNullOrEmpty(name) ? "Discord" : name) : S("WebLoggedOut");
                logIn.Visibility = b.LoggedIn ? Visibility.Collapsed : Visibility.Visible;
                discordSettings.Visibility = logOut.Visibility = b.LoggedIn ? Visibility.Visible : Visibility.Collapsed;
                // Web mode needs a login; a Web mode already chosen stays pickable (logged out later, or set before this rule)
                var canWeb = b.LoggedIn || plugin.Settings.WebSignedIn || webItem.IsSelected;
                webItem.IsEnabled = canWeb;
                webItem.Opacity = canWeb ? 1 : 0.4;   // Playnite's ComboBoxItem style draws a disabled item like an enabled one
                webItem.ToolTip = canWeb ? null : S("ModeWebNeedsLogin");
            }
            System.ComponentModel.PropertyChangedEventHandler changed = (s, e) =>
            {
                if (e.PropertyName == nameof(BridgeViewModel.LoggedIn) || e.PropertyName == nameof(BridgeViewModel.MyName)) Dispatcher.BeginInvoke(new Action(ShowWeb));
            };
            Loaded += (s, e) => { plugin.Bridge.PropertyChanged += changed; ShowWeb(); };
            Unloaded += (s, e) => plugin.Bridge.PropertyChanged -= changed;
            p.Children.Add(Card("WebHeader", web, Buttons(logIn, discordSettings, logOut)));

            var hist = Dim(Plain("", 12));
            hist.SetBinding(TextBlock.TextProperty, new Binding(nameof(BridgeViewModel.HistoryStats)) { Source = plugin.Bridge });
            p.Children.Add(Card("HistoryHeader", hist, Dim(Plain(string.Format(S("HistoryNote"), plugin.HistoryPath ?? S("HistoryDisabled")), 11)),
                Buttons(Btn("ClearHistory", () => { if (MessageBox.Show(DiscordBridgePlugin.L("LOCDiscordBridge_Dialog_ClearHistory"), DiscordBridgePlugin.L("LOCDiscordBridge_Dialog_Title"), MessageBoxButton.YesNo) == MessageBoxResult.Yes) { var _ = plugin.Bridge.RunAsync("history.clear"); } }))));

            // support: a zip the user attaches to a report; Explorer shows it selected (the user pressed the button: Explorer may take the front)
            Button save = null;
            save = Btn("SaveDiagnostics", async () =>
            {
                save.IsEnabled = false;
                try { var zip = await plugin.Bridge.SaveDiagnosticsAsync(); System.Diagnostics.Process.Start("explorer.exe", "/select,\"" + zip + "\""); }
                catch (Exception ex) { MessageBox.Show(ex.Message, DiscordBridgePlugin.L("LOCDiscordBridge_Dialog_Title")); }
                finally { save.IsEnabled = true; }
            });
            p.Children.Add(Card("SupportHeader", Dim(Plain(S("SupportNote"), 12)),
                Buttons(save, Btn("OpenDataFolder", () => System.Diagnostics.Process.Start("explorer.exe", "\"" + plugin.GetPluginUserDataPath() + "\"")))));

            p.Children.Add(Card("AboutHeader", Dim(Plain(S("AboutClients"), 12)), Dim(Plain(S("AboutNever"), 12)),
                Dim(Plain(S("AboutGestures"), 12)), Dim(Plain(S("AboutRisk"), 12))));

            var links = new Grid();
            links.ColumnDefinitions.Add(new ColumnDefinition());
            links.ColumnDefinitions.Add(new ColumnDefinition());
            links.RowDefinitions.Add(new RowDefinition());
            links.RowDefinitions.Add(new RowDefinition());
            void Add(int row, int col, UIElement icon, string title, string caption, string url)
            {
                var b = Link(icon, title, caption, url); Grid.SetRow(b, row); Grid.SetColumn(b, col); links.Children.Add(b);
            }
            Add(0, 0, Brand.Icon(Brand.GitHub, null, 20), S("LinkGitHub"), "github.com/justin-delano/DiscordBridge", Brand.RepoUrl);
            Add(0, 1, Brand.Icon(Brand.GitHub, null, 20), S("LinkWiki"), "github.com/justin-delano/DiscordBridge/wiki", Brand.WikiUrl);
            Add(1, 0, Brand.Icon(Brand.Discord, Brand.DiscordColor, 20), S("LinkDiscord"), S("LinkDiscordCaption"), Brand.DiscordUrl);
            Add(1, 1, Brand.Icon(Brand.Kofi, Brand.KofiColor, 20), S("LinkKofi"), "ko-fi.com/justindelano", Brand.KofiUrl);
            p.Children.Add(Card("LinksHeader", links));

            Content = new ScrollViewer { Content = p, VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
        }

        private static string S(string name) => DiscordBridgePlugin.L("LOCDiscordBridge_Settings_" + name);
        // sizes: 16 = title (FontSizeLarger), 13 = section (FontSizeLarge), else body (FontSize) — Playnite's theme constants, not points
        private static TextBlock Text(string name, double size, bool bold) { var t = Plain(S(name), size); t.FontWeight = bold ? FontWeights.SemiBold : FontWeights.Normal; return t; }
        private static TextBlock Plain(string s, double size) => BridgeElements.Themed(new TextBlock { Text = s, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 2, 0, 6) }, size: size >= 16 ? "FontSizeLarger" : size >= 13 ? "FontSizeLarge" : size <= 11 ? "FontSizeSmall" : "FontSize");
        private static TextBlock Dim(TextBlock t) { t.SetResourceReference(TextBlock.ForegroundProperty, "TextBrushDarker"); return t; }

        /// <summary>A section: a rounded card on the plugin's row tint, its header, then its rows spaced evenly.</summary>
        private static Border Card(string header, params UIElement[] rows)
        {
            var sp = new StackPanel();
            var h = Text(header, 13, true); h.Margin = new Thickness(0, 0, 0, 10); sp.Children.Add(h);
            foreach (var r in rows) { if (r is FrameworkElement f && f.Margin == default(Thickness)) f.Margin = new Thickness(0, 4, 0, 4); sp.Children.Add(r); }
            var card = new Border { CornerRadius = new CornerRadius(8), Padding = new Thickness(16, 14, 16, 14), Margin = new Thickness(0, 14, 0, 0), Child = sp };
            card.SetResourceReference(Border.BackgroundProperty, "DiscordBridge_RowHoverBrush");
            return card;
        }
        private static Button Btn(string name, Action a) { var b = new Button { Content = S(name), Margin = new Thickness(0, 0, 8, 8), Padding = new Thickness(12, 6, 12, 6) }; b.Click += (x, y) => a(); return b; }
        /// <summary>A link tile like PlayniteAchievements': logo, title, the address dimmed; opens the browser.</summary>
        private static Button Link(UIElement icon, string title, string caption, string url)
        {
            var text = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
            var t = Plain(title, 12); t.Margin = new Thickness(0); t.FontWeight = FontWeights.SemiBold; t.TextWrapping = TextWrapping.NoWrap; t.TextTrimming = TextTrimming.CharacterEllipsis;
            var c = Dim(Plain(caption, 11)); c.Margin = new Thickness(0); c.TextWrapping = TextWrapping.NoWrap; c.TextTrimming = TextTrimming.CharacterEllipsis;
            text.Children.Add(t); text.Children.Add(c);
            ((FrameworkElement)icon).Margin = new Thickness(0, 0, 10, 0);
            ((FrameworkElement)icon).VerticalAlignment = VerticalAlignment.Center;
            var d = new DockPanel(); DockPanel.SetDock(icon, Dock.Left); d.Children.Add(icon); d.Children.Add(text);
            var b = new Button { Content = d, ToolTip = url, Margin = new Thickness(0, 0, 8, 8), Padding = new Thickness(12, 8, 12, 8), HorizontalContentAlignment = HorizontalAlignment.Left };
            System.Windows.Automation.AutomationProperties.SetName(b, title);
            b.Click += (x, y) => { try { BridgeViewModel.Browse(url); } catch { } };
            return b;
        }
        private static WrapPanel Buttons(params UIElement[] items) { var r = new WrapPanel { Margin = new Thickness(0, 4, 0, 2) }; foreach (var i in items) r.Children.Add(i); return r; }
        private static DockPanel Line(UIElement control, UIElement help) { var d = new DockPanel { Margin = new Thickness(0, 2, 0, 8) }; DockPanel.SetDock(control, Dock.Left); d.Children.Add(control); d.Children.Add(help); return d; }
        private static CheckBox Check(string name, string path) { var c = new CheckBox { Content = BridgeElements.Themed(new TextBlock { Text = S(name), TextWrapping = TextWrapping.Wrap }), Margin = new Thickness(0, 6, 0, 6) }; c.SetBinding(CheckBox.IsCheckedProperty, new Binding(path)); return c; }
    }
}

using System;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Media;
using Playnite.SDK.Controls;

namespace DiscordBridge
{
    public static partial class BridgeElements
    {
        public sealed class ListElement : PluginUserControl
        {
            public ListElement(ElementCatalog.Element e, BridgeViewModel vm)
            {
                DataContext = vm;
                var lb = new ListBox { HorizontalContentAlignment = HorizontalAlignment.Stretch };
                ScrollViewer.SetHorizontalScrollBarVisibility(lb, ScrollBarVisibility.Disabled);   // rows get the list's width, so TextWrapping/TextTrimming apply (theme rows too)
                lb.SetBinding(ItemsControl.ItemsSourceProperty, new Binding(e.Path));
                var open = e.Path == "Channels" ? "OpenChannel" : e.Path == "Servers" ? "OpenServer" : e.Path == "Dms" ? "OpenDm" : null;
                if (open != null) lb.SetBinding(System.Windows.Controls.Primitives.Selector.SelectedItemProperty, new Binding(open) { Mode = BindingMode.OneWay });   // what Discord shows is the list's selection
                OptionalStyle(lb, "DiscordBridge_ListStyle");
                var rows = "DiscordBridge_ItemStyle_" + e.Name;
                if (Application.Current?.TryFindResource(rows) != null) lb.SetResourceReference(ItemsControl.ItemContainerStyleProperty, rows);
                else if (Application.Current?.TryFindResource("DiscordBridge_ListStyle") == null && RowStyleFor(e.Name) is Style row) { lb.ItemContainerStyle = row; lb.BorderThickness = new Thickness(0); lb.Padding = new Thickness(0); lb.Background = Brushes.Transparent; }   // a theme ListBox's padding shifted the rail off the Home button
                if (e.Path == "Messages" || e.Path == "HistoryMessages") _follow = FollowMessages(lb, vm, e.Path == "HistoryMessages");
                else if (MoreOf(e.Path) is string more) { PageAtEnd(lb, vm, more); if (AboveOf(e.Path) is string above) PageAtTop(lb, vm, above); }
                if (e.Name == "ServerRail") { ScrollViewer.SetVerticalScrollBarVisibility(lb, ScrollBarVisibility.Hidden); }   // Discord's rail scrolls without a bar
                if (Application.Current?.TryFindResource("DiscordBridge_Template_" + e.Name) != null) lb.SetResourceReference(ItemsControl.ItemTemplateProperty, "DiscordBridge_Template_" + e.Name);   // the theme's own row
                else { var dt = DefaultTemplate(e.Name) ?? DefaultTemplate("Text"); if (dt != null) lb.ItemTemplate = dt; }   // built-in row (avatar + text); else ToString() with its emoji drawn
                if (e.Wrap) lb.ItemsPanel = new ItemsPanelTemplate(new FrameworkElementFactory(typeof(WrapPanel)));
                if (e.Fill)
                {   // Discord's call grid (VideoGrid: 16:9 cells, as large as the room allows); the list does not scroll
                    lb.ItemsPanel = new ItemsPanelTemplate(new FrameworkElementFactory(typeof(VideoGrid)));
                    ScrollViewer.SetVerticalScrollBarVisibility(lb, ScrollBarVisibility.Disabled);
                    lb.VerticalContentAlignment = VerticalAlignment.Stretch;
                }
                // Controller-safe: moving the selection (D-pad / arrows / single click) only SELECTS; A / Enter / double-click OPENS.
                lb.SelectionChanged += (s, a) => { if (lb.SelectedItem != null) Select(vm, lb.SelectedItem); };
                lb.KeyDown += (s, a) => { if (a.Key == Key.Enter || a.Key == Key.Space) { Open(vm, e, lb.SelectedItem); a.Handled = true; } };
                // navigation lists open on one click (a double click would fire the open three times: two ups + the double-click);
                // select-only lists (Messages/Pinned/Members/VoiceUsers) keep double-click as their open gesture
                if (e.Command != null)
                    lb.PreviewMouseLeftButtonUp += (s, a) => { if (RowOf(a.OriginalSource) is ListBoxItem lbi && !InButton(a.OriginalSource, lbi)) Open(vm, e, lbi.DataContext); };   // a row's own button (a friend's Call) runs only its command
                else
                    lb.MouseDoubleClick += (s, a) => { if (!InEditor(a.OriginalSource as DependencyObject)) Open(vm, e, lb.SelectedItem); };   // a double click in EditBox selects a word
                if (e.Path != "SelectedActions") { var menu = new ContextMenu(); OptionalStyle(menu, "DiscordBridge_ContextMenuStyle"); lb.ContextMenu = menu; lb.ContextMenuOpening += (s, a) => { if (!FillMenu(vm, lb, ItemUnder(a.OriginalSource))) a.Handled = true; }; }   // also under a theme's own row template
                Content = lb;
                if (e.Load == null) return;
                // showing the list is the gesture that fills it (a tab opened, a theme view shown)
                var reload = e.ReloadOn == null ? null : typeof(BridgeViewModel).GetProperty(e.ReloadOn);
                Action load = () => { if (reload == null || reload.GetValue(vm) != null) { var _ = vm.RunAsync(e.Load); } };
                IsVisibleChanged += (s, a) => { if ((bool)a.NewValue) load(); };
                if (reload == null) return;
                _reload = (s, a) => { if (IsVisible) load(); };
                System.ComponentModel.PropertyChangedEventManager.AddHandler(vm, _reload, e.ReloadOn);   // weak: the VM outlives theme views
            }
            private EventHandler<System.ComponentModel.PropertyChangedEventArgs> _reload, _follow;

            /// <summary>The row under a mouse event; its source can be a `Run` of a message body, which is no Visual (GetParent throws on it).</summary>
            internal static ListBoxItem RowOf(object source)
            {
                var dep = source as DependencyObject;
                while (dep != null && !(dep is ListBoxItem)) dep = (dep is Visual || dep is System.Windows.Media.Media3D.Visual3D ? VisualTreeHelper.GetParent(dep) : null) ?? LogicalTreeHelper.GetParent(dep);
                return dep as ListBoxItem;
            }
            private static bool InEditor(DependencyObject d)
            {
                for (; d != null && !(d is ListBoxItem); d = (d is Visual || d is System.Windows.Media.Media3D.Visual3D ? VisualTreeHelper.GetParent(d) : null) ?? LogicalTreeHelper.GetParent(d))
                    if (d is RichTextBox) return true;
                return false;
            }
            private static bool InButton(object source, ListBoxItem row)
            {
                for (var dep = source as DependencyObject; dep != null && dep != row; dep = (dep is Visual || dep is System.Windows.Media.Media3D.Visual3D ? VisualTreeHelper.GetParent(dep) : null) ?? LogicalTreeHelper.GetParent(dep))
                    if (dep is ButtonBase || dep is System.Windows.Documents.Hyperlink) return true;
                return false;
            }

            /// <summary>
            /// The row's `Actions` as a context menu (styles: DiscordBridge_ContextMenuStyle, DiscordBridge_MenuItemStyle). A theme row template with
            /// its own ContextMenu wins (WPF opens the innermost one). The row becomes the selection; on Servers / Channels / Dms only the
            /// view-model's (the list's own selection is bound to what Discord shows).
            /// </summary>
            private static bool FillMenu(BridgeViewModel vm, ListBox lb, object item)
            {
                var actions = item == null ? null : vm.ActionsFor(item);
                if (actions == null || actions.Count == 0) return false;
                if (BindingOperations.IsDataBound(lb, Selector.SelectedItemProperty)) Select(vm, item); else lb.SelectedItem = item;
                var menu = lb.ContextMenu; menu.Items.Clear();
                foreach (var act in actions)
                {
                    if (act.Confirm && menu.Items.Count > 0) menu.Items.Add(new Separator());   // the destructive one sits apart
                    menu.Items.Add(MenuItemOf(vm, act));
                }
                return true;
            }

            private static MenuItem MenuItemOf(BridgeViewModel vm, ItemAction act)
            {
                var mi = act.IsLevel ? LevelItem(vm, act) : act.Options != null ? new MenuItem { Header = act.Label, Tag = act.Key } : new MenuItem { Header = act.Label, Command = vm.Run, CommandParameter = act, Tag = act.Key };
                if (act.Checked != null)
                {   // Discord's check items (Mute) and radios (a level): the check follows the item's live state, the click runs the change
                    mi.IsCheckable = false; mi.IsChecked = act.Checked.Value;
                    if (act.Item != null && act.StatePath != null)
                        mi.SetBinding(MenuItem.IsCheckedProperty, act.Value != null
                            ? new Binding(act.StatePath) { Source = act.Item, Mode = BindingMode.OneWay, Converter = new IsValue(act.Value), FallbackValue = false }
                            : new Binding(act.StatePath) { Source = act.Item, Mode = BindingMode.OneWay, FallbackValue = false, TargetNullValue = false });
                }
                if (act.Options != null)
                {
                    foreach (var o in act.Options) mi.Items.Add(MenuItemOf(vm, o));
                    // radios whose state no read gave yet: one read of Discord's menu when the submenu opens, the checks move when it returns
                    if (act.Options.Any(o => o.Value != null) && act.Options.All(o => o.Checked != true))
                    {
                        var asked = false;
                        mi.SubmenuOpened += (s, e) => { if (ReferenceEquals(e.OriginalSource, mi) && !asked) { asked = true; var _ = vm.RunAsync(act.Command); } };
                    }
                }
                OptionalStyle(mi, "DiscordBridge_MenuItemStyle");
                if (act.IsLevel && act.Level == null) { var _ = vm.RunAsync(act.Command); }   // not known yet: one read of Discord's menu, the slider moves when it returns
                return mi;
            }

            /// <summary>A radio item's check: the bound state equals its value.</summary>
            private sealed class IsValue : IValueConverter
            {
                private readonly string _v; public IsValue(string v) { _v = v; }
                public object Convert(object value, Type t, object p, System.Globalization.CultureInfo c) => value as string == _v;
                public object ConvertBack(object value, Type t, object p, System.Globalization.CultureInfo c) => Binding.DoNothing;
            }

            /// <summary>A level action as Discord draws it in its menu: the label over a 0–100 slider (DiscordBridge_SliderStyle), the menu stays open
            /// while it is dragged; the value goes out as `Command|n` on release.</summary>
            private static MenuItem LevelItem(BridgeViewModel vm, ItemAction act)
            {
                var s = new Slider { Minimum = 0, Maximum = 100, SmallChange = 5, LargeChange = 10, IsSnapToTickEnabled = true, TickFrequency = 1, MinWidth = 160, Value = act.Level ?? 0 };
                if (act.Item != null && act.StatePath != null) s.SetBinding(RangeBase.ValueProperty, new Binding(act.StatePath) { Source = act.Item, Mode = BindingMode.OneWay, FallbackValue = 0.0, TargetNullValue = 0.0 });
                OptionalStyle(s, "DiscordBridge_SliderStyle");
                var pct = Themed(new TextBlock { MinWidth = 40, Margin = new Thickness(8, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center });
                pct.SetBinding(TextBlock.TextProperty, new Binding("Value") { Source = s, StringFormat = "{0:0}%" });
                var row = new DockPanel(); DockPanel.SetDock(pct, Dock.Right); row.Children.Add(pct); row.Children.Add(s);
                var panel = new StackPanel(); panel.Children.Add(Themed(new TextBlock { Text = act.Label })); panel.Children.Add(row);
                Func<double, bool> fromItem = v => act.Item?.GetType().GetProperty(act.StatePath ?? "")?.GetValue(act.Item) is int cur && Math.Abs(cur - v) < 0.5;
                SliderElement.SendOnRelease(s, v => { var _ = vm.RunAsync(act.Command + "|" + v); }, fromItem);
                return new MenuItem { Header = panel, StaysOpenOnClick = true, Tag = act.Key };
            }

            /// <summary>The item a right-click means: a voice user drawn inside the row (a voice channel's occupants) before the row itself.</summary>
            internal static object ItemUnder(object source)
            {
                for (var dep = source as DependencyObject; dep != null && !(dep is ListBoxItem); dep = (dep is Visual || dep is System.Windows.Media.Media3D.Visual3D ? VisualTreeHelper.GetParent(dep) : null) ?? LogicalTreeHelper.GetParent(dep))
                    if (dep is FrameworkElement fe && fe.DataContext is VoiceUser vu) return vu;
                return RowOf(source)?.DataContext;
            }

            /// <summary>A row's "more" button (the message hover bar): the same menu as a right-click, under the button.</summary>
            internal static void ShowMenu(FrameworkElement button)
            {
                var row = RowOf(button); var lb = row == null ? null : ItemsControl.ItemsControlFromItemContainer(row) as ListBox;
                if (lb?.ContextMenu == null || !(lb.DataContext is BridgeViewModel vm) || !FillMenu(vm, lb, row.DataContext)) return;
                lb.ContextMenu.PlacementTarget = button; lb.ContextMenu.Placement = PlacementMode.Bottom; lb.ContextMenu.IsOpen = true;
            }

            internal static void Select(BridgeViewModel vm, object item)
            {
                vm.Picked(item);
                switch (item)
                {
                    case MessageInfo m: if (!m.Stored) vm.SelectedMessage = m; break;   // a stored row is no target for Reply/Edit/React
                    case ServerInfo sv: vm.SelectedServer = sv; break;
                    case ChannelInfo c: if (c.IsCategory) break; if (c.IsVoice) vm.SelectedVoiceChannel = c; else vm.SelectedChannel = c; break;
                    case DmInfo d: vm.SelectedDm = d; break;
                    case FriendInfo f: vm.SelectedFriend = f; break;
                    case PostInfo p: vm.SelectedPost = p; break;
                    case MemberInfo mb: if (mb.IsCategory) break; vm.SelectedMember = mb; break;
                    case EmojiCategory ec: vm.EmojiSearch = ""; vm.EmojiCategory = ec.Key; break;   // moving through the sections shows each
                    case CacheStore.Hit h: vm.SelectedHit = h; break;
                    case CacheStore.Conversation cv: vm.SelectedConversation = cv; break;
                    case DeviceInfo dv: if (dv.Kind == DeviceKind.Input) vm.SelectedInputDevice = dv; else if (dv.Kind == DeviceKind.Output) vm.SelectedOutputDevice = dv; else vm.SelectedCameraDevice = dv; break;
                }
            }

            internal static void Open(BridgeViewModel vm, ElementCatalog.Element e, object item)
            {
                if (item == null) return;
                if (item is ItemAction act) { if (vm.Run.CanExecute(act)) vm.Run.Execute(act); return; }
                if (item is ReactorsTab tab) { var t = vm.RunAsync(tab.OpenCommand); return; }
                if (item is ChannelInfo { IsListed: true } listed) { var t = vm.RunAsync(listed.OpenCommand); return; }   // a Threads popout row: no id, thread.pick by name
                string guild = "", id = "", cmd = e.Command ?? (item is MemberInfo || item is ReactorInfo ? "dm.start:{1}" : null);   // Members: select-only on click, open gesture = DM
                if (cmd == null) return;
                switch (item)
                {
                    case ChannelInfo ch: guild = ch.GuildId; id = ch.Id; if (ch.IsCategory) cmd = "category.toggle:{0}/{1}"; else if (ch.IsVoice) cmd = "voice.join:{0}/{1}"; else if (ch.IsThread) cmd = "post.open:{0}/{1}"; break;
                    case ServerInfo sv: id = sv.Id; if (sv.IsFolder) { cmd = "folder.toggle:{1}"; id = sv.FolderId; } break;
                    case DmInfo dm: id = dm.Id; break;
                    case FriendInfo fr: id = fr.Id; break;
                    case PostInfo po: guild = po.GuildId; id = po.Id; break;
                    case MemberInfo mb: if (mb.IsCategory) return; id = mb.Username; break;
                    case ReactorInfo rx: id = rx.Username; break;
                    case EmojiCategory ec: id = ec.Key; break;
                    case EmojiInfo em: id = em.Key; break;
                    case QuickReaction qr: id = qr.Slot.ToString(); break;
                    case StickerInfo st: if (string.IsNullOrEmpty(st.Id)) return; id = st.Id; break;
                    case GifInfo gf: id = gf.Id; break;
                    case CacheStore.Hit h: id = h.ConversationId; break;
                    case CacheStore.Conversation cv: id = cv.Id; break;
                    case DeviceInfo dv: id = dv.Name; break;
                    case ShareSource ss: id = ss.Id; break;
                    case ForwardDestination fd: id = fd.Key; break;
                    case VideoFeed vf: id = vf.Id; break;   // a click focuses it (video.focus): without this case a tile click did nothing
                    case DiscordNotification dn: id = vm.Notifications.IndexOf(dn).ToString(); break;
                    default: return;
                }
                var _ = vm.RunAsync(string.Format(cmd, guild, id));
            }
        }
    }
}

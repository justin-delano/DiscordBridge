using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Input;
using Playnite.SDK.Controls;

namespace DiscordBridge
{
    public static partial class BridgeElements
    {
        /// <summary>
        /// A search box (Kind.Search): a TextBox on the scope's Query with its Suggestions listed right under it, in the layout (no popup: a popup
        /// covered what lay below and took its clicks), shown while the box has focus. Keys stay in the box: Up / Down move the marked
        /// suggestion, Enter / Tab pick it, Esc clears. A click picks too, without taking the focus.
        /// </summary>
        public sealed class SearchElement : PluginUserControl
        {
            public SearchElement(ElementCatalog.Element e, BridgeViewModel vm)
            {
                var scope = (SearchScope)typeof(BridgeViewModel).GetProperty(e.Path).GetValue(vm);
                DataContext = scope;
                var tb = new TextBox { ToolTip = WebTip(e), Tag = WebOnly(e) ? "web" : null };
                tb.SetBinding(TextBox.TextProperty, new Binding(nameof(SearchScope.Query)) { Mode = BindingMode.TwoWay, UpdateSourceTrigger = UpdateSourceTrigger.PropertyChanged });
                if (CapOf(e) != Caps.None) tb.SetBinding(IsEnabledProperty, new Binding("CanType") { Source = vm });
                OptionalStyle(tb, "DiscordBridge_TextBoxStyle");

                var lb = SuggestionList(e, vm, scope, () => tb.Focus());
                Action sync = () => lb.Visibility = scope.HasSuggestions && tb.IsKeyboardFocusWithin ? Visibility.Visible : Visibility.Collapsed;
                _sync = (s, a) => sync();
                System.ComponentModel.PropertyChangedEventManager.AddHandler(scope, _sync, nameof(SearchScope.HasSuggestions));   // weak: the VM outlives theme views
                tb.IsKeyboardFocusWithinChanged += (s, a) => sync(); sync();

                tb.PreviewKeyDown += (s, a) =>
                {
                    if (!scope.HasSuggestions) return;
                    switch (a.Key)
                    {
                        case Key.Down: scope.Move(1); break;
                        case Key.Up: scope.Move(-1); break;
                        case Key.Enter: case Key.Tab: vm.Pick(scope, scope.Marked); break;
                        case Key.Escape: scope.Query = ""; break;
                        default: return;
                    }
                    a.Handled = true;
                };
                var sp = new StackPanel(); sp.Children.Add(Hinted(tb, e)); sp.Children.Add(lb);
                Content = sp;
            }
            private EventHandler<System.ComponentModel.PropertyChangedEventArgs> _sync;
        }

        /// <summary>
        /// A scope's suggestions: each item in its own list's default row (or DiscordBridge_Template_&lt;Name&gt;), the marked one selected; a click
        /// picks it and hands the focus back (`refocus`) — handled on the press, so the box never loses the keyboard.
        /// </summary>
        internal static ListBox SuggestionList(ElementCatalog.Element e, BridgeViewModel vm, SearchScope scope, Action refocus)
        {
            var lb = new ListBox { ItemsSource = scope.Suggestions, MaxHeight = 240, HorizontalContentAlignment = HorizontalAlignment.Stretch, Focusable = false };
            lb.SetBinding(System.Windows.Controls.Primitives.Selector.SelectedIndexProperty, new Binding(nameof(SearchScope.Selected)) { Source = scope, Mode = BindingMode.TwoWay });
            lb.SelectionChanged += (s, a) => { if (lb.SelectedItem != null) lb.ScrollIntoView(lb.SelectedItem); };
            OptionalStyle(lb, "DiscordBridge_ListStyle");
            if (Application.Current?.TryFindResource("DiscordBridge_Template_" + e.Name) != null) lb.SetResourceReference(ItemsControl.ItemTemplateProperty, "DiscordBridge_Template_" + e.Name);
            else foreach (var (type, list) in SuggestionRows) { var dt = DefaultTemplate(list); if (dt != null) lb.Resources.Add(new DataTemplateKey(type), dt); }   // mixed kinds: each its list's row
            if (lb.ItemTemplate == null) lb.ItemTemplateSelector = new TypedOrText();
            lb.PreviewMouseLeftButtonDown += (s, a) => { if (ListElement.RowOf(a.OriginalSource) is ListBoxItem row) { vm.Pick(scope, row.DataContext); refocus?.Invoke(); a.Handled = true; } };
            return lb;
        }

        /// <summary>A mixed list's row: the item type's template (DataTemplateKey) in reach, else DiscordBridge_DefaultTemplate_Text (ToString() with its emoji drawn).</summary>
        private sealed class TypedOrText : DataTemplateSelector
        {
            public override DataTemplate SelectTemplate(object item, DependencyObject container) =>
                item == null ? null : (container as FrameworkElement)?.TryFindResource(new DataTemplateKey(item.GetType())) as DataTemplate ?? DefaultTemplate("Text");
        }

        /// <summary>Which list's default row draws each suggestion type.</summary>
        private static readonly (Type, string)[] SuggestionRows =
        {
            (typeof(DmInfo), "Dms"), (typeof(FriendInfo), "Friends"), (typeof(ServerInfo), "Servers"), (typeof(ChannelInfo), "Channels"),
            (typeof(MemberInfo), "Members"), (typeof(EmojiInfo), "EmojiRows"),
        };

        /// <summary>
        /// ComposeSuggestions: FindCompose's suggestions as their own element (the sidebar puts it above ComposeBox), collapsed while there are none.
        /// ComposeBox drives it: Up / Down, Enter / Tab pick, Esc closes.
        /// </summary>
        public sealed class ComposeSuggestionsElement : PluginUserControl
        {
            public ComposeSuggestionsElement(ElementCatalog.Element e, BridgeViewModel vm)
            {
                DataContext = vm;
                var lb = SuggestionList(e, vm, vm.FindCompose, null); 
                SetBinding(VisibilityProperty, new Binding("FindCompose.HasSuggestions") { Converter = VisibleWhenTrue });
                Content = lb;
            }
        }
    }
}

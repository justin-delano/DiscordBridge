using System;
using System.ComponentModel;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;

namespace DiscordBridge
{
    /// <summary>What the XAML of Themes\ cannot say by itself: Discord's chat scrolling, popouts closing like Discord's, and the composites' elements.</summary>
    public static partial class BridgeElements
    {
        /// <summary>
        /// Discord's pieces (DiscordBridge_Composite_&lt;Name&gt; in Themes\Sidebar.xaml): the template over the view-model, then every
        /// ContentControl named DiscordBridge_&lt;Element&gt; inside it gets that catalog element, as Playnite does for a theme's own.
        /// </summary>
        internal static FrameworkElement Composite(string name, BridgeViewModel vm, DiscordHost host)
        {
            if (!(Res(ResourcePrefix + "Composite_" + name) is DataTemplate dt)) return null;
            var cc = new ContentControl { Content = vm, ContentTemplate = dt, Focusable = false, HorizontalContentAlignment = HorizontalAlignment.Stretch, VerticalContentAlignment = VerticalAlignment.Stretch };
            cc.Loaded += (s, a) => Fill(cc, cc, vm, host);
            return cc;
        }

        private static void Fill(DependencyObject node, ContentControl root, BridgeViewModel vm, DiscordHost host)
        {
            var n = VisualTreeHelper.GetChildrenCount(node);
            for (var i = 0; i < n; i++) Visit(VisualTreeHelper.GetChild(node, i), root, vm, host);
            // a collapsed ContentControl (a popout frame) has not applied its template: its content is not in the visual tree yet
            if (n == 0 && node is ContentControl cc && cc != root && cc.Content is DependencyObject inner) Visit(inner, root, vm, host);
        }
        private static void Visit(DependencyObject c, ContentControl root, BridgeViewModel vm, DiscordHost host)
        {
            if (c is ContentControl slot && slot != root && slot.Content == null && slot.Name.StartsWith(ResourcePrefix))
            {
                var e = ElementCatalog.Resolve(slot.Name.Substring(ResourcePrefix.Length), out var face);
                if (e != null) { slot.Content = Create(e, vm, host, face); return; }
                BridgeLog.Instance.Warn("[ui] no element " + slot.Name);
            }
            Fill(c, root, vm, host);
        }

        /// <summary>
        /// A catalog element inside a list row (DiscordBridge_EditBoxStyle in a message row): the ContentControl holds it while it is visible, for
        /// the view-model up the tree (`VmFor`), and lets it go when hidden (one editor for the row being edited, not one per row). Composites fill
        /// their named slots instead; a row template is built after them.
        /// </summary>
        public static readonly DependencyProperty ElementProperty = DependencyProperty.RegisterAttached("Element", typeof(string), typeof(BridgeElements), new PropertyMetadata(null, (d, e) =>
        {
            if (!(d is ContentControl cc) || !(e.NewValue is string name)) return;
            void Place()
            {
                if (!cc.IsVisible) { cc.Content = null; return; }
                if (cc.Content != null) return;
                var el = ElementCatalog.Resolve(name, out var face); var vm = VmFor(cc); if (el != null && vm != null) cc.Content = Create(el, vm, null, face);
            }
            cc.IsVisibleChanged += (s, a) => Place();
            Place();
        }));
        public static string GetElement(DependencyObject d) => (string)d.GetValue(ElementProperty);
        public static void SetElement(DependencyObject d, string v) => d.SetValue(ElementProperty, v);

        /// <summary>
        /// DiscordBridge_PopoutStyle with Tag="emoji" on a popout panel (its Visibility bound to EmojiShown): a click outside it (but not on its own
        /// toggle, which closes it itself) or Esc closes it (panel.emoji:off), as Discord's popouts close.
        /// </summary>
        public static readonly DependencyProperty PopoutProperty = DependencyProperty.RegisterAttached("Popout", typeof(string), typeof(BridgeElements), new PropertyMetadata(null, (d, e) =>
        {
            if (!(d is FrameworkElement el) || !(e.NewValue is string name)) return;
            Window w = null;
            // a theme's popout sits in its own DataContext: the view-model up the tree, else Host
            void Close() { if (el.IsVisible && VmFor(el) is BridgeViewModel vm) { var _ = vm.RunAsync("panel." + name + ":off"); } }
            MouseButtonEventHandler down = (s, a) => { if (el.IsVisible && !Inside(a.OriginalSource as DependencyObject, el) && !OwnToggle(a.OriginalSource as DependencyObject, name)) Close(); };
            KeyEventHandler key = (s, a) => { if (a.Key == Key.Escape) Close(); };
            el.Loaded += (s, a) => { if (w != null) return; w = Window.GetWindow(el); if (w == null) return; w.PreviewMouseDown += down; w.PreviewKeyDown += key; };
            el.Unloaded += (s, a) => { if (w == null) return; w.PreviewMouseDown -= down; w.PreviewKeyDown -= key; w = null; };
        }));
        public static string GetPopout(DependencyObject d) => (string)d.GetValue(PopoutProperty);
        public static void SetPopout(DependencyObject d, string v) => d.SetValue(PopoutProperty, v);

        private static DependencyObject Up(DependencyObject d) => d is Visual || d is System.Windows.Media.Media3D.Visual3D ? VisualTreeHelper.GetParent(d) ?? LogicalTreeHelper.GetParent(d) : LogicalTreeHelper.GetParent(d);
        private static bool Inside(DependencyObject d, DependencyObject panel) { for (; d != null; d = Up(d)) if (d == panel) return true; return false; }
        private static bool OwnToggle(DependencyObject d, string name)
        {
            for (; d != null; d = Up(d)) if (d is ToggleElement t) return t.Element.Command == "panel." + name + ":on";
            return false;
        }

        /// <summary>
        /// The Messages list scrolls like Discord's chat: a conversation opens at its newest message, new rows keep it there while the reader is
        /// at the bottom, and scrolling up past the oldest row asks for one older page (msgs.older: the scroll is the gesture) without moving
        /// what the reader looks at. Pixel scrolling: rows of very different heights (images) scroll smoothly.
        /// msgs.jump scrolls to its row and selects it; msgs.present (or any row reached at the bottom) returns to following. ViewingOlder = not at the bottom.
        /// Returns the conversation-switch / jump handler: the caller keeps it alive (the VM holds it weakly).
        /// `stored` = HistoryMessages: the same scrolling over the store (history.more), switched by HistoryKey; no jumps, no ViewingOlder.
        /// </summary>
        private static EventHandler<PropertyChangedEventArgs> FollowMessages(ListBox lb, BridgeViewModel vm, bool stored = false)
        {
            VirtualizingPanel.SetScrollUnit(lb, ScrollUnit.Pixel);
            ScrollViewer sv = null; var bottom = true; var older = false;
            var rows = stored ? vm.HistoryMessages : vm.Messages;
            void Older()
            {
                if (older || (stored ? vm.HistoryMessagesDone : vm.HistoryDone) || rows.Count == 0) return;
                older = true; bottom = false;
                vm.RunAsync(stored ? "history.more" : "msgs.older").ContinueWith(_ => lb.Dispatcher.BeginInvoke((Action)(() => older = false)));
            }
            lb.Loaded += (s, a) =>
            {
                if (sv != null) return;
                sv = Find<ScrollViewer>(lb); if (sv == null) return;
                sv.ScrollChanged += (o, e) =>
                {
                    if (e.ExtentHeightChange != 0)
                    {
                        if (bottom) { sv.ScrollToEnd(); return; }
                        if (older && e.ExtentHeightChange > 0 && sv.VerticalOffset < e.ExtentHeightChange) { sv.ScrollToVerticalOffset(sv.VerticalOffset + e.ExtentHeightChange); return; }   // rows came in above: stay on the same row
                    }
                    bottom = sv.VerticalOffset >= sv.ScrollableHeight - 2;
                    if (!stored) vm.ViewingOlder = sv.ScrollableHeight - sv.VerticalOffset > sv.ViewportHeight;   // owner: the bar only after scrolling a screen away, not at the first nudge
                    if (e.VerticalChange < 0 && sv.VerticalOffset <= 0) Older();
                };
                sv.ScrollToEnd();
            };
            // already at the top (a short conversation): the wheel alone asks
            lb.PreviewMouseWheel += (s, a) => { if (a.Delta > 0 && sv != null && sv.VerticalOffset <= 0) Older(); };
            EventHandler<PropertyChangedEventArgs> switched = (s, a) =>
            {
                var m = a.PropertyName == nameof(BridgeViewModel.JumpTarget) ? vm.JumpTarget : null;
                if (m == null || m == vm.Messages.LastOrDefault()) { bottom = true; sv?.ScrollToEnd(); return; }   // a conversation opened / msgs.present
                // msgs.jump: the row selected and centred (Discord highlights it); new rows no longer pull the view down
                bottom = false; lb.SelectedItem = m; lb.ScrollIntoView(m);
                lb.Dispatcher.BeginInvoke(DispatcherPriority.Loaded, (Action)(() =>
                {
                    if (sv != null && lb.ItemContainerGenerator.ContainerFromItem(m) is FrameworkElement c)
                        c.BringIntoView(new Rect(0, (c.ActualHeight - sv.ViewportHeight) / 2, c.ActualWidth, sv.ViewportHeight));
                }));
            };
            if (stored) { PropertyChangedEventManager.AddHandler(vm, switched, nameof(BridgeViewModel.HistoryKey)); return switched; }
            PropertyChangedEventManager.AddHandler(vm, switched, nameof(BridgeViewModel.OpenConversation));   // weak: the VM outlives theme views
            PropertyChangedEventManager.AddHandler(vm, switched, nameof(BridgeViewModel.JumpTarget));
            return switched;
        }

        /// <summary>A paged list's next-page command (its *More button's), null for lists that do not page.</summary>
        private static string MoreOf(string list)
        {
            switch (list)
            {
                case "Dms": return "dms.more";
                case "Channels": return "channels.more";
                case "Members": return "members.more";
                case "Posts": return "posts.more";
                case "Friends": return "friends.more";
                case "NewDmFriends": return "friends.more";
                case "Reactors": return "reactors.more";
                case "Gifs": return "gifs.more";
                default: return null;
            }
        }

        /// <summary>The rows above Discord's scrolled list (`*.above`), null for lists without.</summary>
        private static string AboveOf(string list)
        {
            switch (list)
            {
                case "Dms": return "dms.above";
                case "Channels": return "channels.above";
                case "Members": return "members.above";
                case "Friends": return "friends.above";
                default: return null;
            }
        }

        /// <summary>
        /// Scrolling (or wheeling) up at the top of a list whose Discord list is scrolled down asks for the rows above, one step at a time, until its
        /// *TopDone flag says Discord shows its top. Only the gesture asks (a list shown at its top asks nothing); the rows arrive above the view.
        /// </summary>
        private static void PageAtTop(ListBox lb, BridgeViewModel vm, string above)
        {
            ScrollViewer sv = null; var asking = false;
            var done = typeof(BridgeViewModel).GetProperty(DoneOf(above));
            void Up()
            {
                if (asking || done?.GetValue(vm) as bool? == true || lb.Items.Count == 0) return;
                asking = true;
                vm.RunAsync(above).ContinueWith(_ => lb.Dispatcher.BeginInvoke((Action)(() => asking = false)));
            }
            bool AtTop() => sv != null && sv.VerticalOffset <= 0.5;
            lb.Loaded += (s, a) =>
            {
                if (sv != null) return;
                sv = Find<ScrollViewer>(lb); if (sv == null) return;
                sv.ScrollChanged += (o, e) => { if (e.VerticalChange < 0 && AtTop()) Up(); };
            };
            lb.PreviewMouseWheel += (s, a) => { if (a.Delta > 0 && AtTop()) Up(); };
        }

        /// <summary>
        /// Scrolling (or wheeling) to the end of a paged list asks for its next page, one at a time, until its *Done flag says there is no more:
        /// the scroll is the gesture, as in Discord's own lists. The *More buttons stay for layouts without a scroll.
        /// </summary>
        private static void PageAtEnd(ListBox lb, BridgeViewModel vm, string more)
        {
            ScrollViewer sv = null; var asking = false;
            var done = typeof(BridgeViewModel).GetProperty(DoneOf(more));
            void Next()
            {
                if (asking || done?.GetValue(vm) as bool? == true || lb.Items.Count == 0) return;
                asking = true;
                vm.RunAsync(more).ContinueWith(_ => lb.Dispatcher.BeginInvoke((Action)(() => asking = false)));
            }
            bool AtEnd() => sv != null && sv.VerticalOffset >= sv.ScrollableHeight - Math.Max(2, sv.ViewportHeight / 4);
            lb.Loaded += (s, a) =>
            {
                if (sv != null) return;
                sv = Find<ScrollViewer>(lb); if (sv == null) return;
                sv.ScrollChanged += (o, e) => { if (e.VerticalChange > 0 && sv.ScrollableHeight > 0 && AtEnd()) Next(); };
            };
            lb.PreviewMouseWheel += (s, a) => { if (a.Delta < 0 && AtEnd()) Next(); };
            // a list emptied for new content (another reaction's people) starts at its top, not where the old one was scrolled to
            ((System.Collections.Specialized.INotifyCollectionChanged)lb.Items).CollectionChanged += (s, a) => { if (a.Action == System.Collections.Specialized.NotifyCollectionChangedAction.Reset) sv?.ScrollToTop(); };
        }

        internal static T Find<T>(DependencyObject root) where T : DependencyObject
        {
            for (var i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++)
            {
                var c = VisualTreeHelper.GetChild(root, i);
                if (c is T hit) return hit;
                var deeper = Find<T>(c); if (deeper != null) return deeper;
            }
            return null;
        }
    }
}

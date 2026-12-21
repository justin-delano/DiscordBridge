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
    /// <summary>
    /// Custom-element implementations for ElementCatalog. Each is a tiny PluginUserControl whose single child
    /// (Button / ToggleButton / ListBox / TextBlock / TextBox / Border) picks up the theme's implicit style, or an explicit optional resource:
    /// DiscordBridge_ButtonStyle / ToggleStyle / ListStyle / TextStyle / TextBoxStyle / ImageStyle and DiscordBridge_Template_&lt;List&gt;.
    /// Default rows, styles, converters and brushes live in the loose XAML of Themes\ (BridgeElements.Look).
    /// </summary>
    public static partial class BridgeElements
    {
        /// <summary>`face` (a Button / Toggle with a glyph): Icon = the glyph only (its text in the tooltip), Row = glyph + text as a flat menu row.</summary>
        public static Control Create(ElementCatalog.Element e, BridgeViewModel vm, DiscordHost host, ElementCatalog.Face face = ElementCatalog.Face.Text)
        {
            switch (e.Kind)
            {
                case ElementCatalog.Kind.Button: return new ButtonElement(e, vm, face);
                case ElementCatalog.Kind.Toggle: return new ToggleElement(e, vm, face);
                case ElementCatalog.Kind.List: return e.Name == "ComposeSuggestions" ? (Control)new ComposeSuggestionsElement(e, vm) : new ListElement(e, vm);
                case ElementCatalog.Kind.Text: return new TextElement(e, vm);
                case ElementCatalog.Kind.TextBox: return e.Path == "ComposeText" || e.Path == "EditText" ? (Control)new ComposeBoxElement(e, vm) : new TextBoxElement(e, vm);
                case ElementCatalog.Kind.Image: return new ImageElement(e, vm);
                case ElementCatalog.Kind.Slider: return new SliderElement(e, vm);
                case ElementCatalog.Kind.Choice: return new ChoiceElement(e, vm);
                case ElementCatalog.Kind.Search: return new SearchElement(e, vm);
                case ElementCatalog.Kind.Composite:
                    if (e.Name == "Panel") return new PanelControl(host);
                    if (e.Name == "Sidebar") return new CompositeElement(new DiscordSidebarView(vm, host));
                    var piece = Composite(e.Name, vm, host); if (piece != null) return new CompositeElement(piece);
                    break;
            }
            return null;
        }

        /// <summary>
        /// Optional theme resource as Style. Only when the theme defines it: a resource reference to a missing key leaves the control
        /// with WPF's stock look (white TextBox, gray Button) instead of Playnite's implicit theme style.
        /// </summary>
        private static void OptionalStyle(FrameworkElement el, string key) { if (Application.Current?.TryFindResource(key) != null) el.SetResourceReference(FrameworkElement.StyleProperty, key); }

        /// <summary>Playnite's default theme has no implicit TextBlock style (it is commented out): text takes the theme's brush and font explicitly.</summary>
        internal static TextBlock Themed(TextBlock t, string brush = "TextBrush", string size = "FontSize")
        {
            t.SetResourceReference(TextBlock.ForegroundProperty, brush);
            t.SetResourceReference(TextBlock.FontSizeProperty, size);
            t.SetResourceReference(TextBlock.FontFamilyProperty, "FontFamily");
            return t;
        }

        /// <summary>Which VM flag gates a command: message and DM actions need CanType, history needs the cache. Choice elements gate on their own GatePath.</summary>
        internal static string GateOf(string command) =>
            command == null ? null
            : command == "voicemsg.record" ? "CanRecordVoice"
            : command == "voicemsg.cancel" || command == "voicemsg.done" || command == "msg.sendvoice" ? "RecordingVoice"
            : command == "msg.forward" ? "CanForwardSend"
            : command.StartsWith("msg.") || command.StartsWith("attachment.") || command.StartsWith("compose.") && command != "compose.cancel" || command.StartsWith("user.call") || command.Split(':')[0].EndsWith(".read") || command.StartsWith("dm.start") || command.StartsWith("dm.creategroup") || command.StartsWith("read.") ? "CanType"
            : command.StartsWith("search") || command.StartsWith("history.") ? "HasHistory"
            : command == "attach.pick" ? "CanAttach"
            : command == "nav.back" ? "CanGoBack" : null;

        /// <summary>Buttons Discord shows only in some conversations collapse elsewhere (the flag), wherever a theme places them.</summary>
        internal static string HereOf(string command)
        {
            switch (command)
            {
                case "voice.call": case "voice.videocall": return "CallsHere";
                case "panel.threads:on": return "ThreadsHere";
                case "post.full": case "post.close": return "PostBeside";
                case "members.show": return "MemberListAvailable";
                default: return null;
            }
        }
        private static void Here(ElementCatalog.Element e, FrameworkElement el) { var here = HereOf(e.Command); if (here != null) el.SetBinding(UIElement.VisibilityProperty, new Binding(here) { Converter = VisibleWhenTrue }); }

        /// <summary>Paging buttons collapse themselves once their list has no more pages (the theme needs no converter binding).</summary>
        internal static string DoneOf(string command)
        {
            switch (command)
            {
                case "dms.more": return "DmsDone";
                case "channels.more": return "ChannelsDone";
                case "members.more": return "MembersDone";
                case "posts.more": return "PostsDone";
                case "friends.more": return "FriendsDone";
                case "channels.above": return "ChannelsTopDone";
                case "dms.above": return "DmsTopDone";
                case "members.above": return "MembersTopDone";
                case "friends.above": return "FriendsTopDone";
                case "reactors.more": return "ReactorsDone";
                case "gifs.more": return "GifsDone";
                case "msgs.older": return "HistoryDone";
                case "history.more": return "HistoryMessagesDone";
                default: return null;
            }
        }

        /// <summary>The backend capability an element drives (None = every tier has it).</summary>
        internal static Caps CapOf(ElementCatalog.Element e)
        {
            switch (e.Kind == ElementCatalog.Kind.TextBox || e.Kind == ElementCatalog.Kind.Search ? e.Path : e.Command?.Split(':')[0])
            {
                case "ComposeText": case "msg.send": return Caps.Send;
                case "msg.reply": case "compose.reply": return Caps.Reply;
                case "msg.edit": case "msg.editlast": case "compose.edit": return Caps.Edit;
                case "msg.delete": return Caps.Delete;
                case "attachment.delete": return Caps.RemoveAttachment;
                case "attach.pick": return Caps.Attach;
                case "msg.react": case "compose.react": case "msg.quickreact": return Caps.NewReaction;
                case "msg.pin": case "msg.unpin": return Caps.Pin;
                case "read.channel": case "read.server": return Caps.MarkRead;
                case "msg.unread": return Caps.MarkUnread;
                case "compose.forward": case "msg.forward": case "forward.pick": case "ForwardQuery": case "ForwardText": return Caps.Forward;
                case "FindStartDm": case "dm.start": return Caps.StartDm;
                case "dm.creategroup": return Caps.GroupDm;
                case "dm.close": case "dm.leave": case "dm.add": case "dm.remove": return Caps.DmManage;
                case "folder.toggle": return Caps.Folders;
                case "audio.input": case "audio.output": case "audio.camera": return Caps.Devices;
                default: return Caps.None;
            }
        }

        /// <summary>Needs the web session (login): Discord Desktop lacks the capability. Says so in the tooltip and carries Tag="web" for theme triggers.</summary>
        internal static bool WebOnly(ElementCatalog.Element e) { var c = CapOf(e); return c != Caps.None && (DesktopBackend.Supported & c) == 0; }
        private static string WebOnlyLine(ElementCatalog.Element e) => WebOnly(e) ? Playnite.SDK.ResourceProvider.GetString("LOCDiscordBridge_Msg_WebOnly") + "\n" : "";
        /// <summary>What the user reads on hover: Discord's own phrase when it differs from the face (an icon: its text), and "needs login"; never the catalog's Doc (that is for theme authors).</summary>
        private static string Tip(ElementCatalog.Element e, bool icon = false) { var lng = e.LongText; var tip = (WebOnlyLine(e) + (!lng.StartsWith("<!") && lng != e.Text ? lng : icon ? e.Text : "")).Trim(); return tip == "" ? null : tip; }
        private static string WebTip(ElementCatalog.Element e) => WebOnly(e) ? WebOnlyLine(e).Trim() : null;
        private static void Gate(ElementCatalog.Element e, FrameworkElement el) { var gate = GateOf(e.Command); if (gate != null) el.SetBinding(UIElement.IsEnabledProperty, new Binding(gate)); }

        public sealed class ButtonElement : PluginUserControl
        {
            public ButtonElement(ElementCatalog.Element e, BridgeViewModel vm, ElementCatalog.Face face = ElementCatalog.Face.Text)
            {
                DataContext = vm;
                var b = new Button { Content = e.Text, Command = vm.Run, CommandParameter = e.Command, ToolTip = Tip(e), HorizontalAlignment = HorizontalAlignment.Stretch, Tag = WebOnly(e) ? "web" : null };
                SetGlyph(b, GlyphText(e.Glyph));
                if (e.Glyph != 0 && face == ElementCatalog.Face.Icon) { b.Content = IconFace(b); b.ToolTip = Tip(e, true); b.Style = IconStyle(false, false); }
                else if (e.Glyph != 0 && face == ElementCatalog.Face.Row) { b.Content = RowFace(b, new TextBlock { Text = e.Text }); b.Style = RowStyle(); }
                else OptionalStyle(b, "DiscordBridge_ButtonStyle");
                Gate(e, b); Here(e, b);
                var done = DoneOf(e.Command); if (done != null) b.SetBinding(VisibilityProperty, new Binding(done) { Converter = HiddenWhenTrue });
                if (e.Command == "compose.cancel") b.SetBinding(VisibilityProperty, new Binding("Composing") { Converter = VisibleWhenTrue });
                if (e.Command == "newdm.create" && face == ElementCatalog.Face.Text) b.SetBinding(ContentControl.ContentProperty, new Binding("NewDmCreateLabel"));   // Discord's button: Create DM / Create Group DM
                if (e.Command == "msgs.present") b.SetBinding(VisibilityProperty, new Binding("ViewingOlder") { Converter = VisibleWhenTrue });
                if (e.Command == "voice.joinhere") b.SetBinding(VisibilityProperty, new Binding("InVoiceElsewhere") { Converter = VisibleWhenTrue });
                if (e.Command.StartsWith("voice.answer") || e.Command == "voice.dismiss") b.SetBinding(VisibilityProperty, new Binding(e.Command.StartsWith("voice.answer") ? "HasIncomingCall" : "Ringing") { Converter = VisibleWhenTrue });   // only while a call waits
                Content = b;
            }
        }

        /// <summary>
        /// A ToggleButton that never flips itself: IsChecked mirrors the VM state one-way (a local flip would replace the binding and show a
        /// state the command may not have reached). A press runs the command for the opposite state; the next poll settles IsChecked.
        /// </summary>
        public sealed class StateToggle : ToggleButton { protected override void OnToggle() { } }

        public sealed class ToggleElement : PluginUserControl
        {
            public ToggleElement(ElementCatalog.Element e, BridgeViewModel vm, ElementCatalog.Face face = ElementCatalog.Face.Text)
            {
                DataContext = vm; Element = e;
                var t = new StateToggle { ToolTip = Tip(e), HorizontalAlignment = HorizontalAlignment.Stretch, Tag = WebOnly(e) ? "web" : null };
                t.SetBinding(ToggleButton.IsCheckedProperty, new Binding(e.Path) { Mode = BindingMode.OneWay });
                if (e.Glyph != 0) t.SetBinding(GlyphProperty, new Binding(e.Path) { Mode = BindingMode.OneWay, Converter = new PickGlyph(GlyphText(e.Glyph), GlyphText(e.GlyphOn)) });
                t.Click += (s, a) => { var _ = vm.RunAsync(t.IsChecked == true ? e.OffCommand : e.Command); };
                if (e.Name == "ReplyPing") t.SetBinding(VisibilityProperty, new Binding("CanReplyPing") { Converter = VisibleWhenTrue });   // Discord shows its switch only then
                if (e.Glyph != 0 && face == ElementCatalog.Face.Row)
                {   // glyph + the label (the action a press performs); a panel is a place, like Discord's Home rows: its name, checked while shown
                    var label = new TextBlock();
                    if (e.Command.StartsWith("panel.")) label.Text = e.Text; else label.SetBinding(TextBlock.TextProperty, new Binding(e.LabelPath) { Mode = BindingMode.OneWay });
                    t.Content = RowFace(t, label); t.Style = RowStyle();
                }
                else if (e.Glyph != 0 && face == ElementCatalog.Face.Icon)
                {   // the label (the action a press performs) becomes the tooltip's first line
                    t.Content = IconFace(t); t.Style = IconStyle(true, e.Path == "Muted" || e.Path == "Deafened");
                    var web = WebTip(e)?.Replace("{", "{{").Replace("}", "}}");
                    t.SetBinding(ToolTipProperty, new Binding(e.LabelPath) { Mode = BindingMode.OneWay, StringFormat = web == null ? "{0}" : "{0}\n" + web });
                }
                else if (e.Name == "ReplyPing")
                {   // Discord's face: the state ("@ ON"), the action on hover
                    t.SetBinding(ContentControl.ContentProperty, new Binding("ReplyPingText") { Mode = BindingMode.OneWay });
                    t.SetBinding(ToolTipProperty, new Binding(e.LabelPath) { Mode = BindingMode.OneWay });
                    t.Style = Res(ResourcePrefix + "SwitchStyle") as Style ?? Res(ResourcePrefix + "DefaultSwitchStyle") as Style;
                }
                else if (e.LabelPath == null) { t.Content = e.Text; var key = e.Name == "FriendsAddFriend" ? "AddFriendTabStyle" : "TabStyle"; t.Style = Res(ResourcePrefix + key) as Style ?? Res(ResourcePrefix + "Default" + key) as Style; }   // Add Friend: Discord's green pill   // a place (a Friends tab): its own name, checked while shown
                Gate(e, t); Here(e, t);   // members.show: 1:1 DMs have no member list
                Content = t;
            }
            /// <summary>The catalog entry: a popout knows its own toggle (a press on it is no outside click).</summary>
            public ElementCatalog.Element Element { get; }
        }

        private sealed class PickGlyph : IValueConverter
        {
            private readonly string _off, _on;
            public PickGlyph(string off, string on) { _off = off; _on = on; }
            public object Convert(object value, Type t, object p, System.Globalization.CultureInfo c) => value is bool b && b ? _on : _off;
            public object ConvertBack(object value, Type t, object p, System.Globalization.CultureInfo c) => throw new NotSupportedException();
        }

        public sealed class TextElement : PluginUserControl
        {
            public TextElement(ElementCatalog.Element e, BridgeViewModel vm)
            {
                DataContext = vm;
                var t = Themed(new TextBlock { TextWrapping = TextWrapping.Wrap });
                t.SetBinding(RichTextProperty, new Binding(e.Path));   // names, titles, Discord's phrases: emoji drawn
                OptionalStyle(t, "DiscordBridge_TextStyle");
                Content = t;
            }
        }

        public sealed class TextBoxElement : PluginUserControl
        {
            /// <summary>Boxes that search the store, a stored list or Tenor: typing into them needs no tier that can send.</summary>
            private static readonly System.Collections.Generic.HashSet<string> Searches = new System.Collections.Generic.HashSet<string> { "SearchText", "EmojiSearch", "GifSearch", "StickerSearch", "SoundSearch", "NewDmQuery", "ForwardQuery" };

            public TextBoxElement(ElementCatalog.Element e, BridgeViewModel vm)
            {
                DataContext = vm;
                var tb = new TextBox { TextWrapping = TextWrapping.Wrap, ToolTip = WebTip(e), Tag = WebOnly(e) ? "web" : null };
                tb.SetBinding(TextBox.TextProperty, new Binding(e.Path) { Mode = BindingMode.TwoWay, UpdateSourceTrigger = UpdateSourceTrigger.PropertyChanged });
                if (!Searches.Contains(e.Path)) tb.SetBinding(IsEnabledProperty, new Binding("CanType"));
                if (e.Path == "SearchText") tb.KeyDown += (s, a) => { if (a.Key == Key.Enter) { var _ = vm.RunAsync("search"); a.Handled = true; } };
                if (e.Path == "GifSearch") tb.KeyDown += (s, a) => { if (a.Key == Key.Enter) { var _ = vm.RunAsync("gifs.list"); a.Handled = true; } };   // without waiting for the typing pause
                if (e.Path == "ForwardText") tb.KeyDown += (s, a) => { if (a.Key == Key.Enter && Keyboard.Modifiers == ModifierKeys.None && vm.HasForwardTo) { var _ = vm.RunAsync("msg.forward"); a.Handled = true; } };   // Discord's modal: Enter sends
                OptionalStyle(tb, "DiscordBridge_TextBoxStyle");
                Content = Hinted(tb, e);
            }
        }

        /// <summary>
        /// Discord's placeholder over an empty box (`LOCDiscordBridge_&lt;Name&gt;_Hint`: "Find or start a conversation", "Search"…); a box without
        /// such a key stays as it is. The hint takes no clicks and goes once there is text.
        /// </summary>
        internal static UIElement Hinted(TextBox tb, ElementCatalog.Element e)
        {
            var text = Playnite.SDK.ResourceProvider.GetString(e.Key + "_Hint");
            if (string.IsNullOrEmpty(text) || text.StartsWith("<!")) return tb;
            var hint = Themed(new TextBlock { Text = text, IsHitTestVisible = false, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(8, 0, 8, 0), TextTrimming = TextTrimming.CharacterEllipsis }, "TextBrushDarker");
            OptionalStyle(hint, "DiscordBridge_HintStyle");
            void sync() => hint.Visibility = string.IsNullOrEmpty(tb.Text) ? Visibility.Visible : Visibility.Collapsed;
            tb.TextChanged += (s, a) => sync(); sync();
            var grid = new Grid(); grid.Children.Add(tb); grid.Children.Add(hint);
            return grid;
        }

        /// <summary>
        /// A round 32 px Border painted with the image at Path, animated ones moving (DiscordBridge_ImageStyle may resize or square it: the image
        /// follows its corner radius); the placeholder brush while the image loads or fails; collapsed while the URL is empty.
        /// </summary>
        public sealed class ImageElement : PluginUserControl
        {
            public ImageElement(ElementCatalog.Element e, BridgeViewModel vm)
            {
                DataContext = vm;
                var b = new Border { Width = 32, Height = 32, CornerRadius = new CornerRadius(16) };
                b.SetResourceReference(Border.BackgroundProperty, ResourcePrefix + "AvatarPlaceholderBrush");
                var image = new Border();
                image.SetBinding(Border.CornerRadiusProperty, new Binding(nameof(Border.CornerRadius)) { Source = b });
                image.SetBinding(AnimatedFillProperty, new Binding(e.Path));
                b.Child = image;
                b.SetBinding(VisibilityProperty, new Binding(e.Path) { Converter = HiddenWhenEmpty, FallbackValue = Visibility.Collapsed });   // a null on the path (OpenDm at a server) too
                OptionalStyle(b, "DiscordBridge_ImageStyle");
                Content = b;
            }
        }

        /// <summary>
        /// Caption, percent and a Slider over an int? VM value (DiscordBridge_SliderStyle optional). The value is read once when shown if still unknown;
        /// a change is sent when the thumb is released, or 250 ms after a keyboard / D-pad / track step, so dragging sends one command, not hundreds.
        /// The VM value flows back one-way; a change it causes is never sent again.
        /// </summary>
        public sealed class SliderElement : PluginUserControl
        {
            public SliderElement(ElementCatalog.Element e, BridgeViewModel vm)
            {
                DataContext = vm;
                var s = new Slider { Minimum = 0, Maximum = 100, SmallChange = 5, LargeChange = 10, IsSnapToTickEnabled = true, TickFrequency = 1, ToolTip = Tip(e), MinWidth = 120, VerticalAlignment = VerticalAlignment.Center };
                if (int.TryParse(e.MaxPath, out var fixedMax)) s.Maximum = fixedMax; else s.SetBinding(RangeBase.MaximumProperty, new Binding(e.MaxPath) { Mode = BindingMode.OneWay });
                s.SetBinding(RangeBase.ValueProperty, new Binding(e.Path) { Mode = BindingMode.OneWay, FallbackValue = 0.0, TargetNullValue = 0.0 });
                s.SetBinding(IsEnabledProperty, new Binding(e.Path + "Available"));   // e.g. no mic level while voice runs in the Discord app
                OptionalStyle(s, "DiscordBridge_SliderStyle");
                var caption = Themed(new TextBlock { Text = e.Text, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 8, 0) });
                var pct = Themed(new TextBlock { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(8, 0, 0, 0), MinWidth = 40 });
                pct.SetBinding(TextBlock.TextProperty, new Binding("Value") { Source = s, StringFormat = "{0:0}%" });
                DockPanel.SetDock(caption, Dock.Left); DockPanel.SetDock(pct, Dock.Right);
                var dock = new DockPanel(); dock.Children.Add(caption); dock.Children.Add(pct); dock.Children.Add(s);

                SendOnRelease(s, v => { var _ = vm.RunAsync(e.Command + ":" + v); }, v => IsFromVm(vm, e.Path, v));
                // read once (bare command = read) when shown, and again when it becomes available; never while unavailable (that only prints "not available")
                Action read = () => { var t = vm.GetType(); if (t.GetProperty(e.Path + "Available")?.GetValue(vm) as bool? == true && t.GetProperty(e.Path)?.GetValue(vm) == null) { var _ = vm.RunAsync(e.Command); } };
                // hooked only while shown: the view model outlives every view, and a handler of its would keep this element (and the view around it) alive
                System.ComponentModel.PropertyChangedEventHandler changed = (o, a) => { if (a.PropertyName == e.Path + "Available" && IsLoaded) Dispatcher.BeginInvoke(read); };
                Loaded += (o, a) => { vm.PropertyChanged -= changed; vm.PropertyChanged += changed; read(); };
                Unloaded += (o, a) => vm.PropertyChanged -= changed;
                Content = dock;
            }
            /// <summary>A slider sends its value once: when the thumb is released, or 250 ms after a keyboard / D-pad / track step; never a value
            /// its one-way binding just brought (`fromSource`), so dragging sends one command, not hundreds.</summary>
            internal static void SendOnRelease(Slider s, Action<int> send, Func<double, bool> fromSource)
            {
                var dragging = false; var timer = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromMilliseconds(250) };
                Action fire = () => { timer.Stop(); send((int)Math.Round(s.Value)); };
                timer.Tick += (o, a) => fire();
                s.AddHandler(Thumb.DragStartedEvent, new DragStartedEventHandler((o, a) => dragging = true));
                s.AddHandler(Thumb.DragCompletedEvent, new DragCompletedEventHandler((o, a) => { dragging = false; fire(); }));
                s.ValueChanged += (o, a) =>
                {
                    if (dragging) return;
                    var bound = BindingOperations.GetBindingExpression(s, RangeBase.ValueProperty);
                    if (bound != null && bound.Status == BindingStatus.Active && fromSource(a.NewValue)) return;   // the source moved it: nothing to send
                    timer.Stop(); timer.Start();
                };
            }
            private static bool IsFromVm(BridgeViewModel vm, string path, double v) { var cur = vm.GetType().GetProperty(path)?.GetValue(vm) as int?; return cur != null && Math.Abs(cur.Value - v) < 0.5; }
        }

        /// <summary>
        /// Caption + ComboBox over a device list (DiscordBridge_ComboBoxStyle optional): shows the device Discord marks selected, re-reads the lists
        /// (audio.devices) on every open, and runs Command:&lt;name&gt; when the user picks another one. Enabled by GatePath.
        /// </summary>
        public sealed class ChoiceElement : PluginUserControl
        {
            public ChoiceElement(ElementCatalog.Element e, BridgeViewModel vm)
            {
                DataContext = vm;
                var cb = new ComboBox { DisplayMemberPath = "DisplayName", MinWidth = 160, ToolTip = Tip(e), VerticalAlignment = VerticalAlignment.Center };
                cb.SetBinding(ItemsControl.ItemsSourceProperty, new Binding(e.Path));
                cb.SetBinding(IsEnabledProperty, new Binding(e.GatePath));
                OptionalStyle(cb, "DiscordBridge_ComboBoxStyle");
                var list = typeof(BridgeViewModel).GetProperty(e.Path).GetValue(vm);
                var syncing = false;
                Action mark = () => { syncing = true; cb.SelectedItem = ((System.Collections.IEnumerable)list).OfType<IChoice>().FirstOrDefault(d => d.Selected); syncing = false; };
                var source = (System.Collections.Specialized.INotifyCollectionChanged)list;   // hooked only while shown (as SliderElement)
                System.Collections.Specialized.NotifyCollectionChangedEventHandler changed = (o, a) => Dispatcher.BeginInvoke(mark);
                cb.SelectionChanged += (o, a) => { if (!syncing && cb.SelectedItem is IChoice d && !d.Selected) { var _ = vm.RunAsync(e.Command + ":" + d.ChoiceValue); } };
                // the stored list shows at once, Discord's on every open (a pick cuts the read short)
                if (e.Load != null) cb.DropDownOpened += (o, a) => { var _ = vm.RunAsync(e.Load); };
                Loaded += (o, a) => { source.CollectionChanged -= changed; source.CollectionChanged += changed; mark(); };
                Unloaded += (o, a) => source.CollectionChanged -= changed;
                var caption = Themed(new TextBlock { Text = e.Text, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 8, 0) });
                DockPanel.SetDock(caption, Dock.Left);
                var dock = new DockPanel(); dock.Children.Add(caption); dock.Children.Add(cb);
                Content = dock;
            }
        }

        public sealed class CompositeElement : PluginUserControl
        {
            public CompositeElement(UIElement child) { Content = child; }
        }
    }
}

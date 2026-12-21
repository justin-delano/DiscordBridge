using System;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Markup;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Xunit;
using Xunit.Abstractions;

namespace DiscordBridge.Tests
{
    /// <summary>
    /// The built-in view over FakeBackend data in an off-screen, never-activated window: every slot gets its element, nothing throws in
    /// layout. Writes %TEMP%\DiscordBridge.Tests\sidebar-*.png (Playnite's default desktop theme colors when Playnite is installed) to look at.
    /// Run alone: DISCORDBRIDGE_SHOTS=1 dotnet test --filter SidebarRender.
    /// </summary>
    [Collection("Wpf")]   // one WPF Application per AppDomain: the classes that draw run one after the other
    public class SidebarRenderTests : IDisposable
    {
        private readonly ITestOutputHelper _out;
        private readonly string _db = Path.Combine(Path.GetTempPath(), "DiscordBridge.Tests", Guid.NewGuid().ToString("N") + ".db");
        public SidebarRenderTests(ITestOutputHelper output) { _out = output; }
        public void Dispose() { try { File.Delete(_db); } catch { } }

        [Fact]
        public Task Sidebar_fills_every_slot_and_lays_out() => Environment.GetEnvironmentVariable("DISCORDBRIDGE_SHOTS") == null ? Skip() : Sta(async () =>
        {
            var app = Application.Current ?? new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
            var theme = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Playnite", "Themes", "Desktop", "Default", "Constants.xaml");
            if (File.Exists(theme)) using (var s = File.OpenRead(theme)) app.Resources.MergedDictionaries.Add((ResourceDictionary)XamlReader.Load(s));
            var controls = Path.Combine(Path.GetDirectoryName(theme), "DefaultControls");   // Playnite's implicit control styles (ListBox padding, ScrollViewer…), those that load outside Playnite
            if (Directory.Exists(controls))
                foreach (var f in new[] { "Media.xaml", "Common.xaml" }.Select(n => Path.Combine(Path.GetDirectoryName(theme), n)).Concat(Directory.GetFiles(controls, "*.xaml")))
                    try { using (var s = File.OpenRead(f)) app.Resources.MergedDictionaries.Add((ResourceDictionary)XamlReader.Load(s, new ParserContext { BaseUri = new Uri(f) })); }
                    catch (Exception ex) { _out.WriteLine(Path.GetFileName(f) + " not loaded: " + ex.Message.Split('\n')[0]); }
            BridgeElements.RegisterResources();
            var web = new FakeBackend { Name = "web" };
            // Discord text with emoji wherever it shows (names, titles, poll, reply): every TextBlock drawing one goes through the shared renderer
            web.Servers[0].Name = "🎮 Guild"; web.Channels[0].Name = "Text 📚"; web.Channels[1].Name = "💬-general"; web.Channels[2].Name = "Lounge 🔊"; web.Channels[2].Users[0].Name = "a 🎧";
            // three forum posts under their forum: the rail's straight spine and branches, the last one's elbow
            web.Channels.Add(new ChannelInfo { Id = "203", GuildId = "100", Name = "first post", Kind = "thread", ParentId = "202" });
            web.Channels.Add(new ChannelInfo { Id = "204", GuildId = "100", Name = "second post", Kind = "thread", ParentId = "202" });
            web.Channels.Add(new ChannelInfo { Id = "205", GuildId = "100", Name = "third post", Kind = "thread", ParentId = "202" });
            web.Dms[0].Name = "friend 🐱"; web.Dms[1].Name = "crew 🚀"; web.Friends[0].Name = "friend 🐱"; web.Members[0].Name = "friend 🐱";
            // long lines wrap and a long name trims: the chat never scrolls sideways
            web.Messages.Add(new MessageInfo { Id = "1002", Author = "someone with a very long display name that cannot fit in the chat column at all", Text = string.Join(" ", Enumerable.Repeat("a long message that has to wrap inside the chat column", 12)) });
            web.Messages.Add(new MessageInfo { Id = "1003", Author = "friend", Text = "https://example.com/" + new string('x', 300) });
            web.Messages.Add(new MessageInfo { Id = "1004", Author = "pal", Header = true, AvatarUrl = "https://cdn.discordapp.com/embed/avatars/0.png", Text = "Oh lol 💽 🪢 🤣 🫩 🫆" });   // 🫩 🫆: Unicode 16, absent from Twemoji 15.1
            web.Messages.Add(new MessageInfo { Id = "1005", Author = "friend", Text = "🏓", Thread = new ThreadInfo { Id = "1005", Name = "ping pong league", Label = "12 Messages ›", Preview = "see you at 8" } });   // the thread box under it
            web.Messages.Add(new MessageInfo { Id = "999", Author = "friend 🐱", Text = "look :pog: 🎉", ReplyId = "1005", ReplyTo = "friend 🐱: 🏓",
                EmojiUrls = new System.Collections.Generic.Dictionary<string, string> { ["pog"] = "https://cdn.discordapp.com/emojis/900.webp?size=48" } });
            web.Messages.Add(new MessageInfo { Id = "1006", Author = "friend", Text = "", Poll = new PollInfo { Question = "Which main library view do you use? 📚", Multi = true, TotalVotes = 10, Footer = "6d left",
                Answers = { new PollAnswer { Index = 1, Text = "Horizontal View 🖥️", Votes = 6, Percent = 60, Mine = true }, new PollAnswer { Index = 2, Text = "Vertical View", Votes = 2, Percent = 20 },
                            new PollAnswer { Index = 3, Text = "List View", Votes = 1, Percent = 10 }, new PollAnswer { Index = 4, Text = "Dude, don't remove any of these views!", Votes = 1, Percent = 10 } } } });
            web.Messages.Add(new MessageInfo { Id = "1007", Author = "friend", Text = "", Poll = new PollInfo { Question = "Voted already?", Multi = false, Voted = true, Footer = "1d left",
                Answers = { new PollAnswer { Index = 1, Text = "Yes", Mine = true }, new PollAnswer { Index = 2, Text = "No" } } } });
            web.Messages.Add(new MessageInfo { Id = "1008", Author = "friend", Text = "", Poll = new PollInfo { Question = "Ended", Results = true, Closed = true, TotalVotes = 0, Footer = "Poll closed",
                Answers = { new PollAnswer { Index = 1, Text = "1", Votes = 0, Percent = 0 }, new PollAnswer { Index = 2, Text = "2", Votes = 0, Percent = 0 } } } });
            // system rows: Discord's sentence, the kind's icon, the facts (a call's length and people, a poll result's winner, Jump / View Poll)
            web.Messages.Add(new MessageInfo { Id = "1009", IsSystem = true, Text = "You missed a call from friend 🐱 that lasted a few seconds.",
                SystemInfo = new SystemInfo { Kind = SystemKind.MissedCall, Seconds = 4, People = { new PersonInfo { Id = "5", Username = "friend", Name = "friend 🐱" } } } });
            web.Messages.Add(new MessageInfo { Id = "1010", IsSystem = true, Text = "friend pinned a message to this channel. See all pinned messages.", SystemInfo = new SystemInfo { Kind = SystemKind.Pin, TargetId = "1005" } });
            web.Messages.Add(new MessageInfo { Id = "1011", IsSystem = true, Text = "friend's poll Which view? has closed.",
                SystemInfo = new SystemInfo { Kind = SystemKind.PollResult, TargetId = "1006", Winner = "Horizontal View", WinnerEmoji = "🖥️", WinnerVotes = 6, TotalVotes = 10 } });
            web.Messages.Add(new MessageInfo { Id = "1012", IsSystem = true, Text = "friend's poll Ended has closed.", SystemInfo = new SystemInfo { Kind = SystemKind.PollResult, TargetId = "1008", TotalVotes = 0 } });
            web.Messages.Add(new MessageInfo { Id = "1013", IsSystem = true, Text = "friend started a call.", SystemInfo = new SystemInfo { Kind = SystemKind.Call, Ongoing = true } });
            web.Messages.Add(new MessageInfo { Id = "998", Author = "bot", Header = true, Text = "ping @Mods", MentionsMe = true, IsFirstUnread = true, AuthorColor = "#3498db", IsBot = true,
                RoleMentions = { new RoleMentionInfo { Text = "@Mods", Color = "#e91e63" } } });
            // stickers: one drawn from a local file, one without an image (its placeholder); a Home badge; presence dots
            var sticker = Path.Combine(Path.GetTempPath(), "DiscordBridge.Tests", "sticker.png");
            using (var f = File.Create(sticker)) { var enc = new PngBitmapEncoder(); enc.Frames.Add(BitmapFrame.Create(BitmapSource.Create(4, 4, 96, 96, PixelFormats.Bgra32, null, Enumerable.Repeat((byte)200, 64).ToArray(), 16))); enc.Save(f); }
            web.Messages.Add(new MessageInfo { Id = "1014", Author = "friend", Header = true, Text = "", Edited = true, Stickers = { new StickerInfo { Name = "wave", Url = new Uri(sticker).AbsoluteUri }, new StickerInfo { Name = "lottie" } } });
            web.Dms[0].Status = "online"; web.Dms[0].Unread = true; web.Dms[0].Mentions = 2; web.HomeMentions = 2;
            // server folders: an open one (its glyph, the backdrop down to its last server) and a closed one (its mini grid, a badge) whose servers are known from the store
            web.Servers.Add(new ServerInfo { Id = "folder:7", IsFolder = true, FolderId = "7", Expanded = true, Color = "#E67E22", GuildIds = { "110", "111" } });
            web.Servers.Add(new ServerInfo { Id = "110", Name = "Alpha", FolderId = "7" });
            web.Servers.Add(new ServerInfo { Id = "111", Name = "Beta", FolderId = "7", Mentions = 1, Unread = true });
            web.Servers.Add(new ServerInfo { Id = "folder:8", IsFolder = true, FolderId = "8", Name = "Games", GuildIds = { "120", "121", "122" }, Mentions = 3, Unread = true });
            using (var cache = new CacheStore(_db))
            {
                cache.PutServer("120", "Gamma", ""); cache.PutServer("121", "Delta", ""); cache.PutServer("122", "Epsilon", "");
                var vm = new BridgeViewModel(web, new FakeBackend { Name = "desktop", Caps = Caps.Read | Caps.Voice | Caps.Poll }, cache, null) { Mode = BridgeViewModel.BackendMode.Web };
                await vm.RunAsync("refresh"); await vm.RunAsync("dm.open:300"); await vm.RunAsync("status.set:dnd");
                var view = new DiscordSidebarView(vm, null);
                var w = new Window { Content = view, Width = 1280, Height = 800, Left = -20000, Top = -20000, ShowActivated = false, ShowInTaskbar = false, WindowStyle = WindowStyle.None };
                if (app.TryFindResource("WindowBackgourndBrush") is Brush bg) w.Background = bg; else w.Background = Brushes.Black;
                w.Show();
                async Task Shot(string name)
                {
                    await Dispatcher.Yield(DispatcherPriority.ApplicationIdle); await Task.Delay(300); await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
                    var rtb = new RenderTargetBitmap((int)w.ActualWidth, (int)w.ActualHeight, 96, 96, PixelFormats.Pbgra32); rtb.Render(w);
                    var enc = new PngBitmapEncoder(); enc.Frames.Add(BitmapFrame.Create(rtb));
                    var file = Path.Combine(Path.GetTempPath(), "DiscordBridge.Tests", "sidebar-" + name + ".png");
                    using (var f = File.Create(file)) enc.Save(f);
                    _out.WriteLine(file);
                }
                await Shot("dm"); AllEmojiDrawn(w, "dm");
                Assert.False(Slots(w).Any(c => c.IsVisible && c.Name == "DiscordBridge_DiscordWindowIcon"), "no popup over the web page: no warning");
                vm.CoverHoldMs = 0; web.Cover = new WebCover { Kind = "modal", What = "scrim" };   // a popup of Discord's over the web session's page
                await vm.RefreshLightAsync(); await vm.RefreshLightAsync(); Assert.True(vm.WebBlocked); await Shot("blocked");
                Assert.True(Slots(w).Any(c => c.IsVisible && c.Name == "DiscordBridge_DiscordWindowIcon"), "the warning offers the web window");
                web.Cover = null; await vm.RefreshLightAsync(); Assert.False(vm.WebBlocked);
                Assert.True(vm.TotalMentions == 2, "Home badge: " + vm.TotalMentions);
                var badge = w.FindResource("DiscordBridge_BadgeStyle");
                Assert.Contains(Visuals(w).OfType<ContentControl>(), c => c.IsVisible && c.Style == badge && c.Content is int n && n == 2 && c.DataContext is BridgeViewModel);
                var dot = w.FindResource("DiscordBridge_StatusDotStyle");
                var dots = Visuals(w).OfType<System.Windows.Shapes.Ellipse>().Where(e => e.IsVisible && e.Style == dot).Select(e => e.Tag as string).ToList();
                Assert.True(dots.Contains("online") && dots.Contains("dnd"), "status dots: " + string.Join(",", dots));
                // Discord's default avatar (embed/avatars/<n>.png, what the cache gives a user without a hash) covers the initial
                var dflt = Visuals(w).OfType<ListBoxItem>().Single(li => li.DataContext is MessageInfo m && m.Id == "1004");
                var fill = Visuals(dflt).OfType<ContentControl>().First(c => c.Tag as string == "https://cdn.discordapp.com/embed/avatars/0.png");
                Assert.Equal("https://cdn.discordapp.com/embed/avatars/0.png", BridgeElements.GetAnimatedFill(Visuals(fill).OfType<System.Windows.Shapes.Ellipse>().Last()));
                _out.WriteLine("default avatar drawn: " + (Visuals(fill).OfType<System.Windows.Shapes.Ellipse>().Last().Fill is ImageBrush));
                var chat0 = Visuals(w).OfType<ListBox>().First(l => l.ItemsSource == vm.Messages);
                chat0.ScrollIntoView(vm.Messages.First(m => m.Id == "1014")); await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
                var stickerRow = Visuals(w).OfType<ListBoxItem>().Single(li => li.DataContext is MessageInfo m && m.Id == "1014"); await Shot("stickers");
                Assert.Contains(Visuals(stickerRow).OfType<Image>(), i => i.IsVisible && i.DataContext is StickerInfo && i.Source != null);
                var placeholder = w.FindResource("DiscordBridge_MediaPlaceholderStyle");
                Assert.Contains(Visuals(stickerRow).OfType<ContentControl>(), c => c.IsVisible && c.Style == placeholder && c.DataContext is StickerInfo st && st.Name == "lottie");
                chat0.ScrollIntoView(vm.Messages.Last()); await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
                var empty = Slots(w).Where(c => c.Content == null).Select(c => c.Name).ToList();
                Assert.True(empty.Count == 0, "unfilled: " + string.Join(", ", empty));
                // a null Content still applies a ContentTemplate (to the inherited MessageInfo): a row without a poll must show no poll card
                var cards = Visuals(w).OfType<ListBoxItem>().Where(li => li.DataContext is MessageInfo m && m.Poll == null)
                    .SelectMany(li => Visuals(li).OfType<ContentControl>().Where(c => c.IsVisible && System.Windows.Data.BindingOperations.GetBinding(c, ContentControl.ContentProperty)?.Path?.Path == "Poll")
                    .Select(c => ((MessageInfo)li.DataContext).Id)).ToList();
                Assert.True(cards.Count == 0, "poll cards on rows without a poll: " + string.Join(", ", cards));
                Assert.Contains(Visuals(w).OfType<ListBoxItem>(), li => li.DataContext is MessageInfo m && m.Poll != null);
                // row extras (the oldest row): the name in the role color, the role mention as a colored chip
                var chat = Visuals(w).OfType<ListBox>().First(l => l.ItemsSource == vm.Messages);
                chat.ScrollIntoView(vm.Messages.First(m => m.Id == "998")); await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
                var extras = Visuals(w).OfType<ListBoxItem>().Single(li => li.DataContext is MessageInfo m && m.Id == "998"); await Shot("extras");
                Assert.Contains(Visuals(extras).OfType<TextBlock>(), t => t.IsVisible && t.Foreground is SolidColorBrush b && b.Color == Color.FromRgb(0x34, 0x98, 0xdb));
                Assert.Contains(Visuals(extras).OfType<TextBlock>().SelectMany(t => t.Inlines.OfType<System.Windows.Documents.Run>()), r => r.Text == "@Mods" && r.Foreground is SolidColorBrush b && b.Color == Color.FromRgb(0xe9, 0x1e, 0x63));
                // a bot's card (PlayBot's shape): accent color, author, formatted description, thumbnail at the right; its link buttons below
                var card = new EmbedInfo { Title = "Addon", Url = "https://playnite.link/addons.html#x", Color = "#bf0086", AuthorName = "The Bearclaw", Description = "Updated to 0.3.2:\n\n- **Fixed** a crash\n- Faster",
                                           ThumbnailUrl = new Uri(Path.Combine(Path.GetTempPath(), "DiscordBridge.Tests", "sticker.png")).AbsoluteUri };
                card.DescriptionFormats = Markdown.Parse(card.Description);
                var bot = new MessageInfo { Id = "997", Author = "Playbot", Header = true, Text = "", IsBot = true, Embeds = { card },
                Buttons = { new ButtonInfo { Label = "Details", Url = "https://playnite.link/x" }, new ButtonInfo { Label = "Source", Emoji = "✨" } } };
                vm.Messages.Insert(0, bot); chat.ScrollIntoView(bot); await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
                var botRow = Visuals(w).OfType<ListBoxItem>().Single(li => li.DataContext == bot); await Shot("bot-card");
                Assert.Contains(Visuals(botRow).OfType<Border>(), b => b.IsVisible && b.BorderBrush is SolidColorBrush c && c.Color == Color.FromRgb(0xbf, 0x00, 0x86));   // the accent bar
                Assert.Equal(2, Visuals(botRow).OfType<Button>().Count(b => b.IsVisible && b.DataContext is ButtonInfo));
                vm.Messages.Remove(bot);
                chat.ScrollIntoView(vm.Messages.Last()); await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
                // a system card only on system rows; Jump only with a target
                var sys = Visuals(w).OfType<ListBoxItem>().Where(li => li.DataContext is MessageInfo m && !m.IsSystem)
                    .SelectMany(li => Visuals(li).OfType<ContentControl>().Where(c => c.IsVisible && System.Windows.Data.BindingOperations.GetBinding(c, ContentControl.ContentProperty)?.Path?.Path == "SystemInfo")
                    .Select(c => ((MessageInfo)li.DataContext).Id)).ToList();
                Assert.True(sys.Count == 0, "system cards on ordinary rows: " + string.Join(", ", sys));
                Assert.Contains(Visuals(w).OfType<ListBoxItem>(), li => li.DataContext is MessageInfo m && m.SystemKind == SystemKind.PollResult);
                await PollClicks(w, vm);
                await RowFills();
                await PeopleScroll(w, vm, web);
                await vm.RunAsync("poll.voters:1006|1"); await Shot("voters"); await vm.RunAsync("msg.reactors:1002"); await Shot("reactors");
                Assert.True(BridgeElements.Find<ScrollViewer>(Visuals(w).OfType<ListBox>().First(l => l.IsVisible && l.ItemsSource == vm.Reactors)).VerticalOffset == 0, "another tab's people start at the top"); await vm.RunAsync("panel.reactors:off");
                await OwnItemsControl(vm);
                await vm.RunAsync("dm.open:301"); await vm.RefreshLightAsync(); await Shot("group"); AllEmojiDrawn(w, "group"); Assert.True(vm.MembersShown, "a group DM shows its members");   // the open reads no members: the poll after it carries them
                Assert.Equal("Message crew 🚀", vm.ComposePlaceholder);   // a group DM by its name, no "@"
                await vm.RunAsync("dm.open:300");
                await vm.RunAsync("panel.settings:on"); await Shot("settings");
                vm.Notify(new DiscordNotification { Kind = "mention", Source = "badge", Key = "100", ServerId = "100", Title = "Guild", Count = 2 });
                vm.Notify(new DiscordNotification { Kind = "message", Source = "web", Key = "@me/300", Author = "friend", Text = "see you at 8 🎮" });
                vm.Notify(new DiscordNotification { Kind = "call", Source = "call", Key = "@me/301", Author = "crew 🚀" });
                Assert.True(vm.HasNewNotification);
                await vm.RunAsync("panel.notifications:on"); Assert.False(vm.HasNewNotification, "opening the popout marks them seen"); await Shot("notifications"); AllEmojiDrawn(w, "notifications");
                await vm.RunAsync("panel.notifications:off");
                // the share picker popout and the call's videos; live capture paused: a render test never captures this machine's screens
                BridgeElements.AnimationsPaused = true;
                web.Voice = new VoiceState { Connected = true, Videos = {
                    new VideoFeed { Id = "friend#stream#0", Username = "friend", Name = "friend", Kind = "stream", Watching = true },
                    new VideoFeed { Id = "friend#camera#0", Username = "friend", Name = "friend", Kind = "camera", Watching = true },
                    new VideoFeed { Id = "crew#stream#0", Username = "crew", Name = "crew 🚀", Kind = "stream" } } };
                await vm.RefreshLightAsync();
                await vm.RunAsync("voice.share"); Assert.True(vm.ShareShown); await Shot("share");
                await vm.RunAsync("share.tab:screens"); await Shot("share-screens");
                await vm.RunAsync("panel.share:off"); Assert.False(vm.ShareShown); await Shot("video");
                await vm.RunAsync("video.focus:friend#stream#0"); Assert.True(vm.VideoFocused); Assert.Equal(2, vm.VideoStrip.Count); await Shot("video-focus");
                await vm.RunAsync("video.expand:on"); Assert.True(vm.CallExpanded); await Shot("video-full");
                await vm.RunAsync("video.expand:off"); await vm.RunAsync("video.focus"); Assert.False(vm.VideoFocused);
                // another conversation: Discord's picture-in-picture = a small corner video, the chat keeps the column
                web.Voice = new VoiceState { Connected = true, Videos = { new VideoFeed { Id = "friend#stream#0", Username = "friend", Name = "friend", Kind = "stream", Watching = true, Pip = true } } };
                await vm.RefreshLightAsync(); Assert.True(vm.HasPip && !vm.CallShown); await Shot("video-pip");
                // no video: the people in the call as Discord's call view; then a call waiting in the open DM
                web.Voice = new VoiceState { Connected = true, Participants = { new VoiceUser { Name = "friend", Speaking = true }, new VoiceUser { Name = "me", Muted = true } } };
                await vm.RefreshLightAsync(); Assert.True(vm.CallHere && vm.CallShown && !vm.HasVideo); await Shot("call");
                web.Voice = new VoiceState { IncomingCall = true, Ringing = true, Incoming = "300" };
                await vm.RefreshLightAsync(); Assert.True(vm.IncomingHere && vm.CallShown); await Shot("call-incoming");
                web.Voice = new VoiceState(); await vm.RefreshLightAsync(); BridgeElements.AnimationsPaused = false;
                Assert.False(vm.CallShown);
                // the search popout: history hits drawn as the chat draws them, and the stored view of a conversation
                await vm.RunAsync("search:lol"); await vm.RunAsync("history.show:@me/300"); await vm.RunAsync("panel.search:on");
                Assert.True(vm.SearchResults.Count > 0 && vm.HistoryMessages.Count > 0, "search hits " + vm.SearchResults.Count + ", stored rows " + vm.HistoryMessages.Count);
                await Shot("search"); AllEmojiDrawn(w, "search");
                Assert.Contains(Slots(w), c => c.Name == "DiscordBridge_HistoryMessages" && c.IsVisible);
                await vm.RunAsync("panel.search:off");
                await vm.RunAsync("compose.reply:" + vm.Messages.First().Id); await Shot("reply");   // not the emoji popout: its images download from the network
                await vm.RunAsync("compose.cancel"); await vm.RunAsync("panel.settings:off");
                // Forward: Discord's Forward To over the chat, where to listed at once, one chosen, the message under the list; no bar over the message box
                await vm.RunAsync("compose.forward:" + vm.Messages.First(m => !m.IsSystem).Id); Assert.True(vm.ForwardShown && vm.ForwardDestinations.Count > 1, "Forward lists where to");
                await vm.RunAsync(vm.ForwardDestinations[1].PickCommand); vm.ForwardText = "look"; await Shot("forward");
                Assert.True(Slots(w).Any(c => c.IsVisible && c.Name == "DiscordBridge_ForwardDestinations"), "the popout shows its list");
                Assert.False(Slots(w).Any(c => c.IsVisible && c.Name == "DiscordBridge_ComposeBanner"), "no Forwarding bar over the message box");
                await vm.RunAsync("compose.cancel"); Assert.False(vm.ForwardShown);
                // an edit in its row: Discord's inline editor under the author, the draft stays in the message box, no bar over it
                var editable = vm.Messages.Last(m => !m.IsSystem && !vm.NotMine(m));
                vm.ComposeText = "draft"; await vm.RunAsync("compose.edit:" + editable.Id); await Shot("edit");
                Assert.Equal(2, Visuals(w).OfType<RichTextBox>().Count(r => r.IsVisible));
                Assert.Contains(Visuals(w).OfType<RichTextBox>(), r => r.IsVisible && r.IsKeyboardFocusWithin);
                await vm.RunAsync("compose.cancel"); Assert.Equal("draft", vm.ComposeText); vm.ComposeText = "";
                Assert.Equal(1, Visuals(w).OfType<RichTextBox>().Count(r => r.IsVisible));
                // the upload tray in the box (an image tile, a file tile), then a multi-line text: + and the buttons stay on the first line
                var notes = Path.Combine(Path.GetTempPath(), "DiscordBridge.Tests", "notes.txt"); File.WriteAllText(notes, "hello");
                await vm.RunAsync("attach.add:" + sticker + "|" + notes); Assert.Equal(2, vm.ComposeAttachments.Count); await Shot("attach");
                Assert.Contains(Visuals(w).OfType<ListBoxItem>(), li => li.IsVisible && li.DataContext is UploadInfo u && u.IsImage);
                vm.ComposeText = "one\ntwo\nthree"; await Shot("compose-multiline"); vm.ComposeText = "**bold** *it* `code` ||boo||\n> quote"; vm.ComposeCaret = 2; vm.ComposeSelection = 4; Assert.True(vm.HasComposeSelection); await Shot("compose-markdown");
                bool BarShown() => Visuals(w).OfType<ContentControl>().Any(c => c.Name == "DiscordBridge_FormatBar" && c.IsVisible);
                Assert.True(BarShown(), "text selected: the formatting toolbar shows");
                vm.ComposeSelection = 0; await Dispatcher.Yield(DispatcherPriority.ApplicationIdle); Assert.False(BarShown(), "nothing selected: the toolbar collapses, like Discord's");
                vm.ComposeText = ""; await vm.RunAsync("attach.clear"); await Shot("compose-empty");
                await vm.RunAsync("ch.open:100/200"); await vm.RunAsync("compose.reply:" + vm.Messages.First().Id);
                Assert.True(vm.CanReplyPing, "a reply in a server channel offers the mention switch"); await Shot("reply-server"); AllEmojiDrawn(w, "server");
                await vm.RunAsync("compose.cancel"); await vm.RunAsync("emojis.list"); await vm.RunAsync("compose.react:" + vm.Messages.First().Id);
                Assert.True(vm.EmojiShown); await Shot("emoji");   // its images come from the network: the layout is what this shot checks
                await vm.RunAsync("compose.cancel"); await vm.RunAsync("panel.emoji:off");
                // the GIF popout: one GIF drawn from a local file, one without a preview (its placeholder)
                vm.GifSite = new OneGifPage(new GifInfo { Id = "1", Page = "https://tenor.com/view/x-gif-1", Url = new Uri(sticker).AbsoluteUri, Width = 4, Height = 4 }, new GifInfo { Id = "2", Page = "https://tenor.com/view/y-gif-2" });
                await vm.RunAsync("panel.gifs:on"); Assert.True(vm.GifsShown && vm.Gifs.Count == 2); await Shot("gifs");
                Assert.Contains(Visuals(w).OfType<Image>(), i => i.IsVisible && i.DataContext is GifInfo g && g.Id == "1" && i.Source != null);
                Assert.Contains(Visuals(w).OfType<ContentControl>(), c => c.IsVisible && c.Style == placeholder && c.DataContext is GifInfo g && g.Id == "2");
                await vm.RunAsync("panel.gifs:off");
                var serverChat = Visuals(w).OfType<ListBox>().First(l => l.ItemsSource == vm.Messages);
                serverChat.ScrollIntoView(vm.Messages.First(m => m.Id == "1005")); await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
                Assert.True(vm.ThreadsHere, "a text channel offers Discord's Threads button");
                Assert.Contains(Visuals(w).OfType<ListBoxItem>().Single(li => li.DataContext is MessageInfo m && m.Id == "1005").DataContext is MessageInfo t ? Visuals(Visuals(w).OfType<ListBoxItem>().Single(li => li.DataContext == t)).OfType<TextBlock>() : null,
                                tb => tb.IsVisible && tb.Inlines.OfType<System.Windows.Documents.Run>().Any(r => r.Text == "ping pong league"));
                await vm.RunAsync("panel.threads:on"); await vm.RunAsync("threads.list"); Assert.True(vm.ThreadsShown && vm.Threads.Count > 0); await Shot("threads");
                await vm.RunAsync("panel.threads:off");
                web.Posts = new System.Collections.Generic.List<PostInfo>
                {
                    new PostInfo { Id = "500", GuildId = "100", ChannelId = "202", Title = "How do I install mods? 🛠️", Author = "someone 🐱", Preview = "Hi, how to install mods to the game?", MessageCount = 12, Age = "2h ago", Unread = true, Tags = { "Windows 🪟", "Mod Installers" }, Reaction = new ReactionInfo { Emoji = "🔥", Count = 3 },
                        // a signed link Discord Desktop showed (expired since): the image comes from Discord's HTTP cache when this machine has it
                        ThumbnailUrl = "https://media.discordapp.net/attachments/1479115490709344347/1479115491107667989/big-icon.png?ex=6ae4a225&is=6ae350a5&hm=75f4429b44348a0820168245af2c9ae686612d43d06549cd414e5b33feef91ed&=&format=webp&quality=lossless&width=282&height=282" },
                    new PostInfo { Id = "501", GuildId = "100", ChannelId = "202", Title = "A read post without tags", Author = "other", Preview = "Short.", MessageCount = 2, Age = "1d ago" },
                };
                await vm.RunAsync("compose.cancel"); await vm.RunAsync("guild.open:100"); await vm.RunAsync("ch.open:100/202"); Assert.True(vm.Posts.Count == 2 && vm.OpenForum != null, "the forum shows its cards: " + vm.Posts.Count + " " + vm.OpenForum + " " + vm.Status); await Shot("forum"); AllEmojiDrawn(w, "forum");
                await vm.RunAsync("post.side:100/500"); Assert.True(vm.PostBeside && vm.Posts.Count == 2, "a card opens its post beside the forum"); Assert.True(vm.ComposePlaceholder.Contains("How do I install mods"), "the box sends into the post: " + vm.ComposePlaceholder); await Shot("post-beside"); AllEmojiDrawn(w, "post-beside");
                Assert.True(Slots(w).Any(c => c.IsVisible && c.Name == "DiscordBridge_PostCloseIcon") && Slots(w).Any(c => c.IsVisible && c.Name == "DiscordBridge_Posts") && Slots(w).Any(c => c.IsVisible && c.Name == "DiscordBridge_Messages"),
                            "beside: the cards, the post's rows and the panel's Close show together");
                await vm.RunAsync("post.close"); Assert.False(Slots(w).Any(c => c.IsVisible && c.Name == "DiscordBridge_Messages"), "closed: the forum alone");
                await vm.RunAsync("post.open:100/500"); Assert.True(vm.OpenPostCard?.Author == "someone 🐱", "the open post shows its card");
                Assert.False(Slots(w).Any(c => c.IsVisible && (c.Name == "DiscordBridge_Posts" || c.Name == "DiscordBridge_PostCloseIcon")), "full view: no cards, no panel header"); await Shot("post"); AllEmojiDrawn(w, "post");
                Assert.True(vm.OpenParent?.Id == "202" && vm.OpenChannelRow?.IsThread == true && vm.OpenTitle == vm.OpenPostCard.Title, "a post outside the list: its card's title under its forum");
                await vm.RunAsync("post.open:100/203"); Assert.True(vm.OpenParent?.Id == "202" && vm.OpenTitle == "first post", "a listed thread: forum › thread"); await Shot("thread");
                await vm.RunAsync("panel.friends:on"); await Shot("friends"); AllEmojiDrawn(w, "friends");
                Assert.True(vm.AtHome);
                var tabs = Slots(w).Where(c => c.IsVisible && (c.Name == "DiscordBridge_FriendsOnline" || c.Name == "DiscordBridge_FriendsPending" || c.Name == "DiscordBridge_FriendsPageRow")).ToList();
                Assert.True(tabs.Count == 3 && tabs.All(c => c.Content != null), "the Friends page's tabs and Home's Friends row show once the page opens");
                await vm.RunAsync("friends.list:add"); await Shot("friends-add");
                Assert.True(Slots(w).Any(c => c.IsVisible && c.Name == "DiscordBridge_AddFriendBox"), "Add Friend shows its form in place of the list");
                await vm.RunAsync("friends.list:all"); await vm.RunAsync("panel.newdm:on"); await vm.RunAsync("newdm.load"); await vm.RunAsync("newdm.tick:" + vm.NewDmFriends.First().Id);
                await Shot("friends-newdm");
                Assert.True(Slots(w).Any(c => c.IsVisible && c.Name == "DiscordBridge_NewDmFriends"), "Select Friends lists the friends");
                w.Close();
            }
        });

        /// <summary>
        /// A poll answer and the footer buttons take a click in the sidebar: the hit test lands on the button, nothing above it takes the press,
        /// its command runs, and a tick redraws the row in place (a same-instance Replace in Messages keeps the row's container: nothing redrew).
        /// The press itself is the automation peer's Invoke: a raised MouseDown carries the real mouse's button state, so a Button never presses.
        /// </summary>
        private async Task PollClicks(Window w, BridgeViewModel vm)
        {
            Button Find(string cmd) => Visuals(w).OfType<Button>().FirstOrDefault(b => b.CommandParameter as string == cmd && b.IsVisible);
            async Task Click(string cmd)
            {
                await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
                var b = Find(cmd); Assert.True(b != null, "no visible button for " + cmd);
                b.BringIntoView(); await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);   // the rows after the poll (system rows) scroll it up
                var hit = w.InputHitTest(b.TranslatePoint(new Point(b.ActualWidth / 2, b.ActualHeight / 2), w)) as DependencyObject;
                Assert.True(Up(hit).Contains(b), cmd + ": the hit test finds " + string.Join(" < ", Up(hit).Take(8).Select(d => d.GetType().Name)));
                var press = new MouseButtonEventArgs(Mouse.PrimaryDevice, Environment.TickCount, MouseButton.Left) { RoutedEvent = Mouse.PreviewMouseDownEvent };
                ((UIElement)Up(hit).First(d => d is UIElement)).RaiseEvent(press); Assert.False(press.Handled, cmd + ": a parent took the press");
                Assert.True(b.Command is RoutedCommand rc ? rc.CanExecute(b.CommandParameter, b) : b.Command?.CanExecute(b.CommandParameter) == true, cmd + ": no runnable command");
                ((System.Windows.Automation.Provider.IInvokeProvider)new System.Windows.Automation.Peers.ButtonAutomationPeer(b).GetPattern(System.Windows.Automation.Peers.PatternInterface.Invoke)).Invoke();
                for (var i = 0; i < 50 && vm.LastCommand != cmd; i++) await Task.Delay(20);
                Assert.True(vm.LastCommand == cmd && vm.LastResult == "ok", cmd + " => " + vm.LastCommand + " " + vm.LastResult + " " + vm.Status);
                await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
            }
            bool Marked(string cmd) => Visuals(Find(cmd)).OfType<Border>().First(x => x.Name == "mark").IsVisible;
            await Click("poll.tick:1006|2");
            Assert.True(Marked("poll.tick:1006|2"), "the ticked answer draws its outline");
            Assert.True(Find("poll.vote:1006").IsEnabled, "Vote is enabled after a tick");
            await Click("poll.tick:1006|2");
            Assert.False(Marked("poll.tick:1006|2"), "a second click unticks"); Assert.False(Find("poll.vote:1006").IsEnabled, "nothing ticked: Vote is off");
            await Click("poll.tick:1006|3"); await Click("poll.vote:1006");
            await Click("poll.results:1006");
            await Click("poll.unvote:1007");
            Assert.True(new[] { "results", "back", "vote", "unvote" }.All(k => Find("poll." + k + ":1008") == null), "an ended poll shows none of Discord's buttons");
        }

        /// <summary>
        /// Auto with one account: the app's row draws without avatar, author id, image URL, embed image or custom emoji; the mirrored web
        /// session's rows fill them after the first draw, and the same container redraws them (no rebuild). A poll that reads the same rows
        /// again changes nothing: no row swapped, no property raised, the body not drawn again.
        /// </summary>
        private async Task RowFills()
        {
            const string avatar = "https://cdn.discordapp.com/avatars/5/a.png", image = "https://cdn.discordapp.com/attachments/200/9/a.png",
                         gif = "https://media.tenor.com/x.webp", poster = "https://media.tenor.com/y.webp", pog = "https://cdn.discordapp.com/emojis/900.webp?size=48";
            System.Collections.Generic.List<MessageInfo> App() => new System.Collections.Generic.List<MessageInfo>
            {
                new MessageInfo { Id = "1000", ChannelId = "200", Author = "friend", Header = true, Text = "look :pog:", Attachments = { new AttachmentInfo { Type = "image" } }, Embeds = { new EmbedInfo(), new EmbedInfo { Inline = true, Gifv = true } } },
            };
            var web = new FakeBackend { Name = "web", Messages = new System.Collections.Generic.List<MessageInfo>() };   // nothing rendered there yet
            var desktop = new FakeBackend { Name = "desktop", Caps = Caps.Read | Caps.Voice | Caps.Poll, Messages = App() };
            using (var cache = new CacheStore(_db + ".fills"))
            {
                var vm = new BridgeViewModel(web, desktop, cache, null) { Mode = BridgeViewModel.BackendMode.Auto };
                await vm.RunAsync("ch.open:100/200"); await vm.RunAsync("health");
                var w = new Window { Content = new DiscordSidebarView(vm, null), Width = 1280, Height = 800, Left = -20000, Top = -20000, ShowActivated = false, ShowInTaskbar = false, WindowStyle = WindowStyle.None };
                w.Show(); await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
                var row = Visuals(w).OfType<ListBoxItem>().Single(li => li.DataContext is MessageInfo m && m.Id == "1000");
                var shown = (MessageInfo)row.DataContext; var root = VisualTreeHelper.GetChild(row, 0);
                T Bound<T>(DependencyProperty p, string path) where T : DependencyObject =>
                    Visuals(row).OfType<T>().First(x => System.Windows.Data.BindingOperations.GetBinding(x, p)?.Path?.Path == path);
                var body = Visuals(row).OfType<TextBlock>().Single(t => BridgeElements.GetMessageBody(t) != null);
                var drawn = body.Inlines.FirstInline;
                string Avatar() => BridgeElements.GetAnimatedFill(Visuals(Bound<ContentControl>(FrameworkElement.TagProperty, "AvatarUrl")).OfType<System.Windows.Shapes.Ellipse>().Last());
                Assert.True(string.IsNullOrEmpty(Avatar()), "no avatar yet");
                Assert.True(string.IsNullOrEmpty(BridgeElements.GetAnimatedSource(Bound<Image>(FrameworkElement.TagProperty, "Url"))), "no image URL yet");
                Border EmbedBox() => Visuals(row).OfType<Border>().First(b => b.DataContext is EmbedInfo);
                Assert.True(EmbedBox().Visibility == Visibility.Collapsed && EmbedBox().ActualHeight == 0, "an embed with nothing to draw leaves no gap");
                var placeholder = w.FindResource("DiscordBridge_MediaPlaceholderStyle");
                ContentControl Placeholder(object item) => Visuals(row).OfType<ContentControl>().Single(c => c.Style == placeholder && c.DataContext == item);
                Assert.True(Placeholder(shown.Attachments[0]).IsVisible && Placeholder(shown.Embeds[1]).IsVisible, "an image slot and a GIF without URL show their placeholders");

                web.Messages = new System.Collections.Generic.List<MessageInfo>
                {
                    new MessageInfo { Id = "1000", ChannelId = "200", Author = "friend", AuthorId = "5", AvatarUrl = avatar, Text = "look :pog:", Attachments = { new AttachmentInfo { Type = "image", Url = image } },
                        Embeds = { new EmbedInfo { ImageUrl = gif }, new EmbedInfo { ImageUrl = poster, VideoUrl = poster + ".mp4", Inline = true, Gifv = true } }, EmojiUrls = new System.Collections.Generic.Dictionary<string, string> { ["pog"] = pog } },
                };
                desktop.Messages = App(); await vm.RefreshLightAsync(); await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
                Assert.Same(shown, vm.Messages.Single()); Assert.Equal("5", shown.AuthorId);
                Assert.True(ReferenceEquals(row, Visuals(w).OfType<ListBoxItem>().Single(li => li.DataContext == shown)) && ReferenceEquals(root, VisualTreeHelper.GetChild(row, 0)), "the row redraws in its own container");
                Assert.Equal(avatar, Avatar());
                Assert.Equal(image, BridgeElements.GetAnimatedSource(Bound<Image>(FrameworkElement.TagProperty, "Url")));
                Assert.Equal(gif, BridgeElements.GetAnimatedSource(Visuals(row).OfType<Image>().First(i => i.DataContext is EmbedInfo && System.Windows.Data.BindingOperations.GetBinding(i, FrameworkElement.TagProperty)?.Path?.Path == "ImageUrl")));
                Assert.False(ReferenceEquals(drawn, body.Inlines.FirstInline), "the body draws the custom emoji the web session knew");
                Assert.Equal(Visibility.Visible, EmbedBox().Visibility);
                Assert.Equal(poster, BridgeElements.GetAnimatedSource(Visuals(row).OfType<Image>().First(i => i.DataContext == shown.Embeds[1] && System.Windows.Data.BindingOperations.GetBinding(i, FrameworkElement.TagProperty)?.Path?.Path == "ImageUrl")));
                Assert.False(shown.Embeds[1].AwaitsUrl || shown.Attachments[0].Url == "", "the fill reached the GIF and the slot");
                Assert.Equal(shown.Embeds[1].MediaMissing, Placeholder(shown.Embeds[1]).IsVisible);   // gone, unless the made-up URL already failed to download

                var raised = new System.Collections.Generic.List<string>(); var changed = 0; drawn = body.Inlines.FirstInline;
                shown.PropertyChanged += (s, e) => raised.Add(e.PropertyName);
                foreach (var a in shown.Attachments) a.PropertyChanged += (s, e) => raised.Add("attachment." + e.PropertyName);
                foreach (var e in shown.Embeds) e.PropertyChanged += (s, x) => raised.Add("embed." + x.PropertyName);
                vm.Messages.CollectionChanged += (s, e) => changed++;
                desktop.Messages = App(); await vm.RefreshLightAsync(); await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
                raised.RemoveAll(x => x.EndsWith("MediaMissing"));                                                // the made-up URLs failing to download (the view's report), not the poll
                Assert.True(raised.Count == 0 && changed == 0, "an unchanged poll redraws nothing: " + string.Join(", ", raised) + " / " + changed + " list changes");
                Assert.Same(shown, vm.Messages.Single()); Assert.Same(drawn, body.Inlines.FirstInline);
                w.Close();
            }
        }

        /// <summary>
        /// The who-reacted popout pages by scrolling, for reactions and for a poll's voters: its tabs show the message's reactions / answers, and
        /// the list scrolled to its end asks for the next page (reactors.more) until ReactorsDone.
        /// </summary>
        private async Task PeopleScroll(Window w, BridgeViewModel vm, FakeBackend web)
        {
            web.PeoplePage = 20; web.ReactorRows.Clear(); web.VoterRows.Clear();
            for (var i = 0; i < 30; i++) web.ReactorRows.Add(new ReactorInfo { Emoji = "👍", EmojiCount = 30, Name = "Person " + i, Username = "p" + i });
            web.ReactorRows.Add(new ReactorInfo { Emoji = "❤️", EmojiCount = 1, Name = "Heart", Username = "h" });
            for (var i = 0; i < 30; i++) web.VoterRows.Add(new ReactorInfo { Emoji = "Horizontal View", EmojiCount = 30, Name = "Voter " + i, Username = "v" + i });
            foreach (var m in new[] { vm.Messages.First(x => x.Id == "1002"), web.Messages.First(x => x.Id == "1002") }.Distinct())
            { m.Reactions.Add(new ReactionInfo { MessageId = m.Id, Emoji = "👍", Count = 30 }); m.Reactions.Add(new ReactionInfo { MessageId = m.Id, Emoji = "❤️", Count = 1 }); }   // the polls read the fake's row (the same instance once it left the poll's recent window)
            async Task Scrolled(string cmd, string more)
            {
                await vm.RunAsync(cmd); await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
                Assert.True(vm.ReactorsShown && vm.Reactors.Count == 20, cmd + ": " + vm.Reactors.Count + " " + vm.Status);
                var lb = Visuals(w).OfType<ListBox>().First(l => l.IsVisible && l.ItemsSource == vm.Reactors);
                for (var page = 0; page < 5 && !vm.ReactorsDone; page++)
                {
                    var had = vm.Reactors.Count; await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
                    var sv = BridgeElements.Find<ScrollViewer>(lb); sv.ScrollToEnd();
                    for (var i = 0; i < 100 && vm.Reactors.Count == had; i++) await Task.Delay(20);
                    Assert.True(vm.Reactors.Count > had, cmd + ": scrolled to the end, no next page (" + had + ", scrollable " + sv.ScrollableHeight + ", offset " + sv.VerticalOffset + ", list " + lb.ActualHeight + ")");
                }
                Assert.True(vm.ReactorsDone && vm.Reactors.Count == 30, cmd + ": " + vm.Reactors.Count);
                Assert.Contains(more, web.Calls);
            }
            await Scrolled("msg.reactors:1002", "reactors:1002|👍+");
            Assert.Equal(new[] { "👍", "❤️" }, vm.ReactorsTabs.Select(t => t.Key));
            await vm.RunAsync(vm.ReactorsTabs[1].OpenCommand); Assert.Equal("h", vm.Reactors.Single().Username);
            await Scrolled("poll.voters:1006|1", "voters:1006|1+");
            Assert.Equal(4, vm.ReactorsTabs.Count); Assert.True(vm.ReactorsTabs[0].IsOpen && vm.ReactorsTabs[0].IsAnswer);
            await vm.RunAsync("panel.reactors:off");
        }

        /// <summary>No shown TextBlock draws an emoji as characters (white glyphs): those holding one go through RichText or MessageBody.</summary>
        private void AllEmojiDrawn(Window w, string where)
        {
            foreach (var t in Visuals(w).OfType<TextBlock>().Where(t => t.IsVisible && BridgeElements.GetRichText(t) != null && Emoji.Split(t.Text, null).Any(p => p.IsEmoji)))
                _out.WriteLine(where + ": an image failed, its characters show: " + t.Text);
            var raw = Visuals(w).OfType<TextBlock>().Where(t => t.IsVisible && BridgeElements.GetRichText(t) == null && BridgeElements.GetMessageBody(t) == null
                && Emoji.Split(t.Text, null).Any(p => p.IsEmoji)).Select(t => t.Text + " < " + string.Join(" < ", Up(t).Skip(1).Take(8).Select(d => d.GetType().Name + (d is FrameworkElement f && f.Name != "" ? "#" + f.Name : "")))).ToList();
            Assert.True(raw.Count == 0, where + ": emoji as text in " + string.Join(" | ", raw));
        }

        /// <summary>A piece in a theme's own ItemsControl (no DiscordBridge_ list, no view-model DataContext): its buttons run through `Host`.</summary>
        private async Task OwnItemsControl(BridgeViewModel vm)
        {
            BridgeElements.Host = vm;
            try
            {
                var own = new ItemsControl { ItemsSource = new[] { vm.Messages.First(m => m.Id == "1006").Poll } };
                own.SetResourceReference(ItemsControl.ItemTemplateProperty, "DiscordBridge_PollCard");
                var w = new Window { Content = own, DataContext = "a theme's own context", Width = 500, Height = 400, Left = -20000, Top = -20000, ShowActivated = false, ShowInTaskbar = false, WindowStyle = WindowStyle.None };
                w.Show(); await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
                const string cmd = "poll.results:1006";
                var b = Visuals(w).OfType<Button>().FirstOrDefault(x => x.CommandParameter as string == cmd);
                Assert.True(b != null && b.Command is RoutedCommand rc && rc.CanExecute(cmd, b), "the theme's own ItemsControl: " + cmd + " is runnable");
                Assert.True(b.IsEnabled, "the button asked CanExecute once its parameter arrived");
                ((System.Windows.Automation.Provider.IInvokeProvider)new System.Windows.Automation.Peers.ButtonAutomationPeer(b).GetPattern(System.Windows.Automation.Peers.PatternInterface.Invoke)).Invoke();
                for (var i = 0; i < 50 && vm.LastCommand != cmd; i++) await Task.Delay(20);
                Assert.Equal(cmd, vm.LastCommand);
                w.Close();
            }
            finally { BridgeElements.Host = null; }
        }

        private static System.Collections.Generic.IEnumerable<DependencyObject> Up(DependencyObject d)
        {
            for (; d != null; d = d is Visual || d is System.Windows.Media.Media3D.Visual3D ? VisualTreeHelper.GetParent(d) : LogicalTreeHelper.GetParent(d)) yield return d;
        }

        private static System.Collections.Generic.IEnumerable<DependencyObject> Visuals(DependencyObject d)
        {
            if (d == null) yield break;
            for (var i = 0; i < VisualTreeHelper.GetChildrenCount(d); i++)
            {
                var c = VisualTreeHelper.GetChild(d, i); yield return c;
                foreach (var x in Visuals(c)) yield return x;
            }
        }

        // opt-in (set DISCORDBRIDGE_SHOTS=1): its Application belongs to its own thread, and other UI tests in the same run would trip over it
        private Task Skip() { _out.WriteLine("skipped: set DISCORDBRIDGE_SHOTS=1 to render"); return Task.CompletedTask; }

        private static System.Collections.Generic.IEnumerable<ContentControl> Slots(DependencyObject d)
        {
            for (var i = 0; i < VisualTreeHelper.GetChildrenCount(d); i++)
            {
                var c = VisualTreeHelper.GetChild(d, i);
                if (c is ContentControl cc && cc.Name.StartsWith("DiscordBridge_")) yield return cc;
                foreach (var x in Slots(c)) yield return x;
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

        /// <summary>A GIF site answering every search with the same GIFs, and nothing more.</summary>
        private sealed class OneGifPage : IGifSite
        {
            private readonly GifInfo[] _gifs;
            public OneGifPage(params GifInfo[] gifs) { _gifs = gifs; }
            public Task<GifPage> SearchAsync(string query) => Task.FromResult(new GifPage { Gifs = _gifs.ToList(), Done = true });
            public Task<GifPage> MoreAsync() => Task.FromResult(new GifPage { Done = true });
            public Task<string> PictureAsync(string page) => Task.FromResult<string>(null);
            public void Idle() { }
            public void Dispose() { }
        }
    }
}

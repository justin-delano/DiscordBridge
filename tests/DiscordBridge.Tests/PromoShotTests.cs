using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Markup;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Shapes;
using System.Windows.Threading;
using Xunit;
using Xunit.Abstractions;
using IOPath = System.IO.Path;

namespace DiscordBridge.Tests
{
    /// <summary>
    /// The promo screenshot: the built-in view over a made-up server, people and messages (nothing of a real account; avatars and server icons
    /// drawn here), set into the brand package's frame (backdrop, window edge, Playnite's own sidebar strip). Writes
    /// BrandingPackage\03-branding-kit\02-promo-materials\discordbridge-promotional-screenshot.png. Emoji pictures come from the network.
    /// Run alone: DISCORDBRIDGE_PROMO=1 dotnet test --filter PromoShot.
    /// </summary>
    [Collection("Wpf")]
    public class PromoShotTests : IDisposable
    {
        // the frame's hole for the view (px) and the size the view is laid out at (the designer's capture: ~0.75 px per DIP)
        private const int ViewX = 200, ViewY = 128, ViewW = 1840, ViewH = 1025;
        private const double Scale = 0.75;
        private readonly ITestOutputHelper _out;
        private readonly string _dir = IOPath.Combine(IOPath.GetTempPath(), "DiscordBridge.Tests", "promo");
        private readonly string _db = IOPath.Combine(IOPath.GetTempPath(), "DiscordBridge.Tests", Guid.NewGuid().ToString("N") + ".db");
        // role colors by name: member rows and voice occupants learn theirs by the user id in a Discord avatar link, which a drawn picture has not
        private readonly Dictionary<string, string> _colors = new Dictionary<string, string>();
        public PromoShotTests(ITestOutputHelper output) { _out = output; }
        public void Dispose() { try { File.Delete(_db); } catch { } }

        [Fact]
        public Task Promo_screenshot_renders_over_made_up_data()
        {
            if (Environment.GetEnvironmentVariable("DISCORDBRIDGE_PROMO") == null) { _out.WriteLine("skipped: set DISCORDBRIDGE_PROMO=1 to render"); return Task.CompletedTask; }
            return StaTest.Run(async () =>
            {
                Thread.CurrentThread.CurrentCulture = CultureInfo.GetCultureInfo("en-US");
                var root = RepoRoot(); Assert.True(root != null, "DiscordBridge.sln not found above the test directory");
                var promo = IOPath.Combine(root, "BrandingPackage", "03-branding-kit", "02-promo-materials");
                Directory.CreateDirectory(_dir);
                var app = Application.Current ?? new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
                var theme = IOPath.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Playnite", "Themes", "Desktop", "Default", "Constants.xaml");
                if (File.Exists(theme)) using (var s = File.OpenRead(theme)) app.Resources.MergedDictionaries.Add((ResourceDictionary)XamlReader.Load(s));
                var controls = IOPath.Combine(IOPath.GetDirectoryName(theme), "DefaultControls");
                if (Directory.Exists(controls))
                    foreach (var f in new[] { "Media.xaml", "Common.xaml" }.Select(n => IOPath.Combine(IOPath.GetDirectoryName(theme), n)).Concat(Directory.GetFiles(controls, "*.xaml")))
                        try { using (var s = File.OpenRead(f)) app.Resources.MergedDictionaries.Add((ResourceDictionary)XamlReader.Load(s, new ParserContext { BaseUri = new Uri(f) })); }
                        catch (Exception ex) { _out.WriteLine(IOPath.GetFileName(f) + " not loaded: " + ex.Message.Split('\n')[0]); }
                BridgeElements.RegisterResources();

                var web = Server(promo);
                using (var cache = new CacheStore(_db))
                {
                    var vm = new BridgeViewModel(web, new FakeBackend { Name = "desktop", Caps = Caps.Read | Caps.Voice | Caps.Poll }, cache, null) { Mode = BridgeViewModel.BackendMode.Web };
                    await vm.RunAsync("refresh"); await vm.RunAsync("guild.open:100"); await vm.RunAsync("ch.open:100/200"); await vm.RefreshLightAsync();
                    Assert.True(vm.MembersShown, "the member list shows");
                    foreach (var m in vm.Members) if (m.Name != null && _colors.TryGetValue(m.Name, out var c)) m.NameColor = c;
                    foreach (var u in vm.Channels.SelectMany(c => c.Users)) if (_colors.TryGetValue(u.Name, out var c)) u.NameColor = c;
                    var view = new DiscordSidebarView(vm, null) { LayoutTransform = new ScaleTransform(Scale, Scale) };
                    var back = new LinearGradientBrush { StartPoint = new Point(0, 0), EndPoint = new Point(0, 1) };
                    back.GradientStops.Add(new GradientStop(Color.FromRgb(0x09, 0x08, 0x10), 0)); back.GradientStops.Add(new GradientStop(Color.FromRgb(0x12, 0x11, 0x23), 0.055));
                    back.GradientStops.Add(new GradientStop(Color.FromRgb(0x06, 0x09, 0x17), 0.3)); back.GradientStops.Add(new GradientStop(Color.FromRgb(0x05, 0x08, 0x15), 1));
                    var w = new Window { Content = view, Width = ViewW, Height = ViewH, Left = -20000, Top = -20000, ShowActivated = false, ShowInTaskbar = false, WindowStyle = WindowStyle.None, ResizeMode = ResizeMode.NoResize, Background = back };
                    w.Show();
                    var chat = Visuals(w).OfType<System.Windows.Controls.ListBox>().First(l => l.ItemsSource == vm.Messages);
                    // pictures arrive after the layout (files, emoji from the network): the shot waits until their count holds for 1.5 s, 20 s at most
                    for (int last = -1, same = 0, i = 0; i < 66 && same < 5; i++)
                    {
                        await Dispatcher.Yield(DispatcherPriority.ApplicationIdle); await Task.Delay(300);
                        chat.ScrollIntoView(vm.Messages.Last());
                        var n = Visuals(w).OfType<System.Windows.Controls.Image>().Count(x => x.IsVisible && x.Source != null) + Visuals(w).OfType<Ellipse>().Count(x => x.IsVisible && x.Fill is ImageBrush);
                        same = n == last ? same + 1 : 0; last = n;
                    }
                    await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
                    Assert.Equal(ViewW, (int)Math.Round(w.ActualWidth)); Assert.Equal(ViewH, (int)Math.Round(w.ActualHeight));
                    var shot = new RenderTargetBitmap(ViewW, ViewH, 96, 96, PixelFormats.Pbgra32); shot.Render(w);
                    w.Close();

                    var frame = new BitmapImage(); frame.BeginInit(); frame.CacheOption = BitmapCacheOption.OnLoad; frame.UriSource = new Uri(IOPath.Combine(promo, "discordbridge-promotional-frame.png")); frame.EndInit();
                    var dv = new DrawingVisual();
                    using (var dc = dv.RenderOpen())
                    {
                        dc.DrawImage(shot, new Rect(ViewX, ViewY, ViewW, ViewH));
                        dc.DrawImage(frame, new Rect(0, 0, frame.PixelWidth, frame.PixelHeight));
                        // the selected item of Playnite's strip: the plugin's mark (the capture was taken with the earlier icon)
                        dc.DrawEllipse(new SolidColorBrush(Color.FromRgb(95, 96, 103)), null, new Point(176.75, 245.25), 10.5, 10.5);
                        var mark = Geometry.Parse(Brand.Mark).Clone(); var k = 16 / Brand.MarkBox.Width;
                        mark.Transform = new MatrixTransform(k, 0, 0, k, 176.75 - 8 - Brand.MarkBox.X * k, 245.25 - Brand.MarkBox.Height * k / 2 - Brand.MarkBox.Y * k);
                        dc.DrawGeometry(new SolidColorBrush(Color.FromRgb(236, 236, 238)), null, mark);
                        // Playnite's caption buttons, where the designer's capture had them
                        var pen = new Pen(new SolidColorBrush(Color.FromRgb(0x9C, 0x9C, 0x9C)), 1);
                        dc.DrawLine(pen, new Point(1959, 150.5), new Point(1968, 150.5));
                        dc.DrawRectangle(null, pen, new Rect(1985.5, 148.5, 7, 7)); dc.DrawLine(pen, new Point(1987.5, 146.5), new Point(1995, 146.5)); dc.DrawLine(pen, new Point(1994.5, 146.5), new Point(1994.5, 154));
                        dc.DrawLine(pen, new Point(2012.5, 146), new Point(2021.5, 155)); dc.DrawLine(pen, new Point(2021.5, 146), new Point(2012.5, 155));
                    }
                    var all = new RenderTargetBitmap(frame.PixelWidth, frame.PixelHeight, 96, 96, PixelFormats.Pbgra32); all.Render(dv);
                    var file = IOPath.Combine(promo, "discordbridge-promotional-screenshot.png");
                    Save(all, file); _out.WriteLine(file);
                }
            }, 180000);
        }

        /// <summary>The made-up account's Discord: servers, the open server's channels, its members, the open channel's messages.</summary>
        private FakeBackend Server(string promo)
        {
            string kaz = Peak("kaz", "#1d3b53", "#f4a259", "#f6f1e7"), tilda = Ident("tilda", "#8e6bbf"), dex = Face("dex", "#f2c94c", "#2b2118"), june = Moon("june", "#1b2440", "#f3e9c6"),
                   marlowe = Letter("marlowe", "m", "#7a1f2b", "#f7e9e3", "Georgia", true), moth = Rings("moth", "#20262e", "#9ad1d4"), ricky = Ident("ricky", "#3fa672"), sunny = Sun("sunny", "#6ec3f4", "#ffd75e");
            var web = new FakeBackend { Name = "web", Me = "june", MeAvatar = june };
            web.Servers = new List<ServerInfo>
            {
                new ServerInfo { Id = "100", Name = "Backlog Club", IconUrl = Bars("backlog", "#22262f", "#fc962f") },
                new ServerInfo { Id = "101", Name = "DiscordBridge", IconUrl = new Uri(IOPath.Combine(promo, "..", "..", "02-icon", "02-solid", "512px", "db-icon-poster-master-gradient.png")).AbsoluteUri, Unread = true },
                new ServerInfo { Id = "102", Name = "mk tuesdays", IconUrl = Letter("s-mk", "MK", "#c0392b", "#ffffff", "Segoe UI", false), Mentions = 2, Unread = true },
                new ServerInfo { Id = "103", Name = "kitchen", IconUrl = Letter("s-k", "k", "#3d4451", "#e8e8e8", "Segoe UI", false) },
                new ServerInfo { Id = "104", Name = "Retro Corner", IconUrl = Letter("s-r", "R", "#0f8b8d", "#f5f0e1", "Georgia", true) },
                new ServerInfo { Id = "105", Name = "peak baggers", IconUrl = Peak("s-peak", "#dfe7ee", "#4a6fa5", "#ffffff") },
                new ServerInfo { Id = "106", Name = "DT" },
                new ServerInfo { Id = "107", Name = "night owls", IconUrl = Moon("s-moon", "#2b1d4f", "#ffd75e"), Unread = true },
                new ServerInfo { Id = "108", Name = "pixel art daily", IconUrl = Ident("s-pixel", "#e5567a") },
                new ServerInfo { Id = "109", Name = "Sunday League", IconUrl = Rings("s-rings", "#14532d", "#f1f5f0") },
                new ServerInfo { Id = "110", Name = "the greenhouse", IconUrl = Sun("s-sun", "#2f6f4f", "#f4d35e") },
                new ServerInfo { Id = "111", Name = "speedrun lounge", IconUrl = Letter("s-sr", "S", "#f2f2f2", "#16181d", "Consolas", true), Mentions = 1, Unread = true },
                new ServerInfo { Id = "112", Name = "book nook", IconUrl = Face("s-face", "#ef8354", "#2d3142") },
                new ServerInfo { Id = "113", Name = "A" },
                new ServerInfo { Id = "114", Name = "work friends", IconUrl = Bars("s-bars", "#4f5d75", "#bfc0c0") },
            };
            ChannelInfo Ch(string id, string name, string kind = "text", string cat = null, string catName = null, bool unread = false, int mentions = 0, string parent = null) =>
                new ChannelInfo { Id = id, GuildId = "100", Name = name, Kind = kind, IsVoice = kind == "voice", CategoryId = cat, CategoryName = catName, Unread = unread, Mentions = mentions, ParentId = parent };
            var night = Ch("231", "Game Night", "voice", "230", "Voice");
            night.Users.Add(new VoiceUser { Name = "kaz", AvatarUrl = kaz }); night.Users.Add(new VoiceUser { Name = "moth", AvatarUrl = moth, Muted = true });
            web.Channels = new List<ChannelInfo>
            {
                Ch("190", "rules"), Ch("191", "announcements", "announcement"), Ch("192", "introductions"),
                Ch("199", "Hangout", "category"), Ch("200", "general", cat: "199", catName: "Hangout"), Ch("201", "screenshots", cat: "199", catName: "Hangout", unread: true),
                Ch("202", "pets", cat: "199", catName: "Hangout"), Ch("203", "off-topic", cat: "199", catName: "Hangout"),
                Ch("210", "Games", "category"), Ch("211", "looking-for-group", cat: "210", catName: "Games", unread: true, mentions: 1), Ch("212", "co-op-night", cat: "210", catName: "Games"),
                Ch("213", "deals", cat: "210", catName: "Games", unread: true), Ch("214", "recommendations", "forum", "210", "Games"),
                Ch("215", "cozy stuff for the deck", "thread", "210", "Games", parent: "214"), Ch("216", "what are you playing this week", "thread", "210", "Games", parent: "214"),
                Ch("220", "Playnite", "category"), Ch("221", "themes", cat: "220", catName: "Playnite"), Ch("222", "library-help", cat: "220", catName: "Playnite"), Ch("223", "setups", "forum", "220", "Playnite"),
                Ch("230", "Voice", "category"), night, Ch("232", "AFK", "voice", "230", "Voice"),
            };

            MemberInfo Cat(string name, int n) => new MemberInfo { Id = "cat:" + name, Name = name, Kind = "category", Count = n };
            MemberInfo Who(string id, string name, string cat, string status, string avatar = null, string activity = null, string custom = null) =>
                new MemberInfo { Id = id, Name = name, ExactUsername = name.ToLowerInvariant().Replace(" ", ""), CategoryName = cat, Status = status, AvatarUrl = avatar, Activity = activity, ActivityLabel = activity == null ? null : "Playing " + activity, CustomStatus = custom };
            web.Members = new List<MemberInfo>
            {
                Cat("Mods", 2), Who("9001", "kaz", "Mods", "online", kaz, "Deep Rock Galactic"), Who("9002", "Tilda", "Mods", "dnd", tilda, custom: "closing tonight"),
                Cat("Online", 6), Who("9003", "dex", "Online", "online", dex), Who("9004", "june", "Online", "online", june), Who("9005", "marlowe", "Online", "online", marlowe, custom: "couch"),
                Who("9006", "moth", "Online", "idle", moth), Who("9007", "ricky b", "Online", "online", ricky, "Balatro"), Who("9008", "Sunny", "Online", "idle", sunny, custom: "back sunday"),
                Cat("Offline", 13),
            };
            var gone = new[] { "alba", "Bram", "cortado", "Devi", "eel", "fenn", "goose", "Hollis", "ines", "jort", "Kip", "lowtide", "nan" };
            var faces = new Dictionary<string, string> { ["alba"] = Ident("alba", "#d9822b"), ["Devi"] = Sun("devi", "#33365c", "#f08a5d"), ["fenn"] = Peak("fenn", "#f0e6d2", "#5b7553", "#ffffff"), ["Hollis"] = Letter("hollis", "H", "#2a2d34", "#e0b84c", "Georgia", true), ["jort"] = Face("jort", "#9bc53d", "#1b1b1e"), ["lowtide"] = Rings("lowtide", "#0b3c5d", "#d9b310") };
            for (var i = 0; i < gone.Length; i++) web.Members.Add(Who("91" + i.ToString("00"), gone[i], "Offline", "offline", faces.TryGetValue(gone[i], out var f) ? f : null));

            const string mod = "#e8a23c", regular = "#5fb2f0";
            foreach (var n in new[] { "kaz", "Tilda" }) _colors[n] = mod;
            foreach (var n in new[] { "dex", "june", "marlowe" }) _colors[n] = regular;
            var day = DateTime.Today; var seq = 0; var rows = new List<MessageInfo>();
            MessageInfo Say(int hour, int minute, string id, string name, string avatar, string color, string text, bool header = true)
            {
                var ms = (long)(day.AddHours(hour).AddMinutes(minute).AddSeconds(seq).ToUniversalTime() - new DateTime(1970, 1, 1, 0, 0, 0, DateTimeKind.Utc)).TotalMilliseconds;
                var m = new MessageInfo { Id = ((ms - 1420070400000L << 22) + seq++).ToString(), ChannelId = "200", Author = name, AuthorId = id, AvatarUrl = header ? avatar : null, AuthorColor = color, Text = text, Header = header, Mine = name == "june" };
                rows.Add(m); return m;
            }
            MessageInfo Kaz(int h, int m, string t, bool head = true) => Say(h, m, "9001", "kaz", kaz, mod, t, head);
            MessageInfo Tilda(int h, int m, string t, bool head = true) => Say(h, m, "9002", "Tilda", tilda, mod, t, head);
            MessageInfo Dex(int h, int m, string t, bool head = true) => Say(h, m, "9003", "dex", dex, regular, t, head);
            MessageInfo June(int h, int m, string t, bool head = true) => Say(h, m, "9004", "june", june, regular, t, head);
            MessageInfo Marlowe(int h, int m, string t, bool head = true) => Say(h, m, "9005", "marlowe", marlowe, regular, t, head);
            void Reply(MessageInfo m, MessageInfo to, string avatar) { m.ReplyId = to.Id; m.ReplyTo = "@" + to.Author + ": " + to.Text; m.ReplyAvatarUrl = avatar; }

            var first = Kaz(20, 41, "anyone on tonight");
            Dex(20, 43, "yeah give me 20 min, eating"); Dex(20, 43, "what are we playing", false);
            var rock = Kaz(20, 44, "deep rock? we never finished that deep dive");
            Tilda(20, 47, "cant, closing tonight"); Tilda(20, 47, "start without me", false);
            var mine = June(20, 48, "im in, have to update first tho"); Reply(mine, rock, kaz);
            var gigs = Dex(20, 49, "it was like 11 gigs for me"); Reply(gigs, mine, june); gigs.MentionsMe = true; gigs.Reactions.Add(new ReactionInfo { Emoji = "😭", Count = 2, Me = true });
            Say(20, 52, "9006", "moth", moth, null, "can i join if i havent played since launch");
            Kaz(20, 52, "yes");
            Marlowe(20, 58, "ok unrelated but im typing this from playnite");
            Dex(20, 58, "?");
            var logo = Marlowe(20, 59, "theres a discord extension for it now. logo and everything");
            logo.Attachments = new List<AttachmentInfo> { new AttachmentInfo { Type = "image", Name = "discordbridge.png", Url = new Uri(IOPath.Combine(promo, "discordbridge-logo-showcase.png")).AbsoluteUri } };
            Kaz(21, 0, "wait does voice work in fullscreen");
            Marlowe(21, 1, "yeah thats mostly what i use it for"); Marlowe(21, 1, "controller, couch, done", false);
            var nice = June(21, 3, "ok that logo is kind of great"); nice.Reactions.Add(new ReactionInfo { Emoji = "❤️", Count = 3 });
            Say(21, 4, "9007", "ricky b", ricky, null, "its a controller with the discord face on it lol");
            var late = Tilda(21, 6, "off at 10, save me a spot"); Reply(late, first, kaz); late.Reactions.Add(new ReactionInfo { Emoji = "👍", Count = 1 });
            June(21, 8, "update done, hopping in game night");
            Dex(21, 8, "omw");
            web.Messages = rows;
            web.Path = "/channels/100/200";
            return web;
        }

        // Avatars and server icons, drawn here (128 px): plain shapes and letters, nothing of a real person or product.
        private string Png(string name, Action<DrawingContext> draw)
        {
            var dv = new DrawingVisual(); using (var dc = dv.RenderOpen()) draw(dc);
            var rtb = new RenderTargetBitmap(128, 128, 96, 96, PixelFormats.Pbgra32); rtb.Render(dv);
            var file = IOPath.Combine(_dir, name + ".png"); Save(rtb, file);
            return new Uri(file).AbsoluteUri;
        }
        private static void Save(BitmapSource b, string file) { var enc = new PngBitmapEncoder(); enc.Frames.Add(BitmapFrame.Create(b)); using (var f = File.Create(file)) enc.Save(f); }
        private static Brush B(string hex) => new SolidColorBrush((Color)ColorConverter.ConvertFromString(hex));
        private static readonly Rect All = new Rect(0, 0, 128, 128);

        /// <summary>A 5×5 mirrored block pattern from the name (the kind of default avatar many sites hand out).</summary>
        private string Ident(string name, string color) => Png(name, dc =>
        {
            dc.DrawRectangle(B("#eceef1"), null, All);
            uint h = 2166136261; foreach (var c in name) h = (h ^ c) * 16777619;
            for (var y = 0; y < 5; y++)
                for (var x = 0; x < 3; x++)
                {
                    if ((h >> (y * 3 + x) & 1) == 0) continue;
                    dc.DrawRectangle(B(color), null, new Rect(19 + x * 18, 19 + y * 18, 18.5, 18.5));
                    dc.DrawRectangle(B(color), null, new Rect(19 + (4 - x) * 18, 19 + y * 18, 18.5, 18.5));
                }
        });
        private string Letter(string name, string text, string back, string fore, string font, bool bold) => Png(name, dc =>
        {
            dc.DrawRectangle(B(back), null, All);
            var t = new FormattedText(text, CultureInfo.InvariantCulture, FlowDirection.LeftToRight, new Typeface(new FontFamily(font), FontStyles.Normal, bold ? FontWeights.Bold : FontWeights.SemiBold, FontStretches.Normal), text.Length > 1 ? 54 : 78, B(fore), 1);
            dc.DrawText(t, new Point((128 - t.Width) / 2, (128 - t.Height) / 2));
        });
        private string Face(string name, string back, string fore) => Png(name, dc =>
        {
            dc.DrawRectangle(B(back), null, All);
            dc.DrawEllipse(B(fore), null, new Point(46, 54), 7, 9); dc.DrawEllipse(B(fore), null, new Point(82, 54), 7, 9);
            dc.DrawGeometry(null, new Pen(B(fore), 6) { StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round }, Geometry.Parse("M 42,80 Q 64,100 86,80"));
        });
        private string Moon(string name, string back, string fore) => Png(name, dc =>
        {
            dc.DrawRectangle(B(back), null, All);
            dc.DrawGeometry(B(fore), null, new CombinedGeometry(GeometryCombineMode.Exclude, new EllipseGeometry(new Point(60, 64), 34, 34), new EllipseGeometry(new Point(76, 54), 30, 30)));
            dc.DrawEllipse(B(fore), null, new Point(94, 34), 3, 3); dc.DrawEllipse(B(fore), null, new Point(104, 62), 2, 2);
        });
        private string Peak(string name, string back, string fore, string snow) => Png(name, dc =>
        {
            dc.DrawRectangle(B(back), null, All);
            dc.DrawGeometry(B(fore), null, Geometry.Parse("M 0,128 L 44,52 L 70,92 L 88,66 L 128,128 Z"));
            dc.DrawGeometry(B(snow), null, Geometry.Parse("M 44,52 L 56,72 L 46,68 L 38,76 L 32,72 Z"));
        });
        private string Rings(string name, string back, string fore) => Png(name, dc =>
        {
            dc.DrawRectangle(B(back), null, All);
            foreach (var r in new[] { 14, 28, 42 }) dc.DrawEllipse(null, new Pen(B(fore), 6), new Point(64, 64), r, r);
        });
        private string Sun(string name, string back, string fore) => Png(name, dc =>
        {
            dc.DrawRectangle(B(back), null, All);
            dc.DrawEllipse(B(fore), null, new Point(64, 64), 22, 22);
            for (var i = 0; i < 8; i++)
            {
                var a = i * Math.PI / 4;
                dc.DrawLine(new Pen(B(fore), 6) { StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round }, new Point(64 + 32 * Math.Cos(a), 64 + 32 * Math.Sin(a)), new Point(64 + 44 * Math.Cos(a), 64 + 44 * Math.Sin(a)));
            }
        });
        private string Bars(string name, string back, string fore) => Png(name, dc =>
        {
            dc.DrawRectangle(B(back), null, All);
            for (var i = 0; i < 3; i++) dc.DrawRoundedRectangle(B(fore), null, new Rect(30 + i * 8, 36 + i * 22, 68 - i * 16, 12), 6, 6);
        });

        private static string RepoRoot()
        {
            for (var d = new DirectoryInfo(IOPath.GetDirectoryName(new Uri(typeof(PromoShotTests).Assembly.CodeBase).LocalPath)); d != null; d = d.Parent)
                if (File.Exists(IOPath.Combine(d.FullName, "DiscordBridge.sln"))) return d.FullName;
            return null;
        }

        private static IEnumerable<DependencyObject> Visuals(DependencyObject d)
        {
            if (d == null) yield break;
            for (var i = 0; i < VisualTreeHelper.GetChildrenCount(d); i++)
            {
                var c = VisualTreeHelper.GetChild(d, i); yield return c;
                foreach (var x in Visuals(c)) yield return x;
            }
        }
    }
}

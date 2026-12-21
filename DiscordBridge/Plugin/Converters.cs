using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Net.Cache;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Data;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace DiscordBridge
{
    // The converters of the default templates (Themes\DefaultTemplates.xaml declares each under a DiscordBridge_* key a theme can use too).

    /// <summary>
    /// URL string → BitmapImage decoded at ConverterParameter px wide (default 64: avatars and icons; 0 = full size), WinINet-cached and kept in a
    /// bounded dictionary: polls Replace() whole lists and every row would otherwise start a new download. WPF has no WebP codec; Discord's
    /// CDN serves the same file as .png (the scripts already rewrite, older cache rows may not be).
    /// </summary>
    public sealed class ImageConverter : IValueConverter
    {
        // least recently used goes first: clearing everything at the limit made every row of the next poll decode (or download) again
        private const int Max = 1500;   // an emoji category alone is up to 511 images
        internal const long CacheLimitBytes = 64L << 20;
        private static long _cacheBytes;
        internal static long CachedBytes { get { lock (Cache) return _cacheBytes; } }
        private static readonly Dictionary<string, long> Sizes = new Dictionary<string, long>();
        private static readonly Dictionary<string, LinkedListNode<KeyValuePair<string, BitmapSource>>> Cache = new Dictionary<string, LinkedListNode<KeyValuePair<string, BitmapSource>>>();
        private static readonly LinkedList<KeyValuePair<string, BitmapSource>> Order = new LinkedList<KeyValuePair<string, BitmapSource>>();
        /// <summary>The display scale WPF renders at (2 at 200 %): decode widths are device-independent pixels.</summary>
        internal static double Scale { get { if (_scale == 0) { try { _scale = Math.Max(1, VisualTreeHelper.GetDpi(new DrawingVisual()).DpiScaleX); } catch { _scale = 1; } } return _scale; } }
        private static double _scale;
        public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
        {
            var url = value as string; if (string.IsNullOrEmpty(url)) return null;
            // an error answer (an expired signed link: 404) or bytes no codec reads: never asked again; a fill brings the same file's fresh link (MediaUrls)
            if (MediaUrls.Failed(url)) return null;
            int width = parameter is int w ? w : int.TryParse(parameter as string, out var p) ? p : 64;
            if (width > 0) width = (int)Math.Ceiling(width * Scale);   // widths are device-independent: decoded at layout size, a 200 % screen stretched every picture 2x
            var key = width + "|" + url;
            BitmapImage bi; byte[] bytes = null;
            lock (Cache) if (Cache.TryGetValue(key, out var hit)) { Order.Remove(hit); Order.AddFirst(hit); return hit.Value.Value; }
            if (Lottie.IsUrl(url)) return Keep(key, AnimatedImage.LottieStill(url, width));   // a Lottie sticker: its first frame, drawn here
            try
            {
                // Discord's and our WebView2's HTTP caches first (any size/format of the same path; WIC decodes the cached WebP), the network after
                // (Twemoji from jsdelivr is never there: asking cost a lookup and a rescan per standard emoji)
                var discord = url.Contains("discordapp.") || url.Contains("discord.com");
                bytes = discord ? ChromiumCache.Shared.Image(url) : null; if (bytes == null && discord) ChromiumCache.Shared.RefreshInBackground();
                if (bytes != null && IsWebP(bytes)) return Keep(key, WebP(bytes, width));
                bi = new BitmapImage(); bi.BeginInit();
                if (bytes != null) { bi.StreamSource = new System.IO.MemoryStream(bytes); bi.CacheOption = BitmapCacheOption.OnLoad; }
                else { bi.UriSource = new Uri(Png(url), UriKind.Absolute); bi.UriCachePolicy = new RequestCachePolicy(RequestCacheLevel.CacheIfAvailable); }
                if (width > 0) bi.DecodePixelWidth = width;
                if (bytes == null)
                {   // a failed download stays a blank image, out of the dictionary: no answer (offline) or a refusal (403/429/5xx: jsdelivr refused standard
                    // emoji for a while, then served them) is asked again at the next showing; a missing file (404/410: Discord's expired links) or undecodable bytes never (logged once)
                    void Failed(Exception ex, bool final)
                    {
                        lock (Cache) if (Cache.TryGetValue(key, out var n) && n.Value.Value == bi) RemoveCached(key);
                        if (!final) BridgeLog.Instance.Warn("[image] " + BridgeLog.Url(url) + ": " + ex?.Message);
                        else if (MediaUrls.Fail(url)) BridgeLog.Instance.Warn("[image] " + BridgeLog.Url(url) + ": " + ex?.Message + " (not asked again)");
                    }
                    bi.DownloadFailed += (s, a) => Failed(a.ErrorException, a.ErrorException is System.Net.WebException we && we.Response is System.Net.HttpWebResponse r
                                                                            && (r.StatusCode == System.Net.HttpStatusCode.NotFound || r.StatusCode == System.Net.HttpStatusCode.Gone));
                    bi.DecodeFailed += (s, a) => Failed(a.ErrorException, true);
                    bi.DownloadCompleted += (s, a) =>
                    {
                        lock (Cache) if (Cache.TryGetValue(key, out var n) && n.Value.Value == bi) { Size(key, bi); TrimCache(); }
                    };
                }
                bi.EndInit();
                if (bytes != null) bi.Freeze();
            }
            catch (Exception ex)
            {   // cached bytes no codec reads: the same bytes every time
                if (bytes != null && MediaUrls.Fail(url)) BridgeLog.Instance.Warn("[image] " + BridgeLog.Url(url) + ": cached bytes: " + ex.Message + " (not asked again)");
                return null;
            }
            return Keep(key, bi);
        }
        private static bool IsWebP(byte[] b) => b.Length > 12 && b[0] == 'R' && b[1] == 'I' && b[2] == 'F' && b[3] == 'F' && b[8] == 'W' && b[9] == 'E' && b[10] == 'B' && b[11] == 'P';
        /// <summary>
        /// Windows' WebP codec reports no pixel format: WPF's default conversion picks Bgr32 and drops the alpha channel (a transparent icon on black,
        /// broken edges) whenever no scaling happens (no decode width, or the image's own width). Converted to Bgra32 explicitly, scaled down only.
        /// </summary>
        private static BitmapSource WebP(byte[] bytes, int width)
        {
            var frame = BitmapDecoder.Create(new System.IO.MemoryStream(bytes), BitmapCreateOptions.PreservePixelFormat, BitmapCacheOption.OnLoad).Frames[0];
            BitmapSource src = new FormatConvertedBitmap(frame, PixelFormats.Bgra32, null, 0);
            if (width > 0 && width < frame.PixelWidth)
            {
                var s = (double)width / frame.PixelWidth; src = new TransformedBitmap(src, new ScaleTransform(s, s));
                var stride = src.PixelWidth * 4; var pixels = new byte[stride * src.PixelHeight]; src.CopyPixels(pixels, stride, 0);
                src = BitmapSource.Create(src.PixelWidth, src.PixelHeight, src.DpiX, src.DpiY, PixelFormats.Bgra32, null, pixels, stride);   // release the full-size decoder behind the thumbnail
            }
            src.Freeze();
            return src;
        }
        internal static BitmapSource Keep(string key, BitmapSource bi)
        {
            lock (Cache)
            {
                RemoveCached(key);
                Cache[key] = Order.AddFirst(new KeyValuePair<string, BitmapSource>(key, bi));
                Size(key, bi); TrimCache();
            }
            return bi;
        }
        private static void Size(string key, BitmapSource bi)
        {
            if (Sizes.TryGetValue(key, out var before)) _cacheBytes -= before;
            var bytes = bi == null ? 0 : (long)bi.PixelWidth * bi.PixelHeight * Math.Max(4, (bi.Format.BitsPerPixel + 7) / 8);
            Sizes[key] = bytes; _cacheBytes += bytes;
        }
        private static void RemoveCached(string key)
        {
            if (Cache.TryGetValue(key, out var node)) { Cache.Remove(key); Order.Remove(node); }
            if (Sizes.TryGetValue(key, out var bytes)) { _cacheBytes -= bytes; Sizes.Remove(key); }
        }
        private static void TrimCache() { while (Order.Last != null && (Cache.Count > Max || _cacheBytes > CacheLimitBytes)) RemoveCached(Order.Last.Value.Key); }
        public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) => throw new NotSupportedException();
        public static string Png(string url) => url.Contains("discordapp.") ? Regex.Replace(url, @"\.webp(?=\?|$)", ".png") : url;
    }

    /// <summary>An icon URL → its image as a brush (a Border's background takes its corner radius: server icons); none = DiscordBridge_AvatarPlaceholderBrush.</summary>
    public sealed class UrlToBrushConverter : IValueConverter
    {
        public object Convert(object value, Type t, object p, CultureInfo c)
        {
            if (BridgeElements.UrlToImage.Convert(value, typeof(ImageSource), p ?? 96, c) is ImageSource img) return new ImageBrush(img) { Stretch = Stretch.UniformToFill };
            return Application.Current?.TryFindResource(BridgeElements.ResourcePrefix + "AvatarPlaceholderBrush");
        }
        public object ConvertBack(object value, Type t, object p, CultureInfo c) => throw new NotSupportedException();
    }

    /// <summary>bool → Visible when it equals VisibleWhen, else Otherwise (Collapsed; Hidden keeps the space).</summary>
    public sealed class BoolToVisibility : IValueConverter
    {
        public bool VisibleWhen { get; set; } = true;
        public Visibility Otherwise { get; set; } = Visibility.Collapsed;
        public object Convert(object value, Type t, object p, CultureInfo c) => (value is bool b && b) == VisibleWhen ? Visibility.Visible : Otherwise;
        public object ConvertBack(object value, Type t, object p, CultureInfo c) => throw new NotSupportedException();
    }

    /// <summary>Empty / null string → Collapsed (Invert: Visible only while empty).</summary>
    public sealed class EmptyToCollapsed : IValueConverter
    {
        public bool Invert { get; set; }
        public object Convert(object value, Type t, object p, CultureInfo c) => string.IsNullOrEmpty(value as string) != Invert ? Visibility.Collapsed : Visibility.Visible;
        public object ConvertBack(object value, Type t, object p, CultureInfo c) => throw new NotSupportedException();
    }

    /// <summary>A count → Visible above 0 (badges, lists that are only shown while they hold something).</summary>
    public sealed class PositiveToVisible : IValueConverter
    {
        public object Convert(object value, Type t, object p, CultureInfo c) => value is int n && n > 0 ? Visibility.Visible : Visibility.Collapsed;
        public object ConvertBack(object value, Type t, object p, CultureInfo c) => throw new NotSupportedException();
    }

    /// <summary>First character of a name (a whole surrogate pair), upper-cased: the placeholder's letter.</summary>
    public sealed class InitialConverter : IValueConverter
    {
        public object Convert(object value, Type t, object p, CultureInfo c)
        {
            var s = (value as string ?? "").TrimStart('@', '#', ' '); if (s.Length == 0) return "";
            return (char.IsSurrogatePair(s, 0) ? s.Substring(0, 2) : s.Substring(0, 1)).ToUpper(c);
        }
        public object ConvertBack(object value, Type t, object p, CultureInfo c) => throw new NotSupportedException();
    }

    /// <summary>A server without an icon shows its initials, as Discord does ("Hollow Knight" → "HK").</summary>
    public sealed class AcronymConverter : IValueConverter
    {
        public object Convert(object value, Type t, object p, CultureInfo c) =>
            string.Concat((value as string ?? "").Split(new[] { ' ' }, StringSplitOptions.RemoveEmptyEntries).Take(4).Select(w => char.IsSurrogatePair(w, 0) ? w.Substring(0, 2) : w.Substring(0, 1)));
        public object ConvertBack(object value, Type t, object p, CultureInfo c) => throw new NotSupportedException();
    }

    /// <summary>The value's text upper-cased (Discord's group headers).</summary>
    public sealed class UpperConverter : IValueConverter
    {
        public object Convert(object value, Type t, object p, CultureInfo c) => value?.ToString().ToUpper(c);
        public object ConvertBack(object value, Type t, object p, CultureInfo c) => throw new NotSupportedException();
    }

    /// <summary>Status code → DiscordBridge_StatusBrush_&lt;code&gt; looked up live (a theme's key wins); null for unknown / no status.</summary>
    public sealed class StatusBrushConverter : IValueConverter
    {
        internal static readonly string[] Statuses = { "online", "idle", "dnd", "offline", "streaming", "invisible" };
        public object Convert(object value, Type t, object p, CultureInfo c)
        {
            var s = value as string; if (string.IsNullOrEmpty(s) || Array.IndexOf(Statuses, s) < 0) return null;
            return Application.Current?.TryFindResource(BridgeElements.ResourcePrefix + "StatusBrush_" + s) as Brush;
        }
        public object ConvertBack(object value, Type t, object p, CultureInfo c) => throw new NotSupportedException();
    }

    /// <summary>A known presence → Visible (the dot), anything else (unknown, a group DM) → Collapsed.</summary>
    public sealed class KnownStatusConverter : IValueConverter
    {
        public object Convert(object value, Type t, object p, CultureInfo c) => Array.IndexOf(StatusBrushConverter.Statuses, value as string) >= 0 ? Visibility.Visible : Visibility.Collapsed;
        public object ConvertBack(object value, Type t, object p, CultureInfo c) => throw new NotSupportedException();
    }

    /// <summary>ChannelInfo → its kind's icon: '#' for text (the template draws that one in the theme's font), Segoe MDL2 glyphs for the rest, a chevron for a group.</summary>
    public sealed class ChannelGlyphConverter : IValueConverter
    {
        public object Convert(object value, Type t, object p, CultureInfo c)
        {
            if (value is ForwardDestination fd) { if (fd.IsDm) return ""; value = new ChannelInfo { Kind = fd.Kind }; }   // a Forward row: its channel's icon
            if (!(value is ChannelInfo ch)) return "";
            if (ch.IsCategory) return char.ConvertFromUtf32(ch.Collapsed ? 0xE76C : 0xE70D);
            if (ch.IsVoice || ch.Kind == "voice" || ch.Kind == "stage") return char.ConvertFromUtf32(0xE767);
            switch (ch.Kind)
            {
                case "forum": case "media": return char.ConvertFromUtf32(0xE8BD);
                case "announcement": return char.ConvertFromUtf32(0xE789);
                case "thread": return char.ConvertFromUtf32(0xE8F2);   // the rows hide it (the rail stands in); the chat header shows it
                default: return "#";
            }
        }
        public object ConvertBack(object value, Type t, object p, CultureInfo c) => throw new NotSupportedException();
    }

    /// <summary>An item action's language-free Key (reply, edit, react…) → its icon; empty when there is none.</summary>
    public sealed class ActionGlyphConverter : IValueConverter
    {
        private static readonly Dictionary<string, int> Glyphs = new Dictionary<string, int>
        {
            ["react"] = 0xE76E, ["reply"] = 0xE97A, ["edit"] = 0xE70F, ["reactions"] = 0xE8E1, ["pin"] = 0xE718, ["unpin"] = 0xE77A, ["copy"] = 0xE8C8, ["delete"] = 0xE74D, ["remove"] = 0xE74D,
            ["open"] = 0xE8A7, ["call"] = 0xE717, ["join"] = 0xE717, ["read"] = 0xE8FB, ["message"] = 0xE8BD, ["toggle"] = 0xE70D,
        };
        public object Convert(object value, Type t, object p, CultureInfo c) => value is string k && Glyphs.TryGetValue(k, out var g) ? char.ConvertFromUtf32(g) : "";
        public object ConvertBack(object value, Type t, object p, CultureInfo c) => throw new NotSupportedException();
    }

    /// <summary>A file name's extension (AttachmentInfo.Extension) → a Segoe MDL2 glyph by group: archive, code/text, audio, video, image, else a document.</summary>
    public sealed class FileGlyphConverter : IValueConverter
    {
        private static readonly (int glyph, string[] exts)[] Groups =
        {
            (0xF012, new[] { "zip", "7z", "rar", "gz", "tar", "xz", "bz2", "pext", "pthm", "cab", "iso" }),
            (0xE943, new[] { "txt", "log", "md", "json", "xml", "yaml", "yml", "ini", "cfg", "toml", "csv", "cs", "js", "ts", "py", "c", "h", "cpp", "java", "lua", "ps1", "sh", "bat", "html", "css", "xaml", "sql", "diff", "patch" }),
            (0xE8D6, new[] { "mp3", "ogg", "wav", "flac", "m4a", "opus", "aac" }),
            (0xE714, new[] { "mp4", "webm", "mov", "mkv", "avi" }),
            (0xEB9F, new[] { "png", "jpg", "jpeg", "gif", "webp", "bmp", "svg" }),
        };
        public object Convert(object value, Type t, object p, CultureInfo c)
        {
            var e = value as string ?? "";
            foreach (var (glyph, exts) in Groups) if (exts.Contains(e)) return char.ConvertFromUtf32(glyph);
            return char.ConvertFromUtf32(0xE8A5);
        }
        public object ConvertBack(object value, Type t, object p, CultureInfo c) => throw new NotSupportedException();
    }

    /// <summary>
    /// An AttachmentInfo → the most of its text there is: the bytes Discord fetched for its preview, from Discord's HTTP cache (what Discord's own
    /// "View whole file" shows: the first ~50 KB), else the preview as rendered. Nothing is requested.
    /// </summary>
    public sealed class FileTextConverter : IValueConverter
    {
        public object Convert(object value, Type t, object p, CultureInfo c)
        {
            if (!(value is AttachmentInfo a)) return null;
            var text = string.IsNullOrEmpty(a.Url) ? null : ChromiumCache.Shared.FileText(a.Url);
            return string.IsNullOrEmpty(text) || text.Length < (a.Preview?.Length ?? 0) ? a.Preview : text;
        }
        public object ConvertBack(object value, Type t, object p, CultureInfo c) => throw new NotSupportedException();
    }

    /// <summary>
    /// A row's Actions → the ones whose Key is in ConverterParameter ("react,reply,edit": Discord's message hover bar), in that order. As a
    /// multi-binding (DiscordBridge_QuickActionsStyle): [Actions, the keys] — the keys come from the ItemsControl's Tag.
    /// </summary>
    public sealed class QuickActionsConverter : IValueConverter, IMultiValueConverter
    {
        public object Convert(object value, Type t, object p, CultureInfo c)
        {
            var keys = (p as string ?? "").Split(',');
            return (value as IEnumerable<ItemAction>)?.Where(a => keys.Contains(a.Key)).OrderBy(a => Array.IndexOf(keys, a.Key)).ToList();
        }
        public object Convert(object[] values, Type t, object p, CultureInfo c) => values.Length < 2 ? null : Convert(values[0], t, values[1] as string, c);
        public object ConvertBack(object value, Type t, object p, CultureInfo c) => throw new NotSupportedException();
        public object[] ConvertBack(object value, Type[] t, object p, CultureInfo c) => throw new NotSupportedException();
    }
}

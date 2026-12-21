using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;

namespace DiscordBridge
{
    /// <summary>
    /// Discord's attachment links are signed (`?ex=&amp;is=&amp;hm=`) and expire: the CDN then answers 404 ("This content is no longer available.").
    /// The same file under another signature (a fresh read, a newer cached messages page, a cached image entry) shares its path
    /// `/attachments/&lt;channel&gt;/&lt;attachment id&gt;/&lt;name&gt;` on either host — that path, exactly, is the file; nothing else replaces a link.
    /// </summary>
    public static class MediaUrls
    {
        private static readonly HashSet<string> Gone = new HashSet<string>();

        /// <summary>The image path answered `url` with an error or bytes no codec reads: never asked again this run. True the first time (log once).</summary>
        public static bool Fail(string url)
        {
            if (string.IsNullOrEmpty(url)) return false;
            lock (Gone) { if (Gone.Count > 5000) Gone.Clear(); return Gone.Add(url); }
        }
        public static bool Failed(string url) { if (string.IsNullOrEmpty(url)) return false; lock (Gone) return Gone.Contains(url); }

        /// <summary>Both are Discord attachment links to the same file (host, size and signature aside).</summary>
        public static bool SameFile(string a, string b)
        {
            var p = AttachmentPath(a); return p != null && p == AttachmentPath(b);
        }
        private static string AttachmentPath(string url)
        {
            if (string.IsNullOrEmpty(url) || !Uri.TryCreate(url, UriKind.Absolute, out var u)) return null;
            if (!u.Host.EndsWith("discordapp.com") && !u.Host.EndsWith("discordapp.net")) return null;
            var parts = u.AbsolutePath.Split('/');   // "", "attachments", channel, attachment id, name
            return parts.Length == 5 && parts[1] == "attachments" && IsId(parts[2]) && IsId(parts[3]) && parts[4].Length > 0 ? u.AbsolutePath : null;
        }
        private static bool IsId(string s) { if (s.Length == 0) return false; foreach (var c in s) if (c < '0' || c > '9') return false; return true; }

        /// <summary>
        /// A media URL as models keep it: a `data:` URL is "" — Discord's blurred placeholder or a video's poster while the real file loads (a
        /// `data:` poster was stored as an embed's image), never the file; the placeholder shows until a real link fills it.
        /// </summary>
        public static string Real(string url) => url != null && url.StartsWith("data:", StringComparison.OrdinalIgnoreCase) ? "" : url;

        /// <summary>An absolute URL's path (host, query and fragment dropped); null when `url` is not one.</summary>
        public static string PathOf(string url) => !string.IsNullOrEmpty(url) && Uri.TryCreate(url, UriKind.Absolute, out var u) ? u.AbsolutePath : null;

        /// <summary>A video file by its extension (`.mp4`, `.webm`, `.mov`): no image to decode. The media proxy's frame of one (`format=`) is an image.</summary>
        public static bool IsVideo(string url) => url != null && VideoExt.IsMatch(url) && !Rendition.IsMatch(url);
        private static readonly Regex Rendition = new Regex(@"[?&]format=", RegexOptions.Compiled);
        /// <summary>An attachment link's kind by its extension: "image", "video", "audio" or "file". The media proxy's frame of a video is the video.</summary>
        public static string TypeOf(string url) => url != null && ImageExt.IsMatch(url) ? "image" : url != null && VideoExt.IsMatch(url) ? "video" : IsAudio(url) ? "audio" : "file";

        /// <summary>A video attachment's file link from any link to it: the media proxy's frame (`…x.mp4?…&amp;format=webp&amp;width=…`) loses its rendition parameters.</summary>
        public static string VideoFile(string url)
        {
            if (url == null || !VideoExt.IsMatch(url) || !Rendition.IsMatch(url) || !Uri.TryCreate(url, UriKind.Absolute, out var u)) return url;
            var q = u.Query.TrimStart('?').Split('&').Where(p => p.Length > 0 && !Renditions.Contains(p.Split('=')[0])).ToList();
            return u.GetLeftPart(UriPartial.Path) + (q.Count > 0 ? "?" + string.Join("&", q) + "&" : "");
        }
        private static readonly HashSet<string> Renditions = new HashSet<string> { "format", "width", "height", "quality" };
        /// <summary>An audio file Discord plays in its audio player (`wrapperAudio_`), voice messages' `.ogg` included.</summary>
        public static bool IsAudio(string url) => url != null && AudioExt.IsMatch(url);
        private static readonly Regex AudioExt = new Regex(@"\.(mp3|ogg|oga|opus|wav|flac|m4a|aac)(\?|$)", RegexOptions.IgnoreCase | RegexOptions.Compiled);
        private static readonly Regex ImageExt = new Regex(@"\.(png|jpe?g|gif|webp)(\?|$)", RegexOptions.IgnoreCase | RegexOptions.Compiled);
        private static readonly Regex VideoExt = new Regex(@"\.(mp4|webm|mov)(\?|$)", RegexOptions.IgnoreCase | RegexOptions.Compiled);

        /// <summary>
        /// A video attachment's first frame as Discord's clients ask for it: the same signed link on the media proxy with `format=webp` (seen in both
        /// clients' HTTP caches: `media.discordapp.net/attachments/…/x.mp4?ex=…&amp;hm=…&amp;format=webp&amp;width=…`). Null for anything else.
        /// </summary>
        public static string VideoPoster(string url)
        {
            if (!IsVideo(url) || AttachmentPath(url) == null || !Uri.TryCreate(url, UriKind.Absolute, out var u)) return null;
            var q = u.Query.TrimStart('?').TrimEnd('&');
            return "https://media.discordapp.net" + u.AbsolutePath + "?" + (q.Length > 0 ? q + "&" : "") + "format=webp";
        }

        /// <summary>A YouTube video's id from a link to it (watch?v=, youtu.be/, /shorts/, /embed/, /live/; any youtube.com subdomain, youtube-nocookie.com); null otherwise.</summary>
        public static string YouTubeId(string url)
        {
            if (string.IsNullOrEmpty(url) || !Uri.TryCreate(url, UriKind.Absolute, out var u) || u.Scheme != "https" && u.Scheme != "http") return null;
            var host = u.Host.ToLowerInvariant(); var path = u.AbsolutePath.Split(new[] { '/' }, StringSplitOptions.RemoveEmptyEntries);
            string id = null;
            if (host == "youtu.be") id = path.Length > 0 ? path[0] : null;
            else if (host == "youtube.com" || host.EndsWith(".youtube.com") || host == "youtube-nocookie.com" || host.EndsWith(".youtube-nocookie.com"))
            {
                if (path.Length == 1 && path[0] == "watch") { var m = Regex.Match(u.Query, @"[?&]v=([^&#]+)"); id = m.Success ? m.Groups[1].Value : null; }
                else if (path.Length >= 2 && (path[0] == "shorts" || path[0] == "embed" || path[0] == "live" || path[0] == "v")) id = path[1];
            }
            return id != null && YouTubeIdShape.IsMatch(id) ? id : null;
        }
        private static readonly Regex YouTubeIdShape = new Regex(@"^[A-Za-z0-9_-]{11}$", RegexOptions.Compiled);
        /// <summary>
        /// A YouTube video's id from its thumbnail (`i.ytimg.com/vi/&lt;id&gt;/…`, also through Discord's `images-ext-*/external/…/https/i.ytimg.com/vi/&lt;id&gt;/…`
        /// proxy): a card read with another link (its provider's, rows stored before the title-link rule) still names its video. Null otherwise.
        /// </summary>
        public static string YouTubeThumbId(string url)
        {
            if (string.IsNullOrEmpty(url)) return null;
            var m = YouTubeThumb.Match(url);
            return m.Success && YouTubeIdShape.IsMatch(m.Groups[1].Value) ? m.Groups[1].Value : null;
        }
        private static readonly Regex YouTubeThumb = new Regex(@"^https://(?:i\d?\.ytimg\.com|images-ext-\d+\.discordapp\.net/external/[^/]+/https/i\d?\.ytimg\.com)/(?:vi|vi_webp)/([^/]+)/", RegexOptions.Compiled);

        /// <summary>`known` takes the place of the failed `shown`: the same file under another link that has not failed itself.</summary>
        public static bool Replaces(string shown, string known) => !string.IsNullOrEmpty(known) && known != shown && !Failed(known) && SameFile(shown, known);
    }
}

using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;

namespace DiscordBridge
{
    /// <summary>One IA2 node of a message row, read once (`DesktopDiscord.Media.cs`): the parser below never calls into Discord.</summary>
    internal sealed class IaNode
    {
        public int Role; public string Name, Value; public Dictionary<string, string> At = new Dictionary<string, string>(); public List<IaNode> Kids = new List<IaNode>();
        public string Attr(string k) => At.TryGetValue(k, out var v) ? v : "";
        public bool Has(string token) => Ia2.HasClass(At, token);
        public IEnumerable<IaNode> Desc() { foreach (var k in Kids) { yield return k; foreach (var d in k.Desc()) yield return d; } }
        public string Text() { var sb = new StringBuilder(); void Go(IaNode n) { if (n.Role == Ia2.RoleText || n.Kids.Count == 0 && n.Role == Ia2.RoleLink) sb.Append(n.Name); else foreach (var k in n.Kids) Go(k); } Go(this); return sb.ToString().Trim(); }
    }

    /// <summary>
    /// What a message row's images are, from its own IA2 subtree (the DOM's `img src`, which UIA lacks) — the web reader's rules over the same DOM:
    /// custom emoji in the row's own `message-content-&lt;mid&gt;` (a reply's quote has another id), reaction pills in `message-reactions-&lt;mid&gt;`,
    /// and under `message-accessories-&lt;mid&gt;`: embeds (`article`), stickers (`stickerAsset_`), image attachments (`/attachments/` addresses).
    /// </summary>
    internal sealed class RowMedia
    {
        public List<AttachmentInfo> Images = new List<AttachmentInfo>();
        public List<EmbedInfo> Embeds = new List<EmbedInfo>();
        public List<StickerInfo> Stickers = new List<StickerInfo>();
        /// <summary>Custom emoji in the text: name (no colons) → image.</summary>
        public Dictionary<string, string> Emojis = new Dictionary<string, string>();
        /// <summary>Custom reaction pills: ":name:" (the pill image's name, as UIA reads it) → image.</summary>
        public Dictionary<string, string> Reactions = new Dictionary<string, string>();
        /// <summary>The reply preview (`repliedMessage_`): the quoted message's id and its author's avatar (`replyAvatar_`).</summary>
        public string ReplyId, ReplyAvatarUrl;
        /// <summary>The header's role icon (`roleIcon_` in `h3`, outside the reply preview).</summary>
        public string RoleIconUrl;
        /// <summary>The content's text and formatting as IA2 shows them (`RowText`); null when the row has no content.</summary>
        public string FormatText; public List<FormatSpan> Formats;
        /// <summary>Images and stickers in document order: UIA shows each as an attachment slot ("Image" Button over an Image).</summary>
        private readonly List<AttachmentInfo> _visuals = new List<AttachmentInfo>();
        /// <summary>A stored row's attachments (`From`), position for position.</summary>
        private List<AttachmentInfo> _stored;

        public static RowMedia Of(IaNode li, string mid)
        {
            var m = new RowMedia();
            void Go(IaNode n, string region, EmbedInfo embed)
            {
                var id = n.Attr("id");
                if (n.Has("repliedMessage_"))
                {
                    m.ReplyId = n.Desc().Select(x => x.Attr("id")).FirstOrDefault(x => x.StartsWith("message-content-"))?.Substring(16);
                    m.ReplyAvatarUrl = Avatar(Ia2.Src(n.Desc().FirstOrDefault(x => x.Role == Ia2.RoleGraphic && x.Has("replyAvatar_"))?.At));
                    return;
                }
                if (id == "message-content-" + mid) { region = "content"; if (m.Formats == null) { var t = RowText.Of(n); m.FormatText = t.text; m.Formats = t.formats; } }
                else if (id == "message-reactions-" + mid) region = "reactions";
                else if (id == "message-accessories-" + mid) region = "accessories";
                else if (id.StartsWith("message-content-")) region = null;   // a reply's quoted message
                if (region == "accessories" && embed == null && n.Attr("tag") == "article")
                {
                    // the web's classes: `embedAuthor_` (name, icon), the picture under `embedMedia_`, the small `embedThumbnail_`; the description with its
                    // formatting as the content's (`RowText`); no accent color in IA2 (the cache's)
                    var desc = n.Desc().FirstOrDefault(x => x.Has("embedDescription"));
                    var text = desc == null ? (text: "", formats: null) : RowText.Of(desc);
                    string Img(string cls) => Plain(n.Desc().Where(x => x.Has(cls)).SelectMany(x => new[] { x }.Concat(x.Desc())).Where(x => x.Role == Ia2.RoleGraphic).Select(x => Ia2.Src(x.At)).FirstOrDefault(s => s != null));
                    embed = new EmbedInfo
                    {
                        Title = n.Desc().FirstOrDefault(x => x.Has("embedTitle"))?.Text() ?? "",
                        Description = text.text ?? "", DescriptionFormats = text.formats != null && text.formats.Count > 0 ? text.formats : null,
                        AuthorName = Nul(n.Desc().FirstOrDefault(x => x.Has("embedAuthorName"))?.Text()),
                        AuthorIconUrl = Img("embedAuthorIcon"),
                        ThumbnailUrl = Img("embedThumbnail"),
                        // the title's link is the embed's page (a YouTube video's watch link); the first link can be the provider's or the author's
                        Url = (n.Desc().FirstOrDefault(x => x.Role == Ia2.RoleLink && x.Has("embedTitleLink_") && !string.IsNullOrEmpty(x.Value))
                               ?? n.Desc().FirstOrDefault(x => x.Role == Ia2.RoleLink && !string.IsNullOrEmpty(x.Value)))?.Value ?? "",
                        Provider = n.Desc().FirstOrDefault(x => x.Has("embedProvider"))?.Text() ?? "",
                        ImageUrl = Img("embedMedia") ?? "",
                    };
                    m.Embeds.Add(embed);
                }
                else if (region == "accessories" && embed == null && n.Has("inlineMediaEmbed_"))
                {   // an image link or a "GIF" = an `embedVideo_` node inside (its `video` carries no src in IA2: the web session or the HTTP cache fills it), drawn bare
                    embed = new EmbedInfo { ImageUrl = Plain(n.Desc().Where(x => x.Role == Ia2.RoleGraphic).Select(x => Ia2.Src(x.At)).FirstOrDefault(s => s != null)) ?? "",
                                            Inline = true, Gifv = n.Desc().Any(x => x.Has("embedVideo_")) };
                    m.Embeds.Add(embed);
                }
                var src = n.Role == Ia2.RoleGraphic ? Ia2.Src(n.At) : null;
                if (src != null && region == null && m.RoleIconUrl == null && n.Has("roleIcon_")) m.RoleIconUrl = Plain(src);
                if (src != null && embed == null)
                {
                    var custom = Emoji.CustomId(src, out _) != null;
                    if (region == "content" && custom && n.Name != null && n.Name.Length > 2 && n.Name.StartsWith(":") && n.Name.EndsWith(":")) m.Emojis[n.Name.Trim(':')] = src;
                    else if (region == "reactions" && custom && !string.IsNullOrEmpty(n.Name)) m.Reactions[n.Name] = src;
                    else if (region == "accessories" && n.Has("stickerAsset_")) { m.Stickers.Add(new StickerInfo { Url = src, Name = "" }); m._visuals.Add(new AttachmentInfo { Type = "sticker" }); }
                    else if (region == "accessories" && src.Contains("/attachments/") && !m.Images.Any(i => Path(i.Url) == Path(Plain(src))))
                    {
                        var a = new AttachmentInfo { Type = "image", Url = Plain(src), Name = n.Name ?? "" };
                        m.Images.Add(a); m._visuals.Add(a);
                    }
                }
                foreach (var k in n.Kids) Go(k, region, embed);
            }
            Go(li, null, null);
            return m;
        }

        /// <summary>
        /// What a row stored complete already holds (its attachments' URLs, its text's custom emoji, its custom pills' images, a reply's quoted
        /// author's avatar) — the media an IA2 read of the same shape gives; null when anything is missing (then IA2 reads it). The same shape
        /// has as many attachments: they pair by position. `embedsShown`: the embeds the live row renders (`MessageInfo.EmbedsShown`); a stored copy
        /// holding fewer was saved before Discord rendered one (a "GIF" stored without its mark), so IA2 reads it.
        /// </summary>
        public static RowMedia From(MessageInfo s, int? embedsShown = null, bool formatsUnsure = false)
        {
            if (formatsUnsure) return null;   // a stored copy's formatting may be another tier's: Discord Desktop reads its own (IA2)
            if (embedsShown is int shown && s.Embeds.Count < shown) return null;
            if (s.Attachments.Any(a => string.IsNullOrEmpty(a.Url) || MediaUrls.Failed(a.Url))) return null;   // an expired link: IA2 shows the one Discord has now
            if (s.Embeds.Any(e => MediaUrls.Failed(e.ImageUrl))) return null;
            if (s.Reactions.Any(r => r.Emoji != null && r.Emoji.StartsWith(":") && string.IsNullOrEmpty(r.ImageUrl))) return null;
            if (!string.IsNullOrEmpty(s.ReplyTo) && string.IsNullOrEmpty(s.ReplyAvatarUrl)) return null;
            if (s.Embeds.Any(e => e.Blank && !e.Gifv)) return null;   // bare media stored without its image (or unmarked): IA2 may have it now; a "GIF" it never has
            var emojis = s.EmojiUrls ?? new Dictionary<string, string>();
            if (CustomName.Matches(s.Text ?? "").Cast<Match>().Any(x => !emojis.ContainsKey(x.Groups[1].Value))) return null;
            var m = new RowMedia
            {
                Embeds = s.Embeds.ToList(), Stickers = s.Stickers.ToList(), Emojis = new Dictionary<string, string>(emojis), ReplyId = s.ReplyId, ReplyAvatarUrl = s.ReplyAvatarUrl, RoleIconUrl = s.RoleIconUrl,
                Reactions = s.Reactions.Where(r => r.Emoji != null && r.Emoji.StartsWith(":") && !string.IsNullOrEmpty(r.ImageUrl)).GroupBy(r => r.Emoji).ToDictionary(g => g.Key, g => g.First().ImageUrl),
            };
            m._stored = s.Attachments.Select(a => new AttachmentInfo { Type = a.Type, Url = a.Url, Name = a.Name }).ToList();
            return m;
        }
        /// <summary>The attachment and embed image links this read gives a row (`DesktopDiscord.Media` reads a row again once when one failed).</summary>
        public IEnumerable<string> Links() => (_stored ?? Enumerable.Empty<AttachmentInfo>()).Concat(Images).Select(a => a.Url).Concat(Embeds.Select(e => e.ImageUrl)).Where(u => !string.IsNullOrEmpty(u));
        private static readonly Regex CustomName =new Regex(@":([A-Za-z0-9_~\-]{2,32}):", RegexOptions.Compiled);

        /// <summary>An avatar image at the size the rows use (`ChromiumCache.AvatarUrl`); the cache serves any size by path.</summary>
        public static string Avatar(string src) => string.IsNullOrEmpty(src) ? null : Size.Replace(src, "${1}64");
        private static readonly Regex Size = new Regex(@"([?&]size=)\d+", RegexOptions.Compiled);
        private static string Nul(string s) => string.IsNullOrEmpty(s) ? null : s;
        private static string Path(string u) => MediaUrls.PathOf(u) ?? u;
        /// <summary>The web reader's `plain`: Discord's preview transcode parameters dropped (WPF cannot decode WebP), the CDN signature kept.</summary>
        public static string Plain(string u)
        {
            if (string.IsNullOrEmpty(u)) return u;
            var q = u.IndexOf('?'); if (q < 0) return u;
            var keep = u.Substring(q + 1).Split('&').Where(p => p.Length > 0 && !Transcode.Contains(p.Split('=')[0])).ToList();
            return u.Substring(0, q) + (keep.Count > 0 ? "?" + string.Join("&", keep) : "");
        }
        private static readonly HashSet<string> Transcode = new HashSet<string> { "format", "width", "height", "quality" };

        /// <summary>
        /// Into a row read from UIA (exact or nothing): URL-less attachment slots pair with the images and stickers in order when the counts agree
        /// (a sticker's slot goes: it is a sticker), else with the images alone when those counts agree; embeds and stickers when the row has none;
        /// the row's stickers IA2's images when the counts agree; reaction pills and text emoji their images; the rest fills blanks only (`MessageInfo.FillBlanks`).
        /// </summary>
        public void ApplyTo(MessageInfo m)
        {
            if (_stored != null)
                for (var i = 0; i < m.Attachments.Count && i < _stored.Count; i++)
                    if (string.IsNullOrEmpty(m.Attachments[i].Url)) { m.Attachments[i].Url = _stored[i].Url; if (!m.Attachments[i].IsAudio) m.Attachments[i].Type = _stored[i].Type; }
            var slots = m.Attachments.Where(a => string.IsNullOrEmpty(a.Url) && !a.IsAudio).ToList();   // a voice message has no picture: its URL comes from the cache or the web
            var pairs = slots.Count > 0 && slots.Count == _visuals.Count ? _visuals : slots.Count > 0 && slots.Count == Images.Count ? Images : null;
            if (pairs != null)
                for (var i = 0; i < slots.Count; i++)
                    if (pairs[i].Type == "sticker") m.Attachments.Remove(slots[i]);
                    else { slots[i].Url = pairs[i].Url; slots[i].Type = "image"; }
            // the formatting UIA left undecided (`MessageInfo.FormatsUnsure`), laid onto the UIA text; a text that differs takes none
            if (m.FormatsUnsure && Formats != null && RowText.OnText(m.Text, FormatText, Formats) is var f && f != null) { m.Text = f.Value.text; m.Formats = f.Value.formats; m.FormatsUnsure = false; }   // decided
            foreach (var r in m.Reactions) if (string.IsNullOrEmpty(r.ImageUrl) && r.Emoji != null && Reactions.TryGetValue(r.Emoji, out var u)) r.ImageUrl = u;
            if (Emojis.Count > 0) m.EmojiUrls = new Dictionary<string, string>(Emojis);
            if (m.Stickers.Count == Stickers.Count)   // the row's stickers (named, from UIA) take IA2's images in order; a Lottie sticker has none in IA2 → counts differ, none taken
                for (var i = 0; i < Stickers.Count; i++) if (string.IsNullOrEmpty(m.Stickers[i].Url)) m.Stickers[i].Url = Stickers[i].Url;
            m.FillBlanks(new MessageInfo { Embeds = Embeds.ToList(), Stickers = Stickers.ToList(), ReplyId = ReplyId, ReplyAvatarUrl = ReplyAvatarUrl, RoleIconUrl = RoleIconUrl });
        }
    }
}

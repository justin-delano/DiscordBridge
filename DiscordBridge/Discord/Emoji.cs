using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using Newtonsoft.Json;

namespace DiscordBridge
{
    /// <summary>A run of message text, or one emoji drawn as an image (`ImageUrl`; `Text` = the emoji's own characters / :name:, the fallback).</summary>
    public sealed class TextPart
    {
        public string Text { get; set; }
        public string ImageUrl { get; set; }
        [JsonIgnore] public bool IsEmoji => ImageUrl != null;
        /// <summary>This part is (inside) a link: its href (`MessageInfo.Links`; null for a channel-mention chip).</summary>
        public string LinkUrl { get; set; }
        /// <summary>A link's click: `link.open:&lt;url&gt;`, or `link.mention:&lt;message&gt;|&lt;n&gt;` for a chip.</summary>
        public string OpenCommand { get; set; }
        [JsonIgnore] public bool IsLink => OpenCommand != null;
        /// <summary>
        /// This part is a mention chip: `user` ("@name"), `role` ("@Role", @everyone; `MessageInfo.RoleMentions`) or `channel` (a discord.com/channels
        /// chip, `LinkInfo.Mention`); null = none. `MentionColor` = a role's "#rrggbb" when Discord colors it.
        /// </summary>
        public string Mention { get; set; }
        [JsonIgnore] public bool IsMention => Mention != null;
        [JsonIgnore] public bool IsRoleMention => Mention == "role";
        public string MentionColor { get; set; }

        /// <summary>Discord's formatting on this part (`Markdown.Stylize`; any kind of part: a run, an emoji, a link, a chip). `Text` stays the exact text.</summary>
        public TextStyle Style { get; set; }
        public bool Has(TextStyle s) => (Style & s) != 0;
        /// <summary>A heading's level, 1–3 (`#`, `##`, `###`); 0 = none.</summary>
        public int HeadingLevel { get; set; }
        /// <summary>A code block's language (```lang); null = none.</summary>
        public string CodeLanguage { get; set; }
        /// <summary>A list item's nesting, 1 = top level; 0 = no list.</summary>
        public int ListDepth { get; set; }
        /// <summary>On the first part of a list item only: what Discord draws before it, "•" or "3."; null elsewhere.</summary>
        public string ListMarker { get; set; }
        /// <summary>A spoiler's identity (message + its position): every part of one spoiler shares it; a click reveals them together (plugin state).</summary>
        public string SpoilerKey { get; set; }
        /// <summary>A Discord timestamp (`&lt;t:epoch[:style]&gt;`): its Unix seconds when known (raw text), null when only the rendered words are.</summary>
        public long? Epoch { get; set; }
        /// <summary>The timestamp's style letter (t, T, d, D, f, F, R); null = f.</summary>
        public string TimeFormat { get; set; }

        /// <summary>This part with another text, every mark kept (a cut at a format span's edge).</summary>
        internal TextPart With(string text) => new TextPart { Text = text, ImageUrl = ImageUrl, LinkUrl = LinkUrl, OpenCommand = OpenCommand, Mention = Mention, MentionColor = MentionColor,
            Style = Style, HeadingLevel = HeadingLevel, CodeLanguage = CodeLanguage, ListDepth = ListDepth, ListMarker = ListMarker, SpoilerKey = SpoilerKey, Epoch = Epoch, TimeFormat = TimeFormat };

        /// <summary>
        /// Marks each mention chip's text in `parts` (role or user; Linkify's rule: in reading order, each at or after the previous one; a text run is cut at its
        /// ends). A chip whose text is not found stays plain text.
        /// </summary>
        public static List<TextPart> Mentionify(List<TextPart> parts, IList<RoleMentionInfo> roles)
        {
            if (parts == null || roles == null || roles.Count == 0) return parts;
            var all = string.Concat(parts.Select(p => p.Text));
            var spans = new List<(int at, int end, string color, bool user)>(); var from = 0;
            foreach (var r in roles)
            {
                if (string.IsNullOrEmpty(r?.Text)) continue;
                var at = all.IndexOf(r.Text, from, StringComparison.Ordinal); if (at < 0) continue;
                spans.Add((at, at + r.Text.Length, string.IsNullOrEmpty(r.Color) ? null : r.Color, r.User)); from = at + r.Text.Length;
            }
            if (spans.Count == 0) return parts;
            var out_ = new List<TextPart>(); var pos = 0;
            foreach (var p in parts)
            {
                var len = p.Text?.Length ?? 0;
                if (p.IsEmoji || len == 0) { out_.Add(p); pos += len; continue; }
                var cut = pos;
                while (cut < pos + len)
                {
                    var inside = spans.FirstOrDefault(x => cut >= x.at && cut < x.end); var chip = inside.end > inside.at;
                    var next = chip ? inside.end : spans.Where(x => x.at > cut).Select(x => x.at).DefaultIfEmpty(pos + len).Min();
                    next = Math.Min(next, pos + len);
                    out_.Add(new TextPart { Text = p.Text.Substring(cut - pos, next - cut), LinkUrl = p.LinkUrl, OpenCommand = p.OpenCommand, Mention = chip ? (inside.user ? "user" : "role") : p.Mention, MentionColor = chip ? inside.color : p.MentionColor });
                    cut = next;
                }
                pos += len;
            }
            return out_;
        }

        /// <summary>
        /// Marks each link's text in `parts`: links in reading order, each found at or after the previous one (both readers append a link's shown
        /// text to the message text in place). A text run is cut at the link's ends; an emoji inside it carries the link too. A link whose text is
        /// not found stays unmarked.
        /// </summary>
        public static List<TextPart> Linkify(List<TextPart> parts, IList<LinkInfo> links, string messageId = null)
        {
            if (parts == null || links == null || links.Count == 0) return parts;
            var all = string.Concat(parts.Select(p => p.Text));
            var spans = new List<(int at, int end, string url, string cmd, bool chip)>(); var from = 0;
            foreach (var l in links)
            {
                var cmd = !string.IsNullOrEmpty(l?.Url) ? "link.open:" + l.Url : l?.Mention != null && messageId != null ? "link.mention:" + messageId + "|" + l.Mention : null;
                var chip = string.IsNullOrEmpty(l?.Url) && l?.Mention != null;   // a stored row's channel chip presses nothing, yet looks like one
                if (string.IsNullOrEmpty(l?.Text) || cmd == null && !chip) continue;
                var at = all.IndexOf(l.Text, from, StringComparison.Ordinal); if (at < 0) continue;
                spans.Add((at, at + l.Text.Length, l.Url, cmd, chip)); from = at + l.Text.Length;
            }
            if (spans.Count == 0) return parts;
            var out_ = new List<TextPart>(); var pos = 0;
            foreach (var p in parts)
            {
                var len = p.Text?.Length ?? 0;
                if (p.IsEmoji || len == 0) { var s = spans.FirstOrDefault(x => pos >= x.at && pos < x.end); out_.Add(new TextPart { Text = p.Text, ImageUrl = p.ImageUrl, LinkUrl = s.url, OpenCommand = s.cmd, Mention = s.chip ? "channel" : null }); pos += len; continue; }
                var cut = pos;
                while (cut < pos + len)
                {
                    var inside = spans.FirstOrDefault(x => cut >= x.at && cut < x.end);
                    var next = inside.end > inside.at ? inside.end : spans.Where(x => x.at > cut).Select(x => x.at).DefaultIfEmpty(pos + len).Min();
                    next = Math.Min(next, pos + len);
                    out_.Add(new TextPart { Text = p.Text.Substring(cut - pos, next - cut), LinkUrl = inside.url, OpenCommand = inside.cmd, Mention = inside.chip ? "channel" : null });
                    cut = next;
                }
                pos += len;
            }
            return out_;
        }
    }

    /// <summary>
    /// Emoji as Discord draws them. Standard emoji = Twemoji PNGs (the art Discord uses; Discord serves it as SVG under hashed names WPF cannot decode
    /// or derive), loaded from the Twemoji CDN on demand (owner) — WPF on .NET Framework draws color emoji fonts as white glyphs. Custom emoji =
    /// Discord's CDN by id (Discord's HTTP cache first, ImageConverter), the id from the one stored emoji with that name (none or several: text).
    /// </summary>
    public static class Emoji
    {
        public const string TwemojiBase = "https://cdn.jsdelivr.net/gh/jdecked/twemoji@17.0.0/assets/72x72/";
        public static string CustomUrl(string id, bool animated) => $"https://cdn.discordapp.com/emojis/{id}.webp?size=48" + (animated || IsAnimated(id) ? "&animated=true" : "");   // Discord's own address (its HTTP cache keys by path)

        private static readonly HashSet<string> AnimatedIds = new HashSet<string>();
        /// <summary>
        /// Custom emoji known to move, from focus-independent sources: `&lt;a:name:id&gt;` markup, the picker's `data-animated`, a reaction's
        /// `emoji.animated` in Discord's HTTP cache, the `emojis` table. Discord's own img src is the still variant (no `animated=true`) while its
        /// window is unfocused — always, for the off-screen web session and a parked app — so a src alone never says "still".
        /// </summary>
        public static void MarkAnimated(IEnumerable<string> ids) { lock (AnimatedIds) foreach (var id in ids) if (!string.IsNullOrEmpty(id)) AnimatedIds.Add(id); }
        public static bool IsAnimated(string id) { if (id == null) return false; lock (AnimatedIds) return AnimatedIds.Contains(id); }

        private static readonly Regex Custom = new Regex(@"^:([A-Za-z0-9_~\-]{2,32}):", RegexOptions.Compiled);
        private static readonly Regex CustomSrc = new Regex(@"^https://(?:cdn|media)\.discordapp\.(?:com|net)/emojis/(\d+)\.(\w+)(?:\?(.*))?$", RegexOptions.Compiled);

        /// <summary>A custom emoji image address (`…/emojis/&lt;id&gt;.webp?size=56[&amp;animated=true]`, `.gif` = animated) → its id; null otherwise.</summary>
        public static string CustomId(string src, out bool animated)
        {
            animated = false; var m = CustomSrc.Match(src ?? ""); if (!m.Success) return null;
            animated = m.Groups[2].Value == "gif" || m.Groups[3].Value.Split('&').Contains("animated=true") || IsAnimated(m.Groups[1].Value);
            return m.Groups[1].Value;
        }

        /// <summary>Text → runs and emoji. `custom(name)` = the URL of a custom emoji by its name (null: stays text).</summary>
        public static List<TextPart> Split(string text, Func<string, string> custom)
        {
            var parts = new List<TextPart>(); if (string.IsNullOrEmpty(text)) return parts;
            var run = new StringBuilder();
            void Flush() { if (run.Length > 0) { parts.Add(new TextPart { Text = run.ToString() }); run.Clear(); } }
            for (var i = 0; i < text.Length;)
            {
                if (text[i] == ':' && custom != null)
                {
                    var m = Custom.Match(text.Substring(i, Math.Min(36, text.Length - i)));
                    var url = m.Success ? custom(m.Groups[1].Value) : null;
                    if (url != null) { Flush(); parts.Add(new TextPart { Text = m.Value, ImageUrl = url }); i += m.Length; continue; }
                }
                var len = Sequence(text, i);
                if (len > 0) { Flush(); var seq = text.Substring(i, len); parts.Add(new TextPart { Text = seq, ImageUrl = TwemojiBase + FileName(seq) + ".png" }); i += len; continue; }
                run.Append(text[i]); i++;
            }
            Flush();
            return parts;
        }

        private static readonly Regex Markup = new Regex(@"<(a?):([A-Za-z0-9_~\-]{2,32}):(\d{15,21})>", RegexOptions.Compiled);
        /// <summary>
        /// Text as the message box holds it → runs and emoji: a server emoji is Discord's markup `&lt;:name:id&gt;` / `&lt;a:name:id&gt;` (its image by id;
        /// `Text` = the markup itself), standard emoji their characters. Concatenating every part's `Text` gives the input back.
        /// </summary>
        public static List<TextPart> SplitMarkup(string text)
        {
            var parts = new List<TextPart>(); if (string.IsNullOrEmpty(text)) return parts;
            var at = 0;
            foreach (Match m in Markup.Matches(text))
            {
                if (m.Index > at) parts.AddRange(Split(text.Substring(at, m.Index - at), null));
                parts.Add(new TextPart { Text = m.Value, ImageUrl = CustomUrl(m.Groups[3].Value, m.Groups[1].Value == "a") });
                at = m.Index + m.Length;
            }
            if (at < text.Length) parts.AddRange(Split(text.Substring(at), null));
            return parts;
        }

        /// <summary>
        /// A reaction's identity: a custom emoji = Discord's markup `&lt;:name:id&gt;` / `&lt;a:name:id&gt;` from its own image's id, a standard emoji its
        /// characters. A custom emoji whose image is not known yet stays its bare name (picked only where one tab / pill carries it).
        /// </summary>
        public static string Identity(string emoji, string imageUrl)
        {
            var id = CustomId(imageUrl, out var animated);
            return id == null || string.IsNullOrEmpty(emoji) ? emoji : "<" + (animated ? "a" : "") + ":" + emoji.Trim(':') + ":" + id + ">";
        }
        /// <summary>The id of an identity in markup form; null for characters or a bare name.</summary>
        public static string MarkupId(string key) { var m = Markup.Match(key ?? ""); return m.Success && m.Index == 0 && m.Length == key.Length ? m.Groups[3].Value : null; }
        private static bool BareName(string key) => Regex.IsMatch((key ?? "").Trim(':'), @"^[A-Za-z0-9_~\-]{2,32}$");
        /// <summary>
        /// The one tab (of Discord's Reactions modal) for an identity: by the custom emoji's id in the tab image's src, by characters for a standard
        /// emoji (U+FE0F ignored), a bare name only when exactly one custom tab has it; -1 when none or several (two custom emojis can share a name).
        /// `null` = the first tab, as the modal opens. Tabs: (characters, :code:, image src).
        /// </summary>
        public static int PickTab(IList<(string chars, string code, string src)> tabs, string key)
        {
            if (key == null) return tabs.Count > 0 ? 0 : -1;
            var id = MarkupId(key); string F(string s) => (s ?? "").Replace("️", "");
            var hits = Enumerable.Range(0, tabs.Count).Where(i =>
                id != null ? CustomId(tabs[i].src, out _) == id
                : BareName(key) ? CustomId(tabs[i].src, out _) != null && string.Equals((tabs[i].code ?? "").Trim(':'), key.Trim(':'), StringComparison.Ordinal)
                : F(tabs[i].chars).Length > 0 && F(tabs[i].chars) == F(key)).ToList();
            return hits.Count == 1 ? hits[0] : -1;
        }

        /// <summary>The same emoji as Discord writes it in different places: the character with or without U+FE0F, a :code: with or without colons.</summary>
        public static bool Same(string a, string b)
        {
            string K(string x) => (x ?? "").Replace("\uFE0F", "").Trim().Trim(':');
            return K(a).Length > 0 && string.Equals(K(a), K(b), StringComparison.OrdinalIgnoreCase);
        }

        /// <summary>A reaction's emoji (its characters, or a custom one's name with or without colons) → image URL, null when unknown.</summary>
        public static string ImageOf(string emoji, Func<string, string> custom)
        {
            if (string.IsNullOrEmpty(emoji)) return null;
            var name = emoji.Trim(':');
            if (custom != null && Regex.IsMatch(name, @"^[A-Za-z0-9_~\-]{2,32}$")) return custom(name);
            var parts = Split(emoji, null);
            return parts.Count == 1 && parts[0].IsEmoji ? parts[0].ImageUrl : null;
        }

        /// <summary>Twemoji's file name: code points in hex joined by '-', U+FE0F dropped unless the sequence has a ZWJ (twemoji's own rule).</summary>
        public static string FileName(string seq)
        {
            var s = seq.IndexOf('‍') < 0 ? seq.Replace("️", "") : seq;
            var cps = new List<string>();
            for (var i = 0; i < s.Length; i += char.IsSurrogatePair(s, i) ? 2 : 1) cps.Add(char.ConvertToUtf32(s, i).ToString("x"));
            return string.Join("-", cps);
        }

        /// <summary>Length (UTF-16 units) of the emoji sequence starting at `i`, 0 when none: keycaps, flag pairs, pictographs with variation
        /// selector / skin tone / tags, joined by ZWJ. A text-default symbol (©, ↔, ▸) counts only with U+FE0F after it.</summary>
        private static int Sequence(string t, int i)
        {
            int W(int at) => at < t.Length && char.IsSurrogatePair(t, at) ? 2 : 1;
            var c = SafeCp(t, i); if (c < 0) return 0;
            var j = i + W(i);
            if (c == '#' || c == '*' || c >= '0' && c <= '9')
            {
                if (SafeCp(t, j) == 0xFE0F) j++;
                return SafeCp(t, j) == 0x20E3 ? j + 1 - i : 0;
            }
            if (c >= 0x1F1E6 && c <= 0x1F1FF) { var d = SafeCp(t, j); return d >= 0x1F1E6 && d <= 0x1F1FF ? j + 2 - i : 0; }
            if (!Pictograph(c)) return 0;
            if (c < 0x1F000 && SafeCp(t, j) != 0xFE0F && !DefaultEmoji.Contains(c)) return 0;
            while (true)
            {
                var n = SafeCp(t, j);
                if (n == 0xFE0F || n == 0x20E3 || n >= 0x1F3FB && n <= 0x1F3FF || n >= 0xE0020 && n <= 0xE007F) { j += W(j); continue; }
                if (n == 0x200D && Pictograph(SafeCp(t, j + 1))) { j += 1; j += W(j); continue; }
                return j - i;
            }
        }
        private static int SafeCp(string t, int at) { try { return at < t.Length && !char.IsLowSurrogate(t[at]) ? char.ConvertToUtf32(t, at) : -1; } catch { return -1; } }
        private static bool Pictograph(int c) =>
            c >= 0x1F000 && c <= 0x1FAFF && !(c >= 0x1F3FB && c <= 0x1F3FF) || c >= 0x2190 && c <= 0x21FF || c >= 0x2300 && c <= 0x23FF || c >= 0x2460 && c <= 0x27BF
            || c >= 0x2900 && c <= 0x297F || c >= 0x2B00 && c <= 0x2BFF || c == 0x203C || c == 0x2049 || c == 0x2122 || c == 0x2139 || c == 0x3030 || c == 0x303D
            || c == 0x3297 || c == 0x3299 || c == 0xA9 || c == 0xAE;
        /// <summary>Symbols below U+1F000 that are emoji without U+FE0F (Unicode Emoji_Presentation).</summary>
        private static readonly HashSet<int> DefaultEmoji = new HashSet<int>(new[]
        {
            0x231A, 0x231B, 0x23E9, 0x23EA, 0x23EB, 0x23EC, 0x23F0, 0x23F3, 0x25FD, 0x25FE, 0x2614, 0x2615, 0x267F, 0x2693, 0x26A1, 0x26AA, 0x26AB,
            0x26BD, 0x26BE, 0x26C4, 0x26C5, 0x26CE, 0x26D4, 0x26EA, 0x26F2, 0x26F3, 0x26F5, 0x26FA, 0x26FD, 0x2705, 0x270A, 0x270B, 0x2728, 0x274C,
            0x274E, 0x2753, 0x2754, 0x2755, 0x2757, 0x2795, 0x2796, 0x2797, 0x27B0, 0x27BF, 0x2B1B, 0x2B1C, 0x2B50, 0x2B55,
        }.Concat(Enumerable.Range(0x2648, 12)));
    }
}

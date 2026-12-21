using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;

namespace DiscordBridge
{
    /// <summary>
    /// Discord's Markdown, the one tokenizer for raw text (ComposeBox while typing, a message as Discord's HTTP cache holds it) and the one place
    /// format spans become part styles (`Stylize`, also for the readers' spans). Rules as Discord's composer and messages apply them: ``` blocks
    /// (an optional language right after the fence), `code`, at a line's start `&gt; ` / `&gt;&gt;&gt; ` quotes, `#`–`###` headings, `-# ` subtext,
    /// `- ` / `* ` / `1. ` list items (two spaces of indent per level); inline `**bold**`, `*italic*` / `_italic_`, `__underline__`, `~~strike~~`,
    /// `||spoiler||`, `\` escapes, `&lt;t:epoch[:style]&gt;` timestamps. Mentions, custom emoji and links are opaque (an underscore in them is no italic).
    /// </summary>
    public static partial class Markdown
    {
        private static readonly Regex Fence = new Regex(@"\G([A-Za-z0-9_+\-#.]+)\n", RegexOptions.Compiled);
        private static readonly Regex HeadingRx = new Regex(@"\G(#{1,3}) (?=\S)", RegexOptions.Compiled);
        private static readonly Regex SubtextRx = new Regex(@"\G-# (?=\S)", RegexOptions.Compiled);
        private static readonly Regex ListRx = new Regex(@"\G( *)(?:([-*])|(\d{1,9})\.) (?=\S)", RegexOptions.Compiled);
        private static readonly Regex TimeRx = new Regex(@"\G<t:(-?\d{1,13})(?::([tTdDfFR]))?>", RegexOptions.Compiled);
        private static readonly Regex OpaqueRx = new Regex(@"\G(?:<a?:[A-Za-z0-9_~\-]{2,32}:\d{15,21}>|<(?:@[!&]?|#)\d{15,21}>|<?https?://[^\s<>]+)", RegexOptions.Compiled);

        /// <summary>Raw Markdown → format spans over it, markers included (`mark`), ordered by start (the longer first).</summary>
        public static List<FormatSpan> Parse(string text)
        {
            var spans = new List<FormatSpan>(); if (string.IsNullOrEmpty(text)) return spans;
            var mark = new bool[text.Length]; var quoteFrom = -1; var at = 0;
            void Mark(int a, int n) { spans.Add(new FormatSpan { At = a, Length = n, Kind = "mark" }); for (var k = a; k < a + n; k++) mark[k] = true; }
            var segments = new List<(int a, int b)>();
            while (at < text.Length)
            {
                // a code block first: nothing inside it is Markdown
                var open = text.IndexOf("```", at, StringComparison.Ordinal);
                var close = open < 0 ? -1 : text.IndexOf("```", open + 3, StringComparison.Ordinal);
                if (close < 0) { segments.Add((at, text.Length)); break; }
                if (open > at) segments.Add((at, open));
                var body = open + 3; string lang = null;
                var m = Fence.Match(text, body);
                if (m.Success && body + m.Length < close) { lang = m.Groups[1].Value; body += m.Length; }
                else if (body < close && text[body] == '\n') body++;
                Mark(open, body - open);
                var end = close > body && text[close - 1] == '\n' ? close - 1 : close;   // the line break before the closing fence is the fence's, as Discord draws it
                spans.Add(new FormatSpan { At = body, Length = end - body, Kind = "pre", Lang = lang });
                Mark(end, close + 3 - end);
                at = close + 3;
            }
            foreach (var (a, b) in segments) Blocks(text, a, b, spans, Mark, ref quoteFrom);
            foreach (var (a, b) in segments) Inline(text, a, b, spans, mark, Mark);
            if (quoteFrom >= 0 && quoteFrom < text.Length) spans.Add(new FormatSpan { At = quoteFrom, Length = text.Length - quoteFrom, Kind = "quote" });
            return spans.Where(s => s.Length > 0).OrderBy(s => s.At).ThenByDescending(s => s.Length).ToList();
        }

        /// <summary>Line-start rules over [a, b): quotes, headings, subtext, list items (an ordered item counts on from the one before it, as Discord numbers them).</summary>
        private static void Blocks(string t, int a, int b, List<FormatSpan> spans, Action<int, int> mark, ref int quoteFrom)
        {
            var prevDepth = 0; var prevNumber = 0;
            for (var ls = a; ls < b;)
            {
                var nl = t.IndexOf('\n', ls); var le = nl < 0 || nl >= b ? b : nl; var withBreak = le < b ? le + 1 : le;
                if (ls == 0 || t[ls - 1] == '\n')
                {
                    var p = ls;
                    if (quoteFrom < 0 && string.CompareOrdinal(t, p, ">>> ", 0, 4) == 0) { mark(p, 4); quoteFrom = p + 4; p += 4; }
                    else if (quoteFrom < 0 && string.CompareOrdinal(t, p, "> ", 0, 2) == 0) { mark(p, 2); spans.Add(new FormatSpan { At = p + 2, Length = withBreak - p - 2, Kind = "quote" }); p += 2; }
                    Match m;
                    var listed = false;
                    if ((m = HeadingRx.Match(t, p)).Success && p + m.Length <= le) { mark(p, m.Length); spans.Add(new FormatSpan { At = p + m.Length, Length = le - p - m.Length, Kind = "h", N = m.Groups[1].Length }); }
                    else if ((m = SubtextRx.Match(t, p)).Success && p + m.Length <= le) { mark(p, m.Length); spans.Add(new FormatSpan { At = p + m.Length, Length = le - p - m.Length, Kind = "sub" }); }
                    else if ((m = ListRx.Match(t, p)).Success && p + m.Length <= le)
                    {
                        var depth = 1 + m.Groups[1].Length / 2; var n = 0;
                        if (m.Groups[3].Success) n = prevNumber > 0 && prevDepth == depth ? prevNumber + 1 : int.Parse(m.Groups[3].Value);
                        mark(p, m.Length); spans.Add(new FormatSpan { At = p + m.Length, Length = le - p - m.Length, Kind = "li", N = n, Depth = depth });
                        prevDepth = depth; prevNumber = n; listed = true;
                    }
                    if (!listed) { prevDepth = 0; prevNumber = 0; }
                }
                ls = withBreak; if (ls == le) break;
            }
        }

        private const string Escapable = @"\*_~|`>#-<:[]().";
        private static readonly string[] Delims = { "**", "__", "~~", "||", "*", "_" };
        private static string KindOf(string d) => d == "**" ? "b" : d == "__" ? "u" : d == "~~" ? "s" : d == "||" ? "spoiler" : "i";

        /// <summary>Inline rules over [a, b), skipping the line markers found before; nested emphasis recurses into the content.</summary>
        private static void Inline(string t, int a, int b, List<FormatSpan> spans, bool[] marked, Action<int, int> mark)
        {
            for (var i = a; i < b;)
            {
                if (marked[i]) { i++; continue; }
                var c = t[i];
                if (c == '\\' && i + 1 < b && Escapable.IndexOf(t[i + 1]) >= 0) { mark(i, 1); i += 2; continue; }
                if (c == '`')
                {
                    var k = 1; while (i + k < b && t[i + k] == '`') k++;
                    var j = i + k; var fence = new string('`', k);
                    while ((j = t.IndexOf(fence, j, StringComparison.Ordinal)) >= 0 && j < b && j + k < b && t[j + k] == '`') j += k + 1;
                    if (j < 0 || j + k > b || j == i + k) { i += k; continue; }
                    mark(i, k); spans.Add(new FormatSpan { At = i + k, Length = j - i - k, Kind = "code" }); mark(j, k);
                    i = j + k; continue;
                }
                Match m;
                if (c == '<' && (m = TimeRx.Match(t, i)).Success && i + m.Length <= b)
                {
                    long.TryParse(m.Groups[1].Value, out var epoch);
                    spans.Add(new FormatSpan { At = i, Length = m.Length, Kind = "time", Epoch = epoch, Format = m.Groups[2].Success ? m.Groups[2].Value : null });
                    i += m.Length; continue;
                }
                if ((c == '<' || c == 'h') && (m = OpaqueRx.Match(t, i)).Success && (c == '<' || i == 0 || !char.IsLetterOrDigit(t[i - 1]))) { i += m.Length; continue; }
                var done = false;
                foreach (var d in Delims)
                {
                    if (string.CompareOrdinal(t, i, d, 0, d.Length) != 0) continue;
                    if (d.Length == 1 && i + 1 < b && t[i + 1] == d[0]) continue;   // a lone * / _ beside another is no italic marker
                    if (d == "_" && i > 0 && char.IsLetterOrDigit(t[i - 1])) continue;
                    var j = Close(t, d, i + d.Length, b, marked); if (j < 0) continue;
                    mark(i, d.Length); spans.Add(new FormatSpan { At = i + d.Length, Length = j - i - d.Length, Kind = KindOf(d) });
                    Inline(t, i + d.Length, j, spans, marked, mark);
                    mark(j, d.Length); i = j + d.Length; done = true; break;
                }
                if (!done) i++;
            }
        }

        /// <summary>The closing delimiter for content starting at `c`: non-empty content; `**` / `__` / `*` not followed by the same character
        /// (`***x***` = bold over italic); `*` content neither starts nor ends with a space and skips `**` pairs; `_` not followed by a letter.</summary>
        private static int Close(string t, string d, int c, int b, bool[] marked)
        {
            var single = d.Length == 1;
            if (c >= b || single && char.IsWhiteSpace(t[c])) return -1;
            for (var j = c + 1; j + d.Length <= b; j++)
            {
                if (t[j - 1] == '\\') continue;
                if (marked[j]) continue;
                if (string.CompareOrdinal(t, j, d, 0, d.Length) != 0) continue;
                var after = j + d.Length < b ? t[j + d.Length] : '\0';
                if (d == "**" || d == "__") { if (after == d[0]) continue; return j; }
                if (single)
                {
                    if (after == d[0]) { j++; continue; }   // a ** pair inside the italic
                    if (d == "*" && char.IsWhiteSpace(t[j - 1])) continue;
                    if (d == "_" && char.IsLetterOrDigit(after)) continue;
                    return j;
                }
                return j;
            }
            return -1;
        }

        /// <summary>
        /// Puts format spans on parts (whose texts concatenate to the text the spans index): runs are cut at span edges, an emoji takes the spans
        /// around its start. `key` names the message for spoiler identities. A zero-length spoiler (Discord Desktop keeps a hidden spoiler's
        /// text out of UIA and IA2) becomes an empty spoiler part at its place: the renderer draws it hidden. Parts and spans are left unchanged;
        /// new parts come back.
        /// </summary>
        public static List<TextPart> Stylize(List<TextPart> parts, IList<FormatSpan> spans, string key = null)
        {
            if (parts == null || spans == null || spans.Count == 0) return parts;
            var live = spans.Where(s => s != null && s.Length > 0).ToList();
            var hidden = spans.Where(s => s != null && s.Length == 0 && s.Kind == "spoiler").OrderBy(s => s.At).ToList();
            if (live.Count == 0 && hidden.Count == 0) return parts;
            var cuts = live.Concat(hidden).SelectMany(s => new[] { s.At, s.End }).Distinct().OrderBy(x => x).ToList();
            var spoilers = live.Concat(hidden).Where(s => s.Kind == "spoiler").OrderBy(s => s.At).ThenBy(s => s.Length).ToList();
            var out_ = new List<TextPart>(); var pos = 0;
            foreach (var p in parts)
            {
                var len = p.Text?.Length ?? 0;
                if (p.IsEmoji || len == 0) { out_.Add(Apply(p.With(p.Text), pos, live, spoilers, key)); pos += len; continue; }
                var cut = pos;
                while (cut < pos + len)
                {
                    var next = cuts.FirstOrDefault(x => x > cut && x < pos + len); if (next == 0) next = pos + len;
                    out_.Add(Apply(p.With(p.Text.Substring(cut - pos, next - cut)), cut, live, spoilers, key));
                    cut = next;
                }
                pos += len;
            }
            // each hidden spoiler before the first part starting at or after its place
            foreach (var h in hidden)
            {
                int at = 0, k = 0;
                for (; k < out_.Count && at < h.At; k++) at += out_[k].Text?.Length ?? 0;
                var empty = Apply(new TextPart { Text = "" }, h.At, live, spoilers, key);
                empty.Style |= TextStyle.Spoiler; empty.SpoilerKey = (key ?? "") + "|" + spoilers.IndexOf(h);
                out_.Insert(k, empty);
            }
            return out_;
        }

        private static TextPart Apply(TextPart q, int at, List<FormatSpan> spans, List<FormatSpan> spoilers, string key)
        {
            FormatSpan item = null;
            foreach (var s in spans)
            {
                if (at < s.At || at >= s.End) continue;
                switch (s.Kind)
                {
                    case "b": q.Style |= TextStyle.Bold; break;
                    case "i": q.Style |= TextStyle.Italic; break;
                    case "u": q.Style |= TextStyle.Underline; break;
                    case "s": q.Style |= TextStyle.Strike; break;
                    case "code": q.Style |= TextStyle.Code; break;
                    case "pre": q.Style |= TextStyle.CodeBlock; q.CodeLanguage = s.Lang; break;
                    case "quote": q.Style |= TextStyle.Quote; break;
                    case "h": q.Style |= TextStyle.Heading; q.HeadingLevel = s.N; break;
                    case "sub": q.Style |= TextStyle.Subtext; break;
                    case "li": if (item == null || s.Depth > item.Depth) item = s; break;
                    case "spoiler": q.Style |= TextStyle.Spoiler; q.SpoilerKey = (key ?? "") + "|" + spoilers.IndexOf(s); break;
                    case "time": q.Style |= TextStyle.Timestamp; q.Epoch = s.Epoch; q.TimeFormat = s.Format; break;
                    case "mark": q.Style |= TextStyle.Marker; break;
                }
            }
            if (item != null)
            {
                q.Style |= TextStyle.ListItem; q.ListDepth = Math.Max(1, item.Depth);
                q.ListMarker = at == item.At ? (item.N > 0 ? item.N + "." : "•") : null;
            }
            return q;
        }

        /// <summary>A timestamp as Discord shows it, local time and the current culture's patterns: t 3:00 PM, T 3:00:00 PM, d 10/31/2026, D October 31, 2026,
        /// f (default) October 31, 2026 3:00 PM, F Saturday, October 31, 2026 3:00 PM; R (relative) shows f — "in 2 hours" is Discord's wording, not ours.</summary>
        public static string TimeText(long epoch, string format, System.Globalization.CultureInfo culture = null)
        {
            var c = culture ?? System.Globalization.CultureInfo.CurrentCulture;
            DateTime when;
            try { when = DateTimeOffset.FromUnixTimeSeconds(epoch).LocalDateTime; } catch (ArgumentOutOfRangeException) { return null; }
            var longDate = c.DateTimeFormat.LongDatePattern;
            var noWeekday = Regex.Replace(longDate, @"dddd[,\s]*", "").Trim().Trim(',').Trim();
            switch (format)
            {
                case "t": return when.ToString("t", c);
                case "T": return when.ToString("T", c);
                case "d": return when.ToString("d", c);
                case "D": return when.ToString(noWeekday, c);
                case "F": return when.ToString(longDate, c) + " " + when.ToString("t", c);
                default: return when.ToString(noWeekday, c) + " " + when.ToString("t", c);
            }
        }
    }
}

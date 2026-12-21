using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;

namespace DiscordBridge
{
    /// <summary>
    /// The way back: a read message (its text and `Formats`) as the Markdown Discord's box would hold (`Serialize`, one canonical marker per style),
    /// raw Markdown as Discord shows it (`Visible`), and the comparable form of both (`Shape`): what an edit's confirmation and the round trip test.
    /// </summary>
    public static partial class Markdown
    {
        /// <summary>Raw Markdown as Discord draws it: the markers gone, the spans over what is left.</summary>
        public static (string text, List<FormatSpan> formats) Visible(string raw)
        {
            raw = raw ?? ""; var spans = Parse(raw);
            var marked = new bool[raw.Length];
            foreach (var s in spans.Where(x => x.Kind == "mark")) for (var k = s.At; k < s.End; k++) marked[k] = true;
            var map = new int[raw.Length + 1]; var sb = new StringBuilder();
            for (var i = 0; i < raw.Length; i++) { map[i] = sb.Length; if (!marked[i]) sb.Append(raw[i]); }
            map[raw.Length] = sb.Length;
            var formats = spans.Where(s => s.Kind != "mark").Select(s => new FormatSpan { At = map[s.At], Length = map[s.End] - map[s.At], Kind = s.Kind, N = s.N, Depth = s.Depth, Lang = s.Lang, Epoch = s.Epoch, Format = s.Format })
                .Where(s => s.Length > 0).ToList();
            return (sb.ToString(), formats);
        }

        /// <summary>
        /// What a reader and the tokenizer agree on, whitespace aside (a reader's block ends and Markdown's line breaks differ in where the newline
        /// falls): the text with whitespace runs as one space, and each span as kind (+ level / number / depth / language) and the words it covers —
        /// a quote per line, a list item its first line (a nested list is its own item). Raw text (marker spans present) is taken through `Visible`.
        /// </summary>
        public static string Shape(string text, IList<FormatSpan> formats)
        {
            if (formats != null && formats.Any(s => s.Kind == "mark")) { var v = Visible(text); text = v.text; formats = v.formats; }
            text = text ?? "";
            string W(string s) => Regex.Replace(s, @"\s+", " ").Trim();
            var items = new List<string>();
            foreach (var s in (formats ?? new List<FormatSpan>()).Where(s => s.Length > 0 && s.End <= text.Length).OrderBy(s => s.At).ThenByDescending(s => s.Length).ThenBy(s => s.Kind, StringComparer.Ordinal))
            {
                var covered = text.Substring(s.At, s.Length);
                var head = s.Kind + (s.Kind == "h" || s.Kind == "li" ? s.N.ToString() : "") + (s.Kind == "li" ? "/" + Math.Max(1, s.Depth) : "") + (s.Kind == "pre" ? "(" + s.Lang + ")" : "");
                if (s.Kind == "quote") items.AddRange(covered.Split('\n').Select(W).Where(l => l.Length > 0).Select(l => head + ":" + l));
                else if (s.Kind == "li") items.Add(head + ":" + W(covered.Split('\n')[0]));
                else if (s.Kind != "time") items.Add(head + ":" + W(covered));
            }
            return W(text) + "\u0001" + string.Join("\u0002", items.Distinct());
        }
        public static string Shape(MessageInfo m) => Shape(m?.Text, m?.Formats);
        /// <summary>Typed Markdown and a read message show the same: text and formatting (`Shape`).</summary>
        public static bool Same(string typed, MessageInfo read) => read != null && Shape(typed, Parse(typed ?? "")) == Shape(read);
        /// <summary>
        /// The same words, whitespace and formatting aside (Discord Desktop's read lacks underline and subtext); a spoiler Discord keeps hidden
        /// may be missing from the read (its text is not exposed there).
        /// </summary>
        /// <summary>
        /// A read row is what was typed: the same words, or a lone link Discord shows as its embed alone (a GIF link: no text on either tier,
        /// live, one embed). Only a whole message that is one http(s) link counts.
        /// </summary>
        public static bool SentAs(string typed, MessageInfo read)
        {
            if (read == null) return false;
            if (SameText(typed, read.Text)) return true;
            var t = (typed ?? "").Trim();
            return string.IsNullOrWhiteSpace(read.Text) && (read.Embeds?.Count > 0 || read.EmbedsShown > 0)
                && t.Length > 0 && !t.Any(char.IsWhiteSpace) && Uri.TryCreate(t, UriKind.Absolute, out var u) && (u.Scheme == "https" || u.Scheme == "http");
        }

        public static bool SameText(string typed, string read)
        {
            string W(string s) => Regex.Replace(s ?? "", @"\s+", " ").Trim();
            var v = Visible(typed); var r = W(read);
            if (W(v.text) == r) return true;
            var sb = new StringBuilder(v.text);
            foreach (var s in v.formats.Where(x => x.Kind == "spoiler").OrderByDescending(x => x.At)) sb.Remove(s.At, s.Length);
            return W(sb.ToString()) == r;
        }

        /// <summary>
        /// What a read lacks that the message's raw Markdown holds (Discord's HTTP cache `content`, or another read's spoilers): a timestamp's
        /// epoch (Discord renders only its words) and a hidden spoiler's text (a zero-length span: Discord Desktop exposes none). Each by position,
        /// only when the counts agree; never anything else. True when the row changed.
        /// </summary>
        public static bool FromContent(MessageInfo m, string raw, IList<string> spoilerTexts = null)
        {
            if (m?.Formats == null || m.Formats.Count == 0) return false;
            var times = m.Formats.Where(s => s.Kind == "time").OrderBy(s => s.At).ToList();
            var spoilers = m.Formats.Where(s => s.Kind == "spoiler").OrderBy(s => s.At).ThenBy(s => s.Length).ToList();
            var needTime = times.Any(s => s.Epoch == null); var needSpoiler = spoilers.Any(s => s.Length == 0);
            if (!needTime && !needSpoiler) return false;
            var changed = false;
            List<FormatSpan> rawSpans = null; string visible = null;
            if (raw != null) { rawSpans = Parse(raw); var v = Visible(raw); visible = v.text; spoilerTexts = spoilerTexts ?? v.formats.Where(s => s.Kind == "spoiler").OrderBy(s => s.At).Select(s => v.text.Substring(s.At, s.Length)).ToList(); }
            if (needTime && rawSpans != null)
            {
                var rawTimes = rawSpans.Where(s => s.Kind == "time").OrderBy(s => s.At).ToList();
                if (rawTimes.Count == times.Count)
                    for (var i = 0; i < times.Count; i++) if (times[i].Epoch == null) { times[i].Epoch = rawTimes[i].Epoch; times[i].Format = rawTimes[i].Format; changed = true; }
            }
            if (needSpoiler && spoilerTexts != null && spoilerTexts.Count == spoilers.Count)
            {
                var text = m.Text ?? "";
                for (var i = spoilers.Count - 1; i >= 0; i--)
                {
                    var s = spoilers[i]; var add = spoilerTexts[i] ?? ""; if (s.Length != 0 || add.Length == 0) continue;
                    foreach (var o in m.Formats) if (!ReferenceEquals(o, s)) { if (o.At >= s.At && !(o.At == s.At && o.Length == 0 && o.Kind != "spoiler")) o.At += add.Length; else if (o.End > s.At) o.Length += add.Length; }
                    text = text.Insert(s.At, add); s.Length = add.Length; changed = true;
                }
                m.Text = text;
            }
            return changed;
        }

        /// <summary>A read's spoiler texts in order (another read of the message that exposes them: the web session's, the store's); null where one is hidden.</summary>
        public static List<string> SpoilersOf(MessageInfo m) =>
            m?.Formats == null ? null : m.Formats.Where(s => s.Kind == "spoiler").OrderBy(s => s.At).ThenBy(s => s.Length).Select(s => s.Length == 0 ? null : m.Text.Substring(s.At, s.Length)).ToList();

        /// <summary>
        /// `m`'s hidden spoilers from another read of the same message that shows some (the store's, the shown row: Discord Desktop hides a revealed
        /// spoiler again once the row re-renders), each by position, only when both read the same text around the spoilers. True when `m` changed.
        /// </summary>
        public static bool SpoilersFrom(MessageInfo m, MessageInfo from)
        {
            if (m?.Formats == null || from?.Formats == null || ReferenceEquals(m, from) || !m.Formats.Any(s => s.Kind == "spoiler" && s.Length == 0)) return false;
            return Around(m) == Around(from) && FromContent(m, null, SpoilersOf(from));
        }
        private static string Around(MessageInfo m)
        {
            var sb = new StringBuilder(m.Text ?? "");
            foreach (var s in m.Formats.Where(x => x.Kind == "spoiler").OrderByDescending(x => x.At)) if (s.At <= sb.Length) sb.Remove(s.At, Math.Min(s.Length, sb.Length - s.At));
            return sb.ToString();
        }

        /// <summary>
        /// A read message as the Markdown Discord's box holds: one canonical marker per style (`**`, `*`, `__`, `~~`, `||`, a backtick run longer
        /// than any inside, ``` + language, `&gt; ` on each quoted line, `#`s, `-# `, `- ` / `n. ` with two spaces of indent per level) and a timestamp
        /// with a known epoch as `&lt;t:epoch[:style]&gt;`. Raw text (marker spans present) comes back as it is. Plain text is escaped only when it would
        /// otherwise read as Markdown (`Shape` of the result differs): then every `\ * _ ~ | `` ` outside code and line-start `&gt; # - n.` take a backslash.
        /// </summary>
        public static string Serialize(string text, IList<FormatSpan> formats)
        {
            text = text ?? "";
            if (formats == null || formats.Count == 0) { var bare = Build(text, new List<FormatSpan>(), false); return Shape(bare, Parse(bare)) == Shape(text, null) ? bare : Build(text, new List<FormatSpan>(), true); }
            if (formats.Any(s => s.Kind == "mark")) return text;
            var spans = formats.Where(s => s.Length > 0 && s.End <= text.Length).ToList();
            var plain = Build(text, spans, false);
            return Shape(plain, Parse(plain)) == Shape(text, spans) ? plain : Build(text, spans, true);
        }

        private static readonly Dictionary<string, string> Pair = new Dictionary<string, string> { ["b"] = "**", ["i"] = "*", ["u"] = "__", ["s"] = "~~", ["spoiler"] = "||" };

        private static string Build(string text, List<FormatSpan> spans, bool escape)
        {
            var open = new List<string>[text.Length + 1]; var close = new List<string>[text.Length + 1];
            for (var i = 0; i <= text.Length; i++) { open[i] = new List<string>(); close[i] = new List<string>(); }
            var code = new bool[text.Length]; var replaced = new string[text.Length]; var skip = new bool[text.Length];
            var lineStart = new List<(int at, string prefix)>();
            // outer spans open first and close last: by start, longer first
            foreach (var s in spans.OrderBy(s => s.At).ThenByDescending(s => s.Length).ThenBy(s => s.Kind, StringComparer.Ordinal))
            {
                var covered = text.Substring(s.At, s.Length);
                switch (s.Kind)
                {
                    case "pre":
                        open[s.At].Add("```" + (s.Lang ?? "") + "\n"); close[s.End].Insert(0, "\n```");
                        for (var k = s.At; k < s.End; k++) code[k] = true; break;
                    case "code":
                        var run = Regex.Matches(covered, "`+").Cast<Match>().Select(m => m.Length).DefaultIfEmpty(0).Max(); var fence = new string('`', run + 1);
                        var pad = covered.StartsWith("`") || covered.EndsWith("`") ? " " : "";
                        open[s.At].Add(fence + pad); close[s.End].Insert(0, pad + fence);
                        for (var k = s.At; k < s.End; k++) code[k] = true; break;
                    case "time":
                        if (s.Epoch is long e) { replaced[s.At] = "<t:" + e + (s.Format != null ? ":" + s.Format : "") + ">"; for (var k = s.At + 1; k < s.End; k++) skip[k] = true; }
                        break;
                    case "h": lineStart.Add((s.At, new string('#', Math.Max(1, Math.Min(3, s.N))) + " ")); break;
                    case "sub": lineStart.Add((s.At, "-# ")); break;
                    case "li": lineStart.Add((s.At, new string(' ', 2 * (Math.Max(1, s.Depth) - 1)) + (s.N > 0 ? s.N + ". " : "- "))); break;
                    case "quote":
                        lineStart.Add((s.At, "> "));
                        for (var k = s.At; k < s.End - 1; k++) if (text[k] == '\n') lineStart.Add((k + 1, "> "));
                        break;
                    default:
                        if (Pair.TryGetValue(s.Kind, out var mk)) { open[s.At].Add(mk); close[s.End].Insert(0, mk); }
                        break;
                }
            }
            // a quote's marker goes before a heading's or an item's on the same line
            var prefixes = lineStart.GroupBy(x => x.at).ToDictionary(g => g.Key, g => string.Concat(g.OrderBy(x => x.prefix.StartsWith(">") ? 0 : 1).Select(x => x.prefix)));
            var sb = new StringBuilder();
            for (var i = 0; i <= text.Length; i++)
            {
                foreach (var c in close[i]) sb.Append(c);
                if (i == text.Length) break;
                if (prefixes.TryGetValue(i, out var p)) { if (sb.Length > 0 && sb[sb.Length - 1] != '\n') sb.Append('\n'); sb.Append(p); }
                foreach (var o in open[i]) sb.Append(o);
                if (skip[i]) continue;
                if (replaced[i] != null) { sb.Append(replaced[i]); continue; }
                var ch = text[i];
                var atLine = sb.Length == 0 || sb[sb.Length - 1] == '\n';
                if (escape && !code[i] && (@"\*_~|`".IndexOf(ch) >= 0 || atLine && (ch == '>' || ch == '#' || ch == '-')
                                           || ch == '.' && i + 1 < text.Length && text[i + 1] == ' ' && LineDigits(sb)))
                    sb.Append('\\');
                sb.Append(ch);
            }
            return sb.ToString();
        }
        /// <summary>The line so far is only digits (an ordered item's number follows a "." there).</summary>
        private static bool LineDigits(StringBuilder sb)
        {
            var k = sb.Length - 1; var n = 0;
            while (k >= 0 && char.IsDigit(sb[k])) { k--; n++; }
            return n > 0 && (k < 0 || sb[k] == '\n');
        }
    }
}

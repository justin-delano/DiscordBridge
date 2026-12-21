using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;

namespace DiscordBridge
{
    /// <summary>
    /// Discord's formatting from a row's IA2 subtree (`message-content-&lt;mid&gt;`): IA2 names each element's tag, which UIA does not — the web
    /// reader's rules (Scripts `textOf`) over the same DOM: strong/em/u/s/del, inline `code`, `pre` (language = the code's class token without a
    /// module hash), `blockquote`, h1–h3, `small`, ul/ol &gt; li, `spoilerContent_` (a `hidden_` one holds no text: a zero-length span marks it), a
    /// `timestamp` element holding words (no `time`) = a &lt;t:…&gt; timestamp. The spans are laid onto the UIA text (`OnText`), never the
    /// other way round. **spike**: no formatted row was read live through IA2 yet.
    /// </summary>
    internal static class RowText
    {
        /// <summary>A row's text without surrounding whitespace, except the space before a hidden spoiler at its end ("and ||x||": that space
        /// stays, the spoiler's text goes after it once known); `lead` = what the start lost.</summary>
        internal static (int lead, string text) Trimmed(string s, IEnumerable<FormatSpan> spans)
        {
            var lead = s.Length - s.TrimStart().Length;
            var end = Math.Max(s.TrimEnd().Length, Math.Min(s.Length, spans.Where(x => x.Length == 0 && x.Kind == "spoiler").Select(x => x.At).DefaultIfEmpty(0).Max()));
            return (lead, end <= lead ? "" : s.Substring(lead, end - lead));
        }

        /// <summary>The content's text as IA2 shows it and its spans (offsets into that text).</summary>
        public static (string text, List<FormatSpan> formats) Of(IaNode content)
        {
            var sb = new StringBuilder(); var spans = new List<FormatSpan>(); var depth = 0; var underline = 0;
            void Span(string kind, Action body, int n = 0, int d = 0, string lang = null)
            {
                var at = sb.Length; body();
                if (sb.Length > at) spans.Add(new FormatSpan { At = at, Length = sb.Length - at, Kind = kind, N = n, Depth = d, Lang = lang });
            }
            void Walk(IaNode n) { foreach (var k in n.Kids) One(k); }
            void One(IaNode k)
            {
                var tag = k.Attr("tag");
                if (k.Role == Ia2.RoleText)
                {   // an underlined run (`text-underline`, read from its text style: Chromium keeps no <u> element); next to another, one span
                    var at = sb.Length; sb.Append(k.Name ?? "");
                    if (k.Attr("text-underline") == "1" && underline == 0 && sb.Length > at)
                    {
                        var prev = spans.LastOrDefault(s => s.Kind == "u" && s.End == at);
                        if (prev != null) prev.Length += sb.Length - at; else spans.Add(new FormatSpan { At = at, Length = sb.Length - at, Kind = "u" });
                    }
                    return;
                }
                if (k.Has("hiddenVisually_") || tag == "time") return;
                if (k.Has("timestamp")) { if (!k.Desc().Any(x => x.Attr("tag") == "time")) Span("time", () => Walk(k)); return; }
                if (k.Has("spoilerContent_") && k.Has("hidden_")) { spans.Add(new FormatSpan { At = sb.Length, Length = 0, Kind = "spoiler" }); return; }
                if (k.Has("channelMention")) { sb.Append(MentionText(k)); return; }
                if (k.Role == Ia2.RoleGraphic) { sb.Append(k.Name ?? ""); return; }
                switch (tag)
                {
                    case "strong": Span("b", () => Walk(k)); return;
                    case "em": Span("i", () => Walk(k)); return;
                    case "u": underline++; Span("u", () => Walk(k)); underline--; return;
                    case "s": case "del": Span("s", () => Walk(k)); return;
                    case "code": Span("code", () => Walk(k)); return;
                    case "blockquote": Span("quote", () => Walk(k)); return;
                    case "small": Span("sub", () => Walk(k)); return;
                    case "h1": case "h2": case "h3": Span("h", () => Walk(k), tag[1] - '0'); return;
                    case "ul": case "ol": depth++; Walk(k); depth--; return;
                    case "pre":
                        var code = k.Kids.FirstOrDefault(x => x.Attr("tag") == "code") ?? k;
                        var lang = code.Attr("class").Split(' ').FirstOrDefault(t => t.Length > 0 && t != "hljs" && t.IndexOf('_') < 0 && !t.StartsWith("scrollbar", StringComparison.OrdinalIgnoreCase));
                        Span("pre", () => Walk(code), lang: lang); return;
                    case "li": Span("li", () => Walk(k), 0, Math.Max(1, depth)); return;   // its number: `Number`
                }
                if (k.Has("spoilerContent_")) { Span("spoiler", () => Walk(k)); return; }
                Walk(k);
            }
            Walk(content);
            Number(content, spans);
            return (sb.ToString(), spans);
        }

        /// <summary>Ordered items: `ol` children numbered 1, 2, … in document order (IA2 shows no `start`); the spans of `li` under an `ol` take them.</summary>
        private static void Number(IaNode content, List<FormatSpan> spans)
        {
            var items = new List<int>();
            void Go(IaNode n)
            {
                var tag = n.Attr("tag");
                if (tag == "ol" || tag == "ul") { var i = 0; foreach (var k in n.Kids) { if (k.Attr("tag") == "li") items.Add(tag == "ol" ? ++i : 0); Go(k); } return; }
                foreach (var k in n.Kids) Go(k);
            }
            Go(content);
            // spans were added in closing order: an inner item before its outer one; sort the items' spans by start to pair them with document order
            var li = spans.Where(s => s.Kind == "li").OrderBy(s => s.At).ThenByDescending(s => s.Length).ToList();
            for (var i = 0; i < li.Count && i < items.Count; i++) li[i].N = items[i];
        }

        /// <summary>The web's rule (Scripts `mentionText`, UIA `MentionText`): segments opened by `icon_` nodes (`imageIcon_` = the server), U+2060 dropped.</summary>
        private static string MentionText(IaNode chip)
        {
            var seg = new List<(bool srv, StringBuilder n)>();
            void Walk(IaNode n)
            {
                foreach (var k in n.Kids)
                {
                    if (k.Has("icon_")) { seg.Add((k.Has("imageIcon_"), new StringBuilder())); continue; }
                    if (k.Role == Ia2.RoleText)
                    {
                        var v = (k.Name ?? "").Replace("⁠", "").Replace("﻿", ""); if (v.Length == 0) continue;
                        if (seg.Count == 0) seg.Add((true, new StringBuilder()));
                        seg[seg.Count - 1].n.Append(v); continue;
                    }
                    Walk(k);
                }
            }
            Walk(chip);
            return string.Join(" › ", seg.Select(x => { var n = x.n.ToString().Trim(); return x.srv ? n : n.Length > 0 ? "#" + n : "\U0001F4AC"; }).Where(x => x.Length > 0));
        }

        /// <summary>
        /// IA2's spans laid onto the UIA text: the two must hold the same characters apart from line breaks (else nothing: null); each span maps
        /// by those characters. A block (heading, subtext, quote, code block, list item) the UIA text runs into its neighbors gets its line breaks.
        /// </summary>
        public static (string text, List<FormatSpan> formats)? OnText(string uia, string raw, List<FormatSpan> spans)
        {
            uia = uia ?? ""; raw = raw ?? "";
            var (lead, ia2) = Trimmed(raw, spans);
            spans = spans.Select(s => new FormatSpan { At = s.At - lead, Length = s.Length, Kind = s.Kind, N = s.N, Depth = s.Depth, Lang = s.Lang }).ToList();
            string Flat(string s) => s.Replace("\n", "");
            if (Flat(uia) != Flat(ia2)) return null;
            // ia2 offset → uia offset through the characters that are not line breaks
            var map = new int[ia2.Length + 1]; var j = 0;
            for (var i = 0; i < ia2.Length; i++)
            {
                if (ia2[i] == '\n') { map[i] = j; continue; }
                while (j < uia.Length && uia[j] == '\n') j++;
                map[i] = j; j++;
            }
            map[ia2.Length] = uia.Length;
            var text = uia;
            var out_ = spans.Select(s =>
            {
                var a = Math.Max(0, Math.Min(ia2.Length, s.At)); var e = Math.Max(a, Math.Min(ia2.Length, s.End));
                // an end right after the last character of the span: one past that character's uia place
                var ua = map[a]; var ue = e == 0 ? 0 : e >= ia2.Length ? uia.Length : map[e - 1] + (ia2[e - 1] == '\n' ? 0 : 1);
                while (ua < ue && ua < uia.Length && uia[ua] == '\n') ua++;
                while (ue > ua && uia[ue - 1] == '\n') ue--;
                return new FormatSpan { At = ua, Length = ue - ua, Kind = s.Kind, N = s.N, Depth = s.Depth, Lang = s.Lang };
            }).Where(s => s.Length > 0 || s.Kind == "spoiler" && spans.Any(x => x.Kind == "spoiler" && x.Length == 0)).ToList();
            foreach (var s in out_.Where(s => Block(s.Kind)).OrderByDescending(s => s.At).ToList())
            {
                if (s.End < text.Length && text[s.End] != '\n') text = Break(text, out_, s.End);
                if (s.At > 0 && text[s.At - 1] != '\n') text = Break(text, out_, s.At);
            }
            return (text, out_.OrderBy(s => s.At).ThenByDescending(s => s.Length).ToList());
        }
        private static bool Block(string kind) => kind == "h" || kind == "sub" || kind == "quote" || kind == "pre" || kind == "li";
        /// <summary>A line break into `text` at `at`: spans from there on move, a span around it grows.</summary>
        private static string Break(string text, List<FormatSpan> spans, int at)
        {
            foreach (var s in spans) { if (s.At >= at) s.At++; else if (s.End > at) s.Length++; }
            return text.Insert(at, "\n");
        }
    }
}

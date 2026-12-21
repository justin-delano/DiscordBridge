using System;
using System.Linq;

namespace DiscordBridge
{
    /// <summary>
    /// Discord's formatting toolbar over ComposeText: the selection (ComposeCaret + ComposeSelection) wrapped in Markdown markers, or unwrapped when
    /// they are already there (a toggle, like Discord's buttons). The text stays plain Markdown: what ComposeBox shows styled is what gets sent.
    /// </summary>
    public sealed partial class BridgeViewModel
    {
        private int _selection, _editSelection;
        /// <summary>Characters selected in ComposeText from ComposeCaret on (ComposeBox keeps it at its selection); 0 = none.</summary>
        public int ComposeSelection { get { return _selection; } set { value = Math.Max(0, value); if (_selection == value) return; _selection = value; N(); N(nameof(HasComposeSelection)); } }
        /// <summary>The same in EditText (EditBox).</summary>
        public int EditSelection { get { return _editSelection; } set { value = Math.Max(0, value); if (_editSelection == value) return; _editSelection = value; N(); N(nameof(HasComposeSelection)); } }
        /// <summary>Text is selected in the box in use (ComposeBox, or EditBox while editing in the row): Discord shows its formatting toolbar (FormatBar).</summary>
        public bool HasComposeSelection => BoxSelection > 0;

        /// <summary>compose.format:&lt;bold|italic|underline|strike|code|spoiler|quote&gt; over the selection; nothing selected: the markers at the caret, the caret between them.</summary>
        private void FormatSelection(string kind)
        {
            var text = BoxText ?? "";
            var a = BoxCaret < 0 || BoxCaret > text.Length ? text.Length : BoxCaret; var len = Math.Min(BoxSelection, text.Length - a);
            var r = Format(text, a, len, kind);
            if (r.text == null) { Status = Refused("compose.format:<bold|italic|underline|strike|code|spoiler|quote>"); return; }
            // caret and selection first: the box redraws on the text and selects them
            BoxSelection = r.len; BoxCaret = r.at;
            BoxText = r.text;
        }

        /// <summary>The text with [at, at+len) formatted as `kind` (or unformatted when its markers surround it); the formatted stretch's new place.</summary>
        internal static (string text, int at, int len) Format(string text, int at, int len, string kind)
        {
            var sel = text.Substring(at, len);
            if (kind == "quote")
            {   // every line the selection touches: "> " added, or taken off when all have it
                var ls = text.LastIndexOf('\n', Math.Max(0, at - 1)) + 1; if (at == 0) ls = 0;
                var le = text.IndexOf('\n', at + len); if (le < 0) le = text.Length;
                var lines = text.Substring(ls, le - ls).Split('\n');
                var quoted = lines.All(l => l.StartsWith("> "));
                var block = string.Join("\n", lines.Select(l => quoted ? l.Substring(2) : "> " + l));
                var shift = quoted ? -2 : 2;
                return (text.Substring(0, ls) + block + text.Substring(le), Math.Max(ls, at + shift), Math.Max(0, len + (block.Length - (le - ls)) - shift));
            }
            var mk = kind == "bold" ? "**" : kind == "italic" ? "*" : kind == "underline" ? "__" : kind == "strike" ? "~~" : kind == "spoiler" ? "||" : kind == "code" ? (sel.IndexOf('\n') >= 0 ? "```" : "`") : null;
            if (mk == null) return (null, at, len);
            var open = mk == "```" ? "```\n" : mk; var close = mk == "```" ? "\n```" : mk;
            // around the selection: the same marker character on both sides; `*` counts parity (** bold, * italic, *** both)
            int Run(int from, int step) { var n = 0; for (var i = from; i >= 0 && i < text.Length && text[i] == mk[0]; i += step) n++; return n; }
            if (mk == "*" || mk == "**")
            {
                var around = Math.Min(Run(at - 1, -1), Run(at + len, 1));
                var has = mk == "*" ? around % 2 == 1 : around >= 2;
                if (has) return (text.Remove(at + len, mk.Length).Remove(at - mk.Length, mk.Length), at - mk.Length, len);
                var inside = Math.Min(LeadRun(sel, '*'), TrailRun(sel, '*'));
                if (len > 2 * mk.Length && (mk == "*" ? inside % 2 == 1 : inside >= 2) && inside * 2 < len)
                    return (text.Substring(0, at) + sel.Substring(mk.Length, len - 2 * mk.Length) + text.Substring(at + len), at, len - 2 * mk.Length);
            }
            else
            {
                if (at >= open.Length && at + len + close.Length <= text.Length && text.Substring(at - open.Length, open.Length) == open && text.Substring(at + len, close.Length) == close)
                    return (text.Remove(at + len, close.Length).Remove(at - open.Length, open.Length), at - open.Length, len);
                if (len >= open.Length + close.Length && sel.StartsWith(open) && sel.EndsWith(close))
                    return (text.Substring(0, at) + sel.Substring(open.Length, len - open.Length - close.Length) + text.Substring(at + len), at, len - open.Length - close.Length);
            }
            return (text.Substring(0, at) + open + sel + close + text.Substring(at + len), at + open.Length, len);
        }
        private static int LeadRun(string s, char c) { var n = 0; while (n < s.Length && s[n] == c) n++; return n; }
        private static int TrailRun(string s, char c) { var n = 0; while (n < s.Length && s[s.Length - 1 - n] == c) n++; return n; }
    }
}

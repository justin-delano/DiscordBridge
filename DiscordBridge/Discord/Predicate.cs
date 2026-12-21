using System;
using System.Linq;
using System.Text.RegularExpressions;
using Newtonsoft.Json.Linq;

namespace DiscordBridge
{
    /// <summary>
    /// The regression manifest's invariants over a reader's JSON output (`JsonDiff.Shape`): nonnull · count&gt;=N · count==N · count&lt;=N ·
    /// all:&lt;path&gt; · some:&lt;path&gt; · has:&lt;path&gt; · any:&lt;path&gt;=&lt;v&gt; · any:&lt;path&gt;~&lt;substring&gt; · none:&lt;path&gt;=&lt;v&gt; ·
    /// is:&lt;path&gt;=&lt;v&gt;. A path is dotted (`poll.question`); `.length` counts an array. Shapes leave out empty values, so "has" = present.
    /// </summary>
    public sealed class Predicate
    {
        public string Op, Path, Value, Text; public int N; public bool Contains;

        private static readonly Regex Form = new Regex(@"^(?:(?<op>nonnull)|count(?<cmp>>=|==|<=)(?<n>\d+)|(?<op>all|some|has):(?<path>[\w.]+)|(?<op>any|none|is):(?<path>[\w.]+)(?<eq>=|~)(?<v>.*))$");

        public static bool TryParse(string text, out Predicate p)
        {
            p = null; var m = Form.Match(text ?? "");
            if (!m.Success) return false;
            p = new Predicate { Text = text, Op = m.Groups["op"].Success ? m.Groups["op"].Value : "count" + m.Groups["cmp"].Value, Path = m.Groups["path"].Value, Value = m.Groups["v"].Value, Contains = m.Groups["eq"].Value == "~" };
            if (m.Groups["n"].Success) p.N = int.Parse(m.Groups["n"].Value);
            return true;
        }

        /// <summary>Null when it holds, else why not. `resolve` fills {placeholders} in the value.</summary>
        public string Check(JToken output, Func<string, string> resolve = null)
        {
            var v = resolve == null ? Value : resolve(Value);
            var items = output as JArray;
            switch (Op)
            {
                case "nonnull": return output == null || output.Type == JTokenType.Null ? "no output" : null;
                case "count>=": return Count(output) >= N ? null : $"count {Count(output)} < {N}";
                case "count==": return Count(output) == N ? null : $"count {Count(output)} ≠ {N}";
                case "count<=": return Count(output) <= N ? null : $"count {Count(output)} > {N}";
                case "has": return Present(At(output, Path)) ? null : Path + " missing";
                case "is": return Same(At(output, Path), v) ? null : $"{Path} = {Show(At(output, Path))}, not {v}";
            }
            if (items == null) return "not a list";
            var hits = items.Count(i => Op == "all" || Op == "some" ? Present(At(i, Path)) : Matches(At(i, Path), v));
            switch (Op)
            {
                case "all": return hits == items.Count ? null : $"{items.Count - hits} of {items.Count} without {Path}";
                case "some": return hits > 0 ? null : $"none of {items.Count} has {Path}";
                case "any": return hits > 0 ? null : $"none of {items.Count} has {Path}{(Contains ? "~" : "=")}{v}";
                case "none": return hits == 0 ? null : $"{hits} of {items.Count} have {Path}={v}";
                default: return "unknown predicate " + Text;
            }
        }

        private bool Matches(JToken t, string v) => Contains ? t != null && t.Type != JTokenType.Null && (t.Type == JTokenType.String ? (string)t : t.ToString()).IndexOf(v, StringComparison.Ordinal) >= 0 : Same(t, v);
        private static bool Same(JToken t, string v) =>
            t == null || t.Type == JTokenType.Null ? v == "" || v == "null" || v == "false" || v == "0"   // shapes leave defaults out
            : t.Type == JTokenType.Boolean ? string.Equals(v, ((bool)t).ToString(), StringComparison.OrdinalIgnoreCase)
            : (t.Type == JTokenType.String ? (string)t : t.ToString(Newtonsoft.Json.Formatting.None)) == v;
        private static int Count(JToken t) => t is JArray a ? a.Count : t == null || t.Type == JTokenType.Null ? 0 : 1;
        private static bool Present(JToken t) => t != null && t.Type != JTokenType.Null && !(t is JArray a && a.Count == 0) && !(t.Type == JTokenType.String && (string)t == "");
        private static string Show(JToken t) => t == null ? "(none)" : t.ToString(Newtonsoft.Json.Formatting.None);

        /// <summary>A dotted path into a shape; `length` of an array is its count.</summary>
        public static JToken At(JToken t, string path)
        {
            if (string.IsNullOrEmpty(path)) return t;
            foreach (var part in path.Split('.'))
            {
                if (t == null) return null;
                if (part == "length" && t is JArray a) { t = new JValue(a.Count); continue; }
                t = t is JObject o ? o.Properties().FirstOrDefault(p => string.Equals(p.Name, part, StringComparison.OrdinalIgnoreCase))?.Value : null;
            }
            return t;
        }
    }

    /// <summary>
    /// A regression read-back: "&lt;reader&gt;[&lt;field&gt;=&lt;value&gt;] &lt;predicate&gt;". The bracket narrows the reader's list to its first item with that
    /// field (one message by id) before the predicate runs on that item.
    /// </summary>
    public sealed class ReadBack
    {
        public string Reader, Field, Value; public Predicate Test;

        private static readonly Regex Head = new Regex(@"^(\w+)(?:\[([\w.]+)=([^\]]*)\])?$");

        /// <summary>`fill` resolves placeholders in each half after the split at the first space (a filled value may hold spaces).</summary>
        public static bool TryParse(string spec, Func<string, string> fill, out ReadBack r)
        {
            r = null; var sp = (spec ?? "").IndexOf(' '); if (sp <= 0) return false;
            fill = fill ?? (x => x);
            var m = Head.Match(fill(spec.Substring(0, sp)));
            if (!m.Success || !Predicate.TryParse(fill(spec.Substring(sp + 1)), out var p)) return false;
            r = new ReadBack { Reader = m.Groups[1].Value, Field = m.Groups[2].Success ? m.Groups[2].Value : null, Value = m.Groups[3].Value, Test = p };
            return true;
        }

        /// <summary>Null when it holds, else why not. Narrowed and no item matches: "no …", except for `none` (nothing there to contradict it).</summary>
        public string Check(JToken output)
        {
            if (Field == null) return Test.Check(output);
            var item = (output as JArray)?.OfType<JObject>().FirstOrDefault(x => Predicate.At(x, Field)?.ToString() == Value);
            if (item == null) return Test.Op == "none" ? null : $"no {Reader} with {Field}={Value}";
            return Test.Check(item);
        }
    }
}

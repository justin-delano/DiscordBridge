using System.Linq;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace DiscordBridge
{
    /// <summary>Where two reader outputs differ: replay against live, a fixture's replay against its expected file, one tier against the other.</summary>
    public static class JsonDiff
    {
        /// <summary>Recorded outputs read back as they were written: ISO times stay strings (JObject.Parse makes them Date tokens, never equal to a reader's string).</summary>
        public static JObject Parse(string json)
        {
            using (var r = new JsonTextReader(new System.IO.StringReader(json)) { DateParseHandling = DateParseHandling.None }) return JObject.Load(r);
        }

        /// <summary>Reader output as compact JSON (defaults and nulls left out): what expected files, parity diffs and reports hold.</summary>
        public static JToken Shape(object result) => result == null ? JValue.CreateNull() : JToken.FromObject(result, ShapeSerializer);
        private static readonly JsonSerializer ShapeSerializer = JsonSerializer.Create(new JsonSerializerSettings
            { NullValueHandling = NullValueHandling.Ignore, DefaultValueHandling = DefaultValueHandling.Ignore, ReferenceLoopHandling = ReferenceLoopHandling.Ignore });

        /// <summary>The first JSON path where two shapes differ, with both values (cut).</summary>
        public static string First(JToken a, JToken b, string path = "")
        {
            if (a?.Type != b?.Type) return $"{path}: {Cut(a)} ≠ {Cut(b)}";
            if (a is JObject oa && b is JObject ob)
            {
                foreach (var k in oa.Properties().Select(p => p.Name).Union(ob.Properties().Select(p => p.Name)))
                    if (!JToken.DeepEquals(oa[k], ob[k])) return oa[k] == null || ob[k] == null ? $"{path}.{k}: {Cut(oa[k])} ≠ {Cut(ob[k])}" : First(oa[k], ob[k], path + "." + k);
                return null;
            }
            if (a is JArray xa && b is JArray xb)
            {
                for (var i = 0; i < System.Math.Min(xa.Count, xb.Count); i++) if (!JToken.DeepEquals(xa[i], xb[i])) return First(xa[i], xb[i], $"{path}[{i}]");
                return xa.Count == xb.Count ? null : $"{path}: {xa.Count} items ≠ {xb.Count}";
            }
            return JToken.DeepEquals(a, b) ? null : $"{path}: {Cut(a)} ≠ {Cut(b)}";
        }
        private static string Cut(JToken t) { var s = t?.ToString(Formatting.None) ?? "(none)"; return s.Length > 120 ? s.Substring(0, 120) + "…" : s; }
    }
}

using System;
using System.Collections.Generic;
using System.Linq;
using FlaUI.Core.Definitions;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace DiscordBridge
{
    /// <summary>
    /// Desktop fixtures: the window's whole raw tree as one cached read (`SnapWithRects`, the walk `DumpTree` makes), written as JSON, read
    /// back into `Node`s so the readers' parse steps replay offline exactly as they ran live.
    /// </summary>
    public sealed partial class DesktopDiscord
    {
        /// <summary>The window tree as fixture JSON: {appVersion, locale, path, captured, anon, tree}; null when not attached (never `Ready()`: it launches).</summary>
        public string CaptureTree(bool anonymize)
        {
            var root = SnapWindow(); if (root == null) return null;
            return FixtureJson(root, anonymize);
        }
        /// <summary>The whole window tree, raw view with rectangles; null when not attached.</summary>
        internal Node SnapWindow() => _win == null ? null : SnapWithRects(_win);
        internal string FixtureJson(Node root, bool anonymize)
        {
            var anon = anonymize ? new TreeAnonymizer(Phrases()) : null;
            var meta = new JObject { ["appVersion"] = AppVersion, ["locale"] = Locale, ["path"] = PathIn(root), ["captured"] = DateTime.UtcNow.ToString("o"), ["anon"] = anonymize, ["tree"] = ToJson(root, anon) };
            return meta.ToString(Formatting.None);
        }

        /// <summary>What anonymizing keeps: the word packs' labels, kinds, statuses and terms (the readers parse them, they name no one).</summary>
        internal IEnumerable<string> Phrases() =>
            _words.Values.SelectMany(v => v).Concat(_kinds.Values.SelectMany(v => v)).Concat(_statusWords.Values.SelectMany(v => v))
                .Concat(_terms.Values).Concat(_settingsRows.Values).Concat(_settingsFields.Values);

        internal static JObject ToJson(Node n, TreeAnonymizer anon)
        {
            string T(string s) => anon == null ? s : anon.Text(s);
            var o = new JObject { ["t"] = n.Type.ToString() };
            if (n.Name != "") o["n"] = T(n.Name);
            if (n.Id != "") o["id"] = n.Id;
            if (n.Value != "") o["v"] = T(n.Value);
            if (n.Help != "") o["h"] = T(n.Help);
            if (n.Class != "") o["c"] = n.Class;
            if (n.Role != "") o["role"] = n.Role;
            if (n.Level != 0) o["lv"] = n.Level;
            if (!n.Control) o["raw"] = true;
            if (n.Toggle is bool t) o["tg"] = t;
            if (n.Picked is bool p) o["pk"] = p;
            if (n.Expand is ExpandCollapseState e) o["ex"] = e.ToString();
            if (!n.Rect.IsEmpty) o["r"] = new JArray(n.Rect.X, n.Rect.Y, n.Rect.Width, n.Rect.Height);
            if (n.Raw.Count > 0) o["k"] = new JArray(n.Raw.Select(k => ToJson(k, anon)));
            return o;
        }

        internal static Node FromJson(JObject o)
        {
            string S(string k) => (string)o[k] ?? "";
            var n = new Node
            {
                Type = Enum.TryParse<ControlType>(S("t"), out var ct) ? ct : ControlType.Unknown,
                Name = S("n"), Id = S("id"), Value = S("v"), Help = S("h"), Class = S("c"), Role = S("role"), Level = (int?)o["lv"] ?? 0,
                Control = !((bool?)o["raw"] ?? false), Toggle = (bool?)o["tg"], Picked = (bool?)o["pk"],
                Expand = Enum.TryParse<ExpandCollapseState>(S("ex"), out var ex) ? ex : (ExpandCollapseState?)null,
            };
            if (o["r"] is JArray r && r.Count == 4) n.Rect = new System.Drawing.Rectangle((int)r[0], (int)r[1], (int)r[2], (int)r[3]);
            if (o["k"] is JArray kids) foreach (var k in kids.OfType<JObject>()) n.Raw.Add(FromJson(k));
            return n;
        }

        /// <summary>A fixture's root node and its metadata (appVersion, path, captured, anon).</summary>
        internal static Node LoadTree(string json, out JObject meta)
        {
            meta = JObject.Parse(json);
            var tree = (JObject)meta["tree"]; meta.Remove("tree");
            return FromJson(tree);
        }

        /// <summary>The page path from RootWebArea's Value, as `DocumentPath` reads it live.</summary>
        internal static string PathIn(Node root) => MediaUrls.PathOf(RawFirst(root, x => x.Id == "RootWebArea")?.Value ?? "");

        /// <summary>A raw-view node's ancestors, nearest first.</summary>
        private static IEnumerable<Node> Ancestors(Node root, Node n)
        {
            var up = RawPairs(root).ToDictionary(p => p.node, p => p.parent);
            for (var p = n; up.TryGetValue(p, out var a); p = a) yield return a;
        }
    }
}

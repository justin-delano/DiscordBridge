using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;

namespace DiscordBridge
{
    /// <summary>
    /// Server stickers from Discord Desktop's sticker picker, read pass by pass (`DesktopDiscord.ServerStickers`). UIA gives each cell only its label
    /// "&lt;localized word&gt;, &lt;name&gt;, &lt;description&gt;" and each section header "&lt;localized word&gt;, &lt;pack&gt;"; the server ids come from the
    /// category rail (IA2: each server item's `guildIcon_` img src `/icons/&lt;server&gt;/`). A header belongs to the one rail server whose name ends
    /// it after ", " (none or two: no server). Rows are virtualized and the current header is sticky: a header's row = the smallest row read after it,
    /// a row's section = the header with the largest row ≤ it. A section with a row no pass saw is left out (the stored copy stays).
    /// </summary>
    internal sealed class StickerSections
    {
        /// <summary>A rail item that is a server (neither Discord's generic sections nor its own packs); Id null when it has no icon to read.</summary>
        public sealed class RailServer { public string Id, Name; }
        /// <summary>One element of a pass, in document order: a header (Cell null) or a cell `sticker-picker-grid-&lt;col&gt;-&lt;row&gt;` with its Button's label.</summary>
        public sealed class Item { public string Header, Cell, Label; }

        private static readonly Regex Icon = new Regex(@"/icons/(\d+)/", RegexOptions.Compiled);
        public static string ServerOfIcon(string src) { var m = Icon.Match(src ?? ""); return m.Success ? m.Groups[1].Value : null; }

        private readonly List<RailServer> _rail;
        private readonly Dictionary<string, int> _headers = new Dictionary<string, int>();     // header label → its first row
        private readonly Dictionary<string, string> _cells = new Dictionary<string, string>();  // cell id → label
        private readonly HashSet<int> _rows = new HashSet<int>();
        public StickerSections(IEnumerable<RailServer> rail) { _rail = rail.ToList(); }

        public int Highest => _rows.Count == 0 ? -1 : _rows.Max();

        public void Add(IEnumerable<Item> pass)
        {
            var pending = new List<string>();
            foreach (var it in pass)
            {
                if (it.Cell == null) { if (!string.IsNullOrEmpty(it.Header)) pending.Add(it.Header); continue; }
                var row = RowOf(it.Cell); if (row < 0) continue;
                foreach (var p in pending) if (!_headers.TryGetValue(p, out var seen) || row < seen) _headers[p] = row;
                pending.Clear();
                _rows.Add(row); _cells[it.Cell] = it.Label ?? "";
            }
        }

        private static int RowOf(string id) => id.StartsWith("sticker-picker-grid-") && int.TryParse(id.Substring(id.LastIndexOf('-') + 1), out var r) ? r : -1;
        private string SectionOf(int row) => _headers.Where(x => x.Value <= row).OrderBy(x => x.Value).Select(x => x.Key).LastOrDefault();

        /// <summary>The rail server of a header, null when no single one matches.</summary>
        public RailServer ServerOf(string header)
        {
            var hits = _rail.Where(r => !string.IsNullOrEmpty(r.Name) && header != null && header.EndsWith(", " + r.Name, StringComparison.Ordinal)).ToList();
            return hits.Count == 1 ? hits[0] : null;
        }

        /// <summary>Every rail server's header was read, and a section below the last of them (or the grid's last row).</summary>
        public bool PastServers(int rowCount)
        {
            if (_rail.Count == 0) return true;
            var servers = _headers.Where(h => ServerOf(h.Key) != null).ToList();
            if (servers.Select(h => ServerOf(h.Key)).Distinct().Count() < _rail.Count) return rowCount > 0 && Highest >= rowCount - 1;
            var last = servers.Max(h => h.Value);
            return _headers.Any(h => h.Value > last && ServerOf(h.Key) == null) || rowCount > 0 && Highest >= rowCount - 1;
        }

        /// <summary>The label after its localized word: "&lt;name&gt;, &lt;description&gt;" (the description may be empty: "&lt;name&gt;,").</summary>
        public static string Text(string label)
        {
            var at = (label ?? "").IndexOf(", ", StringComparison.Ordinal);
            return at < 0 ? null : label.Substring(at + 2);
        }
        /// <summary>Name = the text up to its first ", " (a name holding ", " splits wrong for display; sends and ids compare the whole text).</summary>
        public static (string name, string description) Split(string text)
        {
            var t = text.EndsWith(",") ? text.Substring(0, text.Length - 1) : text;
            var at = t.IndexOf(", ", StringComparison.Ordinal);
            return at < 0 ? (t, "") : (t.Substring(0, at), t.Substring(at + 2));
        }

        /// <summary>
        /// The server stickers read, in grid order. Id = the one known sticker of that server whose name and description give the cell's text
        /// (`known`: Discord's HTTP cache), else "label:&lt;server&gt;/&lt;text&gt;" (desktop sends by the label; no image).
        /// </summary>
        public List<StickerInfo> Result(IEnumerable<StickerInfo> known)
        {
            var have = known.Where(k => k.ServerId != null && !string.IsNullOrEmpty(k.Id)).ToList();
            var gaps = new HashSet<string>();
            if (_rows.Count > 0) for (var r = _rows.Min(); r <= _rows.Max(); r++) if (!_rows.Contains(r)) { var s = SectionOf(r); if (s != null) gaps.Add(s); }
            var list = new List<StickerInfo>();
            foreach (var c in _cells.OrderBy(x => RowOf(x.Key)).ThenBy(x => Col(x.Key)))
            {
                var section = SectionOf(RowOf(c.Key)); if (section == null || gaps.Contains(section)) continue;
                var server = ServerOf(section); if (server?.Id == null) continue;
                var text = Text(c.Value); if (string.IsNullOrEmpty(text)) continue;
                var (name, description) = Split(text);
                var ids = have.Where(k => k.ServerId == server.Id && Gives(k, text, name)).GroupBy(k => k.Id).ToList();
                list.Add(new StickerInfo { Id = ids.Count == 1 ? ids[0].Key : null, Name = name, Description = description, ServerId = server.Id, Pack = server.Name, Usable = false });
                if (ids.Count == 1) list[list.Count - 1].Format = ids[0].Max(k => k.Format);
            }
            // an id two cells could take (the same name seen in chat, no description) names neither
            var shared = new HashSet<string>(list.Where(s => s.Id != null).GroupBy(s => s.Id).Where(g => g.Count() > 1).Select(g => g.Key));
            foreach (var s in list)
            {
                if (s.Id == null || shared.Contains(s.Id)) { s.Id = "label:" + s.ServerId + "/" + s.Name + (s.Description.Length > 0 ? ", " + s.Description : ","); s.Format = 0; }
                else s.Url = StickerInfo.ImageOf(s.Id, s.Format);
            }
            // cells alike (same name, no description: seen in a server's pack) are one entry; the app's send finds no single cell for them
            return list.GroupBy(s => s.Id).Select(x => x.First()).ToList();
        }
        /// <summary>Every cell read in grid order with its section, whatever the rail: Pack = the header after its localized word, no ids or servers.</summary>
        public List<StickerInfo> Cells()
        {
            var list = new List<StickerInfo>();
            foreach (var c in _cells.OrderBy(x => RowOf(x.Key)).ThenBy(x => Col(x.Key)))
            {
                var section = SectionOf(RowOf(c.Key)); if (section == null) continue;
                var text = Text(c.Value); if (string.IsNullOrEmpty(text)) continue;
                var (name, description) = Split(text);
                list.Add(new StickerInfo { Name = name, Description = description, Pack = Text(section) ?? section, Usable = false });
            }
            return list;
        }
        private static int Col(string id) { var p = id.Split('-'); return p.Length >= 2 && int.TryParse(p[p.Length - 2], out var c) ? c : 0; }
        /// <summary>A known sticker with a description gives exactly the cell's text; one seen only in chat (no description) its name.</summary>
        private static bool Gives(StickerInfo k, string text, string name) =>
            k.Description == null ? k.Name == name : k.Description.Length == 0 ? k.Name + "," == text : k.Name + ", " + k.Description == text;
    }
}

using System.Collections.Generic;
using System.Linq;
using FlaUI.Core.Definitions;

namespace DiscordBridge
{
    /// <summary>The emoji picker as one rendered state: what each snapshot pass of `ReadPicker` walks, and the single-pass read a recorded tree replays.</summary>
    public sealed partial class DesktopDiscord
    {
        /// <summary>One element of a picker snapshot, in document order: a section header (Cell null; Nitro = its wrapper carries
        /// `activeNitroHeader_`/`inactiveNitroHeader_`: a server section) or a cell `emoji-picker-grid-&lt;col&gt;-&lt;row&gt;` with its Button.</summary>
        internal sealed class PickerItem { public string Header, Cell; public bool Nitro; public int Row; public Node Button; }

        private static int PickerRow(string id) => int.TryParse(id.Substring(id.LastIndexOf('-') + 1), out var r) ? r : -1;

        internal static IEnumerable<PickerItem> PickerItems(Node grid)
        {
            var parents = new Dictionary<Node, Node>(); foreach (var (node, parent) in RawPairs(grid)) parents[node] = parent;
            foreach (var e in grid.Desc())
            {
                if (e.Type == ControlType.Button && e.Has("header_"))
                {
                    var nitro = parents.TryGetValue(e, out var w) && (w.Has("activeNitroHeader_") || w.Has("inactiveNitroHeader_"));
                    yield return new PickerItem { Header = e.Name, Nitro = nitro };
                    continue;
                }
                var id = e.Id; if (!id.StartsWith("emoji-picker-grid-")) continue;
                var row = PickerRow(id); if (row < 0) continue;
                yield return new PickerItem { Cell = id, Row = row, Button = e.First(x => x.Type == ControlType.Button) ?? e };
            }
        }

        /// <summary>A cell's shortcode token (":name:"; null: no emoji), whether a server's (a token after the shortcode: "from &lt;server&gt;";
        /// standard cells hold shortcodes only) and whether locked (`lockedEmoji_`).</summary>
        internal static (string code, bool custom, bool locked) PickerCell(Node b)
        {
            var tokens = b.Name.Split(' ');
            bool Code(string t) => t.Length > 2 && t.StartsWith(":") && t.EndsWith(":");
            var code = tokens.FirstOrDefault(Code); if (code == null) return (null, false, false);
            return (code, tokens.Any(t => t.Length > 0 && !Code(t)), b.Desc().Any(x => x.Type == ControlType.Image && x.Has("lockedEmoji_")));
        }
        /// <summary>A section's "View all" / "View less" cell: an `emojiItem_` Button without an image.</summary>
        private static bool IsViewAll(Node b) => b.Type == ControlType.Button && b.Has("emojiItem_") && !b.Desc().Any();

        /// <summary>
        /// One rendered state of the open picker (`emoji-picker-tab-panel`), no keys and no IA2: the server sections' emojis, ids left out.
        /// Servers = sections whose header marks Nitro or whose name the category column lists (`categoryItemGuildCategory_`); `status` = the
        /// custom-status dialog's picker (usable unless locked). Null without a grid.
        /// </summary>
        internal static List<EmojiInfo> ParseEmojiPicker(Node panel, bool status)
        {
            var grid = panel?.First(x => x.Id == "emoji-picker-grid"); if (grid == null) return null;
            var servers = new HashSet<string>(panel.Desc().Where(e => e.Has("categoryItemGuildCategory_") && e.Name.Length > 0).Select(e => e.Name));
            var headers = new Dictionary<string, int>(); var pending = new List<string>(); string current = null;
            var found = new Dictionary<string, (string section, string name, bool locked)>();
            foreach (var it in PickerItems(grid))
            {
                if (it.Cell == null) { pending.Add(it.Header); if (it.Nitro) servers.Add(it.Header); continue; }
                var row = it.Row;
                foreach (var p in pending) if (!headers.TryGetValue(p, out var seen) || row < seen) headers[p] = row;
                if (pending.Count > 0) current = pending.Last();
                pending.Clear();
                var section = current ?? headers.Where(x => x.Value <= row).OrderBy(x => x.Value).Select(x => x.Key).LastOrDefault();
                if (section == null) continue;
                var (code, _, locked) = PickerCell(it.Button); if (code == null) continue;
                found[section + "/" + code] = (section, code.Trim(':'), locked);
            }
            return found.Values.Where(x => servers.Contains(x.section))
                .Select(x => new EmojiInfo { Name = x.name, Names = new List<string> { x.name }, Server = x.section, Category = "server:" + x.section, Usable = status && !x.locked })
                .ToList();
        }
        /// <summary>The open emoji picker's panel in a recorded tree (`Column()`'s search); null when none is open.</summary>
        private static Node LocateEmojiPicker(Node root) => root.First(x => x.Id == "emoji-picker-tab-panel");
        /// <summary>The picker came from the custom-status dialog (`StatusInput()` in a recorded tree).</summary>
        private static bool StatusPickerIn(Node root) => root.First(x => x.Id == "custom-status-input") != null;
        /// <summary>`ParseEmojiPicker` over the live picker; null when none is open (never opened here).</summary>
        internal List<EmojiInfo> EmojiPickerShown()
        {
            if (_win == null) return null;
            var panel = _win.FindFirstDescendant(_cf.ByAutomationId("emoji-picker-tab-panel"));
            return panel == null ? null : ParseEmojiPicker(SnapWithRects(panel), StatusInput() != null);
        }
        /// <summary>`EmojiPickerShown` over a recorded tree.</summary>
        internal static List<EmojiInfo> EmojiPickerIn(Node root) => ParseEmojiPicker(LocateEmojiPicker(root), StatusPickerIn(root));
    }
}

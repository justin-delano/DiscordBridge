using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace DiscordBridge
{
    /// <summary>What a support bundle carries from Discord Desktop: its version and its UIA tree's structure, never its words.</summary>
    public sealed partial class DesktopDiscord
    {
        /// <summary>The attached Discord's version from its install folder (`…\Discord\app-1.0.9266\Discord.exe`); null when not attached.</summary>
        public string AppVersion
        {
            get
            {
                var exe = _attachedPid == 0 ? null : ShareWindows.ExeOf((uint)_attachedPid);
                var dir = exe == null ? null : Path.GetFileName(Path.GetDirectoryName(exe));
                return dir != null && dir.StartsWith("app-") ? dir.Substring(4) : dir;
            }
        }

        /// <summary>
        /// The window's raw tree in one cached read: type, class, AutomationId, role, rectangle, control flag — names, values and help texts
        /// only as lengths (they hold messages, names and links). Capped at `max` lines.
        /// </summary>
        public List<string> DumpTree(int max = 20000)
        {
            var lines = new List<string>();
            if (_win == null) { lines.Add("(Discord Desktop not attached)"); return lines; }   // never Ready(): it launches Discord
            var root = SnapWithRects(_win); if (root == null) { lines.Add("(no tree)"); return lines; }
            void Walk(Node n, int depth)
            {
                if (lines.Count >= max) return;
                var r = n.Rect;
                lines.Add(new string(' ', depth) + "[" + n.Type + "]" + (n.Control ? "" : " raw") + (n.Class != "" ? " <" + n.Class + ">" : "") + (n.Id != "" ? " #" + n.Id : "")
                    + (n.Role != "" ? " role:" + n.Role : "") + (n.Level > 0 ? " h" + n.Level : "") + (n.Name != "" ? " name:" + n.Name.Length : "") + (n.Value != "" ? " value:" + n.Value.Length : "")
                    + (n.Toggle is bool t ? " toggle:" + t : "") + (n.Expand is object e ? " " + e : "") + $" {r.X},{r.Y} {r.Width}x{r.Height}");
                foreach (var k in n.Raw) Walk(k, depth + 1);
            }
            Walk(root, 0);
            if (lines.Count >= max) lines.Add("(cut at " + max + " lines)");
            return lines;
        }
    }
}

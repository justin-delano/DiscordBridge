using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;

namespace DiscordBridge
{
    /// <summary>What Discord's quick switcher is asked for one conversation, and how its row is recognized.</summary>
    public sealed class SwitchTarget
    {
        /// <summary>Typed as is: `@username`, `#channel` (text, announcement, thread, followed post), `!voice`, or a group DM's name.</summary>
        public string Query { get; set; }
        /// <summary>The row label's first part: channel or group name; null for a person (the display name is not matched).</summary>
        public string Name { get; set; }
        /// <summary>The row label's last part: the username of a person, the server name of a channel; null for a group.</summary>
        public string Last { get; set; }
        /// <summary>A person's user id: web rows carry it in their avatar URL; a row with another id is never picked.</summary>
        public string UserId { get; set; }
    }

    /// <summary>
    /// Discord's quick switcher, both tiers: the way to a conversation whose sidebar row is not rendered (a paged DM list, a far channel, a
    /// server not open), instead of scrolling the sidebar. Rows carry no snowflake ids; their label (aria-label = UIA name) is
    /// "&lt;name&gt;, &lt;kind&gt;, &lt;username | server&gt;" ("&lt;group&gt;, &lt;kind&gt;" for a group DM; " , &lt;n&gt; unread messages" after either). The kind word is localized and never
    /// read: the query's prefix narrows the kind. A row is picked only when it is the one exact match; done = the page path.
    /// </summary>
    public static class Switcher
    {
        private static readonly ConcurrentDictionary<string, SwitchTarget> _targets = new ConcurrentDictionary<string, SwitchTarget>();
        /// <summary>Set by the view-model before an open (it holds the lists and the store); keyed by page path.</summary>
        public static void Aim(string path, SwitchTarget t) { if (t == null) _targets.TryRemove(path, out _); else _targets[path] = t; }
        public static SwitchTarget TargetOf(string path) => path != null && _targets.TryGetValue(path, out var t) ? t : null;

        /// <summary>Index of the one row matching the target, -1 when none or several (two same-named channels in one server: neither).</summary>
        public static int Pick(IList<string> labels, IList<string> userIds, SwitchTarget t)
        {
            if (t == null || labels == null) return -1;
            var hits = Enumerable.Range(0, labels.Count).Where(i => Matches(labels[i], userIds != null && i < userIds.Count ? userIds[i] : null, t)).Take(2).ToList();
            return hits.Count == 1 ? hits[0] : -1;
        }

        public static bool Matches(string label, string userId, SwitchTarget t)
        {
            if (string.IsNullOrEmpty(label)) return false;
            var unread = label.IndexOf(" , "); if (unread > 0) label = label.Substring(0, unread);   // "…, Group Message , 8 unread messages": a localized count after " , "
            if (t.Last == null) return t.Name != null && label.StartsWith(t.Name + ", ");   // a group: anything else starting so makes two rows → none
            // "<username>, <kind>" without the trailing username (a user's log: the one row for '@<username>' never matched; assumed: no display
            // name, **spike**) — only with the row's avatar naming the same user id
            if (t.Name == null && t.UserId != null && userId == t.UserId && label.StartsWith(t.Last + ", ") && label.IndexOf(", ", t.Last.Length + 2) < 0) return true;
            if (!label.EndsWith(", " + t.Last)) return false;
            var head = label.Substring(0, label.Length - t.Last.Length - 2);              // "<name>, <kind>"
            var cut = head.LastIndexOf(", "); if (cut <= 0 || cut + 2 >= head.Length) return false;
            if (t.Name == null) return t.UserId == null || userId == null || userId == t.UserId;   // a person: the username decides (unique)
            return head.Substring(0, cut) == t.Name;
        }
    }
}

using System.Collections.Generic;

namespace DiscordBridge
{
    /// <summary>
    /// Discord's notification items in a row's right-click menu, same ids on both tiers (app 1.0.9266 and the web): `channel-context` (channels,
    /// categories), `guild-context` (servers), `user-context` (DMs). Mute = a submenu whose items carry the seconds (`…--900`, `…---1` = until
    /// turned back on), replaced by Unmute while muted; Notification Settings = radios carrying Discord's level number (`…--3-false` = category
    /// default, 0 all, 1 @mentions, 2 nothing) and, on a server, check items (`…--suppress-everyone`…). Words are never read.
    /// </summary>
    internal static class NotifyIds
    {
        private static readonly Dictionary<string, string> Seconds = new Dictionary<string, string>
        { ["15m"] = "900", ["1h"] = "3600", ["3h"] = "10800", ["8h"] = "28800", ["24h"] = "86400", ["forever"] = "-1" };
        private static readonly Dictionary<string, string> LevelNumber = new Dictionary<string, string>
        { ["default"] = "3", ["all"] = "0", ["mentions"] = "1", ["nothing"] = "2" };

        /// <summary>A target's menu: `@me/&lt;dm&gt;` → user-context, `g` → guild-context, `g/c` → channel-context.</summary>
        internal static string Root(string target) => target.StartsWith("@me/") ? "user-context" : target.IndexOf('/') < 0 ? "guild-context" : "channel-context";
        internal static bool Server(string root) => root == "guild-context";
        internal static string Mute(string root) => Server(root) ? "guild-context-mute-guild" : root + "-mute-channel";
        internal static string Unmute(string root) => Server(root) ? "guild-context-unmute-guild" : root + "-unmute-channel";
        /// <summary>Notification Settings (none on a DM).</summary>
        internal static string Levels(string root) => Server(root) ? "guild-context-guild-notifications" : root == "channel-context" ? "channel-context-channel-notifications" : null;
        internal static string MuteFor(string root, string time) => Seconds.TryGetValue(time, out var s) ? Mute(root) + "--" + s : null;
        /// <summary>A level radio's id prefix (the part after the number is not understood: matched as a prefix).</summary>
        internal static string Level(string root, string level) => Levels(root) != null && LevelNumber.TryGetValue(level, out var n) ? Levels(root) + "--" + n + "-" : null;
        /// <summary>The level of a radio's id, null for anything else.</summary>
        internal static string LevelOf(string root, string id)
        {
            foreach (var kv in LevelNumber) if (id.StartsWith(Levels(root) + "--" + kv.Value + "-")) return kv.Key;
            return null;
        }
        /// <summary>A server's check items: Hide Muted Channels in the menu, the rest in Notification Settings.</summary>
        internal static readonly string[] Flags = { "hide-muted", "suppress-everyone", "suppress-roles", "suppress-highlights", "mute-events", "mobile-push" };
        internal static string Flag(string root, string flag) => !Server(root) ? null : flag == "hide-muted" ? "guild-context-hide-muted-channels" : Levels(root) + "--" + flag;
        internal static bool InSubmenu(string flag) => flag != "hide-muted";
        /// <summary>The path prefix Discord shows while the target's row can render: its server's channels or Home; null for a server (the column is always there).</summary>
        internal static string Within(string target) => target.StartsWith("@me/") ? "/channels/@me" : target.IndexOf('/') < 0 ? null : "/channels/" + target.Split('/')[0] + "/";
        /// <summary>A target's shape for the log (no names): dm | server | channel.</summary>
        internal static string Shape(string target) => Root(target) == "user-context" ? "dm" : Root(target) == "guild-context" ? "server" : "channel";
    }
}

using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;

namespace DiscordBridge
{
    /// <summary>
    /// Desktop fixtures carry Discord's tree without what people wrote: every letter outside a word-pack phrase becomes x/X (same length, same
    /// case, so equal names stay equal and token parsing — "name (kind)", ", N mentions" — survives), digits and punctuation stay. Links keep
    /// their id path segments (ids are what the readers key on), everything else in them becomes "anon".
    /// </summary>
    internal sealed class TreeAnonymizer
    {
        private readonly List<string> _keep;
        public TreeAnonymizer(IEnumerable<string> phrases) => _keep = phrases.Where(p => p != null && p.Trim().Length > 1).Select(p => p.Trim()).Distinct().OrderByDescending(p => p.Length).ToList();

        public string Text(string s)
        {
            if (string.IsNullOrEmpty(s)) return s ?? "";
            if (Regex.IsMatch(s, @"^https?://\S+$")) return Url(s);
            var keep = new bool[s.Length];
            foreach (var p in _keep)
                for (var i = s.IndexOf(p, StringComparison.OrdinalIgnoreCase); i >= 0; i = s.IndexOf(p, i + p.Length, StringComparison.OrdinalIgnoreCase))
                {
                    // whole words only: "Online" inside "Onlineshop" is a name
                    var before = i == 0 || !char.IsLetterOrDigit(s[i - 1]); var after = i + p.Length == s.Length || !char.IsLetterOrDigit(s[i + p.Length]);
                    if (before && after) for (var k = i; k < i + p.Length; k++) keep[k] = true;
                }
            var sb = new StringBuilder(s.Length);
            for (var i = 0; i < s.Length; i++)
                sb.Append(keep[i] || !char.IsLetter(s[i]) ? s[i] : char.IsUpper(s[i]) ? 'X' : 'x');
            return sb.ToString();
        }

        private static readonly HashSet<string> Segments = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
            { "channels", "@me", "avatars", "icons", "emojis", "stickers", "attachments", "role-icons", "banners", "embed", "guilds", "users", "threads", "channel-icons", "clan-badges", "avatar-decoration-presets" };
        /// <summary>Discord's own hosts keep their path's ids and kinds; a file name keeps its extension; any other host becomes example.invalid.</summary>
        public static string Url(string url)
        {
            if (!Uri.TryCreate(url, UriKind.Absolute, out var u)) return "https://example.invalid/anon";
            var host = u.Host.ToLowerInvariant();
            var discord = host == "discord.com" || host.EndsWith(".discord.com") || host.EndsWith("discordapp.com") || host.EndsWith("discordapp.net");
            if (!discord) return "https://example.invalid/anon";
            var parts = u.AbsolutePath.Split('/').Select(p =>
                p.Length == 0 || Segments.Contains(p) || Regex.IsMatch(p, @"^\d+$") ? p
                : Regex.IsMatch(p, @"\.[A-Za-z0-9]{2,4}$") ? "anon" + p.Substring(p.LastIndexOf('.')) : "anon");
            return u.Scheme + "://" + host + string.Join("/", parts);
        }
    }
}

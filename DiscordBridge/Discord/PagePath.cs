using System.Text.RegularExpressions;

namespace DiscordBridge
{
    /// <summary>Discord's page path (`/channels/&lt;g|@me&gt;/&lt;c&gt;[/threads/&lt;t&gt;|/&lt;message&gt;]`, the same on both tiers) as the conversation it shows.</summary>
    internal static class PagePath
    {
        private static readonly Regex At = new Regex(@"/channels/(@me|\d+)/(\d+)(?:/threads/(\d+))?", RegexOptions.Compiled);

        /// <summary>`@me/&lt;dm&gt;` or `&lt;g&gt;/&lt;c&gt;`; null on any other page.</summary>
        public static string KeyOf(string path)
        {
            var m = At.Match(path ?? "");
            return m.Success ? m.Groups[1].Value + "/" + m.Groups[2].Value : null;
        }

        /// <summary>The channel whose message box the page shows: a panel's thread or post (`…/threads/&lt;t&gt;`), else the channel; null on any other page.</summary>
        public static string BoxOf(string path)
        {
            var m = At.Match(path ?? "");
            return !m.Success ? null : m.Groups[3].Success ? m.Groups[3].Value : m.Groups[2].Value;
        }
    }
}

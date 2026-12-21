using System;
using System.Linq;
using System.Threading.Tasks;
using Newtonsoft.Json.Linq;

namespace DiscordBridge
{
    /// <summary>
    /// The web tier's readers by id, the same calls on the live page and on a fixture (fixtures/web/*.html loaded into a host): regression runs
    /// read them live, tests replay them, the manifest pairs them with the desktop readers of the same id for parity.
    /// </summary>
    internal static class WebReplay
    {
        internal static readonly string[] Readers =
            { "servers", "dms", "channels", "members", "friends", "messages", "composer", "voice", "pins", "threads", "reactors", "voters", "forward", "switcher", "videos", "status", "upload", "quickreact", "soundgrid" };

        /// <summary>The page path: a fixture's recorded `data-db-path`, else the live location.</summary>
        internal static async Task<string> PathAsync(DiscordHost host) =>
            (await host.EvalAsync("document.documentElement.getAttribute('data-db-path')||location.pathname")).Trim('"');

        internal static async Task<JToken> ReadAsync(string reader, DiscordHost host, DiscordReader r)
        {
            async Task<JToken> Raw(string js) { var s = await host.EvalAsync(js); return string.IsNullOrEmpty(s) || s == "null" ? JValue.CreateNull() : JToken.Parse(s); }
            switch (reader)
            {
                case "servers": return JsonDiff.Shape(await r.GetServersAsync(true));
                case "dms": return JsonDiff.Shape(await r.GetDmsAsync(true));
                case "channels": { var g = GuildOf(await PathAsync(host)); return g == null ? new JArray() : JsonDiff.Shape(await r.GetChannelsAsync(g, true)); }
                case "members": return JsonDiff.Shape(await r.GetMembersAsync(true));
                case "friends": return JsonDiff.Shape(await r.GetFriendsInViewAsync());
                case "messages": return JsonDiff.Shape(await r.GetMessagesAsync(true));
                case "composer": return JsonDiff.Shape(await r.GetComposerStateAsync(true));
                case "voice": return JsonDiff.Shape(await r.GetVoiceAsync(true));
                case "pins": return JsonDiff.Shape(await r.GetPinnedAsync());
                case "threads": return await Raw(Scripts.ThreadRows());
                case "reactors": return Reactors(await Raw(Scripts.ReactionsRead()));
                case "voters": return await Raw(Scripts.VotersRead());
                case "forward": return await Raw(Scripts.ForwardState());
                case "switcher": return await Raw(Scripts.SwitcherRows());
                case "videos": return await Raw(Scripts.VideoTiles());
                case "status": return await Raw(Scripts.PopoutStatus());
                case "upload": return await Raw(Scripts.UploadTray());
                case "quickreact": return await Raw(Scripts.QuickReactRead());
                case "soundgrid": return await Raw(Scripts.SoundboardRendered()) is JArray cells
                    ? JsonDiff.Shape(cells.OfType<JObject>().Select(c => new SoundInfo { Id = (string)c["id"], Name = (string)c["name"], Emoji = (string)c["emoji"], Section = (string)c["section"], Locked = (bool?)c["locked"] == true }).ToList())
                    : JValue.CreateNull();
                default: throw new ArgumentException("unknown web reader " + reader);
            }
        }

        /// <summary>Every selector's match count on this page (`Scripts.Probe`): the web half of the hook census.</summary>
        internal static async Task<JObject> SelectorCountsAsync(DiscordHost host, DiscordReader r)
        {
            var o = new JObject();
            foreach (var p in await r.ProbeAsync(GuildOf(await PathAsync(host)) ?? "")) o[p.Name] = p.Error != null && !p.Name.StartsWith("icon:") ? -1 : p.Count;
            return o;
        }

        /// <summary>The modal's open tab as desktop reads it (`DesktopDiscord.ReactorsIn`): one ReactorInfo per rendered person; null without the modal.</summary>
        private static JToken Reactors(JToken state)
        {
            if (!(state is JObject st) || !(st["tabs"] is JArray tabs)) return JValue.CreateNull();
            var tab = tabs.OfType<JObject>().FirstOrDefault(t => (bool?)t["selected"] == true); if (tab == null) return JValue.CreateNull();
            var emoji = string.IsNullOrEmpty((string)tab["emoji"]) ? (string)tab["code"] : (string)tab["emoji"];
            return JsonDiff.Shape((st["rows"] as JArray ?? new JArray()).OfType<JObject>().Select(r => new ReactorInfo
            { Emoji = emoji, EmojiCount = (int?)tab["count"] ?? 0, Name = (string)r["name"], Username = (string)r["username"], AvatarUrl = (string)r["avatar"] }).ToList());
        }

        private static string GuildOf(string path)
        {
            var m = System.Text.RegularExpressions.Regex.Match(path ?? "", @"^/channels/(\d+)/");
            return m.Success ? m.Groups[1].Value : null;
        }
    }
}

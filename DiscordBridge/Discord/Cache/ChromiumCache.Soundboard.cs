using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;
using Newtonsoft.Json.Linq;

namespace DiscordBridge
{
    /// <summary>
    /// Soundboard sounds a client fetched: Discord's own (`/soundboard-default-sounds`: [{sound_id, name, emoji_id, emoji_name, …}], held by
    /// Discord Desktop's cache) and one server's (`/guilds/&lt;id&gt;/soundboard-sounds`: {items:[…]}). Server sounds otherwise arrive over the gateway.
    /// </summary>
    public sealed partial class ChromiumCache
    {
        private static readonly Regex SoundboardSounds = new Regex(@"^/api/v\d+/(?:soundboard-default-sounds|guilds/(\d+)/soundboard-sounds)/?$", RegexOptions.Compiled);
        private readonly Dictionary<string, SoundInfo> _sounds = new Dictionary<string, SoundInfo>();

        private static bool IsSoundboard(string path) => SoundboardSounds.IsMatch(path);

        /// <summary>Under `_users`' lock (the scan's).</summary>
        private void AddSounds(JToken body) { foreach (var s in SoundsOf(body)) _sounds[s.Id] = s; }

        /// <summary>A soundboard response's sounds in its order; `Section` null (the view-model names Discord's own and each server's).</summary>
        internal static List<SoundInfo> SoundsOf(JToken body)
        {
            var items = body is JArray ? Objects(body) : body is JObject o ? Objects(o["items"]) : Enumerable.Empty<JObject>();
            return items.Select(x =>
            {
                var id = (string)x["sound_id"]; if (string.IsNullOrEmpty(id)) return null;
                var emojiId = (string)x["emoji_id"]; var emojiName = (string)x["emoji_name"];
                var guild = (string)x["guild_id"];
                return new SoundInfo
                {
                    Id = id, Name = (string)x["name"] ?? "", ServerId = string.IsNullOrEmpty(guild) || guild == "0" ? null : guild,
                    Emoji = !string.IsNullOrEmpty(emojiId) ? "<:" + (string.IsNullOrEmpty(emojiName) ? "_" : emojiName) + ":" + emojiId + ">" : string.IsNullOrEmpty(emojiName) ? null : emojiName,
                    Locked = x["available"] is JValue a && a.Type == JTokenType.Boolean && !(bool)a,
                };
            }).Where(s => s != null).ToList();
        }

        /// <summary>Every sound learned from the caches (Discord's own first, then servers', each in response order); copies.</summary>
        public List<SoundInfo> Sounds()
        {
            lock (_users) return _sounds.Values.OrderBy(s => s.ServerId == null ? 0 : 1)
                .Select(s => new SoundInfo { Id = s.Id, Name = s.Name, Emoji = s.Emoji, ServerId = s.ServerId, Locked = s.Locked }).ToList();
        }
    }
}

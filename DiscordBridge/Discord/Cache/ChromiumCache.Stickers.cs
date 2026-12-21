using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;
using Newtonsoft.Json.Linq;

namespace DiscordBridge
{
    /// <summary>
    /// Stickers both clients fetched: Discord's own packs (`/sticker-packs?locale=…`: {sticker_packs:[{name, stickers:[…]}]}, one pack
    /// `/sticker-packs/&lt;id&gt;`) and single stickers (`/stickers/&lt;id&gt;`, a server's own with its `guild_id`). Server sticker lists come from the
    /// gateway, never the cache: only what a client looked up.
    /// </summary>
    public sealed partial class ChromiumCache
    {
        private static readonly Regex StickerPacks = new Regex(@"^/api/v\d+/sticker-packs(/\d+)?/?$", RegexOptions.Compiled);
        private static readonly Regex OneSticker = new Regex(@"^/api/v\d+/stickers/\d+/?$", RegexOptions.Compiled);
        private readonly List<(string pack, List<StickerInfo> stickers)> _packs = new List<(string, List<StickerInfo>)>();
        private readonly Dictionary<string, StickerInfo> _serverStickers = new Dictionary<string, StickerInfo>();
        private readonly Dictionary<string, (StickerInfo sticker, string channel)> _chatStickers = new Dictionary<string, (StickerInfo, string)>();

        private static bool IsSticker(string path) => StickerPacks.IsMatch(path) || OneSticker.IsMatch(path);

        /// <summary>Under `_users`' lock (the scan's).</summary>
        private void AddStickers(JToken body)
        {
            foreach (var g in StickersOf(body).GroupBy(s => s.Pack))
            {
                if (g.Key == null) { foreach (var s in g.Where(x => x.ServerId != null)) _serverStickers[s.Id] = s; continue; }
                var at = _packs.FindIndex(x => x.pack == g.Key);
                if (at >= 0) _packs[at] = (g.Key, g.ToList()); else _packs.Add((g.Key, g.ToList()));
            }
        }

        /// <summary>A sticker response's stickers: a packs list or one pack (each sticker's Pack = its pack's name, in the pack's sort order), else one sticker (no Pack).</summary>
        internal static List<StickerInfo> StickersOf(JToken body)
        {
            if (!(body is JObject o)) return new List<StickerInfo>();
            var packs = o["sticker_packs"] is JArray all ? all.OfType<JObject>() : o["stickers"] is JArray ? new[] { o } : null;
            if (packs == null) { var one = ReadSticker(o, null)?.Info; return one == null ? new List<StickerInfo>() : new List<StickerInfo> { one }; }
            return packs.Where(p => !string.IsNullOrEmpty((string)p["name"]))
                .SelectMany(p => Objects(p["stickers"]).Select(x => ReadSticker(x, (string)p["name"])).Where(x => x != null).OrderBy(x => x.Value.SortValue).Select(x => x.Value.Info)).ToList();
        }

        private static (StickerInfo Info, int SortValue)? ReadSticker(JObject o, string pack)
        {
            var id = (string)o?["id"]; if (string.IsNullOrEmpty(id)) return null;
            var format = (int?)o["format_type"] ?? 0;
            var info = new StickerInfo
            {
                Id = id, Name = (string)o["name"] ?? "", Format = format, Description = (string)o["description"] ?? "",
                ServerId = (string)o["guild_id"], Pack = pack, Url = StickerInfo.ImageOf(id, format),
            };
            return (info, (int?)o["sort_value"] ?? 0);
        }

        /// <summary>A message's `sticker_items` ({id, name, format_type}: no server, no description). Under `_users`' lock.</summary>
        private void AddChatStickers(string channel, JObject m)
        {
            foreach (var it in Objects(m["sticker_items"]))
            {
                var id = (string)it["id"]; if (string.IsNullOrEmpty(id)) continue;
                _chatStickers[id] = (new StickerInfo { Id = id, Name = (string)it["name"] ?? "", Format = (int?)it["format_type"] ?? 0 }, channel);
            }
        }

        /// <summary>
        /// Server stickers by id for naming the desktop picker's cells: looked-up ones (`/stickers/&lt;id&gt;`: server, description), then ones seen in
        /// chat, attributed to the server of the channel they were sent in (Description null: matched by name only).
        /// </summary>
        public List<StickerInfo> KnownServerStickers()
        {
            lock (_users)
            {
                var list = _serverStickers.Values.Select(Copy).ToList();
                foreach (var c in _chatStickers.Values)
                {
                    if (_serverStickers.ContainsKey(c.sticker.Id) || !_guildOf.TryGetValue(c.channel ?? "", out var g)) continue;
                    var s = Copy(c.sticker); s.ServerId = g; s.Description = null; list.Add(s);
                }
                return list;
            }
        }

        /// <summary>Discord's packs in the order the response lists them, then the server stickers seen; new instances each call.</summary>
        public List<StickerInfo> Stickers()
        {
            lock (_users)
                return _packs.SelectMany(p => p.stickers).Concat(_serverStickers.Values.OrderBy(s => s.ServerId).ThenBy(s => s.Id, Comparer<string>.Create(Snowflake.Compare)))
                    .Select(Copy).ToList();
        }
        private static StickerInfo Copy(StickerInfo s) => new StickerInfo
        { Id = s.Id, Name = s.Name, Format = s.Format, Description = s.Description, ServerId = s.ServerId, Pack = s.Pack, Url = s.Url };
    }
}

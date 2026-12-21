using System.Collections.Generic;
using System.Linq;
using SqlNado;

namespace DiscordBridge
{
    /// <summary>Stickers by id (facts for every account: name, pack, server, format, description), from the pickers and Discord's HTTP cache.</summary>
    public sealed partial class CacheStore
    {
        [SQLiteTable(Name = "stickers")]
        public sealed class StickerRow
        {
            [SQLiteColumn(IsPrimaryKey = true)] public string Id { get; set; }
            public string Server { get; set; }                                   // the server whose sticker it is; null for Discord's packs
            public long Seen { get; set; }
            public string Data { get; set; }                                     // StickerInfo without its usability
        }

        /// <summary>Usability is per conversation and account: never stored here.</summary>
        public void PutStickers(IEnumerable<StickerInfo> stickers) => Tx(() =>
        {
            foreach (var s in stickers.Where(x => !string.IsNullOrEmpty(x.Id)))
                _db.Save(new StickerRow { Id = s.Id, Server = s.ServerId, Seen = Now, Data = J(new StickerInfo { Id = s.Id, Name = s.Name, Format = s.Format, Pack = s.Pack, ServerId = s.ServerId, Description = s.Description, Url = s.Url }) });
        });
        /// <summary>Server stickers with a real id (not the desktop picker's `label:` ones): facts for naming the app's picker cells.</summary>
        public List<StickerInfo> ServerStickers() => Q(() => _db.Load<StickerRow>("SELECT * FROM stickers WHERE Server IS NOT NULL").ToList())
            .Where(r => !r.Id.StartsWith("label:")).Select(r => D<StickerInfo>(r.Data)).Where(s => s != null).ToList();
        public StickerInfo Sticker(string id) => string.IsNullOrEmpty(id) ? null : D<StickerInfo>(Q(() => _db.LoadByPrimaryKey<StickerRow>(id))?.Data);
    }
}

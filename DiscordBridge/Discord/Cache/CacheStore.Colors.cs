using System.Collections.Generic;
using System.Linq;
using SqlNado;

namespace DiscordBridge
{
    /// <summary>Name colors per server (`NameColors`): a user's role color as their message headers showed it; the newest sighting wins.</summary>
    public sealed partial class CacheStore
    {
        [SQLiteTable(Name = "name_colors")]
        public sealed class NameColorRow
        {
            [SQLiteColumn(IsPrimaryKey = true)] public string Key { get; set; }   // guild|user
            public string Guild { get; set; }
            public string User { get; set; }
            public string Color { get; set; }                                    // "#rrggbb"
            public long Seen { get; set; }
        }

        /// <summary>Newer wins.</summary>
        public void PutNameColors(IEnumerable<NameColorRow> rows) => Tx(() =>
        {
            foreach (var r in rows) { r.Key = r.Guild + "|" + r.User; var have = _db.LoadByPrimaryKey<NameColorRow>(r.Key); if (have == null || have.Seen <= r.Seen) _db.Save(r); }
        });
        public List<NameColorRow> NameColors() => Q(() => _db.LoadAll<NameColorRow>().ToList());
    }
}

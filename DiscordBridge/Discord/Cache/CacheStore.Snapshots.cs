using System;
using System.Collections.Generic;
using System.Linq;

namespace DiscordBridge
{
    public sealed partial class CacheStore
    {
        internal sealed class ListSnapshot
        {
            internal readonly string Account, Kind;
            internal readonly bool Append;
            internal readonly IReadOnlyList<(string Id, string Data)> Items;
            internal ListSnapshot(string account, string kind, bool append, List<(string, string)> items)
            { Account = account; Kind = kind; Append = append; Items = items.AsReadOnly(); }
        }

        // Serialize before queuing: observable rows can change while a previous write is running.
        internal static ListSnapshot Snapshot<T>(string account, string kind, IEnumerable<T> items, Func<T, string> id, bool append = false) =>
            new ListSnapshot(account, kind, append, items.Select(item => (Id: id(item), Data: J(item))).Where(item => !string.IsNullOrEmpty(item.Id)).ToList());

        internal void PutLists(IEnumerable<ListSnapshot> snapshots) => Tx(() =>
        {
            foreach (var snapshot in snapshots)
            {
                if (string.IsNullOrEmpty(snapshot.Account)) continue;
                var account = snapshot.Account; var kind = snapshot.Kind;
                var have = _db.Load<ListRow>("SELECT * FROM lists WHERE Account = ? AND Kind = ?", account, kind).ToDictionary(row => row.ItemId);
                var keep = new HashSet<string>(); var changed = false;
                var pos = snapshot.Append && have.Count != 0 ? have.Values.Max(row => row.Pos) + 1 : 0;
                foreach (var item in snapshot.Items)
                {
                    var position = pos++; keep.Add(item.Id);
                    if (have.TryGetValue(item.Id, out var old) && old.Pos == position && old.Data == item.Data) continue;
                    var row = new ListRow { Key = account + "|" + kind + "|" + item.Id, Account = account, Kind = kind, ItemId = item.Id, Pos = position, Seen = Now, Data = item.Data };
                    _db.Save(row); have[item.Id] = row; changed = true;
                }
                if (!snapshot.Append)
                    foreach (var removed in have.Values.Where(row => !keep.Contains(row.ItemId))) { _db.ExecuteNonQuery("DELETE FROM lists WHERE Key = ?", removed.Key); changed = true; }
                if (changed && kind.StartsWith("members/", StringComparison.Ordinal)) _identityVersion++;
            }
        });
    }
}

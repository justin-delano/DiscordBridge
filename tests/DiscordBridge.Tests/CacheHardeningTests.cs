using System;
using System.IO;
using System.Linq;
using System.Reflection;
using SqlNado;
using Xunit;

namespace DiscordBridge.Tests
{
    public sealed class CacheHardeningTests : IDisposable
    {
        private readonly string _path = Path.Combine(Path.GetTempPath(), "DiscordBridge.Tests", Guid.NewGuid().ToString("N") + ".db");
        private readonly CacheStore _cache;
        public CacheHardeningTests() { _cache = new CacheStore(_path); }
        public void Dispose() { _cache.Dispose(); File.Delete(_path); }
        private static MessageInfo Row(int id) => new MessageInfo { Id = id.ToString(), Text = "row" };
        private SQLiteDatabase Db => (SQLiteDatabase)typeof(CacheStore).GetField("_db", BindingFlags.Instance | BindingFlags.NonPublic).GetValue(_cache);

        [Fact]
        public void Unchanged_lists_write_no_rows_and_snapshots_preserve_values_order_and_removals()
        {
            var a = new DmInfo { Id = "1", Name = "first" }; var b = new DmInfo { Id = "2", Name = "second" };
            var list = new[] { a, b };
            _cache.PutList("account", "dms", list, row => row.Id);
            var changes = Db.ExecuteScalar<long>("SELECT total_changes()");
            _cache.PutList("account", "dms", list, row => row.Id);
            Assert.Equal(changes, Db.ExecuteScalar<long>("SELECT total_changes()"));
            var snapshot = CacheStore.Snapshot("account", "dms", new[] { b, a }, row => row.Id);
            a.Name = "mutated after capture";
            _cache.PutLists(new[] { snapshot });
            Assert.Equal(new[] { "second", "first" }, _cache.List<DmInfo>("account", "dms").Select(row => row.Name));
            _cache.PutList("account", "dms", new[] { a }, row => row.Id);
            Assert.Equal("1", Assert.Single(_cache.List<DmInfo>("account", "dms")).Id);
            _cache.PutList("account", "dms", new[] { b }, row => row.Id, append: true);
            Assert.Equal(new[] { "1", "2" }, _cache.List<DmInfo>("account", "dms").Select(row => row.Id));
            _cache.PutList("another", "dms", new[] { b }, row => row.Id);
            _cache.PutList("account", "dms", Array.Empty<DmInfo>(), row => row.Id);
            Assert.Empty(_cache.List<DmInfo>("account", "dms")); Assert.Single(_cache.List<DmInfo>("another", "dms"));
        }

        [Fact]
        public void Counts_survive_edits_source_upgrades_deletes_retention_clear_and_other_connections()
        {
            Assert.Equal(Tuple.Create(0L, 0L), _cache.Stats());
            _cache.Touch(new CacheStore.Conversation { Id = "g/c", Name = "chat" });
            _cache.Touch(new CacheStore.Conversation { Id = "g/c", Name = "renamed" });
            _cache.Upsert("g/c", new[] { Row(1) });
            var beforeEdit = _cache.Stats();
            _cache.Upsert("g/c", new[] { Row(1) });
            Assert.Same(beforeEdit, _cache.Stats());
            _cache.Upsert("g/c", new[] { Row(2) }, CacheStore.Http);
            Assert.Equal(Tuple.Create(1L, 1L), _cache.Stats());
            _cache.Upsert("g/c", new[] { Row(2) });
            _cache.Upsert("g/c", new[] { Row(1) }, CacheStore.Http);
            Assert.Equal(Tuple.Create(2L, 1L), _cache.Stats());
            _cache.Delete("1"); _cache.Delete("missing");
            Assert.Equal(Tuple.Create(1L, 1L), _cache.Stats());
            _cache.Upsert("g/c", Enumerable.Range(3, CacheStore.MessagesPerConversation + 3).Select(Row));
            Assert.Equal(Tuple.Create((long)CacheStore.MessagesPerConversation, 1L), _cache.Stats());
            using (var other = new CacheStore(_path))
            {
                other.Upsert("g/other", new[] { Row(9000) });
                Assert.Equal(Tuple.Create((long)CacheStore.MessagesPerConversation + 1, 1L), _cache.Stats());
                other.Clear();
                Assert.Equal(Tuple.Create(0L, 0L), _cache.Stats());
            }
            _cache.Upsert("g/c", new[] { Row(1) }); _cache.Clear();
            Assert.Equal(Tuple.Create(0L, 0L), _cache.Stats());
        }

        [Fact]
        public void Rolled_back_writes_invalidate_maintained_counts()
        {
            _cache.Stats();
            Assert.Throws<InvalidOperationException>(() => _cache.Upsert("g/c", BrokenRows()));
            Assert.Equal(Tuple.Create(0L, 0L), _cache.Stats());
        }
        private static System.Collections.Generic.IEnumerable<MessageInfo> BrokenRows()
        { yield return Row(1); throw new InvalidOperationException("rollback"); }

        [Fact]
        public void Guild_member_lookup_joins_only_the_requested_guild_and_uses_its_index()
        {
            _cache.PutUsers(Enumerable.Range(0, 4000).Select(i => new CacheStore.UserRow { Id = i.ToString(), Username = "u" + i, Seen = 1 }));
            _cache.PutServerMembers(Enumerable.Range(0, 4000).Select(i => new CacheStore.ServerMember { Guild = (i % 20).ToString(), User = i.ToString(), Nick = "nick" + i }));
            var users = _cache.UsersInGuild("3");
            Assert.Equal(200, users.Count); Assert.All(users, u => Assert.Equal(3, int.Parse(u.Id) % 20));
            Assert.Contains(users, u => u.Username == "u3" && u.Nick == "nick3");
            var plan = Db.Load<CacheQualityTests.Plan>("EXPLAIN QUERY PLAN SELECT u.Id, u.Username, u.GlobalName, m.Nick FROM server_members m JOIN users u ON u.Id=m.User WHERE m.Guild=?", "3").ToList();
            Assert.Contains(plan, p => p.Detail.Contains("ix_server_members_Guild"));
            Assert.DoesNotContain(plan, p => p.Detail.Contains("SCAN"));
        }

        [Fact]
        public void Closed_stores_reject_late_reads_and_writes_before_calling_sqlite()
        {
            _cache.Dispose();
            Assert.Throws<ObjectDisposedException>(() => _cache.Stats());
            Assert.Throws<ObjectDisposedException>(() => _cache.Touch(new CacheStore.Conversation { Id = "g/c" }));
            Assert.Throws<ObjectDisposedException>(() => _cache.PutAccount("web", "account"));
        }
    }
}

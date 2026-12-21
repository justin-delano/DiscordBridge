using System;
using System.IO;
using System.Linq;
using SqlNado;
using Xunit;

namespace DiscordBridge.Tests
{
    public class CacheQualityTests
    {
        private static string TempDb() => Path.Combine(Path.GetTempPath(), "DiscordBridge.Tests", Guid.NewGuid().ToString("N") + ".db");
        private static MessageInfo Row(string id, string text) => new MessageInfo { Id = id, Text = text, Author = "author" };
        public sealed class Plan { public string Detail { get; set; } }

        [Fact]
        public void History_uses_the_numeric_index_and_orders_across_snowflake_lengths()
        {
            var path = TempDb();
            try
            {
                using (var c = new CacheStore(path))
                {
                    c.Upsert("@me/1", new[] { Row("999", "old"), Row("1000", "new"), Row("1001", "newest") });
                    Assert.Equal(new[] { "1000", "1001" }, c.Recent("@me/1", 2).Select(m => m.Id));
                    Assert.Equal(new[] { "999", "1000" }, c.Recent("@me/1", 2, "1001").Select(m => m.Id));
                }
                using (var db = new SQLiteDatabase(path))
                {
                    var plan = db.Load<Plan>("EXPLAIN QUERY PLAN SELECT * FROM messages WHERE Conversation = ? AND Source <> ? ORDER BY CAST(Id AS INTEGER) DESC LIMIT ?", "@me/1", CacheStore.Http, 600).ToList();
                    Assert.Contains(plan, p => p.Detail.Contains("ix_messages_Conversation_Number"));
                    Assert.DoesNotContain(plan, p => p.Detail.Contains("TEMP B-TREE"));
                }
            }
            finally { File.Delete(path); }
        }

        [Fact]
        public void Search_survives_legacy_index_upgrade_edits_deletions_and_reopen()
        {
            var path = TempDb(); bool fts;
            try
            {
                using (var c = new CacheStore(path)) { fts = c.FullTextEnabled; c.Upsert("@me/1", new[] { Row("1", "original"), Row("2", "removed") }); }
                using (var db = new SQLiteDatabase(path))
                {
                    if (fts)
                    {
                        db.ExecuteNonQuery("DROP TABLE messages_fts_v2");
                        db.ExecuteNonQuery("CREATE VIRTUAL TABLE messages_fts USING fts5(Id UNINDEXED, Text, Author)");
                        db.ExecuteNonQuery("INSERT INTO messages_fts(Id, Text, Author) VALUES ('1', 'original', 'author')");
                    }
                }
                using (var c = new CacheStore(path))
                {
                    Assert.Equal(fts, c.FullTextEnabled);
                    Assert.Single(c.Search("original")); Assert.Single(c.Search("removed"));
                    c.Upsert("@me/1", new[] { Row("1", "edited") }); c.Delete("2");
                    Assert.Empty(c.Search("original")); Assert.Empty(c.Search("removed")); Assert.Single(c.Search("edited"));
                    c.Upsert(null, new[] { Row("3", "http-only") }, CacheStore.Http);
                    Assert.Empty(c.Search("http-only"));
                }
                using (var c = new CacheStore(path)) { Assert.Single(c.Search("edited")); c.Clear(); Assert.Empty(c.Search("edited")); }
                if (fts) using (var db = new SQLiteDatabase(path)) Assert.Equal(0L, db.ExecuteScalar<long>("SELECT COUNT(*) FROM sqlite_master WHERE name = 'messages_fts'"));
            }
            finally { File.Delete(path); }
        }
    }
}

using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Threading;
using System.Threading.Tasks;
using Xunit;

namespace DiscordBridge.Tests
{
    [Collection("ViewModel")]
    public class ViewModelHardeningTests : ViewModelTestBase
    {
        private static TaskCompletionSource<List<MessageInfo>> RowsGate() => new TaskCompletionSource<List<MessageInfo>>(TaskCreationOptions.RunContinuationsAsynchronously);
        private static List<MessageInfo> Page(params string[] ids) => ids.Select(id => new MessageInfo { Id = id, Text = id }).ToList();
        private Task HistoryLoad => (Task)typeof(BridgeViewModel).GetField("_historyLoad", BindingFlags.Instance | BindingFlags.NonPublic).GetValue(_vm);

        [Fact]
        public async Task History_rejects_the_first_A_after_switching_from_A_to_B_to_A()
        {
            var reads = new Queue<TaskCompletionSource<List<MessageInfo>>>();
            var a = RowsGate(); var b = RowsGate(); var latest = RowsGate();
            reads.Enqueue(a); reads.Enqueue(b); reads.Enqueue(latest);
            _vm.HistoryReader = (key, count, before) => reads.Dequeue().Task;
            _vm.HistoryKey = "g/a"; var firstLoad = HistoryLoad;
            _vm.HistoryKey = "g/b"; var secondLoad = HistoryLoad;
            _vm.HistoryKey = "g/a"; var latestLoad = HistoryLoad;
            latest.SetResult(Page("300")); await Within(latestLoad, "latest history");
            a.SetResult(Page("100")); b.SetResult(Page("200"));
            await Within(Task.WhenAll(firstLoad, secondLoad), "stale histories");
            Assert.Equal("300", Assert.Single(_vm.HistoryMessages).Id);
        }

        [Fact]
        public async Task Clearing_history_invalidates_reads_that_were_already_pending()
        {
            var read = RowsGate();
            _vm.HistoryReader = (key, count, before) => read.Task;
            _vm.HistoryKey = "g/a"; var load = HistoryLoad;
            await _vm.RunAsync("history.clear");
            read.SetResult(Page("100")); await Within(load, "stale history after clear");
            Assert.Empty(_vm.HistoryMessages); Assert.True(_vm.HistoryMessagesDone);
            _vm.HistoryReader = null;
            await _vm.RunAsync("history.show:g/a");
            Assert.Empty(_vm.HistoryMessages);
        }

        [Fact]
        public async Task Pagination_from_an_old_generation_cannot_insert_rows_into_a_new_view()
        {
            var more = RowsGate();
            _vm.HistoryReader = (key, count, before) => before != null ? more.Task : Task.FromResult(Page(Enumerable.Range(100, 100).Select(i => i.ToString()).ToArray()));
            await _vm.RunAsync("history.show:g/a");
            var paging = _vm.RunAsync("history.more");
            _vm.HistoryReader = (key, count, before) => Task.FromResult(Page("300"));
            _vm.HistoryKey = "g/b"; await HistoryLoad;
            more.SetResult(Page("50")); await Within(paging, "old history page");
            Assert.Equal("300", Assert.Single(_vm.HistoryMessages).Id);
        }

        [Fact]
        public async Task Shutdown_drains_a_pending_history_read_without_publishing_its_result()
        {
            var read = RowsGate();
            _vm.HistoryReader = (key, count, before) => read.Task;
            _vm.HistoryKey = "g/a";
            var stop = _vm.StopAsync(); Assert.False(stop.IsCompleted);
            read.SetResult(Page("100")); await Within(stop, "history shutdown");
            Assert.Empty(_vm.HistoryMessages);
        }

        private void Write(Action action) => typeof(BridgeViewModel).GetMethod("Write", BindingFlags.Instance | BindingFlags.NonPublic).Invoke(_vm, new object[] { action });
        private void Save(IEnumerable<DmInfo> items) => typeof(BridgeViewModel).GetMethod("Save", BindingFlags.Instance | BindingFlags.NonPublic).MakeGenericMethod(typeof(DmInfo))
            .Invoke(_vm, new object[] { _web, "dms", items, (Func<DmInfo, string>)(row => row.Id) });

        [Fact]
        public async Task Queued_list_saves_coalesce_and_capture_values_before_rows_mutate()
        {
            _cache.PutAccount("web", "account");
            var db = (SqlNado.SQLiteDatabase)typeof(CacheStore).GetField("_db", BindingFlags.Instance | BindingFlags.NonPublic).GetValue(_cache);
            var initial = db.ExecuteScalar<long>("SELECT total_changes()");
            _cache.PutList("account", "reference", new[] { new DmInfo { Id = "1", Name = "reference" } }, row => row.Id);
            var changes = db.ExecuteScalar<long>("SELECT total_changes()");
            var singleSave = changes - initial;
            using (var blocked = new ManualResetEventSlim())
            {
                Write(() => { if (!blocked.Wait(5000)) throw new TimeoutException("test writer gate"); });
                try
                {
                    var row = new DmInfo { Id = "1", Name = "first" };
                    Save(new[] { row }); row.Name = "last captured"; Save(new[] { row }); row.Name = "later mutation";
                }
                finally { blocked.Set(); }
                await Within(_vm.CacheWrites, "list writes");
            }
            Assert.Equal("last captured", Assert.Single(_cache.List<DmInfo>("account", "dms")).Name);
            Assert.Equal(changes + singleSave, db.ExecuteScalar<long>("SELECT total_changes()"));
        }

        [Fact]
        public async Task Other_writes_form_ordering_barriers_between_list_batches()
        {
            _cache.PutAccount("web", "account"); string between = null;
            using (var blocked = new ManualResetEventSlim())
            {
                Write(() => { if (!blocked.Wait(5000)) throw new TimeoutException("test writer gate"); });
                try
                {
                    Save(new[] { new DmInfo { Id = "1", Name = "before" } });
                    Write(() => between = _cache.List<DmInfo>("account", "dms").Single().Name);
                    Save(new[] { new DmInfo { Id = "1", Name = "after" } });
                }
                finally { blocked.Set(); }
                await Within(_vm.CacheWrites, "ordered lists");
            }
            Assert.Equal("before", between); Assert.Equal("after", _cache.List<DmInfo>("account", "dms").Single().Name);
        }

        private object KnownMembers() => typeof(BridgeViewModel).GetMethod("KnownServerMembers", BindingFlags.Instance | BindingFlags.NonPublic).Invoke(_vm, null);

        [Fact]
        public async Task A_failed_member_query_does_not_mark_the_old_snapshot_as_current()
        {
            await _vm.RunAsync("guild.open:100");
            const string id = "123456789012345678";
            _cache.PutUsers(new[] { new CacheStore.UserRow { Id = id, Username = "before", Seen = 1 } });
            _cache.PutServerMembers(new[] { new CacheStore.ServerMember { Guild = "100", User = id } });
            KnownMembers();
            _cache.PutUsers(new[] { new CacheStore.UserRow { Id = id, Username = "after", Seen = 2 } });
            var db = (SqlNado.SQLiteDatabase)typeof(CacheStore).GetField("_db", BindingFlags.Instance | BindingFlags.NonPublic).GetValue(_cache);
            db.ExecuteNonQuery("ALTER TABLE server_members RENAME TO held_members");
            try { Assert.Throws<TargetInvocationException>(() => KnownMembers()); }
            finally { db.ExecuteNonQuery("ALTER TABLE held_members RENAME TO server_members"); }
            Assert.Contains((IEnumerable<(object item, string[] names)>)KnownMembers(), row => row.item is MemberInfo member && member.Name == "after");
        }

        [Fact]
        public async Task Mention_member_snapshot_is_reused_and_invalidated_by_identity_changes()
        {
            await _vm.RunAsync("guild.open:100");
            _cache.PutUsers(new[] { new CacheStore.UserRow { Id = "123456789012345678", Username = "user", Seen = 1 } });
            _cache.PutServerMembers(new[] { new CacheStore.ServerMember { Guild = "100", User = "123456789012345678", Nick = "nick" } });
            var original = KnownMembers(); Assert.Same(original, KnownMembers());
            _cache.PutServerMembers(new[] { new CacheStore.ServerMember { Guild = "100", User = "123456789012345678", Nick = "new nick" } });
            var changed = KnownMembers(); Assert.NotSame(original, changed); Assert.Same(changed, KnownMembers());
            Assert.Contains((IEnumerable<(object item, string[] names)>)changed, row => row.item is MemberInfo member && member.Name == "new nick");
            _cache.Clear(); Assert.NotSame(changed, KnownMembers());
        }
    }
}

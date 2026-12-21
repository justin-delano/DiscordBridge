using System;
using System.IO;
using System.Diagnostics;
using System.Linq;
using System.Threading;
using System.Windows.Threading;
using Newtonsoft.Json;
using SqlNado;

namespace DiscordBridge
{
    /// <summary>
    /// discord_cache.db: everything the plugin learned, from any source (live desktop/web reads, Discord's HTTP caches), kept across restarts.
    /// Shape: each table = the columns it is queried by + `Seen` + `Data` (the whole model as JSON), so a new model field needs no schema
    /// change, a new queried column is one property (SynchronizeSchema adds it), a new entity is one row class + one line in `Tables`.
    /// Per-account display lists live in one table (`lists`, by kind). Storage carries everything; what is shown is the reader's rule.
    /// SQLite via Playnite's SQLNado (lib\SQLNado.dll): `Load&lt;T&gt;(sql)` runs `sql` verbatim, so every query is a full SELECT.
    /// </summary>
    public sealed partial class CacheStore : IDisposable
    {
        public const string Live = "live", Http = "http-cache";
        public const int MessagesPerConversation = 5000;   // owner: messages capped, everything else kept

        private readonly SQLiteDatabase _db;
        private readonly object _lock = new object();
        private readonly bool _fts;
        private bool _disposed;
        public string Path { get; }
        /// <summary>What the constructor could not set up (FTS5 missing → LIKE); the plugin logs it once it has subscribed.</summary>
        public string Note { get; }
        public bool FullTextEnabled => _fts;

        private static readonly Type[] Tables =
        {
            typeof(Row), typeof(Conversation), typeof(UserRow), typeof(ServerMember), typeof(ChannelUser), typeof(MemberName),
            typeof(ServerRow), typeof(ChannelRow), typeof(PinRow), typeof(EmojiRow), typeof(ListRow), typeof(AccountRow),
            typeof(NameColorRow), typeof(StickerRow), typeof(EmojiAssetRow),
        };

        private static readonly object OpenLock = new object();
        public CacheStore(string path)
        {
            Path = path;
            Directory.CreateDirectory(System.IO.Path.GetDirectoryName(path) ?? ".");
            lock (OpenLock)
            {   // two stores opening at once threw NullReferenceException inside SQLNado's constructor
                _db = new SQLiteDatabase(path);
                foreach (var t in Tables) _db.SynchronizeSchema(t);
                foreach (var ix in new[] { "messages(ChannelId)", "server_members(Guild)", "channel_users(Channel)", "channels(Guild)", "channels(ParentId)", "pins(Channel)", "lists(Account, Kind)" })
                    _db.ExecuteNonQuery("CREATE INDEX IF NOT EXISTS ix_" + ix.Replace("(", "_").Replace(", ", "_").Replace(")", "") + " ON " + ix);
                _db.ExecuteNonQuery("CREATE INDEX IF NOT EXISTS ix_messages_Conversation_Number ON messages(Conversation, CAST(Id AS INTEGER))");
                _db.ExecuteNonQuery("DROP INDEX IF EXISTS ix_messages_Conversation_Id");
                try
                {
                    _db.RunTransaction(() =>
                    {
                        var exists = _db.ExecuteScalar<long>("SELECT COUNT(*) FROM sqlite_master WHERE name = 'messages_fts_v2'") > 0;
                        _db.ExecuteNonQuery("CREATE VIRTUAL TABLE IF NOT EXISTS messages_fts_v2 USING fts5(Text, Author)");
                        if (!exists) _db.ExecuteNonQuery("INSERT INTO messages_fts_v2(rowid, Text, Author) SELECT rowid, COALESCE(Text, ''), COALESCE(Author, '') FROM messages WHERE Source = ?", Live);
                        _db.ExecuteNonQuery("DROP TABLE IF EXISTS messages_fts");
                    });
                    _fts = true;
                }
                catch (Exception ex) { Note = "FTS5 unavailable, using LIKE: " + ex.Message; }
                DiscordBridge.Emoji.MarkAnimated(_db.Load<EmojiRow>("SELECT * FROM emojis WHERE Animated = 1").Select(e => e.Id).ToList());
            }
        }

        private static long Now => DateTimeOffset.UtcNow.ToUnixTimeSeconds();
        private static string J(object o) => o == null ? null : JsonConvert.SerializeObject(o);
        private static T D<T>(string s) where T : class { if (string.IsNullOrEmpty(s)) return null; try { return JsonConvert.DeserializeObject<T>(s); } catch { return null; } }
        /// <summary>One transaction under the store's lock (SQLNado is called from the UI thread, the desktop worker and the cache scan).</summary>
        private void EnsureOpen() { if (_disposed) throw new ObjectDisposedException(nameof(CacheStore)); }
        private void Tx(Action a, [System.Runtime.CompilerServices.CallerMemberName] string caller = null)
        {
            using (Hold(caller))
            {
                EnsureOpen();
                try { _db.RunTransaction(a); }
                catch { _stats = null; _identityVersion++; throw; }
            }
        }
        private T Q<T>(Func<T> f, [System.Runtime.CompilerServices.CallerMemberName] string caller = null) { using (Hold(caller)) { EnsureOpen(); return f(); } }

        /// <summary>A UI-thread wait of at least this long is logged with its caller (the reads worth moving off the UI thread).</summary>
        private const int SlowUiWaitMs = 100;
        /// <summary>Set by the plugin: "[cache] ui waited …" lines.</summary>
        public static Action<string> Log;
        /// <summary>The store's lock. A contended Monitor.Enter on an STA thread waits in the CLR's pumping wait, which dispatches messages
        /// sent to the window meanwhile (WPF's own note in DispatcherSynchronizationContext.Wait): on Playnite's UI thread clicks right after a
        /// start came late, the shell's restore was peeked and left in the queue (ProcessWatch had the same wait). With the dispatcher's
        /// processing disabled that Wait calls WaitForMultipleObjectsEx: a plain block, nothing dispatched. Holders run SQLite only and never
        /// wait for the UI thread.</summary>
        private Held Hold([System.Runtime.CompilerServices.CallerMemberName] string caller = null)
        {
            if (Monitor.TryEnter(_lock)) return new Held(_lock);
            var ui = Dispatcher.FromThread(Thread.CurrentThread);
            if (ui == null) { Monitor.Enter(_lock); return new Held(_lock); }
            var waited = Stopwatch.StartNew(); var prior = SynchronizationContext.Current;
            if (!(prior is DispatcherSynchronizationContext)) SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext(ui));   // the CLR asks the current context to wait
            try { using (ui.DisableProcessing()) Monitor.Enter(_lock); }
            finally { if (!(prior is DispatcherSynchronizationContext)) SynchronizationContext.SetSynchronizationContext(prior); }
            if (waited.ElapsedMilliseconds >= SlowUiWaitMs) Log?.Invoke("[cache] ui waited " + waited.ElapsedMilliseconds + " ms for the store (" + caller + ")");
            return new Held(_lock);
        }
        private readonly struct Held : IDisposable
        {
            private readonly object _held;
            public Held(object held) { _held = held; }
            public void Dispose() => Monitor.Exit(_held);
        }

        /// <summary>history.clear: everything, every table.</summary>
        public void Clear() => Tx(() =>
        {
            foreach (var t in Tables) _db.ExecuteNonQuery("DELETE FROM " + ((SQLiteTableAttribute)Attribute.GetCustomAttribute(t, typeof(SQLiteTableAttribute))).Name);
            if (_fts) _db.ExecuteNonQuery("DELETE FROM messages_fts_v2");
            _stats = Tuple.Create(0L, 0L); _identityVersion++;
        });

        public void Dispose() { using (Hold()) { if (_disposed) return; _disposed = true; _db.Dispose(); } }
    }
}

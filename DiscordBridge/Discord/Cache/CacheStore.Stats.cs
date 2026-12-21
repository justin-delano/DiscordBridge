using System;

namespace DiscordBridge
{
    public sealed partial class CacheStore
    {
        private Tuple<long, long> _stats;
        private long _dataVersion, _identityVersion;
        internal long IdentityVersion => Q(() => { CheckVersion(); return _identityVersion; });

        // data_version changes only for commits on another connection (e.g. the dashboard).
        private void CheckVersion()
        {
            var version = _db.ExecuteScalar<long>("PRAGMA data_version");
            if (version == _dataVersion) return;
            _dataVersion = version; _stats = null; _identityVersion++;
        }

        public Tuple<long, long> Stats() => Q(() =>
        {
            CheckVersion();
            return _stats ?? (_stats = Tuple.Create(_db.ExecuteScalar<long>("SELECT COUNT(*) FROM messages WHERE Source <> ?", Http),
                _db.ExecuteScalar<long>("SELECT COUNT(*) FROM conversations")));
        });

        private static bool Counted(string source) => source != null && source != Http;
        private void AdjustStats(long messages = 0, long conversations = 0)
        {
            if (_stats != null && (messages != 0 || conversations != 0)) _stats = Tuple.Create(_stats.Item1 + messages, _stats.Item2 + conversations);
        }
    }
}

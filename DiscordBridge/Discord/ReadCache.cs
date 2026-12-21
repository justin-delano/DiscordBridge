using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Threading.Tasks;

namespace DiscordBridge
{
    internal sealed class ReadCache
    {
        private sealed class Entry { public TimeSpan At; public string Value; }
        private readonly Dictionary<string, Entry> _items = new Dictionary<string, Entry>();
        private readonly Dictionary<string, long> _pending = new Dictionary<string, long>();
        private readonly object _lock = new object();
        private readonly Func<TimeSpan> _now;
        private readonly int _capacity, _maxChars;
        private long _generation, _revision; private int _chars;

        public ReadCache(int capacity = 64, int maxChars = 2 * 1024 * 1024, Func<TimeSpan> clock = null)
        {
            if (capacity < 1 || maxChars < 1) throw new ArgumentOutOfRangeException();
            _capacity = capacity; _maxChars = maxChars;
            var elapsed = Stopwatch.StartNew(); _now = clock ?? (() => elapsed.Elapsed);
        }

        internal int Count { get { lock (_lock) return _items.Count; } }
        internal int Characters { get { lock (_lock) return _chars; } }
        public async Task<string> Read(long generation, string key, Func<Task<string>> read, bool force = false)
        {
            long revision;
            lock (_lock)
            {
                if (_generation != generation) { _generation = generation; _items.Clear(); _pending.Clear(); _chars = 0; }
                var now = _now();
                foreach (var expired in _items.Where(x => now - x.Value.At >= Guard.MinReadInterval).Select(x => x.Key).ToList()) Remove(expired);
                if (!force && _items.TryGetValue(key, out var hit)) return hit.Value;
                revision = ++_revision;
                if (!_pending.ContainsKey(key) && _pending.Count >= _capacity) _pending.Remove(_pending.OrderBy(x => x.Value).First().Key);
                _pending[key] = revision;
            }
            string result;
            try { result = await read().ConfigureAwait(false); }
            catch
            {
                lock (_lock) if (_generation == generation && _pending.TryGetValue(key, out var pending) && pending == revision) _pending.Remove(key);
                throw;
            }
            lock (_lock)
            {
                if (_generation != generation || !_pending.TryGetValue(key, out var pending) || pending != revision) return result;
                _pending.Remove(key);
                Remove(key);
                if (result != null && result.Length <= _maxChars)
                {
                    while (_items.Count >= _capacity || _chars + result.Length > _maxChars) Remove(_items.OrderBy(x => x.Value.At).First().Key);
                    _items[key] = new Entry { At = _now(), Value = result }; _chars += result.Length;
                }
            }
            return result;
        }
        private void Remove(string key) { if (_items.TryGetValue(key, out var entry)) { _chars -= entry.Value.Length; _items.Remove(key); } }
    }
}

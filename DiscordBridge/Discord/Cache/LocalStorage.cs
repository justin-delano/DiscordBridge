using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;

namespace DiscordBridge
{
    /// <summary>
    /// One key of a Chromium Local Storage (leveldb directory), read-only, the way <see cref="ChromiumCache"/> reads the HTTP cache: Discord
    /// Desktop's `%AppData%\discord\Local Storage\leveldb` and our WebView2's `EBWebView\Default\Local Storage\leveldb`. Chromium holds the files
    /// open → FileShare.ReadWrite|Delete. Newest sequence number wins across the `.log` (write batches, appended) and the `.ldb` tables
    /// (immutable; snappy blocks, prefix-compressed internal keys); a deletion hides older values. Chromium's key = "_" + origin + "\0" + "\x01" +
    /// the key in Latin-1; the value starts with 0x01 (Latin-1) or 0x00 (UTF-16LE).
    /// </summary>
    internal static class LocalStorage
    {
        /// <summary>The current value of `key` for `origin` (e.g. "https://discord.com"), or null when absent or deleted.</summary>
        public static string Read(string dir, string origin, string key)
        {
            var want = Encoding.GetEncoding(28591).GetBytes("_" + origin + "\0\u0001" + key);
            Hit best = null;
            foreach (var f in Directory.Exists(dir) ? Directory.GetFiles(dir) : new string[0])
            {
                Hit h = null;
                try
                {
                    if (f.EndsWith(".ldb", StringComparison.OrdinalIgnoreCase)) h = Table(f, want);
                    else if (f.EndsWith(".log", StringComparison.OrdinalIgnoreCase)) h = Log(Bytes(f), want);
                }
                catch (IOException) { }                 // compacted away while we read: its entries live on in a newer table
                catch (InvalidDataException) { }        // a record still being written
                if (h != null && (best == null || h.Seq > best.Seq)) best = h;
            }
            return best == null || best.Value == null ? null : Decode(best.Value);
        }

        internal sealed class Hit { public ulong Seq; public byte[] Value; }   // Value null = deleted

        private static string Decode(byte[] v) => v.Length == 0 ? "" : v[0] == 1 ? Encoding.GetEncoding(28591).GetString(v, 1, v.Length - 1) : Encoding.Unicode.GetString(v, 1, v.Length - 1);

        private static byte[] Bytes(string path)
        {
            using (var s = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
            using (var m = new MemoryStream()) { s.CopyTo(m); return m.ToArray(); }
        }

        // ---------- .ldb tables (immutable: one result per file name) ----------
        private static readonly Dictionary<string, Hit> Tables = new Dictionary<string, Hit>();
        private static readonly Hit None = new Hit();
        private static Hit Table(string path, byte[] want)
        {
            var name = path + "|" + Convert.ToBase64String(want);
            lock (Tables) if (Tables.TryGetValue(name, out var cached)) return cached == None ? null : cached;
            var hit = TableScan(Bytes(path), want);
            lock (Tables) Tables[name] = hit ?? None;
            return hit;
        }
        internal static Hit TableScan(byte[] f, byte[] want)
        {
            if (f.Length < 48) throw new InvalidDataException("short table");
            int p = f.Length - 48;
            Handle(f, ref p); var index = Handle(f, ref p);
            Hit best = null;
            // the index holds one separator ≥ every key of its block: the first one ≥ the key and the next (versions can straddle a boundary)
            var blocks = Entries(Block(f, index.off, index.size)).ToList();
            for (var i = 0; i < blocks.Count; i++)
            {
                if (Compare(UserKey(blocks[i].key), want) < 0) continue;
                foreach (var j in new[] { i, i + 1 }.Where(j => j < blocks.Count))
                {
                    var q = 0; var h = Handle(blocks[j].value, ref q);
                    foreach (var (k, v) in Entries(Block(f, h.off, h.size)))
                    {
                        if (k.Length < 8 || Compare(UserKey(k), want) != 0) continue;
                        var trailer = BitConverter.ToUInt64(k, k.Length - 8);
                        var seq = trailer >> 8;
                        if (best == null || seq > best.Seq) best = new Hit { Seq = seq, Value = (trailer & 0xff) == 1 ? v : null };
                    }
                }
                break;
            }
            return best;
        }
        private static byte[] UserKey(byte[] internalKey) => internalKey.Length < 8 ? internalKey : internalKey.Take(internalKey.Length - 8).ToArray();
        private static int Compare(byte[] a, byte[] b)
        {
            for (int i = 0, n = Math.Min(a.Length, b.Length); i < n; i++) if (a[i] != b[i]) return a[i] - b[i];
            return a.Length - b.Length;
        }
        private static (long off, int size) Handle(byte[] b, ref int p) => ((long)Varint(b, ref p), (int)Varint(b, ref p));
        private static byte[] Block(byte[] f, long off, int size)
        {
            if (off + size + 5 > f.Length) throw new InvalidDataException("block outside the file");
            var raw = new byte[size]; Array.Copy(f, off, raw, 0, size);
            return f[off + size] == 1 ? Snappy(raw) : raw;   // trailer: compression type + crc
        }
        private static IEnumerable<(byte[] key, byte[] value)> Entries(byte[] blk)
        {
            var restarts = BitConverter.ToInt32(blk, blk.Length - 4);
            var end = blk.Length - 4 - 4 * restarts; var p = 0; var key = new byte[0];
            while (p < end)
            {
                var shared = (int)Varint(blk, ref p); var own = (int)Varint(blk, ref p); var vlen = (int)Varint(blk, ref p);
                var k = new byte[shared + own]; Array.Copy(key, k, shared); Array.Copy(blk, p, k, shared, own); p += own;
                var v = new byte[vlen]; Array.Copy(blk, p, v, 0, vlen); p += vlen;
                key = k; yield return (k, v);
            }
        }

        // ---------- .log (32 KB blocks of records holding write batches) ----------
        internal static Hit Log(byte[] f, byte[] want)
        {
            Hit best = null; var rec = new List<byte>();
            for (var block = 0; block < f.Length; block += 32768)
            {
                var p = block; var end = Math.Min(block + 32768, f.Length);
                while (p + 7 <= end)
                {
                    var len = f[p + 4] | f[p + 5] << 8; var type = f[p + 6];
                    if (type == 0 && len == 0) break;                                   // zero padding up to the block's end
                    if (p + 7 + len > end) throw new InvalidDataException("record cut");
                    var frag = new ArraySegment<byte>(f, p + 7, len); p += 7 + len;
                    if (type == 1) Batch(frag.ToArray(), want, ref best);              // full
                    else if (type == 2) { rec.Clear(); rec.AddRange(frag); }            // first
                    else if (type == 3) rec.AddRange(frag);                              // middle
                    else if (type == 4) { rec.AddRange(frag); Batch(rec.ToArray(), want, ref best); rec.Clear(); }   // last
                }
            }
            return best;
        }
        private static void Batch(byte[] b, byte[] want, ref Hit best)
        {
            var seq = BitConverter.ToUInt64(b, 0); var count = BitConverter.ToInt32(b, 8); var p = 12;
            for (var n = 0; n < count; n++)
            {
                var type = b[p++];
                var klen = (int)Varint(b, ref p); var k = new byte[klen]; Array.Copy(b, p, k, 0, klen); p += klen;
                byte[] v = null;
                if (type == 1) { var vlen = (int)Varint(b, ref p); v = new byte[vlen]; Array.Copy(b, p, v, 0, vlen); p += vlen; }
                if (Compare(k, want) == 0 && (best == null || seq + (ulong)n > best.Seq)) best = new Hit { Seq = seq + (ulong)n, Value = v };
            }
        }

        private static ulong Varint(byte[] b, ref int p)
        {
            ulong r = 0; for (var s = 0; ; s += 7) { var c = b[p++]; r |= (ulong)(c & 0x7f) << s; if (c < 0x80) return r; }
        }

        /// <summary>Snappy block format: length varint, then literals and back-references (1-, 2- or 4-byte offsets).</summary>
        internal static byte[] Snappy(byte[] b)
        {
            var p = 0; var n = (int)Varint(b, ref p); var o = new byte[n]; var w = 0;
            while (p < b.Length)
            {
                var t = b[p++]; int len, off;
                switch (t & 3)
                {
                    case 0:
                        len = t >> 2;
                        if (len >= 60) { var nb = len - 59; len = 0; for (var i = 0; i < nb; i++) len |= b[p++] << (8 * i); }
                        len++; Array.Copy(b, p, o, w, len); p += len; w += len; continue;
                    case 1: len = ((t >> 2) & 7) + 4; off = (t >> 5) << 8 | b[p++]; break;
                    case 2: len = (t >> 2) + 1; off = b[p] | b[p + 1] << 8; p += 2; break;
                    default: len = (t >> 2) + 1; off = BitConverter.ToInt32(b, p); p += 4; break;
                }
                if (off <= 0 || off > w || w + len > n) throw new InvalidDataException("bad snappy copy");
                for (var i = 0; i < len; i++, w++) o[w] = o[w - off];               // overlapping copies repeat a run
            }
            if (w != n) throw new InvalidDataException("snappy length");
            return o;
        }
    }
}

using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text;

namespace DiscordBridge
{
    /// <summary>
    /// Read-only view of Chromium's blockfile HTTP caches: Discord Desktop's (%AppData%\discord\Cache\Cache_Data) and our WebView2's, merged.
    /// Nothing is requested and nothing is written; files are opened with full sharing (Discord keeps data_0..3 open: a plain
    /// open fails with "permission denied", FileShare.ReadWrite|Delete reads them).
    /// Format (Chromium net/disk_cache/blockfile): data_1 = 256-byte blocks after an 8 KB header, each an EntryStore — creation time at 24
    /// (µs since 1601), key length 32, long-key address 36, stream sizes 40, stream addresses 56, key inline from 96 (160 bytes, continuing
    /// into the entry's next blocks). Stream 0 = response headers, 1 = body as received (gzip seen; no brotli). An address:
    /// bit 31 set, type bits 28–30 (0 = file f_XXXXXX, 2/3/4 = data_N blocks of 256/1024/4096), file bits 16–23, start block bits 0–15.
    /// Keys are "1/0/_dk_&lt;site&gt; &lt;site&gt; &lt;url&gt;" (partitioned) or "1/0/&lt;url&gt;": the URL is the last space-separated part; a sparse
    /// entry's children (range requests) are "Range_&lt;key&gt;:&lt;signature&gt;:&lt;child&gt;".
    /// </summary>
    public sealed partial class ChromiumCache
    {
        public sealed class Entry
        {
            public string Dir, Url;
            public DateTime Created;
            internal int[] Sizes; internal uint[] Addrs;
            public int BodySize => Sizes[1];
            /// <summary>The HTTP status (`Ok`): 0 = not read yet, -1 = no status line (a sparse entry's parent).</summary>
            internal int Status;
        }

        /// <summary>
        /// A 2xx response, or one without a status line. Discord's CDN answers an expired signed link 404 with a 36-byte body ("This content is
        /// no longer available."), which Chromium caches like an image (12 of 1,094 attachment entries; 5 paths held nothing else). Stream 0 is
        /// Chromium's pickled response info, its raw headers NUL-separated; read once per entry, only on lookup.
        /// </summary>
        internal static bool Ok(Entry e)
        {
            if (e.Status == 0)
            {
                var h = e.Sizes[0] > 0 ? Read(e.Dir, e.Addrs[0], e.Sizes[0]) : null;
                var m = h == null ? null : StatusLine.Match(Encoding.ASCII.GetString(h));
                e.Status = m != null && m.Success ? int.Parse(m.Groups[1].Value) : -1;
            }
            return e.Status < 0 || e.Status / 100 == 2;
        }
        private static readonly System.Text.RegularExpressions.Regex StatusLine = new System.Text.RegularExpressions.Regex(@"HTTP/\d(?:\.\d)? (\d{3})");

        private readonly List<string> _dirList;
        private List<Entry> _entries = new List<Entry>();
        private DateTime _scanned = DateTime.MinValue;
        private readonly object _lock = new object();
        public Action<string> Log;

        public ChromiumCache(params string[] dirs) { _dirList = dirs.ToList(); }
        /// <summary>Discord Desktop's cache directory (it exists whether or not the app runs).</summary>
        public static string DiscordDesktopDir => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "discord", "Cache", "Cache_Data");
        /// <summary>The WebView2 profile's cache under a user-data folder (DiscordHost's).</summary>
        public static string WebViewDir(string userDataFolder) => Path.Combine(userDataFolder, "EBWebView", "Default", "Cache", "Cache_Data");

        /// <summary>Entries of every cache, rescanned at most every `maxAge` (data_1 is ~10 MB: a scan takes well under a second).</summary>
        public List<Entry> Entries(TimeSpan maxAge)
        {
            lock (_lock)
            {
                if (DateTime.UtcNow - _scanned < maxAge) return _entries;
                var all = new List<Entry>();
                foreach (var d in _dirList.Where(Directory.Exists).ToList())
                    try { all.AddRange(Scan(d)); } catch (Exception ex) { Log?.Invoke("cache scan " + d + ": " + ex.Message); }
                _entries = all; _scanned = DateTime.UtcNow; OnScanned(all);
                return all;
            }
        }

        private static IEnumerable<Entry> Scan(string dir)
        {
            var d1 = ReadAll(Path.Combine(dir, "data_1"));
            for (var off = 8192; off + 256 <= d1.Length; off += 256)
            {
                var state = BitConverter.ToInt32(d1, off + 20); var klen = BitConverter.ToInt32(d1, off + 32);
                if (state != 0 || klen <= 0 || klen > 8192) continue;          // 0 = normal; evicted/doomed entries and free blocks skipped
                var longKey = BitConverter.ToUInt32(d1, off + 36);
                byte[] key = null;
                if (klen <= 160 || longKey == 0) { if (off + 96 + klen <= d1.Length) { key = new byte[klen]; Buffer.BlockCopy(d1, off + 96, key, 0, klen); } }
                else key = Read(dir, longKey, klen);
                if (key == null) continue;
                var k = Encoding.UTF8.GetString(key).TrimEnd('\0');
                // a range response (a text attachment's preview) is sparse: its bytes sit in child entries "Range_<parent key>:<signature>:<child>",
                // child n holding bytes n MB to n+1 MB in stream 1 → child 0 = the file's start, taken as a body; later children skipped
                if (k.StartsWith("Range_"))
                {
                    var c2 = k.LastIndexOf(':'); var c1 = c2 > 0 ? k.LastIndexOf(':', c2 - 1) : -1;
                    if (c1 < 0 || k.Substring(c2 + 1).Trim('0').Length > 0) continue;
                    k = k.Substring(6, c1 - 6);
                }
                var url = k.Substring(k.LastIndexOf(' ') + 1); if (url.StartsWith("1/0/")) url = url.Substring(4);
                if (!url.StartsWith("http")) continue;
                var sizes = new int[4]; var addrs = new uint[4];
                for (var i = 0; i < 4; i++) { sizes[i] = BitConverter.ToInt32(d1, off + 40 + 4 * i); addrs[i] = BitConverter.ToUInt32(d1, off + 56 + 4 * i); }
                DateTime created; try { created = DateTime.FromFileTimeUtc(BitConverter.ToInt64(d1, off + 24) * 10); } catch { created = DateTime.MinValue; }
                yield return new Entry { Dir = dir, Url = url, Created = created, Sizes = sizes, Addrs = addrs };
            }
        }

        /// <summary>Body bytes (gzip undone), null when evicted or unreadable — the cache changes under us, every read is best effort.</summary>
        public byte[] Body(Entry e)
        {
            try
            {
                if (e.Sizes[1] <= 0) return null;
                var body = Read(e.Dir, e.Addrs[1], e.Sizes[1]); if (body == null) return null;
                if (body.Length > 2 && body[0] == 0x1f && body[1] == 0x8b)
                    using (var gz = new GZipStream(new MemoryStream(body), CompressionMode.Decompress)) using (var ms = new MemoryStream()) { gz.CopyTo(ms); return ms.ToArray(); }
                return body;
            }
            catch { return null; }
        }

        private static readonly int[] BlockSize = { 0, 0, 256, 1024, 4096 };
        private static byte[] Read(string dir, uint addr, int size)
        {
            if ((addr & 0x80000000) == 0 || size <= 0) return null;
            var type = (int)((addr >> 28) & 7);
            if (type == 0) return ReadRange(Path.Combine(dir, "f_" + (addr & 0x0FFFFFFF).ToString("x6")), 0, size);
            if (type < 2 || type > 4) return null;
            var file = (addr >> 16) & 0xff; var start = addr & 0xffff;
            return ReadRange(Path.Combine(dir, "data_" + file), 8192 + (long)start * BlockSize[type], size);
        }
        private static FileStream Open(string path) => new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        private static byte[] ReadAll(string path) { using (var s = Open(path)) { var b = new byte[s.Length]; var n = 0; while (n < b.Length) { var r = s.Read(b, n, b.Length - n); if (r <= 0) break; n += r; } return b; } }
        private static byte[] ReadRange(string path, long offset, int size)
        {
            try
            {
                using (var s = Open(path))
                {
                    if (offset + size > s.Length) return null;
                    s.Seek(offset, SeekOrigin.Begin); var b = new byte[size]; var n = 0;
                    while (n < size) { var r = s.Read(b, n, size - n); if (r <= 0) return null; n += r; }
                    return b;
                }
            }
            catch { return null; }
        }

        partial void OnScanned(List<Entry> all);
    }
}

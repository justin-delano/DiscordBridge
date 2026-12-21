using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using Newtonsoft.Json.Linq;

namespace DiscordBridge
{
    /// <summary>
    /// Your favorites and frequently used emojis, stickers and GIFs as Discord stored them: FrecencyUserSettings, base64 in Local Storage
    /// `UserSettingsProtoStore-Cache` → `_state["2"].proto` (both clients; Discord Desktop's and the web session's, each its own account's).
    /// Fields: 1 versions, 2 favorite GIFs {1 map url → {1 format (1 image, 2 video), 2 src, 3 width, 4 height, 5 order}}, 3 favorite stickers
    /// {1 ids, fixed64}, 4 sticker frecency {map fixed64 id → item}, 5 favorite emojis {1 names}, 6 emoji frecency {map name|id → item}
    /// (item: 1 total uses, 2 recent uses, 3 frecency, 4 score; -1 or none = not computed yet). An emoji key is a standard emoji's first
    /// shortcode or a server emoji's id. 3 and 5 confirmed by layout only (the owner's account had none set).
    /// </summary>
    public sealed class Frecency
    {
        public sealed class Gif { public string Url; public string Src; public int Format; public int Width; public int Height; public int Order; internal string MessageId; internal int Index; }   // MessageId: a toggle made here on a message's GIF, not stored yet

        public List<Gif> FavoriteGifs { get; } = new List<Gif>();
        public List<string> FavoriteStickers { get; } = new List<string>();
        /// <summary>Most used first (Discord's score, then total uses).</summary>
        public List<string> FrequentStickers { get; } = new List<string>();
        public List<string> FavoriteEmojis { get; } = new List<string>();
        /// <summary>Most used first (Discord's score, then total uses).</summary>
        public List<string> FrequentEmojis { get; } = new List<string>();

        /// <summary>A comparable summary: equal = nothing a list shows changed.</summary>
        public string Signature => string.Join("|", FavoriteGifs.Select(g => g.Url)) + "#" + string.Join(",", FavoriteStickers) + "#" + string.Join(",", FrequentStickers)
            + "#" + string.Join(",", FavoriteEmojis) + "#" + string.Join(",", FrequentEmojis);

        public static Frecency Parse(string json)
        {
            if (string.IsNullOrEmpty(json)) return null;
            try
            {
                var b64 = (string)JObject.Parse(json)["_state"]?["2"]?["proto"]; if (string.IsNullOrEmpty(b64)) return null;
                return FromSettings(Convert.FromBase64String(b64));
            }
            catch (Exception e) when (e is FormatException || e is Newtonsoft.Json.JsonException || e is ArgumentOutOfRangeException || e is IndexOutOfRangeException) { return null; }
        }

        public static Frecency FromSettings(byte[] settings)
        {
            var r = new Frecency();
            foreach (var f in GuildFolders.Fields(settings).Where(f => f.Bytes != null))
                switch (f.No)
                {
                    case 2:
                        foreach (var e in GuildFolders.Fields(f.Bytes).Where(e => e.No == 1 && e.Bytes != null))
                        {
                            var g = new Gif();
                            foreach (var kv in GuildFolders.Fields(e.Bytes))
                                if (kv.No == 1) g.Url = Str(kv.Bytes);
                                else if (kv.No == 2 && kv.Bytes != null)
                                    foreach (var v in GuildFolders.Fields(kv.Bytes))
                                        if (v.No == 1) g.Format = (int)(v.Varint ?? 0);
                                        else if (v.No == 2) g.Src = Str(v.Bytes);
                                        else if (v.No == 3) g.Width = (int)(v.Varint ?? 0);
                                        else if (v.No == 4) g.Height = (int)(v.Varint ?? 0);
                                        else if (v.No == 5) g.Order = (int)(v.Varint ?? 0);
                            if (!string.IsNullOrEmpty(g.Url)) r.FavoriteGifs.Add(g);
                        }
                        break;
                    case 3: r.FavoriteStickers.AddRange(Ids(f.Bytes)); break;
                    case 4: r.FrequentStickers.AddRange(Ranked(f.Bytes, k => k.Fixed?.ToString())); break;
                    case 5: r.FavoriteEmojis.AddRange(GuildFolders.Fields(f.Bytes).Where(e => e.No == 1 && e.Bytes != null).Select(e => Str(e.Bytes)).Where(s => s.Length > 0)); break;
                    case 6: r.FrequentEmojis.AddRange(Ranked(f.Bytes, k => k.Bytes == null ? null : Str(k.Bytes))); break;
                }
            r.FavoriteGifs.Sort((a, b) => a.Order.CompareTo(b.Order));
            return r;
        }

        /// <summary>Sticker ids of field 1: packed (one length-delimited run of fixed64) or one per field.</summary>
        private static IEnumerable<string> Ids(byte[] b)
        {
            foreach (var e in GuildFolders.Fields(b).Where(e => e.No == 1))
                if (e.Fixed.HasValue) yield return e.Fixed.Value.ToString();
                else if (e.Bytes != null) for (var i = 0; i + 8 <= e.Bytes.Length; i += 8) yield return BitConverter.ToUInt64(e.Bytes, i).ToString();
        }

        private static IEnumerable<string> Ranked(byte[] map, Func<GuildFolders.Field, string> keyOf)
        {
            var rows = new List<(string key, long score, long uses)>();
            foreach (var e in GuildFolders.Fields(map).Where(e => e.No == 1 && e.Bytes != null))
            {
                string key = null; long score = 0, uses = 0;
                foreach (var kv in GuildFolders.Fields(e.Bytes))
                    if (kv.No == 1) key = keyOf(kv);
                    else if (kv.No == 2 && kv.Bytes != null)
                        foreach (var v in GuildFolders.Fields(kv.Bytes))
                            if (v.No == 1) uses = (long)(v.Varint ?? 0);
                            else if (v.No == 4) score = (long)(v.Varint ?? 0);
                if (!string.IsNullOrEmpty(key)) rows.Add((key, score, uses));
            }
            return rows.OrderByDescending(x => x.score).ThenByDescending(x => x.uses).Select(x => x.key);
        }

        private static string Str(byte[] b) => b == null ? "" : Encoding.UTF8.GetString(b);

        /// <summary>
        /// A favorite GIF's picture: an image favorite's own src; a Tenor video's (`media.tenor.com/&lt;11-char id&gt;AAAPo/….mp4`, also inside a
        /// Discord `images-ext` proxy link) = Tenor's medium GIF of the same id (`&lt;id&gt;AAAAM`, checked live: the slug is not needed). Null when
        /// neither (Tenor's old `media.tenor.co/videos/&lt;hash&gt;/mp4`, other videos).
        /// </summary>
        public static string Picture(Gif g)
        {
            if (g == null || string.IsNullOrEmpty(g.Src)) return null;
            if (g.Format != 2) return g.Src;
            var m = System.Text.RegularExpressions.Regex.Match(g.Src, @"media\.tenor\.com/([A-Za-z0-9_-]{11})AAAP[A-Za-z0-9_-]/([^/?#]+?)\.mp4");
            return m.Success ? "https://media.tenor.com/" + m.Groups[1].Value + "AAAAM/" + m.Groups[2].Value + ".gif" : null;
        }
    }
}

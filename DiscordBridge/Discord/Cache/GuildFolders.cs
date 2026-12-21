using System;
using System.Collections.Generic;
using System.Linq;
using Newtonsoft.Json.Linq;

namespace DiscordBridge
{
    /// <summary>
    /// The server column's order as Discord stores it: Local Storage `UserSettingsProtoStore-Cache` → `_state["1"].proto` = base64
    /// PreloadedUserSettings, field 14 guild_folders → repeated field 1 folders: field 1 guild_ids (fixed64, packed or not), field 2 id
    /// (Int64Value; set = a real folder, unset = one loose server), field 3 name (StringValue), field 4 color (UInt64Value, 0xRRGGBB; absent =
    /// Discord's default). Read-only, like <see cref="VoiceStore"/>.
    /// </summary>
    internal static class GuildFolders
    {
        public sealed class Folder
        {
            public string Id;
            public List<string> Guilds = new List<string>();
            /// <summary>The name the user gave it; null = none (Discord then shows its servers' names).</summary>
            public string Name;
            /// <summary>`#RRGGBB`, null = Discord's default.</summary>
            public string Color;
            public bool IsFolder => Id != null;
        }

        /// <summary>One entry of the rendered column, top to bottom: a server, or a folder button (`Expanded` null = unknown).</summary>
        public sealed class Entry { public string Name; public bool IsFolder; public bool? Expanded; }

        public static List<Folder> Read(string dir) => Parse(LocalStorage.Read(dir, "https://discord.com", "UserSettingsProtoStore-Cache"));

        public static List<Folder> Parse(string json)
        {
            if (string.IsNullOrEmpty(json)) return null;
            try
            {
                var b64 = (string)JObject.Parse(json)["_state"]?["1"]?["proto"]; if (string.IsNullOrEmpty(b64)) return null;
                return FromProto(Convert.FromBase64String(b64));
            }
            catch (Exception e) when (e is FormatException || e is Newtonsoft.Json.JsonException || e is ArgumentOutOfRangeException || e is IndexOutOfRangeException) { return null; }
        }

        internal static List<Folder> FromProto(byte[] settings)
        {
            var gf = Fields(settings).Where(f => f.No == 14 && f.Bytes != null).Select(f => f.Bytes).LastOrDefault(); if (gf == null) return null;
            var list = new List<Folder>();
            foreach (var f in Fields(gf).Where(f => f.No == 1 && f.Bytes != null))
            {
                var folder = new Folder();
                foreach (var k in Fields(f.Bytes))
                    if (k.No == 1 && k.Bytes != null) for (var i = 0; i + 8 <= k.Bytes.Length; i += 8) folder.Guilds.Add(BitConverter.ToUInt64(k.Bytes, i).ToString());   // packed
                    else if (k.No == 1 && k.Fixed.HasValue) folder.Guilds.Add(k.Fixed.Value.ToString());
                    else if (k.No == 2 && k.Bytes != null) folder.Id = Fields(k.Bytes).Where(v => v.No == 1).Select(v => (v.Varint ?? 0).ToString()).FirstOrDefault() ?? "0";
                    else if (k.No == 3 && k.Bytes != null) { var n = Fields(k.Bytes).Where(v => v.No == 1 && v.Bytes != null).Select(v => System.Text.Encoding.UTF8.GetString(v.Bytes)).FirstOrDefault(); folder.Name = string.IsNullOrWhiteSpace(n) ? null : n; }
                    else if (k.No == 4 && k.Bytes != null) { var c = Fields(k.Bytes).Where(v => v.No == 1 && v.Varint.HasValue).Select(v => v.Varint).FirstOrDefault(); if (c != null) folder.Color = "#" + (c.Value & 0xFFFFFF).ToString("X6"); }
                list.Add(folder);
            }
            return list;
        }

        /// <summary>
        /// The id of each server entry in `column`, in order, when the column is exactly the stored order: every entry pairs with the stored
        /// folder at its position (loose server ↔ unset id with one guild, folder button ↔ set id), an expanded folder is followed by exactly
        /// its servers, and nothing is left over on either side. Anything else (a server joined since the cache was written, an unknown
        /// expand state) → null.
        /// </summary>
        public static List<string> Map(IList<Folder> folders, IList<Entry> column)
        {
            if (folders == null || column == null || column.Count == 0) return null;
            var ids = new List<string>(); var fi = 0;
            for (var i = 0; i < column.Count; i++)
            {
                if (fi >= folders.Count) return null;
                var f = folders[fi++]; var e = column[i];
                if (e.IsFolder != f.IsFolder) return null;
                if (!f.IsFolder) { if (f.Guilds.Count != 1) return null; ids.Add(f.Guilds[0]); continue; }
                if (e.Expanded == null) return null;
                if (e.Expanded == false) continue;
                foreach (var g in f.Guilds) { if (++i >= column.Count || column[i].IsFolder) return null; ids.Add(g); }
            }
            return fi == folders.Count ? ids : null;
        }

        /// <summary>
        /// `Map`, else the stored order with up to `MaxSlack` entries more or fewer at either end (a server joined or left since Discord wrote
        /// its settings: one live column read 18 against 17 stored): ids of the server entries in order, null where nothing pairs. A shifted
        /// alignment counts only when the ids already known (`known`: name → its one confirmed id, else null) agree with it — at least one,
        /// none against — and no other alignment does; anything else → null.
        /// </summary>
        public static List<string> Aligned(IList<Folder> folders, IList<Entry> column, Func<string, string> known)
        {
            var exact = Map(folders, column); if (exact != null) return exact;
            if (folders == null || column == null) return null;
            var names = column.Where(e => !e.IsFolder).Select(e => e.Name).ToList();
            var fits = new List<List<string>>();
            void Try(List<string> ids)
            {
                if (ids == null || ids.Count != names.Count) return;
                int yes = 0;
                for (var i = 0; i < ids.Count; i++) { var k = ids[i] == null ? null : known(names[i]); if (k == null) continue; if (k != ids[i]) return; yes++; }
                if (yes > 0) fits.Add(ids);
            }
            List<string> Pad(List<string> ids, int before, int after) => ids == null ? null : Enumerable.Repeat<string>(null, before).Concat(ids).Concat(Enumerable.Repeat<string>(null, after)).ToList();
            for (var k = 1; k <= MaxSlack; k++)
            {
                if (column.Count > k && column.Take(k).All(e => !e.IsFolder)) Try(Pad(Map(folders, column.Skip(k).ToList()), k, 0));                        // new servers on top
                if (column.Count > k && column.Skip(column.Count - k).All(e => !e.IsFolder)) Try(Pad(Map(folders, column.Take(column.Count - k).ToList()), 0, k));
                if (folders.Count > k && folders.Take(k).All(f => !f.IsFolder)) Try(Map(folders.Skip(k).ToList(), column));                                    // servers left
                if (folders.Count > k && folders.Skip(folders.Count - k).All(f => !f.IsFolder)) Try(Map(folders.Take(folders.Count - k).ToList(), column));
            }
            return fits.Count == 1 ? fits[0] : null;
        }
        private const int MaxSlack = 3;

        /// <summary>Folder rows of a server read (`IsFolder`, `FolderId` set) get their servers, name and color from the stored folder of that id.</summary>
        public static void Fill(IList<ServerInfo> rows, IList<Folder> stored)
        {
            if (rows == null || stored == null) return;
            foreach (var r in rows.Where(r => r.IsFolder))
            {
                var f = stored.FirstOrDefault(x => x.IsFolder && x.Id == r.FolderId); if (f == null) continue;
                r.GuildIds = f.Guilds.ToList(); r.Color = f.Color; if (f.Name != null) r.Name = f.Name;
            }
        }

        internal struct Field { public int No; public ulong? Varint; public ulong? Fixed; public byte[] Bytes; }
        internal static IEnumerable<Field> Fields(byte[] b)
        {
            var i = 0;
            while (i < b.Length)
            {
                var key = Varint(b, ref i); var f = new Field { No = (int)(key >> 3) };
                switch ((int)(key & 7))
                {
                    case 0: f.Varint = Varint(b, ref i); break;
                    case 1: f.Fixed = BitConverter.ToUInt64(b, i); i += 8; break;
                    case 2: { var n = (int)Varint(b, ref i); if (n < 0 || i + n > b.Length) yield break; f.Bytes = new byte[n]; Array.Copy(b, i, f.Bytes, 0, n); i += n; break; }
                    case 5: i += 4; break;
                    default: yield break;
                }
                yield return f;
            }
        }
        private static ulong Varint(byte[] b, ref int i)
        {
            ulong r = 0; var s = 0;
            while (i < b.Length) { var c = b[i++]; r |= (ulong)(c & 0x7f) << s; s += 7; if (c < 0x80 || s > 63) break; }
            return r;
        }
    }
}

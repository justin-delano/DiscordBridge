using System;
using System.Collections.Generic;
using Xunit;

namespace DiscordBridge.Tests
{
    /// <summary>Server ids from Discord's stored folder order, laid over the rendered column only when it matches one-to-one.</summary>
    public class GuildFoldersTests
    {
        private static void Varint(List<byte> o, ulong v) { while (v >= 0x80) { o.Add((byte)(v | 0x80)); v >>= 7; } o.Add((byte)v); }
        private static void Bytes(List<byte> o, int field, List<byte> b) { Varint(o, (ulong)(field << 3 | 2)); Varint(o, (ulong)b.Count); o.AddRange(b); }
        /// <summary>A folder as Discord writes it: packed fixed64 guild ids, and an Int64Value id for a real folder.</summary>
        private static List<byte> Folder(ulong? id, params ulong[] guilds)
        {
            var f = new List<byte>(); var packed = new List<byte>(); foreach (var g in guilds) packed.AddRange(BitConverter.GetBytes(g));
            Bytes(f, 1, packed);
            if (id != null) { var w = new List<byte>(); Varint(w, 1 << 3); Varint(w, id.Value); Bytes(f, 2, w); }
            return f;
        }
        /// <summary>A named, colored folder: StringValue name (field 3), UInt64Value color (field 4).</summary>
        private static List<byte> Named(ulong id, string name, ulong color, params ulong[] guilds)
        {
            var f = Folder(id, guilds);
            var n = new List<byte>(); Bytes(n, 1, new List<byte>(System.Text.Encoding.UTF8.GetBytes(name))); Bytes(f, 3, n);
            var c = new List<byte>(); Varint(c, 1 << 3); Varint(c, color); Bytes(f, 4, c);
            return f;
        }
        private static string Json(params List<byte>[] folders)
        {
            var gf = new List<byte>(); foreach (var f in folders) Bytes(gf, 1, f);
            Varint(gf, 2 << 3 | 2); Varint(gf, 8); gf.AddRange(BitConverter.GetBytes(99UL));   // guild_positions (legacy) is ignored
            var settings = new List<byte>(); Bytes(settings, 13, new List<byte> { 8, 1 }); Bytes(settings, 14, gf);
            return "{\"_state\":{\"1\":{\"proto\":\"" + Convert.ToBase64String(settings.ToArray()) + "\"},\"2\":{}},\"_version\":0}";
        }
        private static GuildFolders.Entry S(string n) => new GuildFolders.Entry { Name = n };
        private static GuildFolders.Entry F(bool? expanded) => new GuildFolders.Entry { IsFolder = true, Expanded = expanded };

        [Fact]
        public void The_settings_proto_yields_loose_servers_and_folders_in_order()
        {
            var f = GuildFolders.Parse(Json(Folder(null, 11), Folder(1158695672, 21, 22, 23), Folder(null, 31)));
            Assert.Equal(3, f.Count);
            Assert.False(f[0].IsFolder); Assert.Equal(new[] { "11" }, f[0].Guilds);
            Assert.Equal("1158695672", f[1].Id); Assert.Equal(new[] { "21", "22", "23" }, f[1].Guilds);
            Assert.Equal(new[] { "31" }, f[2].Guilds);
            Assert.Null(GuildFolders.Parse("{\"_state\":{}}"));
            Assert.Null(GuildFolders.Parse("{\"_state\":{\"1\":{\"proto\":\"%%%\"}}}"));
        }

        [Fact]
        public void A_folder_carries_its_name_and_color()
        {
            var f = GuildFolders.Parse(Json(Named(7, "Games ♥", 0x5865F2, 21, 22), Folder(8, 31)));
            Assert.Equal("Games ♥", f[0].Name); Assert.Equal("#5865F2", f[0].Color);
            Assert.Null(f[1].Name); Assert.Null(f[1].Color);
        }

        [Fact]
        public void A_column_matching_the_stored_order_gets_its_ids()
        {
            var f = GuildFolders.Parse(Json(Folder(null, 11), Folder(7, 21, 22), Folder(null, 31)));
            Assert.Equal(new[] { "11", "31" }, GuildFolders.Map(f, new[] { S("a"), F(false), S("c") }));
            Assert.Equal(new[] { "11", "21", "22", "31" }, GuildFolders.Map(f, new[] { S("a"), F(true), S("b1"), S("b2"), S("c") }));
        }

        [Fact]
        public void Any_mismatch_gives_no_ids_at_all()
        {
            var f = GuildFolders.Parse(Json(Folder(null, 11), Folder(7, 21, 22), Folder(null, 31)));
            Assert.Null(GuildFolders.Map(f, new[] { S("new"), S("a"), F(false), S("c") }));      // a server joined since the cache was written
            Assert.Null(GuildFolders.Map(f, new[] { S("a"), F(false) }));                         // one left over
            Assert.Null(GuildFolders.Map(f, new[] { S("a"), S("b"), S("c") }));                   // a folder where a server is
            Assert.Null(GuildFolders.Map(f, new[] { S("a"), F(null), S("c") }));                  // expand state unknown
            Assert.Null(GuildFolders.Map(f, new[] { S("a"), F(true), S("b1"), S("c") }));         // an open folder missing a server
            Assert.Null(GuildFolders.Map(GuildFolders.Parse(Json(Folder(null, 11, 12))), new[] { S("a") }));   // no folder id, two servers
        }

        [Fact]
        public void A_shifted_column_pairs_only_where_known_ids_confirm_one_alignment()
        {
            var f = GuildFolders.Parse(Json(Folder(null, 11), Folder(7, 21, 22), Folder(null, 31)));
            var joined = new[] { S("new"), S("a"), F(false), S("c") };
            Assert.Null(GuildFolders.Aligned(f, joined, n => null));                                                    // nothing known: no guess
            Assert.Equal(new[] { null, "11", "31" }, GuildFolders.Aligned(f, joined, n => n == "c" ? "31" : null));      // a known pair confirms the shift
            Assert.Null(GuildFolders.Aligned(f, joined, n => n == "c" ? "11" : null));                                   // a known pair against it
            var left = new[] { F(false), S("c") };                                                                        // the top server was left
            Assert.Equal(new[] { "31" }, GuildFolders.Aligned(f, left, n => n == "c" ? "31" : null));
            Assert.Equal(new[] { "11", "31" }, GuildFolders.Aligned(f, new[] { S("a"), F(false), S("c") }, n => null));  // exact needs no pair
        }
    }
}

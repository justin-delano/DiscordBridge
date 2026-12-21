using System;
using System.IO;
using System.Text;
using Xunit;

namespace DiscordBridge.Tests
{
    /// <summary>Per-server names and avatars in the identity rules: a nickname is the name a user shows in that server, never another user's global name.</summary>
    public class ServerIdentityTests : IDisposable
    {
        private readonly string _dir = Path.Combine(Path.GetTempPath(), "DiscordBridge.Tests", "ident-" + Guid.NewGuid().ToString("N"));
        public void Dispose() { try { Directory.Delete(_dir, true); } catch { } }

        private static readonly string Page = "1/0/https://discord.com/api/v9/channels/300/messages?limit=50";
        /// <summary>Channel 300 of server 9 (a thread search links it): Bob (global name) and alice, who is "Bob" in that server.</summary>
        private ChromiumCache Cache(params (string key, string body)[] more)
        {
            var entries = new (string, string)[more.Length + 2];
            entries[0] = (Page, "[{\"id\":\"1000\",\"channel_id\":\"300\",\"author\":{\"id\":\"60\",\"username\":\"bob\",\"global_name\":\"Bob\",\"avatar\":\"b\"}}," +
                                " {\"id\":\"1001\",\"channel_id\":\"300\",\"author\":{\"id\":\"61\",\"username\":\"alice\",\"global_name\":\"Alice\",\"avatar\":\"a\"}}]");
            entries[1] = ("1/0/https://discord.com/api/v9/channels/300/threads/search?archived=true", "{\"threads\":[{\"id\":\"301\",\"guild_id\":\"9\",\"parent_id\":\"300\",\"name\":\"t\"}]}");
            Array.Copy(more, 0, entries, 2, more.Length);
            Write(entries); var c = new ChromiumCache(_dir); c.RefreshNow(); return c;
        }
        private static (string, string) Profile(string user, string username, string guildMember) =>
            ("1/0/https://discord.com/api/v9/users/" + user + "/profile?with_mutual_guilds=true&guild_id=9",
             "{\"user\":{\"id\":\"" + user + "\",\"username\":\"" + username + "\",\"global_name\":\"Alice\",\"avatar\":\"a\"},\"guild_member\":" + guildMember + "}");

        [Fact]
        public void A_nickname_is_not_another_users_global_name()
        {
            var c = Cache(Profile("61", "alice", "{\"nick\":\"Bob\",\"avatar\":null}"));
            Assert.Null(c.UserInChannel("300", "Bob"));                    // two people show "Bob" here: nobody
            Assert.Null(c.UserInChannel("300", "Alice"));                  // alice shows her nickname in this server, not her global name
            Assert.Equal("Bob", c.ShownNameIn("9", "61"));
            Assert.Equal("Alice", c.ShownNameIn(null, "61"));
        }

        [Fact]
        public void A_header_with_its_authors_id_teaches_that_users_nickname()
        {
            var c = Cache();
            var rows = new[] { new MessageInfo { Id = "2000", ChannelId = "300", Author = "bob (PA+DB)", AuthorId = "60", AvatarUrl = "x", Header = true } };
            c.CompleteRows(rows, true);
            Assert.Equal("bob (PA+DB)", c.ShownNameIn("9", "60"));
            var later = new[] { new MessageInfo { Id = "2001", ChannelId = "300", Author = "bob (PA+DB)", Header = true } };
            c.CompleteRows(later, true);
            Assert.Equal("60", later[0].AuthorId);                         // the learned nickname resolves the next row
            c.LearnShownName("9", "60", "Bob");                            // shown as the global name again: no nickname
            Assert.Equal("Bob", c.ShownNameIn("9", "60"));
        }

        [Fact]
        public void A_profile_without_a_nickname_clears_the_learned_one()
        {
            var later = Profile("61", "alice", "{\"nick\":null,\"avatar\":null}"); later.Item1 += "&with_mutual_friends=true";   // a newer response, read after the first
            var c = Cache(Profile("61", "alice", "{\"nick\":\"Captain\",\"avatar\":null}"), later);
            Assert.Equal("Alice", c.ShownNameIn("9", "61"));
            Assert.Null(c.UserInServer("300", "Captain"));
        }

        [Fact]
        public void A_server_avatar_wins_inside_its_server()
        {
            var c = Cache(Profile("61", "alice", "{\"nick\":null,\"avatar\":\"g1\"}"));
            Assert.Equal("https://cdn.discordapp.com/guilds/9/users/61/avatars/g1.webp?size=64", c.AvatarIn("61", "9"));
            Assert.Contains("/avatars/61/a", c.AvatarIn("61", null));
            Assert.Contains("/avatars/61/a", c.AvatarIn("61", "8"));        // another server: the user's own
            var rows = new[] { new MessageInfo { Id = "1001", ChannelId = "300", Author = "Alice", Header = true } };
            c.CompleteRows(rows, true);
            Assert.Equal("https://cdn.discordapp.com/guilds/9/users/61/avatars/g1.webp?size=64", rows[0].AvatarUrl);
        }

        private void Write(params (string key, string body)[] entries)
        {
            Directory.CreateDirectory(_dir);
            var d1 = new byte[8192 + 256 * entries.Length];
            for (var i = 0; i < entries.Length; i++)
            {
                var off = 8192 + 256 * i; var key = Encoding.UTF8.GetBytes(entries[i].key); var body = Encoding.UTF8.GetBytes(entries[i].body);
                BitConverter.GetBytes(0).CopyTo(d1, off + 20);
                BitConverter.GetBytes(DateTime.UtcNow.ToFileTimeUtc() / 10).CopyTo(d1, off + 24);
                BitConverter.GetBytes(key.Length).CopyTo(d1, off + 32);
                BitConverter.GetBytes(body.Length).CopyTo(d1, off + 44);
                BitConverter.GetBytes(0x80000000u | (uint)(i + 1)).CopyTo(d1, off + 60);
                key.CopyTo(d1, off + 96);
                File.WriteAllBytes(Path.Combine(_dir, "f_" + (i + 1).ToString("x6")), body);
            }
            File.WriteAllBytes(Path.Combine(_dir, "data_1"), d1);
        }
    }
}

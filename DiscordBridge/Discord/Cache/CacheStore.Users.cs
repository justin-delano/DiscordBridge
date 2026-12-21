using System.Collections.Generic;
using System.Linq;
using SqlNado;

namespace DiscordBridge
{
    /// <summary>
    /// Identities: users, where they were seen (servers with nicknames, channels) and desktop member-list name pairs. Discord evicts its HTTP cache;
    /// these keep the identity rules (ChromiumCache.Discord.cs) working across restarts. "Unique" in those rules then means unique among all
    /// ever seen — still exact, never a guess.
    /// </summary>
    public sealed partial class CacheStore
    {
        [SQLiteTable(Name = "users")]
        public sealed class UserRow
        {
            [SQLiteColumn(IsPrimaryKey = true)] public string Id { get; set; }
            public string Username { get; set; }
            public string GlobalName { get; set; }
            public string Avatar { get; set; }                                   // hash
            public long Seen { get; set; }                                       // when Discord produced it (newest wins)
            public string Data { get; set; }                                     // the user object as Discord sent it
        }
        [SQLiteTable(Name = "server_members")]
        public sealed class ServerMember
        {
            [SQLiteColumn(IsPrimaryKey = true)] public string Key { get; set; }   // guild|user
            public string Guild { get; set; }
            public string User { get; set; }
            public string Nick { get; set; }
            public long Seen { get; set; }
        }
        [SQLiteTable(Name = "channel_users")]
        public sealed class ChannelUser
        {
            [SQLiteColumn(IsPrimaryKey = true)] public string Key { get; set; }   // channel|user
            public string Channel { get; set; }
            public string User { get; set; }
        }
        /// <summary>Rule 5 pairs: a display name on a desktop member-list row → its username, per channel; null = shown on two rows (nobody).</summary>
        [SQLiteTable(Name = "member_names")]
        public sealed class MemberName
        {
            [SQLiteColumn(IsPrimaryKey = true)] public string Key { get; set; }   // channel|name
            public string Channel { get; set; }
            public string Name { get; set; }
            public string Username { get; set; }
        }

        /// <summary>Newer wins.</summary>
        public void PutUsers(IEnumerable<UserRow> users) => Tx(() =>
        {
            foreach (var u in users) { var have = _db.LoadByPrimaryKey<UserRow>(u.Id); if (have == null || have.Seen <= u.Seen) { _db.Save(u); _identityVersion++; } }
        });
        /// <summary>Nick null = not known by this source (the stored one stays); "" = none in that server (a removed nickname: cleared).</summary>
        public void PutServerMembers(IEnumerable<ServerMember> rows) => Tx(() =>
        {
            foreach (var r in rows)
            {
                r.Key = r.Guild + "|" + r.User; var have = _db.LoadByPrimaryKey<ServerMember>(r.Key);
                if (r.Nick == null && have != null) r.Nick = have.Nick; else if (r.Nick == "") r.Nick = null;
                _db.Save(r);
                _identityVersion++;
            }
        });
        public void PutChannelUsers(IEnumerable<KeyValuePair<string, string>> channelUser) => Tx(() =>
        {
            foreach (var cu in channelUser) _db.Save(new ChannelUser { Key = cu.Key + "|" + cu.Value, Channel = cu.Key, User = cu.Value });
        });
        public void PutMemberNames(string channel, IEnumerable<KeyValuePair<string, string>> nameUsername) => Tx(() =>
        {
            foreach (var p in nameUsername) _db.Save(new MemberName { Key = channel + "|" + p.Key, Channel = channel, Name = p.Key, Username = p.Value });
        });

        public List<UserRow> Users() => Q(() => _db.LoadAll<UserRow>().ToList());
        internal sealed class GuildUser
        {
            public string Id { get; set; }
            public string Username { get; set; }
            public string GlobalName { get; set; }
            public string Nick { get; set; }
        }
        internal List<GuildUser> UsersInGuild(string guild) => Q(() => _db.Load<GuildUser>(
            "SELECT u.Id, u.Username, u.GlobalName, m.Nick FROM server_members m JOIN users u ON u.Id = m.User WHERE m.Guild = ?", guild).ToList());
        /// <summary>The user id of a unique username (the newest row: a username freed and taken again belongs to its latest owner).</summary>
        public string UserIdOf(string username) => UserOf(username)?.Id;
        public UserRow UserById(string id) => id == null ? null : Q(() => _db.LoadByPrimaryKey<UserRow>(id));
        public UserRow UserOf(string username) => username == null ? null : Q(() => _db.Load<UserRow>("SELECT * FROM users WHERE Username = ? ORDER BY Seen DESC LIMIT 1", username).FirstOrDefault());
        public List<ServerMember> ServerMembers() => Q(() => _db.LoadAll<ServerMember>().ToList());
        public List<ChannelUser> ChannelUsers() => Q(() => _db.LoadAll<ChannelUser>().ToList());
        public List<MemberName> MemberNames() => Q(() => _db.LoadAll<MemberName>().ToList());
    }
}

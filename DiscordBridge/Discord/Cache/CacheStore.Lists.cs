using System;
using System.Collections.Generic;
using System.Linq;
using SqlNado;

namespace DiscordBridge
{
    /// <summary>
    /// Facts true for every account (server id ↔ name/icon, channels and threads, pins, emojis) and per-account display lists. Lists are shown
    /// at once from here (startup, server/conversation opens) and replaced by the live read.
    /// </summary>
    public sealed partial class CacheStore
    {
        /// <summary>Confirmed server id ↔ name pairs only (desktop: the open server's links; web: `guildsnav___&lt;id&gt;`).</summary>
        [SQLiteTable(Name = "servers")]
        public sealed class ServerRow
        {
            [SQLiteColumn(IsPrimaryKey = true)] public string Id { get; set; }
            public string Name { get; set; }
            public string Icon { get; set; }                                     // URL as a live read gave it (web), empty when unknown
            public long Seen { get; set; }
        }
        /// <summary>Channels, categories, threads and posts: server, parent, name, kind. Links from sidebar hrefs, thread searches, stream keys.</summary>
        [SQLiteTable(Name = "channels")]
        public sealed class ChannelRow
        {
            [SQLiteColumn(IsPrimaryKey = true)] public string Id { get; set; }
            public string Guild { get; set; }
            public string ParentId { get; set; }
            public string Name { get; set; }
            public string Kind { get; set; }
            public long Seen { get; set; }
            public string Data { get; set; }                                     // the thread object (threads/search) or ChannelInfo
        }
        [SQLiteTable(Name = "pins")]
        public sealed class PinRow
        {
            [SQLiteColumn(IsPrimaryKey = true)] public string Key { get; set; }   // channel|message
            public string Channel { get; set; }
            public string Message { get; set; }
            public long Seen { get; set; }                                       // when Discord produced the pins list
        }
        [SQLiteTable(Name = "emojis")]
        public sealed class EmojiRow
        {
            [SQLiteColumn(IsPrimaryKey = true)] public string Id { get; set; }
            public string Name { get; set; }
            public bool Animated { get; set; }
            /// <summary>The server's name, from Discord's picker (null when only seen in a message or reaction).</summary>
            public string Server { get; set; }
        }
        /// <summary>A standard emoji's image in Discord (`/assets/&lt;hash&gt;.svg`) → its characters, from the add-reaction submenu (`QuickReact.Assets`).</summary>
        [SQLiteTable(Name = "emoji_assets")]
        public sealed class EmojiAssetRow
        {
            [SQLiteColumn(IsPrimaryKey = true)] public string Path { get; set; }
            public string Chars { get; set; }
            public long Seen { get; set; }
        }
        /// <summary>A per-account display list (servers, dms, friends, channels/&lt;guild&gt;, members/&lt;conversation&gt;): one row per item, in order.</summary>
        [SQLiteTable(Name = "lists")]
        public sealed class ListRow
        {
            [SQLiteColumn(IsPrimaryKey = true)] public string Key { get; set; }   // account|kind|id
            public string Account { get; set; }
            public string Kind { get; set; }
            public string ItemId { get; set; }
            public int Pos { get; set; }
            public long Seen { get; set; }
            public string Data { get; set; }
        }
        /// <summary>The last account seen per tier: lists show before the account is read again.</summary>
        [SQLiteTable(Name = "accounts")]
        public sealed class AccountRow
        {
            [SQLiteColumn(IsPrimaryKey = true)] public string Tier { get; set; }
            public string Handle { get; set; }
            public long Seen { get; set; }
        }

        public void PutServer(string id, string name, string icon) => Tx(() =>
        {
            var have = _db.LoadByPrimaryKey<ServerRow>(id);
            _db.Save(new ServerRow { Id = id, Name = name ?? have?.Name, Icon = string.IsNullOrEmpty(icon) ? have?.Icon : icon, Seen = Now });
        });
        public List<ServerRow> Servers() => Q(() => _db.LoadAll<ServerRow>().ToList());

        /// <summary>Fields left null keep what was stored (a sidebar link knows only the server; a thread search knows name and parent).</summary>
        public void PutChannels(IEnumerable<ChannelRow> rows) => Tx(() =>
        {
            foreach (var r in rows)
            {
                if (string.IsNullOrEmpty(r.Id)) continue;
                var have = _db.LoadByPrimaryKey<ChannelRow>(r.Id);
                if (have != null) { r.Guild = r.Guild ?? have.Guild; r.ParentId = r.ParentId ?? have.ParentId; r.Name = r.Name ?? have.Name; r.Kind = r.Kind ?? have.Kind; r.Data = r.Data ?? have.Data; }
                r.Seen = Now; _db.Save(r);
            }
        });
        public List<ChannelRow> Channels() => Q(() => _db.LoadAll<ChannelRow>().ToList());
        /// <summary>The server a channel/thread belongs to, as learned from either cache; null when unknown.</summary>
        public string GuildOf(string channel) => string.IsNullOrEmpty(channel) ? null : Q(() => _db.LoadByPrimaryKey<ChannelRow>(channel))?.Guild;
        /// <summary>A channel's or thread's stored row (server, parent, name, kind); null when unknown.</summary>
        public ChannelRow Channel(string channel) => string.IsNullOrEmpty(channel) ? null : Q(() => _db.LoadByPrimaryKey<ChannelRow>(channel));
        /// <summary>A channel's or thread's name as stored; null when unknown.</summary>
        public string ChannelName(string channel) => string.IsNullOrEmpty(channel) ? null : Q(() => _db.LoadByPrimaryKey<ChannelRow>(channel))?.Name;
        /// <summary>The one thread/post under `parent` with that name; null when none or several.</summary>
        public string ThreadId(string parent, string name)
        {
            if (string.IsNullOrEmpty(parent) || string.IsNullOrEmpty(name)) return null;
            var hits = Q(() => _db.Load<ChannelRow>("SELECT * FROM channels WHERE ParentId = ? AND Name = ? LIMIT 2", parent, name).ToList());
            return hits.Count == 1 ? hits[0].Id : null;
        }

        /// <summary>A channel's pins list as Discord last sent it: replaces the stored one.</summary>
        public void PutPins(string channel, IEnumerable<string> messageIds, long seen) => Tx(() =>
        {
            var have = _db.Load<PinRow>("SELECT * FROM pins WHERE Channel = ? LIMIT 1", channel).FirstOrDefault();
            if (have != null && have.Seen > seen) return;
            _db.ExecuteNonQuery("DELETE FROM pins WHERE Channel = ?", channel);
            foreach (var m in messageIds) _db.Save(new PinRow { Key = channel + "|" + m, Channel = channel, Message = m, Seen = seen });
        });
        /// <summary>Pinned messages of a channel, newest first; null when Discord's pins list for it was never seen.</summary>
        public List<MessageInfo> Pins(string channel)
        {
            var ids = Q(() => _db.Load<PinRow>("SELECT * FROM pins WHERE Channel = ?", channel).Select(p => p.Message).ToList());
            if (ids.Count == 0) return null;
            return ids.Select(Message).Where(m => m != null).OrderByDescending(m => m.Id, Comparer<string>.Create(Snowflake.Compare)).ToList();
        }

        /// <summary>A row without a server keeps the one stored (messages and reactions do not name it; the picker does). Animated stays once known: a
        /// still src (Discord unfocused) never clears it.</summary>
        public void PutEmojis(IEnumerable<EmojiRow> rows) => Tx(() =>
        {
            foreach (var e in rows.Where(r => !string.IsNullOrEmpty(r.Id)))
            {
                var had = _db.LoadByPrimaryKey<EmojiRow>(e.Id);
                if (e.Server == null) e.Server = had?.Server;
                if (had != null && had.Animated) e.Animated = true;
                if (e.Animated) DiscordBridge.Emoji.MarkAnimated(new[] { e.Id });
                _db.Save(e);
            }
        });
        /// <summary>Every stored emoji whose server is known (the browser's server sections).</summary>
        public List<EmojiRow> ServerEmojis() => Q(() => _db.Load<EmojiRow>("SELECT * FROM emojis WHERE Server IS NOT NULL").ToList());
        public EmojiRow Emoji(string id) => Q(() => _db.LoadByPrimaryKey<EmojiRow>(id));
        /// <summary>
        /// The one stored custom emoji with this name. With `server` (the picker's section, the open server): only a row the picker filed under
        /// that server — a row without one (seen in a message or reaction) may be another server's emoji of the same name. Without: the only row.
        /// Several → null.
        /// </summary>
        public EmojiRow EmojiByName(string name, string server = null)
        {
            var hits = Q(() => _db.Load<EmojiRow>("SELECT * FROM emojis WHERE Name = ?", name).ToList());
            if (server != null) hits = hits.Where(h => h.Server == server).ToList();
            return hits.Count == 1 ? hits[0] : null;
        }

        public void PutEmojiAssets(IDictionary<string, string> map) => Tx(() => { foreach (var kv in map) _db.Save(new EmojiAssetRow { Path = kv.Key, Chars = kv.Value, Seen = Now }); });
        public Dictionary<string, string> EmojiAssets() => Q(() => _db.Load<EmojiAssetRow>("SELECT * FROM emoji_assets").ToDictionary(r => r.Path, r => r.Chars));

        /// <summary>Replace a list (`append` = a further page: added after what is stored).</summary>
        public void PutList<T>(string account, string kind, IEnumerable<T> items, Func<T, string> id, bool append = false)
        {
            if (string.IsNullOrEmpty(account)) return;
            PutLists(new[] { Snapshot(account, kind, items, id, append) });
        }
        public List<T> List<T>(string account, string kind) where T : class =>
            string.IsNullOrEmpty(account) ? new List<T>() : Q(() => _db.Load<ListRow>("SELECT * FROM lists WHERE Account = ? AND Kind = ? ORDER BY Pos", account, kind).Select(r => D<T>(r.Data)).Where(x => x != null).ToList());

        /// <summary>Every stored list whose kind starts with `prefix` (members/&lt;guild&gt;/: each channel's member list of a server), in list order.</summary>
        public List<T> ListsStartingWith<T>(string account, string prefix) where T : class =>
            string.IsNullOrEmpty(account) ? new List<T>() : Q(() => _db.Load<ListRow>("SELECT * FROM lists WHERE Account = ? AND substr(Kind, 1, ?) = ? ORDER BY Kind, Pos", account, prefix.Length, prefix).Select(r => D<T>(r.Data)).Where(x => x != null).ToList());
        public void PutAccount(string tier, string handle) { if (!string.IsNullOrEmpty(handle)) Tx(() => _db.Save(new AccountRow { Tier = tier, Handle = handle, Seen = Now })); }
        public string Account(string tier) => Q(() => _db.LoadByPrimaryKey<AccountRow>(tier))?.Handle;
    }
}

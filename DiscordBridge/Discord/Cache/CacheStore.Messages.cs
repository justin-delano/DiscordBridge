using System.Collections.Generic;
using System.Linq;
using SqlNado;

namespace DiscordBridge
{
    /// <summary>
    /// Messages (searchable) and the conversations they belong to. From Discord's HTTP cache only what outlives its eviction usefully is kept
    /// (author id, attachment/embed URLs; the whole message only when pinned) — never shown as history, never searched.
    /// </summary>
    public sealed partial class CacheStore
    {
        [SQLiteTable(Name = "conversations")]
        public sealed class Conversation
        {
            [SQLiteColumn(IsPrimaryKey = true)] public string Id { get; set; }   // "@me/<dm>" or "<guild>/<channel>"
            public string Guild { get; set; }
            public string Name { get; set; }
            public string Kind { get; set; }                                     // dm | group | text | forum | thread
            public string Icon { get; set; }
            public long LastSeen { get; set; }
            [SQLiteColumn(Ignore = true)] public string OpenCommand => "history.open:" + Id;
            [SQLiteColumn(Ignore = true)] public ItemVerbs Do => new ItemVerbs(this);
            [SQLiteColumn(Ignore = true)] public List<ItemAction> Actions => ItemAction.Of(this);
            public override string ToString() => (Kind == "dm" ? "@ " : Kind == "group" ? "👥 " : "# ") + Name;
        }

        [SQLiteTable(Name = "messages")]
        public sealed class Row
        {
            [SQLiteColumn(IsPrimaryKey = true)] public string Id { get; set; }
            public string Conversation { get; set; }                             // null for HTTP-cache rows of conversations never opened here
            public string ChannelId { get; set; }
            public string AuthorId { get; set; }
            public string Author { get; set; }
            public string Text { get; set; }
            public long Seen { get; set; }
            public string Source { get; set; }
            public string Data { get; set; }                                     // MessageInfo
        }

        /// <summary>Search result. Templates bind Message.* (same shape as the live Messages list) and ConversationName.</summary>
        public sealed class Hit
        {
            public Row Row; public Conversation Conversation;
            private MessageInfo _m; public MessageInfo Message => _m ?? (_m = ToMessage(Row));
            public string ConversationId => Row.Conversation;
            public string ConversationName => Conversation?.Name ?? Row.Conversation;
            public string OpenCommand => "history.open:" + Row.Conversation;
            public ItemVerbs Do => new ItemVerbs(this);
            public List<ItemAction> Actions => ItemAction.Of(this);
            public override string ToString() => $"[{ConversationName}] {Row.Author}: {Row.Text}";
        }

        /// <summary>"@me/&lt;dm&gt;" or "&lt;guild&gt;/&lt;channel&gt;" → the DSL command that opens it live.</summary>
        public static string OpenCommandFor(string conversationId)
        {
            if (string.IsNullOrEmpty(conversationId)) return null;
            return conversationId.StartsWith("@me/") ? "dm.open:" + conversationId.Substring(4) : "ch.open:" + conversationId;
        }

        public void Touch(Conversation c) => Tx(() =>
        {
            var exists = _db.LoadByPrimaryKey<Conversation>(c.Id) != null;
            c.LastSeen = Now; _db.Save(c);
            if (!exists) AdjustStats(conversations: 1);
        });

        /// <summary>
        /// Insert or update messages. A live row replaces whatever was stored; an HTTP-cache row never replaces a live one (live rows carry
        /// the reader's completions). Keeps the newest `MessagesPerConversation` per conversation. Returns how many were new.
        /// </summary>
        public int Upsert(string conversationId, IEnumerable<MessageInfo> messages, string source = Live)
        {
            var added = 0; var now = Now;
            Tx(() =>
            {
                var grew = false;
                foreach (var m in messages)
                {
                    if (string.IsNullOrEmpty(m.Id)) continue;
                    var existing = _db.LoadByPrimaryKey<Row>(m.Id);
                    if (existing != null && source == Http && existing.Source != Http) continue;
                    var counted = Counted(existing?.Source);
                    if (conversationId != null && existing?.Conversation != conversationId) grew = true;
                    var had = existing != null && m.IsSystem && (m.SystemInfo == null || m.SystemInfo.Kind == SystemKind.Other) ? ToMessage(existing).SystemInfo : null;
                    var shown = existing != null && m.Formats != null && m.Formats.Any(f => f.Kind == "spoiler" && f.Length == 0) ? ToMessage(existing) : null;
                    var row = existing ?? new Row { Id = m.Id, Seen = now };
                    row.Conversation = conversationId ?? existing?.Conversation; row.ChannelId = m.ChannelId ?? existing?.ChannelId; row.AuthorId = m.AuthorId;
                    row.Author = m.Author; row.Text = m.Text; row.Source = source; row.Data = J(m);
                    // a system row read before Discord's cache named its kind keeps what the store learned (on a copy: `m` may be shown)
                    if (had != null && had.Kind != SystemKind.Other) { var c = ToMessage(row); c.SystemInfo = SystemInfo.Fill(c.SystemInfo, had); row.Data = J(c); }
                    // a spoiler Discord Desktop hid again (a re-render) keeps the text a reveal read
                    if (shown != null) { var c = ToMessage(row); if (Markdown.SpoilersFrom(c, shown)) { row.Text = c.Text; row.Data = J(c); } }
                    // SQLNado may replace a row: remove its old FTS rowid before saving, then use the saved rowid.
                    if (_fts && existing != null) _db.ExecuteNonQuery("DELETE FROM messages_fts_v2 WHERE rowid = (SELECT rowid FROM messages WHERE Id = ?)", m.Id);
                    _db.Save(row);
                    AdjustStats((Counted(source) ? 1 : 0) - (counted ? 1 : 0));
                    if (_fts && source == Live)
                    {
                        _db.ExecuteNonQuery("INSERT INTO messages_fts_v2(rowid, Text, Author) SELECT rowid, ?, ? FROM messages WHERE Id = ?", row.Text ?? "", m.Author ?? "", m.Id);
                    }
                    if (existing == null) added++;
                }
                if (grew && _db.ExecuteScalar<long>("SELECT COUNT(*) FROM messages WHERE Conversation = ?", conversationId) > MessagesPerConversation)
                {
                    const string old = "SELECT rowid FROM messages WHERE Conversation = ? ORDER BY CAST(Id AS INTEGER) DESC LIMIT -1 OFFSET ?";
                    if (_stats != null) AdjustStats(-_db.ExecuteScalar<long>("SELECT COUNT(*) FROM messages WHERE Source <> ? AND rowid IN (" + old + ")", Http, conversationId, MessagesPerConversation));
                    if (_fts) _db.ExecuteNonQuery("DELETE FROM messages_fts_v2 WHERE rowid IN (" + old + ")", conversationId, MessagesPerConversation);
                    _db.ExecuteNonQuery("DELETE FROM messages WHERE rowid IN (" + old + ")", conversationId, MessagesPerConversation);
                }
            });
            return added;
        }

        /// <summary>Stored messages of a conversation as last seen live, oldest first, newest `limit` (older than message `before` when given).</summary>
        public List<MessageInfo> Recent(string conversationId, int limit = 200, string before = null)
        {
            var rows = Q(() => before == null
                ? _db.Load<Row>("SELECT * FROM messages WHERE Conversation = ? AND Source <> ? ORDER BY CAST(Id AS INTEGER) DESC LIMIT ?", conversationId, Http, limit).ToList()
                : _db.Load<Row>("SELECT * FROM messages WHERE Conversation = ? AND Source <> ? AND CAST(Id AS INTEGER) < CAST(? AS INTEGER) ORDER BY CAST(Id AS INTEGER) DESC LIMIT ?", conversationId, Http, before, limit).ToList());
            rows.Reverse();
            return rows.Select(ToMessage).ToList();
        }

        /// <summary>Any stored message (live or HTTP cache) by id: pins, author lookups.</summary>
        public MessageInfo Message(string id) { var r = Q(() => _db.LoadByPrimaryKey<Row>(id)); return r == null ? null : ToMessage(r); }
        public string AuthorIdOf(string messageId) => messageId == null ? null : Q(() => _db.LoadByPrimaryKey<Row>(messageId))?.AuthorId;
        /// <summary>
        /// Stored rows by id, one query per 500 ids (SQLite's variable limit is 999): the identity rules ask for every unresolved row of a read at
        /// once — a lookup per row, under the lock the write queue holds, cost 0.5–1.5 s per poll in a conversation seen for the first time.
        /// </summary>
        public Dictionary<string, Row> Rows(IEnumerable<string> ids)
        {
            var all = ids.Where(i => i != null).Distinct().ToList(); var found = new Dictionary<string, Row>();
            for (var i = 0; i < all.Count; i += 500)
            {
                var part = all.Skip(i).Take(500).Cast<object>().ToArray();
                foreach (var r in Q(() => _db.Load<Row>("SELECT * FROM messages WHERE Id IN (" + string.Join(",", part.Select(_ => "?")) + ")", part).ToList())) found[r.Id] = r;
            }
            return found;
        }
        /// <summary>Author ids of the stored live rows per conversation, one row read per (conversation, author): a 1:1 DM's partner = the one who is not me.</summary>
        public Dictionary<string, HashSet<string>> AuthorsIn(IEnumerable<string> conversations)
        {
            var all = conversations.Where(c => c != null).Distinct().ToList(); var found = new Dictionary<string, HashSet<string>>();
            for (var i = 0; i < all.Count; i += 500)
            {
                var part = all.Skip(i).Take(500).ToList(); var args = part.Cast<object>().Concat(new object[] { Http }).ToArray();
                var rows = Q(() => _db.Load<Row>("SELECT * FROM messages WHERE rowid IN (SELECT MIN(rowid) FROM messages WHERE Conversation IN (" + string.Join(",", part.Select(_ => "?")) +
                                                  ") AND Source <> ? AND AuthorId IS NOT NULL AND AuthorId <> '' GROUP BY Conversation, AuthorId)", args).ToList());
                foreach (var r in rows) { if (!found.TryGetValue(r.Conversation, out var s)) found[r.Conversation] = s = new HashSet<string>(); s.Add(r.AuthorId); }
            }
            return found;
        }

        /// <summary>The server's conversation shown most recently (Discord reopens a server on its last channel, and the plugin follows Discord), or null.</summary>
        public string LastConversationIn(params string[] guildKeys) =>
            guildKeys.Where(g => !string.IsNullOrEmpty(g)).Select(g => Q(() => _db.Load<Conversation>("SELECT * FROM conversations WHERE Guild = ? ORDER BY LastSeen DESC LIMIT 1", g).FirstOrDefault()))
                     .Where(c => c != null).OrderByDescending(c => c.LastSeen).FirstOrDefault()?.Id;
        public List<Conversation> Conversations(int limit = 100) => Q(() => _db.Load<Conversation>("SELECT * FROM conversations ORDER BY LastSeen DESC LIMIT ?", limit).ToList());

        /// <summary>Full-text search over what was seen live. FTS5 query syntax when available (quotes, AND/OR, prefix*); bare words are quoted.</summary>
        public List<Hit> Search(string query, int limit = 100, string conversationId = null)
        {
            if (string.IsNullOrWhiteSpace(query)) return new List<Hit>();
            return Q(() =>
            {
                var scope = conversationId == null ? "" : "Conversation = ? AND ";
                var args = new List<object>(); if (conversationId != null) args.Add(conversationId);
                string where;
                if (_fts)
                {
                    var q = query.Contains("\"") || query.Contains("*") || query.Contains(" AND ") || query.Contains(" OR ") ? query : "\"" + query.Replace("\"", "") + "\"";
                    where = "rowid IN (SELECT rowid FROM messages_fts_v2 WHERE messages_fts_v2 MATCH ?)"; args.Add(q);
                }
                else { var like = "%" + query + "%"; where = "(Text LIKE ? OR Author LIKE ?)"; args.Add(like); args.Add(like); }
                args.Add(Http); args.Add(limit);
                var rows = _db.Load<Row>("SELECT * FROM messages WHERE " + scope + where + " AND Source <> ? ORDER BY CAST(Id AS INTEGER) DESC LIMIT ?", args.ToArray()).ToList();
                var convs = _db.LoadAll<Conversation>().ToDictionary(c => c.Id, c => c);
                return rows.Select(r => new Hit { Row = r, Conversation = r.Conversation != null && convs.ContainsKey(r.Conversation) ? convs[r.Conversation] : null }).ToList();
            });
        }

        /// <summary>A row that vanished from the page (temporary pre-ack id, or deleted): the cache must not keep what Discord no longer shows.</summary>
        public void Delete(string messageId)
        {
            if (string.IsNullOrEmpty(messageId)) return;
            Tx(() =>
            {
                var source = _db.ExecuteScalar<string>("SELECT Source FROM messages WHERE Id = ?", new object[] { messageId });
                if (_fts) _db.ExecuteNonQuery("DELETE FROM messages_fts_v2 WHERE rowid = (SELECT rowid FROM messages WHERE Id = ?)", messageId);
                _db.ExecuteNonQuery("DELETE FROM messages WHERE Id = ?", messageId);
                if (Counted(source)) AdjustStats(-1);
            });
        }

        public static MessageInfo ToMessage(Row r) => D<MessageInfo>(r.Data) ?? new MessageInfo { Id = r.Id, ChannelId = r.ChannelId, AuthorId = r.AuthorId, Author = r.Author, Text = r.Text };
    }
}

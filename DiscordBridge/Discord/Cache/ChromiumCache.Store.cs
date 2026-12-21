using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;

namespace DiscordBridge
{
    /// <summary>
    /// Discord evicts its HTTP cache; what the identity rules learned from it is kept in discord_cache.db (CacheStore) and seeded back at start.
    /// Only derived facts are kept (users, where they were seen, channel → server, threads, pins, emojis, message author/image URLs), never bytes or responses.
    /// </summary>
    public sealed partial class ChromiumCache
    {
        public CacheStore Store { get; private set; }

        private sealed class Pending
        {
            public List<CacheStore.UserRow> Users = new List<CacheStore.UserRow>();
            public List<CacheStore.ServerMember> Members = new List<CacheStore.ServerMember>();
            public List<KeyValuePair<string, string>> ChannelUsers = new List<KeyValuePair<string, string>>();
            public List<CacheStore.ChannelRow> Channels = new List<CacheStore.ChannelRow>();
            public List<CacheStore.EmojiRow> Emojis = new List<CacheStore.EmojiRow>();
            public List<MessageInfo> Messages = new List<MessageInfo>();
            public List<Tuple<string, List<string>, long>> Pins = new List<Tuple<string, List<string>, long>>();
            public bool Empty => Users.Count + Members.Count + ChannelUsers.Count + Channels.Count + Emojis.Count + Messages.Count + Pins.Count == 0;
        }
        private Pending _pending = new Pending();
        private Task _storeWrites = Task.CompletedTask;

        private static long Unix(DateTime utc) => new DateTimeOffset(DateTime.SpecifyKind(utc, DateTimeKind.Utc)).ToUnixTimeSeconds();

        /// <summary>Seed the rules' maps from the store, then write every fact learned from now on to it.</summary>
        public void Attach(CacheStore store) { lock (_users) Store = store; Seed(store); }

        /// <summary>As `Attach`, the seed (four table reads, ~200 ms with 1,600 users) off the caller's thread: facts are written from now on, the
        /// rules know the stored ones once the task ends (rows completed before that are completed again by the next poll).</summary>
        public Task AttachInBackground(CacheStore store) { lock (_users) Store = store; return Task.Run(() => Seed(store)); }

        private void Seed(CacheStore store)
        {
            var sw = System.Diagnostics.Stopwatch.StartNew();
            List<CacheStore.UserRow> users; List<CacheStore.ServerMember> members; List<CacheStore.ChannelUser> inChannels; List<CacheStore.ChannelRow> channels;
            try { users = store.Users(); members = store.ServerMembers(); inChannels = store.ChannelUsers(); channels = store.Channels(); }   // read outside the lock: lookups go on meanwhile
            catch (ObjectDisposedException) { return; }
            lock (_users)
            {
                if (Store != store) return;
                foreach (var u in users)
                {
                    if (u.Id == null || u.Username == null) continue;
                    var seen = DateTimeOffset.FromUnixTimeSeconds(u.Seen).UtcDateTime; User have;
                    if (_users.TryGetValue(u.Id, out have) && have.Seen > seen) continue;
                    _users[u.Id] = new User { Id = u.Id, Username = u.Username, GlobalName = u.GlobalName, Avatar = u.Avatar, Seen = seen };
                    _byUsername[u.Username] = u.Id;
                }
                foreach (var m in members)
                {
                    HashSet<string> s; if (!_inGuild.TryGetValue(m.Guild, out s)) _inGuild[m.Guild] = s = new HashSet<string>(); s.Add(m.User);
                    if (!string.IsNullOrEmpty(m.Nick)) { Dictionary<string, string> n; if (!_nicks.TryGetValue(m.Guild, out n)) _nicks[m.Guild] = n = new Dictionary<string, string>(); n[m.User] = m.Nick; }
                }
                foreach (var cu in inChannels) { HashSet<string> s; if (!_inChannel.TryGetValue(cu.Channel, out s)) _inChannel[cu.Channel] = s = new HashSet<string>(); s.Add(cu.User); }
                foreach (var c in channels.Where(c => !string.IsNullOrEmpty(c.Guild))) _guildOf[c.Id] = c.Guild;
            }
            Log?.Invoke($"cache store: {_users.Count} users, {_guildOf.Count} channels, {_inGuild.Count} servers seeded in {sw.ElapsedMilliseconds} ms");
            RefreshInBackground();   // the first scan (seconds) runs while Playnite starts, not inside the first poll
        }

        /// <summary>Write what the last scan (or a sidebar read) learned, off the caller's thread.</summary>
        private void Flush()
        {
            lock (_users)
            {
                var store = Store; if (store == null || _pending.Empty) return;
                var p = _pending; _pending = new Pending();
                _storeWrites = _storeWrites.ContinueWith(_ =>
                {
                    try
                    {
                        store.PutUsers(p.Users); store.PutServerMembers(p.Members); store.PutChannelUsers(p.ChannelUsers); store.PutChannels(p.Channels);
                        store.PutEmojis(p.Emojis.GroupBy(e => e.Id).Select(g => g.First()));
                        if (p.Messages.Count > 0) store.Upsert(null, p.Messages.GroupBy(m => m.Id).Select(g => g.OrderByDescending(m => m.Text != null).First()), CacheStore.Http);
                        foreach (var pin in p.Pins) store.PutPins(pin.Item1, pin.Item2, pin.Item3);
                    }
                    catch (Exception ex) { Log?.Invoke("cache store write failed: " + ex.Message); }
                }, TaskScheduler.Default);
            }
        }
        public Task DetachAsync(CacheStore store)
        {
            lock (_users)
            {
                if (Store != store) return Task.CompletedTask;
                Flush(); Store = null;
                return _storeWrites;
            }
        }
        /// <summary>Sidebar links learned outside a scan (DesktopBackend.Link) are written with the next flush; this flushes them now.</summary>
        public void FlushLinks() => Flush();

        /// <summary>Attachment URLs learned before Discord evicted the message.</summary>
        private static List<AttachmentInfo> StoredAttachments(string messageId, Dictionary<string, CacheStore.Row> stored)
        {
            try { var s = messageId != null && stored.TryGetValue(messageId, out var r) ? CacheStore.ToMessage(r) : null; return s != null && s.Attachments.Count > 0 && s.Attachments.All(a => !string.IsNullOrEmpty(a.Url)) ? s.Attachments : null; }
            catch { return null; }
        }
        /// <summary>The store's rows for the rows Discord's cache cannot complete (author or image slots missing), in one query.</summary>
        private Dictionary<string, CacheStore.Row> StoredRows(IList<MessageInfo> rows)
        {
            var store = Store; var none = new Dictionary<string, CacheStore.Row>(); if (store == null) return none;
            List<string> ids;
            lock (_users) ids = rows.Where(m => !m.IsSystem && m.Id != null && !_msgs.ContainsKey(m.Id)
                                               && (string.IsNullOrEmpty(m.AvatarUrl) || string.IsNullOrEmpty(m.AuthorId) || m.Attachments.Any(a => string.IsNullOrEmpty(a.Url)))).Select(m => m.Id).ToList();
            try { return ids.Count == 0 ? none : store.Rows(ids); } catch { return none; }
        }
    }
}

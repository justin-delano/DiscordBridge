using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading.Tasks;

namespace DiscordBridge
{
    /// <summary>
    /// A user's role color in a server, learned from what Discord draws: a live message header in a role color (`AuthorColor`, either tier) whose
    /// author id is known gives (server, user) → color. Member rows, voice users and call tiles carry no class that tells a role color from the
    /// default one (`nameContainer_` holds an inline color only with a role; UIA/IA2 expose no inline style), so they take the learned color by user
    /// id, and nothing while the user is unknown. Stored (`name_colors`), seeded at start; the newest sighting wins.
    /// </summary>
    public sealed class NameColors
    {
        private readonly CacheStore _store;
        private readonly object _writeLock = new object();
        private Task _writes = Task.CompletedTask;
        internal Task Writes { get { lock (_writeLock) return _writes; } }
        private readonly Dictionary<string, string> _map = new Dictionary<string, string>(StringComparer.Ordinal);
        private static readonly Regex Hex = new Regex("^#[0-9a-f]{6}$");

        public NameColors(CacheStore store)
        {
            _store = store;
            try { if (store != null) foreach (var r in store.NameColors().OrderBy(r => r.Seen)) if (Hex.IsMatch(r.Color ?? "")) _map[r.Guild + "|" + r.User] = r.Color; }
            catch (Exception) { }   // a store that cannot be read: nothing learned yet
        }

        private static bool Snowflake(string s) => !string.IsNullOrEmpty(s) && s.All(char.IsDigit);

        /// <summary>The color `user` shows in `guild`, null when not learned (DMs have none).</summary>
        public string Of(string guild, string user)
        {
            if (!Snowflake(guild) || !Snowflake(user)) return null;
            lock (_map) return _map.TryGetValue(guild + "|" + user, out var c) ? c : null;
        }

        /// <summary>Live rows (rendered now, either tier): header rows in a role color with a known author and server. True when a color changed.</summary>
        public bool Learn(IEnumerable<MessageInfo> rows, Func<string, string> guildOf)
        {
            var learned = new List<CacheStore.NameColorRow>(); var now = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
            foreach (var m in rows ?? Enumerable.Empty<MessageInfo>())
            {
                if (m == null || m.IsSystem || !m.Header || !Snowflake(m.AuthorId)) continue;
                var color = (m.AuthorColor ?? "").ToLowerInvariant(); if (!Hex.IsMatch(color)) continue;
                var guild = guildOf?.Invoke(m.ChannelId); if (!Snowflake(guild)) continue;
                var key = guild + "|" + m.AuthorId;
                lock (_map) { if (_map.TryGetValue(key, out var had) && had == color) continue; _map[key] = color; }
                learned.Add(new CacheStore.NameColorRow { Guild = guild, User = m.AuthorId, Color = color, Seen = now });
            }
            if (learned.Count == 0) return false;
            var store = _store;
            if (store != null) lock (_writeLock) _writes = _writes.ContinueWith(_ => { try { store.PutNameColors(learned); } catch (Exception) { } }, TaskScheduler.Default);
            return true;
        }

        /// <summary>
        /// Rows without a color yet take their author's learned one in that server: the desktop reads a row's color only in a poll, within a
        /// budget, and history rows have none. A live read's own color still wins (the pager swaps a row whose color differs).
        /// </summary>
        public void Fill(IEnumerable<MessageInfo> rows, Func<string, string> guildOf)
        {
            foreach (var m in rows ?? Enumerable.Empty<MessageInfo>())
            {
                if (m == null || m.IsSystem || m.Pending || !string.IsNullOrEmpty(m.AuthorColor) || !Snowflake(m.AuthorId)) continue;
                var c = Of(guildOf?.Invoke(m.ChannelId), m.AuthorId); if (c != null) m.AuthorColor = c;
            }
        }

        /// <summary>The user a member row names: `user:<username>` (desktop) → the cached user, else the avatar's `avatars/<id>/` (web); null when unknown.</summary>
        public static string UserOf(MemberInfo m, Func<string, string> idOfUsername)
        {
            if (m == null || m.IsCategory) return null;
            if (m.Id != null && m.Id.StartsWith("user:")) { var id = idOfUsername?.Invoke(m.Id.Substring(5)); if (Snowflake(id)) return id; }
            return ChromiumCache.UserOfAvatar(m.AvatarUrl);
        }

        /// <summary>Members of a server list: each row's learned color, or none.</summary>
        public void Paint(IEnumerable<MemberInfo> members, string guild, Func<string, string> idOfUsername)
        {
            foreach (var m in members ?? Enumerable.Empty<MemberInfo>()) if (!m.IsCategory) m.NameColor = Of(guild, UserOf(m, idOfUsername));
        }

        /// <summary>Voice channel occupants (their server's): by the user id in the avatar URL.</summary>
        public void Paint(IEnumerable<ChannelInfo> channels, string fallbackGuild)
        {
            foreach (var c in channels ?? Enumerable.Empty<ChannelInfo>())
                if (c?.Users != null) foreach (var u in c.Users) u.NameColor = Of(c.GuildId ?? fallbackGuild, ChromiumCache.UserOfAvatar(u.AvatarUrl));
        }
    }
}

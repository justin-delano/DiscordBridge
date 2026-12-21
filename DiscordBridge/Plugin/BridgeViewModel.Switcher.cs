using System.Linq;
using System.Text.RegularExpressions;

namespace DiscordBridge
{
    /// <summary>What Discord's quick switcher needs for a conversation (`Switcher`): the backends reach rows that are not rendered through it.</summary>
    public sealed partial class BridgeViewModel
    {
        /// <summary>Aims the switcher at `key` (`@me/&lt;dm&gt;` or `&lt;guild&gt;/&lt;channel&gt;`) for backend `b`'s account lists; nothing when a name is unknown or not unique.</summary>
        private void Aim(IDiscordBackend b, string key)
        {
            if (key == null) return;
            SwitchTarget t = null;
            try { t = TargetFor(b, key); } catch { }
            Switcher.Aim("/channels/" + key, t);
        }

        private SwitchTarget TargetFor(IDiscordBackend b, string key)
        {
            var p = key.Split('/'); if (p.Length != 2 || !Regex.IsMatch(p[1], @"^\d+$")) return null;
            if (p[0] == "@me")
            {
                var d = Dms.FirstOrDefault(x => x.Id == p[1]) ?? Cached<DmInfo>(b, "dms").FirstOrDefault(x => x.Id == p[1]);
                if (d == null || string.IsNullOrEmpty(d.Name)) return null;
                if (d.IsGroup) return new SwitchTarget { Query = d.Name, Name = d.Name };
                // a person by username (exact, unique), never the display name: the desktop row's avatar label, else the avatar URL's user id
                var uid = Regex.Match(d.AvatarUrl ?? "", @"/avatars/(\d+)/") is Match m && m.Success ? m.Groups[1].Value : null;
                var user = d.Username ?? ChromiumCache.Shared.UserById(uid)?.Username;
                return user == null ? null : new SwitchTarget { Query = "@" + user, Last = user, UserId = uid };
            }
            var g = GuildKey(p[0]);
            var ch = Channels.FirstOrDefault(c => c.Id == p[1]) ?? Cached<ChannelInfo>(b, "channels/" + g).FirstOrDefault(c => c.Id == p[1]) ?? StoredChannels().FirstOrDefault(c => c.Id == p[1]);
            if (ch == null || string.IsNullOrEmpty(ch.Name) || ch.IsCategory || ch.IsForum) return null;
            var servers = AllServers.Concat(Cached<ServerInfo>(b, "servers")).Where(s => !s.IsFolder).GroupBy(s => s.Id).Select(x => x.First()).ToList();
            var server = servers.FirstOrDefault(s => s.Id == g)?.Name;
            if (string.IsNullOrEmpty(server) || servers.Count(s => s.Name == server) > 1) return null;   // two servers so named: rows cannot tell them apart
            return new SwitchTarget { Query = (ch.IsVoice ? "!" : "#") + ch.Name, Name = ch.Name, Last = server };
        }
    }
}

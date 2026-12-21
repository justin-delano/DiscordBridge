using System.Collections.Generic;
using System.Collections.Specialized;
using System.Linq;

namespace DiscordBridge
{
    /// <summary>
    /// Role colors of members and voice occupants (`NameColors`): learned from the live message headers of either tier (the rows a poll or an
    /// open read, the mirrored web session's rows), applied by user id to every member row and voice user as it is shown and whenever a color
    /// is learned. Same rule on both tiers; DMs and unknown users get none.
    /// </summary>
    public sealed partial class BridgeViewModel
    {
        private NameColors _nameColors;
        private NameColors Colors => _nameColors ?? (_nameColors = new NameColors(_cache));
        private static string IdOfUsername(string username) => ChromiumCache.Shared.UserByUsername(username)?.Id;

        /// <summary>The server of a row's channel: its known link, else the open conversation's when the row belongs to it.</summary>
        private string GuildOfChannel(string channel) =>
            ChromiumCache.Shared.ServerOf(channel) ?? (channel != null && channel == SnowflakeChannel(OpenConversation) ? GuildOfKey(OpenConversation) : null);
        private static string GuildOfKey(string key) { var g = key?.Split('/')[0]; return !string.IsNullOrEmpty(g) && g.All(char.IsDigit) ? g : null; }

        /// <summary>Rows Discord renders now (never stored rows): their header colors are current.</summary>
        private void LearnNameColors(IEnumerable<MessageInfo> live) { if (Colors.Learn(live, GuildOfChannel)) PaintNames(); }

        private void PaintNames()
        {
            Colors.Paint(Members, GuildOfKey(OpenConversation), IdOfUsername);
            Colors.Paint(Channels, OpenGuildId);
        }

        /// <summary>Rows entering Members / Channels take their color (setting an item's property never changes the list).</summary>
        private void PaintNew(NotifyCollectionChangedEventArgs e)
        {
            if (e.NewItems == null) return;
            var items = e.NewItems.Cast<object>().ToList();
            Colors.Paint(items.OfType<MemberInfo>(), GuildOfKey(OpenConversation), IdOfUsername);
            Colors.Paint(items.OfType<ChannelInfo>(), OpenGuildId);
        }
    }
}

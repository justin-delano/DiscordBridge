using System.Collections.Generic;
using System.Linq;

namespace DiscordBridge
{
    /// <summary>
    /// A message row's extras, the web's `extrasOf` over UIA (same classes): `mentioned_` on the row's message Group, the header's APP tag (Image
    /// `botTag_` without `botTagOP_`) and role icon (Image `roleIcon_`, named in words, no address: IA2 gives its `src`, `RowMedia`), Discord's "new"
    /// divider (`#---new-messages-bar`, a sibling of the rows). The name's role color: `usernameColorOnName_` here, its value from UIA's text
    /// attributes (`DesktopDiscord.Colors.cs`).
    /// </summary>
    public sealed partial class DesktopDiscord
    {
        internal const string NewMessagesBar = "---new-messages-bar";
        /// <summary>The message id of the row right after Discord's "new" divider in the last rows search; null without one.</summary>
        private string _firstUnread;

        private static void Extras(MessageInfo m, Node group, Node header)
        {
            m.MentionsMe = group.Has("mentioned_");
            m.RoleMentions = RoleMentions(group).Select(b => new RoleMentionInfo { Text = b.Name, Color = "", User = !b.Has("roleMention_") }).ToList();
            m.EmbedsShown = EmbedsIn(group); m.AttachmentsShown = SlotsIn(group);
            if (header == null) return;
            m.IsBot = header.First(x => x.Has("botTag_") && !x.Has("botTagOP_")) != null;
            m.RoleIconShown = header.First(x => x.Has("roleIcon_")) != null;
            m.AuthorColorShown = header.First(x => x.Has("usernameColorOnName_")) != null;
        }

        /// <summary>The row's own mention chips (Button `roleMention_`, or a user's Button `mention`; named by what they show), in order: never the reply
        /// preview's quote nor an embed's (raw view: `message-accessories-` is no control element).</summary>
        private static IEnumerable<Node> RoleMentions(Node n)
        {
            foreach (var k in n.Raw)
            {
                if (k.Id.StartsWith("message-reply-context-") || k.Id.StartsWith("message-accessories-") || k.Has("repliedMessage_")) continue;
                if (k.Has("roleMention_") || k.Type == FlaUI.Core.Definitions.ControlType.Button && HasToken(k.Class, "mention")) { yield return k; continue; }
                foreach (var d in RoleMentions(k)) yield return d;
            }
        }

        /// <summary>Embeds the row renders (raw view; the same classes as the web's `embedsOf`): `embedFull_` cards and `inlineMediaEmbed_` bare media
        /// (an image link, a "GIF"), outermost, never the reply preview's.</summary>
        private static int EmbedsIn(Node n)
        {
            var c = 0;
            foreach (var k in n.Raw)
            {
                if (k.Id.StartsWith("message-reply-context-") || k.Has("repliedMessage_")) continue;
                if (k.Has("embedFull_") || k.Has("inlineMediaEmbed_")) c++; else c += EmbedsIn(k);
            }
            return c;
        }

        /// <summary>Attachment slots the row renders (raw view, the web's rule): outermost `mosaicItem_`s, never the reply preview's.</summary>
        private static int SlotsIn(Node n)
        {
            var c = 0;
            foreach (var k in n.Raw)
            {
                if (k.Id.StartsWith("message-reply-context-") || k.Has("repliedMessage_")) continue;
                if (k.Has("mosaicItem_")) c++; else c += SlotsIn(k);
            }
            return c;
        }

        /// <summary>Ids in document order (rows and the divider): the message id of the row that follows the divider.</summary>
        internal static string FirstUnread(IList<string> ids)
        {
            var at = ids.IndexOf(NewMessagesBar);
            if (at < 0 || at + 1 >= ids.Count || !ids[at + 1].StartsWith("chat-messages-")) return null;
            var next = ids[at + 1]; return next.Substring(next.LastIndexOf('-') + 1);
        }
    }
}

using System.Collections.Generic;
using System.Linq;
using FlaUI.Core.Definitions;

namespace DiscordBridge
{
    /// <summary>The pinned-messages popout's rows (`PinnedLive` opens and closes it) as a node parse.</summary>
    public sealed partial class DesktopDiscord
    {
        /// <summary>
        /// `messagesPopoutWrap_` > List `messagesPopout_` > one `messageGroupCozy_` Group per message (control view): id = its `message-timestamp-&lt;mid&gt;`
        /// Text, author = the `username_` Button, text = its own Text children except the `header_` one.
        /// </summary>
        internal static List<MessageInfo> PinsOf(Node popout, string channel)
        {
            var out_ = new List<MessageInfo>();
            var list = popout?.First(l => l.Type == ControlType.List && l.Has("messagesPopout_")); if (list == null) return out_;
            foreach (var g in list.Desc().Where(x => x.Type == ControlType.Group && x.Has("messageGroupCozy_")))
            {
                var ts = g.First(t => t.Type == ControlType.Text && t.Id.StartsWith("message-timestamp-")); if (ts == null) continue;
                var texts = g.Kids.Where(t => t.Type == ControlType.Text && !t.Has("header_")).Select(t => t.Name).Where(t => t.Length > 0);
                var author = g.First(b => b.Type == ControlType.Button && b.Has("username_"))?.Name ?? "";
                out_.Add(new MessageInfo { Id = ts.Id.Substring("message-timestamp-".Length), ChannelId = channel, Author = MessageInfo.CleanAuthor(author), Text = string.Join("\n", texts), Header = true });
            }
            return out_;
        }
        /// <summary>The open popout's rows as rendered (no press); empty while it is closed.</summary>
        internal List<MessageInfo> RenderedPins() => Ready() ? PinsOf(SnapOf(PinsPopout()), RowsChannel()) : new List<MessageInfo>();
        /// <summary>`RenderedPins` over a recorded window tree.</summary>
        internal static List<MessageInfo> ParsePins(Node root) => PinsOf(LocatePinsPopout(root), PinsChannel(root));
        /// <summary>`PinsPopout()` in a recorded tree: the first control-view Group `messagesPopoutWrap_`.</summary>
        private static Node LocatePinsPopout(Node root) => root.First(g => g.Type == ControlType.Group && g.Has("messagesPopoutWrap_"));
        /// <summary>`RowsChannel()` in a recorded tree: the first control-view `chat-messages-&lt;channel&gt;-&lt;id&gt;` ListItem.</summary>
        private static string PinsChannel(Node root)
        {
            var id = root.Desc().Where(x => x.Type == ControlType.ListItem).Select(x => x.Id).FirstOrDefault(x => x.StartsWith("chat-messages-"));
            if (id == null) return null;
            var parts = id.Split('-'); return parts.Length >= 4 ? parts[parts.Length - 2] : null;
        }
    }
}

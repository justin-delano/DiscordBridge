namespace DiscordBridge
{
    /// <summary>
    /// An item's commands by verb, for a theme's own buttons: `CommandParameter="{Binding Do[react:👍]}"` is the Run parameter that reacts 👍 to
    /// that message (CommandParameter is an object, so StringFormat cannot build one). Null when the verb does not apply to the item, which disables
    /// the button: `Do[edit]` greys out on other people's messages without a converter. Only the item's own facts count (`Mine`, `IsSystem`, a
    /// reply's id); pin and unpin both stay offered (whether it is pinned is the plugin's state: `Actions` filters them).
    /// Messages: select, reply, edit, react, react:&lt;emoji&gt;, pin, unpin, unread, forward, delete, copy, reactors, reactors:&lt;emoji&gt;, jump (a reply's quoted message); edit and delete only on yours; a system row offers select, copy and jump (the pinned message, the poll), a stored one (HistoryMessages) copy only.
    /// DMs: open, select, call, read, close (1:1), leave (group), add (the Select Friends popout aimed at it). Friends: open, select, call. Members: dm, select, call. Reactors: dm, call.
    /// Channels: open, select, read, join (voice), toggle (category). Servers: open, select, read. Posts: open, select.
    /// Reactions: toggle, reactors. Staged files (UploadInfo): remove. Attachments: open, play (a video), remove (Discord refuses it on other people's messages and on a lone attachment; `Actions` filters it). Embeds: open (its link), play (YouTube). Bot link buttons (ButtonInfo): open. Polls: vote, unvote, results, back, voters. Poll answers: tick, voters.
    /// Devices: open, select. Share sources: open. Emojis: pick. Quick reactions: react (on SelectedMessage). Stickers (the picker's, with an id): pick. GIFs: pick. Emoji categories: select. Search hits, history conversations: open.
    /// System rows' facts (SystemInfo): jump (the pinned message, the poll). People a system row names (PersonInfo): open (a DM by username).
    /// Voice users (call tiles, voice-channel occupants; not you): mute (toggles your own mute of them), volume (reads; append "|n" for a level 0–100).
    /// </summary>
    public sealed class ItemVerbs
    {
        private readonly object _item;
        internal ItemVerbs(object item) { _item = item; }

        public string this[string verb]
        {
            get
            {
                if (string.IsNullOrEmpty(verb)) return null;
                var c = verb.IndexOf(':'); var arg = c < 0 ? null : verb.Substring(c + 1); var v = c < 0 ? verb : verb.Substring(0, c);
                if (arg != null) return arg.Length == 0 || !(_item is MessageInfo am) || am.IsSystem || am.Stored ? null
                    : v == "react" ? MessageInfo.ReactWith(am.Id, arg) : v == "reactors" ? MessageInfo.ReactorsOf(am.Id, arg) : null;
                switch (_item)
                {
                    case MessageInfo m: return Message(m, v);
                    case DmInfo d: return v == "open" ? d.OpenCommand : v == "select" ? d.SelectCommand : v == "call" ? d.CallCommand : v == "read" ? d.MarkReadCommand : v == "close" ? d.CloseCommand : v == "leave" ? d.LeaveCommand : v == "add" ? d.AddCommand : null;
                    case FriendInfo f: return v == "select" ? f.SelectCommand : !f.IsFriend ? null : v == "open" ? f.OpenCommand : v == "call" ? f.CallCommand : null;   // pending/blocked rows: view only
                    case MemberInfo mb: return v == "dm" ? mb.OpenCommand : v == "select" ? mb.SelectCommand : v == "call" ? mb.CallCommand : null;
                    case ReactorInfo r: return v == "dm" ? r.DmCommand : v == "call" ? r.CallCommand : null;
                    case ChannelInfo ch:
                        switch (v)
                        {
                            case "open": return ch.OpenCommand;
                            case "select": return ch.IsCategory ? null : ch.SelectCommand;
                            case "read": return ch.IsCategory || ch.IsVoice ? null : ch.MarkReadCommand;
                            case "join": return ch.JoinCommand;
                            case "toggle": return ch.ToggleCommand;
                        }
                        return null;
                    case DiscordNotification n: return v == "open" ? n.OpenCommand : null;
                    case ServerInfo s: return v == "open" ? s.OpenCommand : v == "select" ? s.SelectCommand : v == "read" ? s.MarkReadCommand : null;
                    case PostInfo p: return v == "open" ? p.OpenCommand : v == "select" ? p.SelectCommand : null;
                    case ReactionInfo re: return v == "toggle" ? re.ToggleCommand : v == "reactors" ? re.ReactorsCommand : null;
                    case UploadInfo u: return v == "remove" ? u.RemoveCommand : null;
                    case AttachmentInfo a: return v == "open" ? a.OpenCommand : v == "play" ? a.PlayCommand : v == "remove" && a.MessageId != null ? a.RemoveCommand : null;
                    case EmbedInfo em: return v == "play" ? em.PlayCommand : v == "open" && !string.IsNullOrEmpty(em.Url) ? "link.open:" + em.Url : null;
                    case ButtonInfo b: return v == "open" && !string.IsNullOrEmpty(b.Url) ? "link.open:" + b.Url : null;
                    case PollInfo pl:
                        switch (v)
                        {
                            case "vote": return pl.VoteCommand;
                            case "unvote": return pl.UnvoteCommand;
                            case "results": return pl.ResultsCommand;
                            case "back": return pl.BackCommand;
                            case "voters": return pl.VotersCommand;
                        }
                        return null;
                    case PollAnswer pa: return v == "tick" ? pa.TickCommand : v == "voters" ? pa.VotersCommand : null;
                    case DeviceInfo dv: return v == "open" ? dv.OpenCommand : v == "select" ? dv.SelectCommand : null;
                    case ShareSource ss: return v == "open" ? ss.OpenCommand : null;
                    case EmojiInfo e: return v == "pick" ? e.PickCommand : null;
                    case QuickReaction qr: return v == "react" ? qr.ReactCommand : null;
                    case StickerInfo st: return v == "pick" && !string.IsNullOrEmpty(st.Id) ? st.PickCommand : null;
                    case GifInfo gf: return v == "pick" && !string.IsNullOrEmpty(gf.Id) ? gf.PickCommand : null;
                    case SoundInfo so: return v == "play" && !so.Locked && !string.IsNullOrEmpty(so.Id) ? so.PlayCommand : null;
                    case EmojiCategory ec: return v == "select" ? ec.SelectCommand : null;
                    case CacheStore.Hit h: return v == "open" ? h.OpenCommand : null;
                    case CacheStore.Conversation cv: return v == "open" ? cv.OpenCommand : null;
                    case SystemInfo sy: return v == "jump" ? sy.JumpCommand : null;
                    case PersonInfo pe: return v == "open" ? pe.OpenCommand : null;
                    case VoiceUser vu: return v == "watch" ? (vu.Streaming ? vu.WatchCommand : null) : !vu.Other ? null : v == "mute" ? vu.MuteCommand : v == "volume" ? vu.VolumeCommand : null;   // Discord offers neither on your own row
                }
                return null;
            }
        }

        private static string Message(MessageInfo m, string v)
        {
            if (v == "copy") return string.IsNullOrEmpty(m.Text) ? null : m.CopyCommand;
            if (v == "select") return m.SelectCommand;
            if (m.IsSystem) return v == "jump" ? m.SystemInfo?.JumpCommand : null;
            switch (v)
            {
                case "reply": return m.ReplyCommand;
                case "edit": return m.Mine ? m.EditCommand : null;
                case "react": return m.ReactCommand;
                case "pin": return m.PinCommand;
                case "unpin": return m.UnpinCommand;
                case "unread": return m.MarkUnreadCommand;
                case "forward": return m.ForwardCommand;
                case "delete": return m.Mine ? m.DeleteCommand : null;
                case "reactors": return m.ReactorsCommand;
                case "jump": return m.JumpCommand;
            }
            return null;
        }
    }
}

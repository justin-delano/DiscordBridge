using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;

namespace DiscordBridge
{
    /// <summary>
    /// What each item offers (`ItemAction`): the built-in lists' context menus, the SelectedActions strip and a theme's own menus or buttons all
    /// read the same list, so they never disagree. Run takes an action as well as a DSL string, and asks before one marked `Confirm`.
    /// </summary>
    public sealed partial class BridgeViewModel
    {
        // DM / friend / member rows: Discord's call button and "mark as read" act on the open conversation, so these open it first
        private static readonly Dictionary<string, (string open, string then)> Chains = new Dictionary<string, (string, string)>
        {
            ["dm.call"] = ("dm.open", "voice.call"), ["friend.call"] = ("friend.open", "voice.call"), ["user.call"] = ("dm.start", "voice.call"),
            ["dm.read"] = ("dm.open", "read.channel"), ["ch.read"] = ("ch.open", "read.channel"), ["guild.read"] = ("guild.open", "read.server"),
        };

        /// <summary>Asks the user yes/no; Playnite's dialog (themed, fullscreen too), a plain one outside Playnite. Tests replace it.</summary>
        internal Func<string, bool> Confirm { get; set; }
        private bool AskYesNo(string text) => _api != null
            ? _api.Dialogs.ShowMessage(text, L("LOCDiscordBridge_Dialog_Title"), MessageBoxButton.YesNo) == MessageBoxResult.Yes
            : MessageBox.Show(text, L("LOCDiscordBridge_Dialog_Title"), MessageBoxButton.YesNo) == MessageBoxResult.Yes;
        private void Act(ItemAction a)
        {
            if (a == null || a.Confirm && !(Confirm ?? AskYesNo)(L("LOCDiscordBridge_Dialog_Confirm_" + a.Key))) return;
            var _ = RunAsync(a.Command);
        }

        /// <summary>Run's CanExecute: the same gates as the catalog's buttons (CanType for messages and reads, HasHistory, CanGoBack).</summary>
        private bool CanRun(string cmd)
        {
            if (cmd == null) return false;
            switch (BridgeElements.GateOf(cmd))
            {
                case "CanType": return CanType;
                case "CanAttach": return CanAttach;
                case "CanRecordVoice": return CanRecordVoice;
                case "RecordingVoice": return RecordingVoice;
                case "CanForwardSend": return CanForwardSend;
                case "HasHistory": return HasHistory;
                case "CanGoBack": return CanGoBack;
            }
            switch (BridgeElements.HereOf(cmd))
            {   // a theme's own button greys out where Discord has none
                case "CallsHere": return CallsHere;
                case "ThreadsHere": return ThreadsHere;
                case "PostBeside": return PostBeside;
                default: return true;
            }
        }

        /// <summary>The item last selected in any list (or by select.*): SelectedActions are its actions.</summary>
        private object _picked;
        internal void Picked(object item) { if (item is ItemAction) return; _picked = item; N(nameof(SelectedActions)); }
        public List<ItemAction> SelectedActions => ActionsFor(_picked);

        internal List<ItemAction> ActionsFor(object item)
        {
            var a = new List<ItemAction>();
            void Add(string key, string label, string cmd, bool confirm = false) => a.Add(new ItemAction { Key = key, Label = L("LOCDiscordBridge_" + label), Command = cmd, Confirm = confirm });
            switch (item)
            {
                case MessageInfo m when m.Pending: break;   // not Discord's yet: nothing to act on
                case MessageInfo m when !m.IsSystem && m.Stored: if (!string.IsNullOrEmpty(m.Text)) Add("copy", "CopyText", m.CopyCommand); break;
                case MessageInfo m when !m.IsSystem:
                    var pinned = Pinned.Any(p => p.Id == m.Id); var others = NotMine(m);
                    Add("reply", "Reply", m.ReplyCommand);
                    if (!others) Add("edit", "Edit", m.EditCommand);
                    Add("react", "React", m.ReactCommand);
                    if (m.Reactions.Count > 0) Add("reactions", "Action_Reactions", m.ReactorsCommand);
                    Add(pinned ? "unpin" : "pin", pinned ? "PinOff" : "PinOn", pinned ? m.UnpinCommand : m.PinCommand);
                    Add("forward", "Forward", m.ForwardCommand);
                    Add("unread", "MarkUnread", m.MarkUnreadCommand);
                    if (!string.IsNullOrEmpty(m.Text)) Add("copy", "CopyText", m.CopyCommand);
                    if (SoleGif(m) == 0) { var fav = GifIsFavorite(m); Add(fav ? "unfavorite" : "favorite", fav ? "Action_UnfavoriteGif" : "Action_FavoriteGif", (fav ? "gif.unfavorite:" : "gif.favorite:") + m.Id); }
                    if (!others) Add("delete", "Delete", m.DeleteCommand, true);
                    break;
                case UploadInfo up: Add("remove", "Action_RemoveUpload", up.RemoveCommand); break;
                case EmojiInfo e: Add("pick", "Action_Pick", e.PickCommand); Add(e.IsFavorite ? "unfavorite" : "favorite", e.IsFavorite ? "Action_Unfavorite" : "Action_Favorite", e.FavoriteCommand); break;
                case StickerInfo st when st.Id != null: Add("pick", "Action_Send", st.PickCommand); Add(st.IsFavorite ? "unfavorite" : "favorite", st.IsFavorite ? "Action_Unfavorite" : "Action_Favorite", st.FavoriteCommand); break;
                case GifInfo gi: Add("pick", "Action_Send", gi.PickCommand); if (gi.FavoriteCommand != null) Add("unfavorite", "Action_Unfavorite", gi.FavoriteCommand); break;
                case EmbedInfo em: if (em.PlayCommand != null) Add("play", "MediaPlay", em.PlayCommand); break;
                case AttachmentInfo at:
                    if (at.PlayCommand != null) Add("play", "MediaPlay", at.PlayCommand);
                    if (at.OpenCommand != null) Add("open", "FileDownload", at.OpenCommand);
                    if (Removable(at)) Add("remove", "Action_RemoveAttachment", at.RemoveCommand, true);
                    break;
                case DmInfo d:
                    Add("open", "Action_Open", d.OpenCommand); Add("call", "Call", d.CallCommand);
                    if (d.Unread) Add("read", "ReadChannel", d.MarkReadCommand);
                    if (Has(Caps.Notify)) AddNotifyActions(a, d, d.NotifyTarget, d.Muted, levels: false, server: false);
                    if (Data?.Has(Caps.DmManage) == true || WebUsable && _web.Has(Caps.DmManage))
                    {
                        Add("add", "AddToDm", d.AddCommand);
                        if (d.IsGroup) Add("leave", "LeaveGroup", d.LeaveCommand, true); else Add("close", "CloseDm", d.CloseCommand);
                    }
                    Add("copyid", "CopyId", "clip.copy:" + d.Id);
                    break;
                case FriendInfo f: if (!f.IsFriend) break; Add("message", "Action_Message", f.OpenCommand); Add("call", "Call", f.CallCommand); break;
                case MemberInfo mb: if (mb.IsCategory) break; Add("message", "Action_Message", mb.OpenCommand); Add("call", "Call", mb.CallCommand);
                    if (OpenDmId is string g && Dms.FirstOrDefault(x => x.Id == g)?.IsGroup == true && !string.Equals(mb.Username, AccountOf(Data), System.StringComparison.OrdinalIgnoreCase)) Add("kick", "RemoveFromGroup", "dm.remove:" + g + "|" + mb.Username, true);   // Discord offers it to the owner only: refused otherwise
                    break;
                case ReactorInfo r: Add("message", "Action_Message", r.DmCommand); Add("call", "Call", r.CallCommand); break;
                case DiscordNotification n:
                    var ni = Notifications.IndexOf(n); if (ni < 0) break;
                    if (n.IsCall && HasIncomingCall) Add("answer", "Answer", "voice.answer"); else if (n.OpenCommand != null || n.Click != null) Add("open", "Action_Open", "notify.open:" + ni);
                    Add("dismiss", "Action_Dismiss", "notify.dismiss:" + ni);
                    break;
                case ServerInfo s when s.IsFolder: Add("toggle", "Action_ToggleGroup", s.ToggleCommand); break;
                case ServerInfo s:
                    Add("open", "Action_Open", s.OpenCommand);
                    if (s.Unread) Add("read", "ReadServer", s.MarkReadCommand);
                    if (Has(Caps.Notify)) AddNotifyActions(a, s, s.NotifyTarget, s.Muted, levels: true, server: true);
                    Add("copylink", "CopyLink", "clip.copy:https://discord.com/channels/" + s.Id);
                    Add("copyid", "CopyId", "clip.copy:" + s.Id);
                    break;
                case ChannelInfo c:
                    if (c.IsListed) { Add("open", "Action_Open", c.OpenCommand); break; }   // a Threads popout row: no id, no menu of its own here
                    if (c.IsCategory) Add("toggle", "Action_ToggleGroup", c.OpenCommand);
                    else Add(c.IsVoice ? "join" : "open", c.IsVoice ? "Action_Join" : "Action_Open", c.OpenCommand);
                    if (c.Unread && !c.IsVoice && !c.IsForum && !c.IsCategory) Add("read", "ReadChannel", c.MarkReadCommand);
                    if (Has(Caps.Notify)) AddNotifyActions(a, c, c.NotifyTarget, c.Muted, levels: true, server: false);
                    if (!string.IsNullOrEmpty(c.Id) && c.Id.All(char.IsDigit)) { Add("copylink", "CopyLink", "clip.copy:https://discord.com/channels/" + c.GuildId + "/" + c.Id); Add("copyid", "CopyId", "clip.copy:" + c.Id); }
                    break;
                case PostInfo p: Add("open", "Action_Open", p.OpenCommand); break;
                case VoiceUser occupant when VoiceBackend != null:
                    if (occupant.Streaming) Add("watch", "WatchStream", occupant.WatchCommand);   // Discord's profile card offers it on a LIVE person, in the room or not
                    if (!VoiceBackend.Has(Caps.UserVoice)) break;
                    // Discord's own two items on a person. A channel row's occupant is the read's instance: the shown row of that person, else it stamped here (Discord offers both items outside the room too)
                    var vu = VoiceUsers.FirstOrDefault(u => u.Name == occupant.Name) ?? occupant;
                    StampUserVoice(vu, StoredVoice);
                    if (!vu.Other) break;
                    a.Add(new ItemAction { Key = "usermute", Label = L("LOCDiscordBridge_UserMute"), Command = vu.MuteCommand, Checked = vu.LocalMuted ?? false, Item = vu, StatePath = nameof(VoiceUser.LocalMuted) });
                    a.Add(new ItemAction { Key = "uservolume", Label = L("LOCDiscordBridge_UserVolume"), Command = vu.VolumeCommand, IsLevel = true, Level = vu.Volume, Item = vu, StatePath = nameof(VoiceUser.Volume) });
                    break;
                case CacheStore.Hit h:
                    Add("open", "Action_Open", h.OpenCommand);
                    if (!string.IsNullOrEmpty(h.Row.Text)) Add("copy", "CopyText", "clip.copy:" + h.Row.Text);
                    break;
                case CacheStore.Conversation cv: Add("open", "Action_Open", cv.OpenCommand); break;
            }
            return a;
        }

        /// <summary>The data tier offers it (Auto: the app; the web session when the app lacks it and is logged in).</summary>
        private bool Has(Caps c) => Data != null && Data.Has(c) || WebUsable && Mode != BackendMode.Desktop && !AccountsDiffer && _web.Has(c);

        /// <summary>The shown message holding this attachment.</summary>
        private MessageInfo MessageOf(AttachmentInfo a) => a?.MessageId == null ? null : _shown.All.FirstOrDefault(m => m.Id == a.MessageId);
        /// <summary>Discord's "Remove Message Attachment" applies: your message that keeps other content (text or another attachment).</summary>
        private bool Removable(AttachmentInfo a)
        {
            var m = MessageOf(a);
            return m != null && !NotMine(m) && m.Attachments.Contains(a) && (!string.IsNullOrWhiteSpace(m.Text) || m.Attachments.Count > 1);
        }

        /// <summary>clip.copy:&lt;text&gt; — the clipboard is the user's own: nothing reaches Discord.</summary>
        private void Copy(string text)
        {
            try { Clipboard.SetText(text ?? ""); Status = L("LOCDiscordBridge_Msg_Copied"); }
            catch (Exception ex) { Status = Failed(F("LOCDiscordBridge_Msg_Failed", "clip.copy", ex.Message)); }   // another app holds the clipboard; no STA (tests)
        }

        /// <summary>The default browser; tests replace it.</summary>
        internal static Action<string> Browse = url => System.Diagnostics.Process.Start(url);
        private static readonly System.Text.RegularExpressions.Regex DiscordLink = new System.Text.RegularExpressions.Regex(
            @"^https?://(?:(?:ptb|canary)\.)?discord(?:app)?\.com/channels/(@me|\d+)/(\d+)(?:/(\d+))?/?(?:[?#].*)?$", System.Text.RegularExpressions.RegexOptions.IgnoreCase);

        /// <summary>link.open:&lt;url&gt; — a message's link, clicked: a Discord channel/message link opens here (then jumps to the message); any other
        /// http(s) link goes to the default browser (the user's click); nothing else is started.</summary>
        private async Task OpenLinkAsync(string url)
        {
            var m = DiscordLink.Match(url ?? "");
            if (m.Success)
            {
                var open = m.Groups[1].Value == "@me" ? "dm.open:" + m.Groups[2].Value : "ch.open:" + m.Groups[1].Value + "/" + m.Groups[2].Value;
                await RunAsync(open);
                if (m.Groups[3].Success && LastCommand == open && LastResult == "ok") await RunAsync("msgs.jump:" + m.Groups[3].Value);
                return;
            }
            if (!Uri.TryCreate(url, UriKind.Absolute, out var u) || u.Scheme != Uri.UriSchemeHttp && u.Scheme != Uri.UriSchemeHttps)
            { Status = Refused(F("LOCDiscordBridge_Msg_LinkRefused", url)); LastCommand = "link.open:" + url; LastResult = "refused"; return; }
            try { Browse(u.AbsoluteUri); Status = L("LOCDiscordBridge_Msg_LinkOpened"); LastCommand = "link.open:" + url; LastResult = "ok"; }
            catch (Exception ex) { Status = Failed(F("LOCDiscordBridge_Msg_Failed", "link.open", ex.Message)); LastCommand = "link.open:" + url; LastResult = "failed"; }
        }
    }
}

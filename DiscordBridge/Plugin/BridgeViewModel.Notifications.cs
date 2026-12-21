using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using System.Threading.Tasks;
using Playnite.SDK;

namespace DiscordBridge
{
    /// <summary>
    /// One feed for everything Discord signals. Sources: badge rises seen by the poll (both tiers, no login), the open conversation's new rows,
    /// Discord web's own notifications (`NotificationHub`, logged in), calls. The same message from two sources is one
    /// entry; a badge followed by its text within `MergeSeconds` becomes the text. Themes bind `Notifications` / `LastNotification` and trigger
    /// on `NotificationSeq` (changes once per event).
    /// </summary>
    public sealed partial class BridgeViewModel
    {
        private const int NotificationsKept = 50, MergeSeconds = 15;
        public ObservableCollection<DiscordNotification> Notifications { get; } = new ObservableCollection<DiscordNotification>();
        private DiscordNotification _lastNote; public DiscordNotification LastNotification { get { return _lastNote; } private set { _lastNote = value; N(); } }
        private int _noteSeq; public int NotificationSeq { get { return _noteSeq; } private set { _noteSeq = value; N(); } }
        private int _unseen; public int UnseenNotifications { get { return _unseen; } private set { _unseen = value; N(); N(nameof(HasNewNotification)); } }
        public bool HasNewNotification => _unseen > 0;
        /// <summary>Playnite is in front and no game runs: messages of the open conversation stay out of Playnite's notifications (the feed keeps them).</summary>
        public bool PlayniteInFront { get => _inFront; set { if (value != _inFront) { if (value) _frontSince = DateTime.UtcNow; else _backSince = DateTime.UtcNow; } _inFront = value; } }
        private bool _inFront = true; private DateTime _frontSince, _backSince;
        /// <summary>In front for a moment already: the web session's catch-up (clicks and keys in its page) never runs while the user is still
        /// switching windows (a taskbar click on Playnite that did not take, with a mirror running during it).</summary>
        private bool FrontSettled => _inFront && (DateTime.UtcNow - _frontSince).TotalMilliseconds >= FrontHoldMs;
        internal int FrontHoldMs = DiscordBridgePlugin.Consts.MirrorAfterFrontMs;   // tests: 0

        private readonly Dictionary<string, (bool unread, int mentions)> _badges = new Dictionary<string, (bool, int)>();
        /// <summary>A badge rose since the last poll (the first sight of a row only records it: no burst for old badges at start).</summary>
        private bool Rose(string key, bool unread, int mentions)
        {
            var had = _badges.TryGetValue(key, out var was); _badges[key] = (unread, mentions);
            return had && (mentions > was.mentions || unread && !was.unread);
        }
        /// <summary>Another account or tier: its badges are first sights (the tiers read the same rows differently: desktop server pills carry no plain unread).</summary>
        private void ForgetBadges() => _badges.Clear();
        /// <summary>True when the DM's badge rose (a message arrived there): the poll moves it to the top.</summary>
        private bool BadgeDm(UnreadRow d)
        {
            if (!Rose("dm:" + d.Id, d.Unread, d.Mentions)) return false;
            if ("@me/" + d.Id == OpenConversation) return true;
            var dm = Dms.FirstOrDefault(x => x.Id == d.Id);
            Notify(new DiscordNotification { Kind = "message", Source = "badge", Key = "@me/" + d.Id, Author = dm?.Name, ImageUrl = dm?.AvatarUrl, Title = "", Count = Math.Max(d.Mentions, 1) });
            return true;
        }
        /// <summary>
        /// Desktop, a column read (`PollResult.DmPillsRead`): its pills list only unread DMs; a DM without its pill was read (its next message rises
        /// from zero). A pill whose name matched no single DM names none: DMs so named keep what they had (else each poll reset them and the
        /// name's DM "rose" once the list could tell it).
        /// </summary>
        private void PillsRead(List<UnreadRow> pills, ICollection<string> unmatched)
        {
            var shown = new HashSet<string>(pills.Select(d => d.Id));
            foreach (var d in Dms) if (!shown.Contains(d.Id) && !unmatched.Contains(d.Name ?? "")) _badges["dm:" + d.Id] = (false, 0);   // pills present at the first read were only recorded (Rose)
        }
        /// <summary>True when the channel's badge rose into a notification.</summary>
        private bool BadgeChannel(ChannelInfo c)
        {
            if (c.IsVoice || c.IsCategory || !Rose("ch:" + c.Id, c.Unread, c.Mentions) || c.Mentions == 0 && !NotifyServerUnread) return false;   // plain unread: only when asked (Discord's default notifies mentions)
            var key = c.GuildId + "/" + c.Id; if (key == OpenConversation) return false;
            Notify(new DiscordNotification { Kind = c.Mentions > 0 ? "mention" : "unread", Source = "badge", Key = key, ServerId = c.GuildId, Title = "#" + c.Name, Count = c.Mentions });
            return true;
        }
        /// <summary>The server's badge rose into what would be a notification (`NotifyServer` sends it once the channels were read).</summary>
        private bool ServerRose(ServerInfo s)
        {
            if (!Rose("g:" + s.Id, s.Unread, s.Mentions) || s.Mentions == 0 && !NotifyServerUnread) return false;
            return !(OpenConversation != null && OpenConversation.StartsWith(s.Id + "/") && s.Mentions == 0);
        }
        private void NotifyServer(ServerInfo s)
        {
            Notify(new DiscordNotification { Kind = s.Mentions > 0 ? "mention" : "unread", Source = "badge", Key = s.Id.StartsWith("name:") ? null : s.Id, ServerId = s.Id, Title = s.Name, ImageUrl = s.IconUrl, Count = s.Mentions });
        }
        /// <summary>A server's or channel's plain unread dot (no mention) counts as an event; off = mentions only, like Discord's default.</summary>
        public bool NotifyServerUnread { get; set; }

        /// <summary>New rows of the open conversation someone else sent (the poll's tail); rows written before the open are its history, read by it.</summary>
        private void NotifyRows(IEnumerable<MessageInfo> fresh)
        {
            foreach (var m in fresh.Where(m => !m.IsSystem && NotMine(m) && Snowflake.Time(m.Id) is DateTime t && DateTime.Now - t < TimeSpan.FromMinutes(2) && t.ToUniversalTime() >= _openedAt && !string.IsNullOrEmpty(m.AuthorId ?? m.Author) && RowNotifies(m)))
                Notify(new DiscordNotification { Kind = m.MentionsMe ? "mention" : "message", Source = "poll", Key = OpenConversation, MessageId = m.Id, AuthorId = m.AuthorId,
                    Author = m.Author, ImageUrl = m.AvatarUrl, Title = OpenDm != null ? "" : OpenTitle, Text = m.Text, Parts = m.Parts, At = DateTime.Now }, open: true);
        }
        /// <summary>
        /// A server channel's row notifies as its badge would (`BadgeChannel`): a mention unless the level reads nothing; a plain row only with
        /// `NotifyServerUnread` or a level read as all, never in a muted channel (a user set mentions only and got every message of the channel
        /// the web session had open). `default` (category/server level) and unknown levels count as mentions only. DMs: every row.
        /// </summary>
        private bool RowNotifies(MessageInfo m)
        {
            var key = OpenConversation; if (key == null || key.StartsWith("@me/")) return true;
            var c = Channels.FirstOrDefault(x => !x.IsCategory && x.GuildId + "/" + x.Id == key);
            if (c?.NotifyLevel == "nothing") return false;
            return m.MentionsMe || c?.Muted != true && (NotifyServerUnread || c?.NotifyLevel == "all");
        }

        private void IncomingCall()
        {
            var id = IncomingCallId;
            Notify(new DiscordNotification { Kind = Voice.IncomingVideo ? "videocall" : "call", Source = "call", Key = id == null ? null : "@me/" + id, Author = IncomingCallName, ImageUrl = IncomingCallAvatar, Title = "" });
        }

        /// <summary>From `NotificationHub` (the web session), on the UI thread.</summary>
        private void Hub(DiscordNotification n)
        {
            if (n.Source == "web" && !WebCarriesYou) return;   // another account's notifications (Auto with two accounts)
            if (n.Source == "web" && Data == _web && PollingEnabled) { _settle.Stop(); _settle.Interval = Settle; _settle.Start(); }   // badges and lists now, not at the next tick
            if (n.Key == null && n.AuthorId != null) n.Key = OnlyOne(Dms.Where(d => !d.IsGroup && (d.AvatarUrl ?? "").Contains("/avatars/" + n.AuthorId + "/")))?.Id is string dm ? "@me/" + dm : null;   // a 1:1 DM's avatar names its user
            if (n.Key == null && n.AuthorId == null && !string.IsNullOrEmpty(n.Author)) n.Key = OnlyOne(Dms.Where(d => !d.IsGroup && d.Name == n.Author))?.Id is string one ? "@me/" + one : null;   // a notification names its author only: one exact DM or none
            if (n.Key != null && string.IsNullOrEmpty(n.ImageUrl) && n.Key.StartsWith("@me/")) n.ImageUrl = Dms.FirstOrDefault(d => "@me/" + d.Id == n.Key)?.AvatarUrl;
            if (n.Parts == null && n.HasText) n.Parts = Emoji.Split(n.Text, CustomEmoji);
            Notify(n, open: n.Key != null && n.Key == OpenConversation);
        }

        /// <summary>The one entry point: de-duplicates, merges a badge with its text, feeds Playnite's notifications.</summary>
        internal void Notify(DiscordNotification n, bool open = false)
        {
            var now = DateTime.Now;
            bool Near(DiscordNotification x) => (now - x.At).TotalSeconds < MergeSeconds;
            if (n.MessageId != null && Notifications.Any(x => x.MessageId == n.MessageId)) return;   // the same message from another source
            if (n.HasText && Notifications.Any(x => Near(x) && x.Source != n.Source && x.Text == n.Text)) return;   // one message from two sources
            // a call raises its DM's unread badge too (Discord's "started a call" row): one entry, the call
            if (!n.HasText && !n.IsCall && Notifications.Any(x => Near(x) && x.IsCall && x.Key != null && x.Key == n.Key)) return;
            if (n.IsCall) foreach (var b in Notifications.Where(x => Near(x) && !x.IsCall && !x.HasText && x.Key != null && x.Key == n.Key).ToList()) Notifications.Remove(b);
            var same = Notifications.FirstOrDefault(x => Near(x) && x.Key != null && x.Key == n.Key && x.IsCall == n.IsCall);
            if (n.IsCall && same != null) return;   // one ring, one entry
            if (same != null && !n.HasText && same.HasText) return;   // the badge of a message already shown with its text
            var enriched = same != null && n.HasText && !same.HasText;   // a badge's own text: the same event, counted once (the toast shows the text)
            if (same != null && (!same.HasText || !n.HasText))
            {   // a badge, then its text (or a badge rising again): one entry, now the richer one; a new rise back on top
                if (n.HasText) { same.Text = n.Text; same.Parts = n.Parts; same.Kind = n.Kind; same.Source = n.Source; same.MessageId = n.MessageId; same.AuthorId = n.AuthorId; same.Click = n.Click ?? same.Click; }
                if (!string.IsNullOrEmpty(n.Author)) same.Author = n.Author;
                if (!string.IsNullOrEmpty(n.ImageUrl)) same.ImageUrl = n.ImageUrl;
                if (!string.IsNullOrEmpty(n.Title)) same.Title = n.Title;
                if (n.Count > same.Count) same.Count = n.Count;
                if (!enriched) { same.At = now; var i = Notifications.IndexOf(same); if (i > 0) Notifications.Move(i, 0); }
                n = same;
            }
            else
            {
                n.At = now; Notifications.Insert(0, n);
                while (Notifications.Count > NotificationsKept) Notifications.RemoveAt(Notifications.Count - 1);
            }
            n.Summary = n.HasText ? n.Text : n.IsCall ? L(n.Kind == "videocall" ? "LOCDiscordBridge_Note_VideoCall" : "LOCDiscordBridge_Note_Call")
                : n.Kind == "mention" ? F("LOCDiscordBridge_Note_Mentions", n.Count) : L("LOCDiscordBridge_Note_NewMessages");
            LastNotification = n; if (!enriched) UnseenNotifications++; NotificationSeq++;
            Logger.Info("[notify] " + n.Kind + " " + n.Source + " " + (n.Key ?? "?") + (n.HasText ? " text" : n.Count > 0 ? " " + n.Count : ""));
            if (NotifyOnUnread && (!open || !PlayniteInFront)) Toast(n);
        }

        private void Toast(DiscordNotification n)
        {
            if (_api == null) return;
            var who = string.IsNullOrEmpty(n.Author) ? n.Title : string.IsNullOrEmpty(n.Title) ? n.Author : n.Author + " (" + n.Title + ")";
            var text = n.IsCall ? (string.IsNullOrEmpty(n.Author) ? L("LOCDiscordBridge_Notify_IncomingCallUnknown") : F(n.Kind == "videocall" ? "LOCDiscordBridge_Notify_IncomingVideoCall" : "LOCDiscordBridge_Notify_IncomingCall", n.Author))
                : n.HasText ? F("LOCDiscordBridge_Notify_Message", who, n.Text)
                : n.Kind == "mention" ? F("LOCDiscordBridge_Notify_Mentions", who, n.Count)
                : F("LOCDiscordBridge_Notify_NewMessages", who);
            var id = "discordbridge-n-" + (n.IsCall ? "call" : n.Key ?? n.ServerId ?? n.Author ?? "");
            _api.Notifications.Remove(id);   // one per conversation, the newest
            _api.Notifications.Add(new NotificationMessage(id, text, NotificationType.Info, () => { ShowView?.Invoke(); var _ = OpenNotification(n); }));
        }

        /// <summary>notify.seen | notify.clear | notify.open[:n] | notify.dismiss[:n] — our state only (n = index in Notifications, default 0).</summary>
        private void NotifyVerb(string verb, string arg)
        {
            var i = int.TryParse(arg, out var k) ? k : 0; var n = i >= 0 && i < Notifications.Count ? Notifications[i] : null;
            switch (verb)
            {
                case "seen": UnseenNotifications = 0; break;
                case "clear": Notifications.Clear(); LastNotification = null; UnseenNotifications = 0; _api?.Notifications.RemoveAll(); break;
                case "dismiss": if (n == null) { _outcome = "refused"; break; } Notifications.Remove(n); if (n == LastNotification) LastNotification = Notifications.FirstOrDefault(); break;
                default: _outcome = "unsupported"; break;
            }
        }
        /// <summary>notify.open[:n]: runs (and awaits) what the notification is about.</summary>
        private async Task OpenNotificationAsync(string arg)
        {
            var i = int.TryParse(arg, out var k) ? k : 0;
            if (i < 0 || i >= Notifications.Count) { LastCommand = "notify.open" + (arg == "" ? "" : ":" + arg); LastResult = "refused"; return; }
            await OpenNotification(Notifications[i]);
        }
        /// <summary>Shows the plugin's view before a toast's click opens its conversation (Playnite desktop: the sidebar view); null elsewhere.</summary>
        public Action ShowView { get; set; }
        internal int ClickLandsMs = 3000;
        private async Task OpenNotification(DiscordNotification n)
        {
            UnseenNotifications = 0;
            Logger.Info("[notify] click " + n.Kind + " " + n.Source + " " + (n.Key ?? "?"));
            if (n.IsCall && HasIncomingCall) { await RunAsync("voice.answer"); return; }
            if (n.Key == null && n.Click != null && _web != null && _web.Available)
            {   // a web notification names no conversation: Discord's own onclick opens it in the web session, whose path then names it
                var was = PagePath.KeyOf(await _web.PathAsync()); string now = null;
                n.Click();
                await Wait.UntilAsync(async () => (now = PagePath.KeyOf(await _web.PathAsync())) != null && now != was, ClickLandsMs, 100);
                if (now == null || now == was) { Logger.Info("[notify] click: web session did not move"); return; }
                n.Key = now;
            }
            if (n.OpenCommand == null) return;
            await RunAsync(n.OpenCommand);
            // a server's mention badge names the server only: its one mentioned channel, else the server as opened
            if (n.Kind == "mention" && n.Key.IndexOf('/') < 0 && LastResult == "ok" && OnlyOne(Channels.Where(c => !c.IsCategory && c.GuildId == n.Key && c.Mentions > 0)) is ChannelInfo ch)
                await RunAsync("ch.open:" + ch.GuildId + "/" + ch.Id);
        }
    }
}

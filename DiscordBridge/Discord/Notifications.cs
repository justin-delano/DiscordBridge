using System;
using System.Collections.Generic;
using Newtonsoft.Json;

namespace DiscordBridge
{
    /// <summary>
    /// Something Discord signals: a badge that rose (both tiers, no login), Discord web's own notification (author + text, logged in), a call. One shape for every source; the view-model de-duplicates them (`BridgeViewModel.Notifications.cs`).
    /// </summary>
    public sealed class DiscordNotification : Notifying
    {
        /// <summary>message | mention | unread | call | videocall</summary>
        public string Kind { get; set; }
        /// <summary>badge | web | poll | call</summary>
        public string Source { get; set; }
        /// <summary>The conversation: `@me/&lt;dm&gt;` or `&lt;g&gt;/&lt;c&gt;`; a server badge `&lt;g&gt;`; null when the source does not tell.</summary>
        public string Key { get; set; }
        public string ServerId { get; set; }
        public string MessageId { get; set; }
        public string AuthorId { get; set; }
        /// <summary>Who: the author (web/windows), the DM's name (badge, call), the caller.</summary>
        public string Author { get => _author; set { if (Set(ref _author, value)) { Raise(nameof(Who)); Raise(nameof(Where)); } } }
        /// <summary>The author's avatar, a server badge's server icon, the caller's avatar.</summary>
        public string ImageUrl { get => _avatar; set => Set(ref _avatar, value); }
        /// <summary>Where: the conversation or server name as the source names it ("" for a DM).</summary>
        public string Title { get => _title; set { if (Set(ref _title, value)) { Raise(nameof(Who)); Raise(nameof(Where)); } } }
        /// <summary>A row's first line: the author, else the place (a server badge).</summary>
        [JsonIgnore] public string Who => string.IsNullOrEmpty(_author) ? _title ?? "" : _author;
        /// <summary>Beside Who: the place when Who is the author, else "".</summary>
        [JsonIgnore] public string Where => string.IsNullOrEmpty(_author) ? "" : _title ?? "";
        /// <summary>The message text; null when the source has none (a badge).</summary>
        public string Text { get => _text; set { if (Set(ref _text, value)) Raise(nameof(HasText)); } }
        public List<TextPart> Parts { get => _parts; set => Set(ref _parts, value); }
        /// <summary>The badge's value after the rise (mentions, else unread DMs counted as 1); 0 for text-bearing sources.</summary>
        public int Count { get => _count; set => Set(ref _count, value); }
        /// <summary>One line for a row or toast: the text, else the plugin's localized words for what it is ("3 mentions", "New messages", "Incoming call").</summary>
        public string Summary { get => _summary; set => Set(ref _summary, value); }
        public DateTime At { get; set; } = DateTime.Now;
        [JsonIgnore] public bool HasText => !string.IsNullOrEmpty(_text);
        [JsonIgnore] public bool IsCall => Kind == "call" || Kind == "videocall";
        /// <summary>Opens what it is about: the conversation, the server, or the call's DM (`notify.open` is the same for its index).</summary>
        public string OpenCommand => Key == null ? null : Key.StartsWith("@me/") ? "dm.open:" + Key.Substring(4) : Key.IndexOf('/') > 0 ? "ch.open:" + Key : "guild.open:" + Key;
        [JsonIgnore] public ItemVerbs Do => new ItemVerbs(this);
        [JsonIgnore] public List<ItemAction> Actions => ItemAction.Of(this);
        /// <summary>The source's own "clicked" (web: Discord's onclick opens the conversation in the web session).</summary>
        [JsonIgnore] internal Action Click { get; set; }
        private string _author, _avatar, _title, _text, _summary; private List<TextPart> _parts; private int _count;
        public override string ToString() => (Author ?? "") + (string.IsNullOrEmpty(Title) ? "" : " (" + Title + ")") + ": " + (HasText ? Text : Kind + (Count > 0 ? " " + Count : ""));
    }

    /// <summary>Sources outside the poll (WebView2's NotificationReceived) raise here; the view-model listens.</summary>
    public sealed class NotificationHub
    {
        public static readonly NotificationHub Shared = new NotificationHub();
        /// <summary>Raised on the source's thread.</summary>
        public event Action<DiscordNotification> Raised;
        public void Raise(DiscordNotification n) => Raised?.Invoke(n);
    }
}

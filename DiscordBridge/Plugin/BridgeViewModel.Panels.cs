using System.Collections.Generic;
using System.Linq;

namespace DiscordBridge
{
    /// <summary>
    /// What a Discord-like layout shows besides the conversation: pins, search, emoji, stickers, who reacted and settings open as popouts (one at a time,
    /// as in Discord), the Friends page replaces the chat. Our state only — nothing reaches Discord; a list inside a panel loads when the panel
    /// shows it (catalog `load:`). The VM opens them where Discord does: a reaction started → emoji, "View Reactions" → reactors; a conversation
    /// opened → the Friends page closes; a reaction sent → emoji closes; a sticker or GIF sent → its popout closes; Forward → the forward popout, which a
    /// forward sent or cancelled closes.
    /// </summary>
    public sealed partial class BridgeViewModel
    {
        public static readonly string[] PanelNames = { "pins", "threads", "search", "emoji", "gifs", "stickers", "reactors", "settings", "friends", "notifications", "newdm", "share", "soundboard", "forward" };
        private static readonly HashSet<string> Popouts = new HashSet<string> { "pins", "threads", "search", "emoji", "gifs", "stickers", "reactors", "settings", "notifications", "newdm", "share", "soundboard", "forward" };
        private readonly HashSet<string> _panels = new HashSet<string>();

        public bool PinsShown => _panels.Contains("pins");
        public bool SearchShown => _panels.Contains("search");
        public bool EmojiShown => _panels.Contains("emoji");
        public bool GifsShown => _panels.Contains("gifs");
        public bool StickersShown => _panels.Contains("stickers");
        public bool ReactorsShown => _panels.Contains("reactors");
        public bool SettingsShown => _panels.Contains("settings");
        public bool FriendsShown => _panels.Contains("friends");
        public bool NotificationsShown => _panels.Contains("notifications");
        /// <summary>The share picker popout (Discord's "Screen Share" dialog): open from `voice.share` until a pick or `voice.sharecancel`.</summary>
        public bool ShareShown => _panels.Contains("share");
        /// <summary>The soundboard popout (Discord's soundboard picker, in voice).</summary>
        public bool SoundboardShown => _panels.Contains("soundboard");
        public string SoundboardPanelLabel => L(SoundboardShown ? "LOCDiscordBridge_SoundboardPanelOff" : "LOCDiscordBridge_SoundboardPanelOn");
        public string SharePanelLabel => L(Sharing ? "LOCDiscordBridge_ShareOff" : "LOCDiscordBridge_ShareOn");
        public string PinsPanelLabel => L(PinsShown ? "LOCDiscordBridge_PinsPanelOff" : "LOCDiscordBridge_PinsPanelOn");
        public string SearchPanelLabel => L(SearchShown ? "LOCDiscordBridge_SearchPanelOff" : "LOCDiscordBridge_SearchPanelOn");
        public string EmojiPanelLabel => L(EmojiShown ? "LOCDiscordBridge_EmojiPanelOff" : "LOCDiscordBridge_EmojiPanelOn");
        public string GifsPanelLabel => L(GifsShown ? "LOCDiscordBridge_GifPanelOff" : "LOCDiscordBridge_GifPanelOn");
        public string StickersPanelLabel => L(StickersShown ? "LOCDiscordBridge_StickerPanelOff" : "LOCDiscordBridge_StickerPanelOn");
        public string ReactorsPanelLabel => L(ReactorsShown ? "LOCDiscordBridge_ReactorsPanelOff" : "LOCDiscordBridge_ReactorsPanelOn");
        public string SettingsPanelLabel => L(SettingsShown ? "LOCDiscordBridge_SettingsPanelOff" : "LOCDiscordBridge_SettingsPanelOn");
        public string NotificationsPanelLabel => L(NotificationsShown ? "LOCDiscordBridge_NotificationsPanelOff" : "LOCDiscordBridge_NotificationsPanelOn");
        public string FriendsPageLabel => L(FriendsShown ? "LOCDiscordBridge_FriendsPageOff" : "LOCDiscordBridge_FriendsPageOn");

        /// <summary>
        /// The members column: whenever the open conversation has members to show (a group DM as much as a server channel, whether or not Discord's
        /// own panel is open), until the MemberList toggle hides it. MemberListShown stays Discord's state (live polling).
        /// </summary>
        public bool MembersShown => MemberListAvailable && Members.Count > 0 && !_membersHidden;
        private bool _membersHidden;
        private void MembersHidden(bool hidden) { _membersHidden = hidden; N(nameof(MembersShown)); }

        /// <summary>panel.&lt;name&gt;[:on|off] (bare = flip). Opening a popout closes the other popouts.</summary>
        private void Panel(string name, string arg)
        {
            if (!PanelNames.Contains(name)) { Status = Failed(F("LOCDiscordBridge_Msg_NotFound", name)); return; }
            var on = arg == "on" || arg != "off" && !_panels.Contains(name);
            ShowPanel(name, on);
            // the user's press: Discord's Friends page live (the list's own load reads only where Discord already shows it)
            if (on && name == "friends" && !FriendsTabAdd) { var _ = RunAsync("friends.list:" + _friendsTab); }
        }

        private void ShowPanel(string name, bool on)
        {
            if (on == _panels.Contains(name)) return;
            if (on && Popouts.Contains(name)) foreach (var p in PanelNames) if (p != name && Popouts.Contains(p) && _panels.Contains(p)) { ShowPanel(p, false); if (p == "share") { var _ = RunAsync("voice.sharecancel"); } }   // Discord's picker closes with ours
            if (on) _panels.Add(name); else _panels.Remove(name);
            if (!on && name == "newdm") NewDmFor(null);   // a closed popout forgets the conversation it was adding to
            if (on && name == "friends") Home(true);   // Discord's Friends page lives under Home
            if (on && name == "notifications") UnseenNotifications = 0;   // looking at them = seen
            if (on && name == "newdm") { var _ = RunAsync("newdm.load:live"); }   // opened by the user (panel.newdm, dm.add without names): Discord's All list live
            if (on && name == "emoji") { EmojiSearch = ""; var _ = RunAsync("emojis.list"); }   // opened fresh, as Discord's picker (owner); a theme's own grid has no list element to load it
            if (on && name == "gifs") { if (_gifFavorites) { SetGifTab(false); _gifsFor = null; } if (_gifSearch != "") { _gifSearch = ""; N(nameof(GifSearch)); } var _ = RunAsync("gifs.list"); }   // opened fresh, as Discord's picker; the featured GIFs shown before are not read again
            if (!on && name == "gifs") { GifSite?.Idle(); AnimatedImage.Drop(u => u.StartsWith("https://media.tenor.com/", System.StringComparison.Ordinal) || AnimatedImage.Klipy(u)); }   // a sent GIF shown in the chat keeps its own clip
            if (on && name == "soundboard") { if (_soundSearch != "") { _soundSearch = ""; N(nameof(SoundSearch)); FilterSounds(); } var _ = RunAsync("voice.sounds"); }   // a theme's own grid has no list element to load it
            if (!on && name == "emoji" && Reacting) EndCompose();   // the reaction was the popout's: closed, the next pick goes into the text again
            if (on && name == "forward") LoadForwardDestinations();
            if (!on && name == "forward") { ForwardClosed(); if (Forwarding) EndCompose(); }   // Esc / a click outside: Discord's modal cancels the forward
            var title = char.ToUpperInvariant(name[0]) + name.Substring(1);
            N(title + "Shown"); N(name == "friends" ? "FriendsPageLabel" : title + "PanelLabel");
            if (name == "share") N(nameof(CanGoBack));   // Back closes the picker
        }

        /// <summary>Discord's own moments: a reaction started shows the picker; "View Reactions" on one message (an explicit id, not the list's own load) or a poll's total shows who.</summary>
        private void PanelsFollow(string verb, string arg)
        {
            if (verb == "compose.react" && Reacting) ShowPanel("emoji", true);
            else if (verb == "compose.forward" && Forwarding) ShowPanel("forward", true);
            else if (verb == "compose.cancel") ShowPanel("emoji", false);
            else if ((verb == "msg.reactors" || verb == "poll.voters") && arg != "") ShowPanel("reactors", true);   // a poll's voters show in the same popout
        }
    }
}

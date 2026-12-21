using System.Linq;

namespace DiscordBridge
{
    /// <summary>
    /// You, per server: Discord shows a server nickname ("Ann (mod)") in that server's voice rooms, message headers and member list, while the
    /// user panel shows the display name (MyName) everywhere. Matched by user id first; a name only as the one the identity rules learned for that
    /// server (`ChromiumCache.ShownNameIn`: profiles, your own headers, voice occupants with an avatar id).
    /// In voice on another device: a voice room of the shown server lists you while the voice tier is not connected (your phone, a console,
    /// another PC, or Discord Desktop while the plugin runs in Web mode) → `VoiceElsewhere`, with Join here (Discord moves the call to this session).
    /// </summary>
    public sealed partial class BridgeViewModel
    {
        /// <summary>Rules 4–5 for rows the VM completes again (shown, stored, paged): the desktop's member-list pairs too, else the server scope.</summary>
        private ChromiumCache.User Identify(string channel, string name, string server) =>
            (_desktop as DesktopBackend)?.Identify(channel, name, server) ?? ChromiumCache.Shared.UserInServer(channel, name, server);

        /// <summary>The name the data tier's account shows in `guild` (its nickname there when learned), else MyName.</summary>
        private string MyNameIn(string guild) => guild == null ? MyName : ChromiumCache.Shared.ShownNameIn(guild, MyId()) ?? MyName;

        /// <summary>
        /// A voice row of `guild` is the voice tier's own account: by id when both are known; else the handle, the global name, the nickname learned
        /// for that server, or (the data tier carrying voice) the user panel's name.
        /// </summary>
        private bool IsMe(string name, string userId, string guild)
        {
            var handle = AccountOf(VoiceBackend); var id = handle == null ? null : _cache?.UserIdOf(handle);
            if (userId != null && id != null) return userId == id;
            if (string.IsNullOrEmpty(name)) return false;
            var global = ChromiumCache.Shared.UserByUsername(handle)?.GlobalName;   // a voice row without avatar (default) shows the display name
            if (name == handle || !string.IsNullOrEmpty(global) && name == global) return true;
            if (guild != null && id != null && ChromiumCache.Shared.ShownNameIn(guild, id) == name) return true;
            return VoiceBackend == Data && name == MyName;
        }

        /// <summary>Voice occupants whose avatar names their user id show their name in that server: learned for the rules (your own nickname too).</summary>
        private void LearnOccupantNames()
        {
            foreach (var c in VoiceRooms.Where(c => c.GuildId != null && c.Users != null))
                foreach (var u in c.Users) { var id = ChromiumCache.UserOfAvatar(u.AvatarUrl); if (id != null) ChromiumCache.Shared.LearnShownName(c.GuildId, id, u.Name); }
        }

        // ---------- in voice on another device ----------
        /// <summary>The voice room of the shown server that lists you while this session is not in voice; null otherwise. Bind .Name, .GuildId, .Users.</summary>
        public ChannelInfo VoiceElsewhere { get => _elsewhere; private set { if (ReferenceEquals(_elsewhere, value)) return; _elsewhere = value; N(); N(nameof(InVoiceElsewhere)); N(nameof(VoiceElsewhereText)); } }
        private ChannelInfo _elsewhere;
        public bool InVoiceElsewhere => _elsewhere != null;
        /// <summary>"&lt;channel&gt; / &lt;server&gt;" as Discord's voice panel names a room; empty when not in voice elsewhere.</summary>
        public string VoiceElsewhereText
        {
            get { if (_elsewhere == null) return ""; var server = KnownServer(_elsewhere.GuildId)?.Name; return _elsewhere.Name + (string.IsNullOrEmpty(server) ? "" : " / " + server); }
        }
        /// <summary>Your row in that room: its mute / deafen marks are the other device's.</summary>
        public VoiceUser VoiceElsewhereMe { get => _elsewhereMe; private set { if (ReferenceEquals(_elsewhereMe, value)) return; _elsewhereMe = value; N(); } }
        private VoiceUser _elsewhereMe;

        /// <summary>
        /// Only rooms of the server in view: Discord renders occupants of the open server only, so a room elsewhere is not known (stored rows of
        /// other servers are as last seen and never count). Exactly one room listing you, else none.
        /// TODO: a DM call going on elsewhere (its tiles are read only while connected; `IncomingCall` without `Ringing` is all this session sees);
        /// Discord's own "on another device" hook, if it shows one (spike), would cover every server.
        /// </summary>
        private void UpdateElsewhere()
        {
            if (Voice.Connected || Voice.Participants.Count > 0) { VoiceElsewhere = null; VoiceElsewhereMe = null; return; }
            var open = OpenGuildId;
            var hits = VoiceRooms.Where(c => c.GuildId == open && c.Users != null)
                                 .SelectMany(c => c.Users.Where(u => IsMe(u.Name, u.UserId, c.GuildId)).Select(u => new { c, u })).Take(2).ToList();
            VoiceElsewhere = hits.Count == 1 ? hits[0].c : null; VoiceElsewhereMe = hits.Count == 1 ? hits[0].u : null;
        }
    }
}

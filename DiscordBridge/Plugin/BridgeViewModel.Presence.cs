using System;
using System.Collections.ObjectModel;
using System.Linq;
using System.Threading.Tasks;

namespace DiscordBridge
{
    /// <summary>Your status and custom status: read from Discord's stored settings (PresenceStore), set through the account popout.</summary>
    public sealed partial class BridgeViewModel
    {
        private static readonly string[] Statuses = { "online", "idle", "dnd", "invisible" };

        /// <summary>online | idle | dnd | invisible; "" until read.</summary>
        private string _myStatus = ""; public string MyStatus { get { return _myStatus; } private set { if (_myStatus == value) return; _myStatus = value ?? ""; N(); N(nameof(MyStatusLabel)); MarkStatus(); } }
        public string MyStatusLabel => _myStatus == "" ? "" : L("LOCDiscordBridge_Status_" + _myStatus);
        /// <summary>The four statuses for a choice element (DisplayName, Selected = MyStatus); picking runs status.set:&lt;code&gt;.</summary>
        public ObservableCollection<StatusChoice> StatusChoices { get; } = new ObservableCollection<StatusChoice>(Statuses.Select(s => new StatusChoice(s, L("LOCDiscordBridge_Status_" + s), false)));
        private void MarkStatus() => Replace(StatusChoices, Statuses.Select(s => new StatusChoice(s, L("LOCDiscordBridge_Status_" + s), s == _myStatus)).ToList());

        private string _presenceText = ""; public string MyCustomStatus { get { return _presenceText; } private set { if (_presenceText == value) return; _presenceText = value ?? ""; N(); N(nameof(HasCustomStatus)); N(nameof(MyCustomStatusLine)); } }
        /// <summary>The custom status emoji: the character, or :name: for a server emoji (MyCustomStatusEmojiUrl then); "" when none.</summary>
        private string _presenceEmoji = ""; public string MyCustomStatusEmoji { get { return _presenceEmoji; } private set { if (_presenceEmoji == value) return; _presenceEmoji = value ?? ""; N(); N(nameof(HasCustomStatus)); N(nameof(MyCustomStatusLine)); } }
        private string _presenceEmojiUrl = ""; public string MyCustomStatusEmojiUrl { get { return _presenceEmojiUrl; } private set { if (_presenceEmojiUrl == value) return; _presenceEmojiUrl = value ?? ""; N(); } }
        private string _presenceEmojiId;
        public bool HasCustomStatus => _presenceText != "" || _presenceEmoji != "";
        /// <summary>Emoji and text as one line for RichText (a server emoji as &lt;:name:id&gt;, drawn as its image).</summary>
        public string MyCustomStatusLine => ((_presenceEmojiId != null ? "<:" + _presenceEmoji.Trim(':') + ":" + _presenceEmojiId + ">" : _presenceEmoji) + " " + _presenceText).Trim();

        // what this plugin just set shows at once; Discord's stored settings lag (~6 s app, the web session's minutes, and a late web write once
        // carried an earlier set's value) → ordered by the settings' data version, one step per change: a value older than the newest read is a
        // late write; one below `_needVersion` predates this plugin's last set. Time hold only while no version is known.
        private string _heldStatus, _heldCustom; private DateTime _presenceHeldUntil;
        private long _seenVersion, _needVersion; private string _presenceSource;
        private static readonly TimeSpan PresenceHold = TimeSpan.FromSeconds(60);

        /// <summary>The store now follows `source` (tier + account): versions count per account, so they start over.</summary>
        internal void PresenceFrom(string source)
        {
            if (source == _presenceSource) return;
            _presenceSource = source; _seenVersion = _needVersion = 0;
        }

        /// <summary>A set went through: what the store must reach before it may replace what was set.</summary>
        private void HoldPresence()
        {
            if (_seenVersion > 0) _needVersion = Math.Max(_needVersion, _seenVersion) + 1;
            else _presenceHeldUntil = DateTime.UtcNow + PresenceHold;
        }

        /// <summary>What Discord stored (PresenceStore, UI thread). A value this plugin just set wins until a store write after it arrives.</summary>
        internal void ApplyPresence(Presence p)
        {
            if (p == null) return;
            if (p.Version > 0 && p.Version < _seenVersion) { Logger.Info($"[presence] stale store value ignored: {p.LogSummary} (version {p.Version} < {_seenVersion})"); return; }
            if (p.Version > 0) _seenVersion = p.Version;
            var held = p.Version > 0 && _needVersion > 0 ? p.Version < _needVersion : DateTime.UtcNow < _presenceHeldUntil;
            if (!held || _heldStatus == null || p.Status == _heldStatus) { MyStatus = p.Status; _heldStatus = null; }
            if (!held || _heldCustom == null || p.Text == _heldCustom)
            {
                _heldCustom = null; _presenceEmojiId = p.EmojiId;
                MyCustomStatus = p.Text; MyCustomStatusEmoji = p.EmojiId != null ? ":" + p.EmojiName + ":" : p.EmojiName;
                MyCustomStatusEmojiUrl = p.EmojiId != null ? Emoji.CustomUrl(p.EmojiId, false) : "";
            }
        }

        /// <summary>status.set:&lt;s&gt; (bare: says the current one) and status.custom[:text] (bare or empty: clears it).</summary>
        private async Task PresenceAsync(Func<Caps, Task<bool>> can, Func<IDiscordBackend> backend, string verb, string arg)
        {
            if (verb == "status.set")
            {
                if (arg == "") { Status = MyStatusLabel; return; }
                if (!Statuses.Contains(arg)) { Status = Failed(F("LOCDiscordBridge_Msg_NotFound", arg)); return; }
                if (!await can(Caps.Presence)) return;
                var code = await backend().SetStatusAsync(arg);
                if (code != "ok") { Status = Reply(code); return; }
                _heldStatus = arg; HoldPresence(); MyStatus = arg;
                Status = F("LOCDiscordBridge_Msg_StatusSet", MyStatusLabel);
                return;
            }
            var text = arg.Trim();
            if (!await can(Caps.Presence)) return;
            var r = await backend().SetCustomStatusAsync(text);
            if (r != "ok") { Status = Reply(r); return; }
            _heldCustom = text; HoldPresence(); MyCustomStatus = text;
            if (text == "") { MyCustomStatusEmoji = ""; MyCustomStatusEmojiUrl = ""; _presenceEmojiId = null; }
            Status = text == "" ? L("LOCDiscordBridge_Msg_CustomStatusCleared") : F("LOCDiscordBridge_Msg_CustomStatusSet", text);
        }
    }
}

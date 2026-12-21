using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using System.Text.RegularExpressions;

namespace DiscordBridge
{
    /// <summary>
    /// Forward, the plugin's own popout over Discord's "Forward To": compose.forward picks the message and opens it; ForwardDestinations lists DMs,
    /// group DMs, channels and threads this account's lists and the store know (ForwardQuery narrows it), forward.pick chooses one, ForwardText is
    /// the optional message, a bare msg.forward sends. Discord's modal does the sending.
    /// </summary>
    public sealed partial class BridgeViewModel
    {
        public bool ForwardShown => _panels.Contains("forward");
        /// <summary>The optional message sent with the forward (Discord's "Add an optional message..."); cleared once it went out.</summary>
        public string ForwardText { get => _forwardText; set { value = value ?? ""; if (value == _forwardText) return; _forwardText = value; N(); } }
        private string _forwardText = "";
        public bool Forwarding => _composeMode == ComposeKind.Forward;

        /// <summary>Where to, best first: DMs in Discord's order, the open server's channels, then every stored channel; the chosen one has `Picked`.</summary>
        public ObservableCollection<ForwardDestination> ForwardDestinations { get; } = new ObservableCollection<ForwardDestination>();
        private List<ForwardDestination> _forwardAll = new List<ForwardDestination>();
        private string _forwardQuery = "";
        /// <summary>The popout's search: filters ForwardDestinations by name, username, server or parent channel (the chosen one stays).</summary>
        public string ForwardQuery { get => _forwardQuery; set { value = value ?? ""; if (value == _forwardQuery) return; _forwardQuery = value; N(); FilterForward(); } }
        /// <summary>The chosen destination's key (`@me/&lt;dm&gt;` or `&lt;guild&gt;/&lt;channel&gt;`), null = none yet; Send needs one.</summary>
        public string ForwardTo { get; private set; }
        public bool HasForwardTo => ForwardTo != null;
        /// <summary>ForwardSend works: a destination chosen and messages can be acted on (CanType).</summary>
        public bool CanForwardSend => HasForwardTo && CanType;
        private void ForwardToChanged() { N(nameof(ForwardTo)); N(nameof(HasForwardTo)); N(nameof(CanForwardSend)); System.Windows.Input.CommandManager.InvalidateRequerySuggested(); }
        /// <summary>The message being forwarded, for the popout's preview.</summary>
        public MessageInfo ForwardMessage => Forwarding ? _composeTarget : null;
        // TODO: Discord's modal takes up to 5 destinations; msg.forward sends to one.

        /// <summary>The popout opened: every destination known now, nothing chosen.</summary>
        private void LoadForwardDestinations()
        {
            var b = Data; var seen = new HashSet<string>(); var all = new List<ForwardDestination>();
            void Add(ForwardDestination d) { if (d != null && !string.IsNullOrEmpty(d.Name) && seen.Add(d.Key)) all.Add(d); }
            foreach (var d in Dms.Concat(b == null || _cache == null ? Enumerable.Empty<DmInfo>() : Cached<DmInfo>(b, "dms")))
                Add(new ForwardDestination { Key = "@me/" + d.Id, Name = d.Name, Kind = d.IsGroup ? "group" : "dm", Where = d.IsGroup ? null : DmUser(d).user,
                                             AvatarUrl = d.AvatarUrl ?? d.AvatarUrls?.FirstOrDefault() });
            var servers = AllServers.Concat(b == null || _cache == null ? Enumerable.Empty<ServerInfo>() : Cached<ServerInfo>(b, "servers")).Where(s => !s.IsFolder)
                                    .GroupBy(s => s.Id).ToDictionary(x => x.Key, x => x.First());
            // kinds: the shown list, then each server's stored list; the facts table holds many channels without one (a forum read "#" and was offered)
            var listed = b == null || _cache == null ? Enumerable.Empty<ChannelInfo>() : servers.Keys.SelectMany(g => Cached<ChannelInfo>(b, "channels/" + g));
            var channels = Channels.Concat(listed).Concat(StoredChannels().Where(c => !string.IsNullOrEmpty(c.Kind)))
                                   .Where(c => !c.IsCategory && !c.IsForum && !string.IsNullOrEmpty(c.GuildId) && !string.IsNullOrEmpty(c.Name))
                                   .GroupBy(c => c.Id).Select(x => x.First()).ToList();
            var names = channels.GroupBy(c => c.Id).ToDictionary(x => x.Key, x => x.First().Name);
            foreach (var c in channels)
            {
                servers.TryGetValue(c.GuildId, out var s);
                var parent = c.IsThread && c.ParentId != null && names.TryGetValue(c.ParentId, out var p) ? p : null;
                Add(new ForwardDestination { Key = c.GuildId + "/" + c.Id, Name = c.Name, Kind = c.Kind, Where = parent ?? s?.Name, AvatarUrl = s?.IconUrl });
            }
            _forwardAll = all; ForwardTo = null; _forwardQuery = ""; N(nameof(ForwardQuery));
            FilterForward(); ForwardToChanged();
        }

        private void FilterForward()
        {
            var q = Fold(_forwardQuery.Trim());
            var shown = q.Length == 0 ? _forwardAll
                : _forwardAll.Select(d => (d, rank: d.Picked ? -1 : Rank(q, new[] { d.Name, d.Where }))).Where(x => x.d.Picked || x.rank >= 0).OrderBy(x => x.rank)
                             .Select(x => x.d).ToList();
            Sync(ForwardDestinations, shown, d => d.Key);
        }

        /// <summary>forward.pick:&lt;key&gt;: that destination chosen, the previous one let go; the chosen one again = none.</summary>
        private void ForwardPick(string key)
        {
            var d = _forwardAll.FirstOrDefault(x => x.Key == key);
            if (d == null) { _outcome = "refused"; Status = Refused(F("LOCDiscordBridge_Msg_NotFound", key)); return; }
            var on = !d.Picked;
            foreach (var x in _forwardAll) x.Picked = false;
            d.Picked = on; ForwardTo = on ? key : null;
            ForwardToChanged();
        }

        /// <summary>Discord's Forward modal closed with ours: the forward compose ends and the popout's choices go.</summary>
        private void ForwardClosed()
        {
            foreach (var x in _forwardAll) x.Picked = false;
            _forwardAll = new List<ForwardDestination>(); ForwardDestinations.Clear(); ForwardTo = null; _forwardQuery = "";
            N(nameof(ForwardQuery)); ForwardToChanged();
        }

        /// <summary>A bare msg.forward: the popout's message, destination and text; null with Status set when one is missing.</summary>
        private string ForwardArg()
        {
            if (!Forwarding || _composeTarget == null) { Need("Message"); return null; }
            if (ForwardTo == null) { _outcome = "refused"; Status = Refused(L("LOCDiscordBridge_Msg_ForwardPickWhere")); return null; }
            return _composeTarget.Id + "|" + ForwardTo + (ForwardText.Length > 0 ? "|" + ForwardText : "");
        }

        /// <summary>A forward of the popout's message went out: it closes, as Discord's modal does.</summary>
        private void ForwardSent(string mid) { if (Forwarding && _composeTarget?.Id == mid) EndCompose(); }

        /// <summary>
        /// A 1:1 DM's person from its row: the user id in its avatar URL (else `Partner`'s when `partner`) and their username (the row's, else the
        /// HTTP cache's or the store's).
        /// </summary>
        private (string uid, string user) DmUser(DmInfo d, IDiscordBackend partner = null)
        {
            var uid = Regex.Match(d.AvatarUrl ?? "", @"/avatars/(\d+)/") is Match m && m.Success ? m.Groups[1].Value : partner != null ? Partner(partner, d.Id) : null;
            var user = d.Username ?? (uid == null ? null : ChromiumCache.Shared?.UserById(uid)?.Username ?? _cache?.UserById(uid)?.Username);
            return (uid, user);
        }

        /// <summary>
        /// A 1:1 DM's other person when its row shows no avatar (Discord's default one): the one author of its rows who is not this account — Discord's
        /// cached pages of the channel, the store's live rows, the rows shown now. Null unless exactly one.
        /// </summary>
        private string Partner(IDiscordBackend b, string dm)
        {
            var me = _cache?.UserIdOf(AccountOf(b)); if (me == null) return null;
            var ids = new HashSet<string>((ChromiumCache.Shared?.Authors(dm) ?? new List<ChromiumCache.User>()).Select(u => u.Id));
            if (_cache != null && _cache.AuthorsIn(new[] { "@me/" + dm }).TryGetValue("@me/" + dm, out var stored)) ids.UnionWith(stored);
            if (OpenConversation == "@me/" + dm) ids.UnionWith(_shown.All.Where(x => !x.IsSystem && !string.IsNullOrEmpty(x.AuthorId)).Select(x => x.AuthorId));
            var others = ids.Where(x => !string.IsNullOrEmpty(x) && x != me).ToList();
            return others.Count == 1 ? others[0] : null;
        }

        /// <summary>
        /// How the forward modal's row for `key` (`@me/&lt;dm&gt;` or `&lt;guild&gt;/&lt;channel&gt;`) is recognized, from backend `b`'s account lists and the
        /// store: its id (web rows carry it: a channel's or group's id, a person's user id) and its exact label for Discord Desktop ("&lt;display name&gt;,
        /// &lt;username&gt;", "&lt;channel&gt;, &lt;server&gt;", "&lt;thread&gt;, &lt;parent&gt;", "&lt;group&gt;, …"). Null when nothing exact is known.
        /// </summary>
        private ForwardTarget ForwardTargetFor(IDiscordBackend b, string key)
        {
            var p = (key ?? "").Split('/'); if (p.Length != 2 || !Regex.IsMatch(p[1], @"^\d+$")) return null;
            if (p[0] == "@me")
            {
                var d = Dms.FirstOrDefault(x => x.Id == p[1]) ?? Cached<DmInfo>(b, "dms").FirstOrDefault(x => x.Id == p[1]);
                if (d == null || string.IsNullOrEmpty(d.Name)) return null;
                if (d.IsGroup) return new ForwardTarget { RowId = d.Id, Query = d.Name, Group = d.Name };
                var (uid, user) = DmUser(d, b);
                if (uid == null && user == null) return null;
                return new ForwardTarget { RowId = uid, Query = user ?? d.Name, Label = user == null ? null : d.Name + ", " + user };
            }
            var g = GuildKey(p[0]);
            var all = Channels.Concat(Cached<ChannelInfo>(b, "channels/" + g)).Concat(StoredChannels()).ToList();
            var ch = all.FirstOrDefault(c => c.Id == p[1]);
            if (ch == null || string.IsNullOrEmpty(ch.Name) || ch.IsCategory || ch.IsForum) return null;
            string last;
            if (ch.IsThread || !string.IsNullOrEmpty(ch.ParentId) && all.Any(c => c.Id == ch.ParentId && !c.IsCategory)) last = all.FirstOrDefault(c => c.Id == ch.ParentId)?.Name;
            else
            {
                var servers = AllServers.Concat(Cached<ServerInfo>(b, "servers")).Where(s => !s.IsFolder).GroupBy(s => s.Id).Select(x => x.First()).ToList();
                last = servers.FirstOrDefault(s => s.Id == g)?.Name;
                if (last != null && servers.Count(s => s.Name == last) > 1) last = null;   // two servers so named: their rows cannot be told apart
            }
            return new ForwardTarget { RowId = ch.Id, Query = ch.Name, Label = string.IsNullOrEmpty(last) ? null : ch.Name + ", " + last };
        }
    }
}

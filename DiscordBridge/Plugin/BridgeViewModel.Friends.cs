using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using System.Threading.Tasks;

namespace DiscordBridge
{
    /// <summary>
    /// The Friends page as Discord lays it out: tabs Online · All · Pending · Blocked · Add Friend (`FriendsTab`; the list's own load reads the tab
    /// shown, so showing the page again keeps it), and the New DM popout ("Select Friends": tick people, Create DM / Create Group DM) opened from
    /// Home's Direct Messages "+" and the page's header. Pending and blocked rows are view-only.
    /// </summary>
    public sealed partial class BridgeViewModel
    {
        private string _friendsTab = "all";
        private readonly ListPass<FriendInfo> _friendPass = new ListPass<FriendInfo>(f => f.Id);
        /// <summary>online | all | pending | blocked | add (the Add Friend form).</summary>
        public string FriendsTab
        {
            get { return _friendsTab; }
            private set
            {
                if (_friendsTab == value) return;
                _friendsTab = value;
                foreach (var p in new[] { nameof(FriendsTab), nameof(FriendsTabOnline), nameof(FriendsTabAll), nameof(FriendsTabPending), nameof(FriendsTabBlocked), nameof(FriendsTabAdd), nameof(FriendsCaption) }) N(p);
            }
        }
        public bool FriendsTabOnline => _friendsTab == "online";
        public bool FriendsTabAll => _friendsTab == "all";
        public bool FriendsTabPending => _friendsTab == "pending";
        public bool FriendsTabBlocked => _friendsTab == "blocked";
        public bool FriendsTabAdd => _friendsTab == "add";
        /// <summary>Discord's list heading: "Online — 3".</summary>
        public string FriendsCaption => FriendsTabAdd ? "" : F("LOCDiscordBridge_FriendsCaptionFormat", L(TabWord(_friendsTab)), Friends.Count);
        private static string TabWord(string tab) => tab == "online" ? "LOCDiscordBridge_FriendsOnline" : tab == "pending" ? "LOCDiscordBridge_FriendsPending" : tab == "blocked" ? "LOCDiscordBridge_FriendsBlocked" : "LOCDiscordBridge_FriendsAllCaption";
        private static string FriendsKind(FriendsTab t) => t == DiscordBridge.FriendsTab.All ? "friends" : "friends/" + t.Key();

        /// <summary>friends.list[:online|all|pending|blocked|add] (bare = the tab shown); add only shows the form.</summary>
        private async Task FriendsListAsync(IDiscordBackend b, string arg)
        {
            var tabName = arg == "" ? _friendsTab : arg;
            if (tabName != "online" && tabName != "pending" && tabName != "blocked" && tabName != "add") tabName = "all";
            FriendsTab = tabName;
            if (tabName == "add") return;
            var tab = FriendsTabs.Parse(tabName);
            ListsFor(b);
            Sync(Friends, StoredFriends(b, tab), f => f.Id); N(nameof(FriendsCaption));
            _friendPass.Reset();
            // bare = the list's own load: on the app only where Discord already shows its Friends page (it opened that page each time a theme
            // showed the list); the tab buttons and the Friends button read it live (`Panel`), the poll follows the page while it shows
            if (arg == "" && b == _desktop && !IsFriendsPath(await b.PathAsync())) return;
            var live = await b.FriendsAsync(tab, false);
            // a button's read that left Discord elsewhere (lost presses on a user's tray Discord answered ok over a stale list): say so
            if (arg != "" && (live == null || !live.Readable) && await b.PathAsync() is string at && !IsFriendsPath(at)) { Status = Failed(F("LOCDiscordBridge_Msg_NotNavigated", L("LOCDiscordBridge_FriendsPage"))); return; }
            if (_friendsTab != tabName) return;   // another tab was chosen meanwhile: its own read fills the list
            MergeFriends(Friends, live, tab, b);
        }
        /// <summary>A tab as last stored: All keeps names and avatars; Online starts from the stored All (presence is live only); the others from their own copy.</summary>
        private List<FriendInfo> StoredFriends(IDiscordBackend b, FriendsTab tab) =>
            tab == DiscordBridge.FriendsTab.Online ? Cached<FriendInfo>(b, "friends").Where(f => f.IsOnline).ToList() : Cached<FriendInfo>(b, FriendsKind(tab));

        private async Task FriendsMoreAsync(IDiscordBackend b)
        {
            if (FriendsTabAdd) return;
            var tab = FriendsTabs.Parse(_friendsTab);
            MergeFriends(Friends, await b.FriendsAsync(tab, true), tab, b);
        }
        /// <summary>
        /// A tab's window over `target` (the Friends list, or the stored All list behind the New DM picker) by `Reconcile`; stored when it changed
        /// or a pass proved the tab. The All tab feeds the picker.
        /// </summary>
        private void MergeFriends(ObservableCollection<FriendInfo> target, ListWindow<FriendInfo> live, FriendsTab tab, IDiscordBackend b)
        {
            if (live == null || !live.Readable) return;
            if (target.Count == 0) Sync(target, StoredFriends(b, tab), f => f.Id);   // a window over nothing would replace the stored list
            foreach (var f in live) f.Relation = tab.Relation();
            var rekeyed = Rekey(target, live, f => f.Id, f => f.Username, (f, id) => f.Id = id);
            Rekey(_friendPass.Rows, live, f => f.Id, f => f.Username, (f, id) => f.Id = id);
            var changed = Sync(target, Reconcile(target, live, _friendPass, tab.Key(), f => f.Id), f => f.Id) || rekeyed;
            if (target == Friends) AddFriends(new FriendInfo[0], b);
            if (changed || _friendPass.Proved) Save(b, FriendsKind(tab), target, f => f.Id);
            if (tab == DiscordBridge.FriendsTab.All) SetNewDmFriends(target);
        }

        /// <summary>
        /// The poll's DM list and Friends tab (what Discord renders on Home, no navigation or scrolling) over the shown lists: Discord's removals
        /// reach them once a pass proves them (`ListPass`); the Friends tab follows the one Discord shows. A list no longer rendered ends its pass.
        /// </summary>
        private void ReconcileLists(IDiscordBackend b, PollResult r)
        {
            if (r.Path != null && !r.Path.StartsWith("/channels/@me")) _dmPass.Reset();
            if (r.Path != null && !IsFriendsPath(r.Path)) _friendPass.Reset();
            if (r.DmWindow is ListWindow<DmInfo> dms && dms.Readable) { MergeDms(dms, b, poll: true); UnreadDms = Dms.Count(d => d.Unread); }
            if (!(r.FriendsWindow is ListWindow<FriendInfo> friends) || !friends.Readable || r.FriendsTab == null) return;
            var tab = FriendsTabs.Parse(r.FriendsTab);
            if (FriendsTab != r.FriendsTab) { FriendsTab = r.FriendsTab; Sync(Friends, StoredFriends(b, tab), f => f.Id); }
            MergeFriends(Friends, friends, tab, b);
        }

        // ---------- Add Friend ----------
        private string _addFriendName = "";
        public string AddFriendName { get { return _addFriendName; } set { _addFriendName = value ?? ""; N(); } }
        private string _addFriendResult = "";
        /// <summary>The last request's outcome: our "sent" line, or Discord's own refusal as it showed it.</summary>
        public string AddFriendResult { get { return _addFriendResult; } private set { _addFriendResult = value ?? ""; N(); } }
        private bool _addFriendFailed;
        public bool AddFriendFailed { get { return _addFriendFailed; } private set { _addFriendFailed = value; N(); } }

        private async Task AddFriendAsync(IDiscordBackend b, string arg)
        {
            var name = (arg != "" ? arg : AddFriendName).Trim();
            if (name.Length == 0) { Status = Refused(L("LOCDiscordBridge_Msg_AddFriendNoName")); return; }
            var r = Unquote(await b.AddFriendAsync(name));
            if (r == "ok") { AddFriendFailed = false; AddFriendResult = F("LOCDiscordBridge_Msg_FriendRequestSent", name); AddFriendName = ""; Status = AddFriendResult; return; }
            AddFriendFailed = true;
            AddFriendResult = r.StartsWith("error:") && r.Length > 6 ? r.Substring(6) : L(r == "captcha" ? "LOCDiscordBridge_Msg_AddFriendCaptcha" : "LOCDiscordBridge_Msg_FriendRequestFailed");
            Status = r == "unsupported" ? Unsupported(F("LOCDiscordBridge_Msg_NotAvailableOn", "friend.add", b.Name)) : Failed(AddFriendResult + (r.StartsWith("error:") || r == "captcha" ? "" : " (" + r + ")"));
        }

        // ---------- New DM popout ----------
        public bool NewdmShown => _panels.Contains("newdm");
        public string NewdmPanelLabel => L(NewdmShown ? "LOCDiscordBridge_NewDmOff" : "LOCDiscordBridge_NewDmOn");
        /// <summary>Your friends (the stored All list), filtered by NewDmQuery; ticked rows have `Picked`.</summary>
        public ObservableCollection<FriendInfo> NewDmFriends { get; } = new ObservableCollection<FriendInfo>();
        private List<FriendInfo> _newDmAll = new List<FriendInfo>();
        private string _newDmQuery = "";
        public string NewDmQuery { get { return _newDmQuery; } set { _newDmQuery = value ?? ""; N(); FilterNewDm(); } }
        public int NewDmPickCount => _newDmAll.Count(f => f.Picked);
        /// <summary>Discord's button: Create DM for one person, Create Group DM for more.</summary>
        public string NewDmCreateLabel => L(NewDmTarget != null ? (Dms.FirstOrDefault(d => d.Id == NewDmTarget)?.IsGroup == true ? "LOCDiscordBridge_NewDmAddToGroup" : "LOCDiscordBridge_NewDmCreateGroup")
                                            : NewDmPickCount > 1 ? "LOCDiscordBridge_NewDmCreateGroup" : "LOCDiscordBridge_NewDmCreate");
        /// <summary>The DM or group the popout adds people to (Discord's "Add Friends to DM": the same Select Friends popout), null = a new DM.</summary>
        public string NewDmTarget { get; private set; }
        public bool NewDmAdding => NewDmTarget != null;
        private void NewDmFor(string dmId) { if (NewDmTarget == dmId) return; NewDmTarget = dmId; N(nameof(NewDmTarget)); N(nameof(NewDmAdding)); N(nameof(NewDmCreateLabel)); }

        /// <summary>The same live All list and pager as Friends; the cache is only the initial/offline view. On the app the live read opens
        /// Discord's Friends page: only `live` (the popout opened by the user, `ShowPanel`), never the list's own load.</summary>
        private async Task NewDmLoadAsync(IDiscordBackend b, bool live)
        {
            ListsFor(b);
            SetNewDmFriends(Cached<FriendInfo>(b, "friends"));
            if (!b.Has(Caps.Friends) || !live && b == _desktop) return;
            await FriendsListAsync(b, "all");
            SetNewDmFriends(Friends);
        }
        private void SetNewDmFriends(IEnumerable<FriendInfo> all)
        {
            var picked = new HashSet<string>(_newDmAll.Where(f => f.Picked).Select(f => f.Id));
            _newDmAll = all.Where(f => f.IsFriend).OrderBy(f => f.Name ?? "", StringComparer.CurrentCultureIgnoreCase).ToList();
            foreach (var f in _newDmAll) f.Picked = picked.Contains(f.Id);
            FilterNewDm(); NewDmPicksChanged();
        }

        private void FilterNewDm()
        {
            var q = Fold(_newDmQuery.Trim());
            var shown = _newDmAll.Where(f => q.Length == 0 || f.Picked || Fold(f.Name).Contains(q) || Fold(f.Username).Contains(q)).ToList();
            Sync(NewDmFriends, shown, f => f.Id);
        }

        /// <summary>newdm.tick:&lt;id&gt; (bare = clear all): our state only. A group DM holds ten people, you included.</summary>
        private void NewDmTick(string id)
        {
            if (id == "") foreach (var f in _newDmAll) f.Picked = false;
            else if (_newDmAll.FirstOrDefault(x => x.Id == id) is FriendInfo f)
            {
                if (!f.Picked && NewDmPickCount >= DiscordBridgePlugin.Consts.GroupDmMax) { _outcome = "refused"; Status = Refused(F("LOCDiscordBridge_Msg_NewDmFull", DiscordBridgePlugin.Consts.GroupDmMax)); return; }
                f.Picked = !f.Picked;
            }
            else { _outcome = "refused"; Status = Refused(F("LOCDiscordBridge_Msg_NotFound", id)); return; }
            NewDmPicksChanged();
        }
        private void NewDmPicksChanged() { N(nameof(NewDmPickCount)); N(nameof(NewDmCreateLabel)); }

        /// <summary>newdm.create: the ticked people through dm.start (one = their DM, several = a group DM), or dm.add to NewDmTarget; the popout closes once it opened.</summary>
        private async Task NewDmCreateAsync()
        {
            var names = _newDmAll.Where(f => f.Picked).Select(f => string.IsNullOrEmpty(f.Username) ? f.Name : f.Username).Where(n => !string.IsNullOrWhiteSpace(n)).ToList();
            if (names.Count == 0) { Status = Refused(L("LOCDiscordBridge_Msg_NewDmNoPick")); LastCommand = "newdm.create"; LastResult = "refused"; return; }
            await RunAsync(NewDmTarget != null ? "dm.add:" + NewDmTarget + "|" + string.Join(",", names) : (names.Count == 1 ? "dm.start:" : "dm.creategroup:") + string.Join(",", names));
            if (LastResult != "ok" && LastResult != "partial") return;   // partial = made, short of people: the popout is done too
            NewDmTick(""); NewDmQuery = ""; ShowPanel("newdm", false);
        }
    }
}

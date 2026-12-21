using System;
using System.Collections.Generic;
using System.Linq;
using FlaUI.Core.AutomationElements;
using FlaUI.Core.Definitions;

namespace DiscordBridge
{
    /// <summary>
    /// A DM's own housekeeping, same ids on both tiers: a 1:1 row's `#user-context` > `user-context-close-dm`; a group row's `#gdm-context` >
    /// `gdm-context-leave-channel`, then an alertdialog (`actionBar_` > `critical-primary_`; its "leave without notifying" checkbox stays as is).
    /// Rows render only with Home open. Adding = the conversation header's add button (icon action `addToDm`) → the New Message modal's shape
    /// (`bodyControls__` search, `user-row-&lt;n&gt;`, `tagList_`), confirm = the `primary_` beside the search. A member's menu (group DM member list)
    /// holds the removal for the group's owner only.
    /// </summary>
    public sealed partial class DesktopDiscord
    {
        private readonly HashSet<string> _goneDms = new HashSet<string>();
        public bool TakeGoneDm(string dmId) { lock (_goneDms) return _goneDms.Remove(dmId ?? ""); }

        public string CloseDm(string dmId) => DmRowMenu(dmId, id => id == "user-context-close-dm", "desktop close dm", false);
        public string LeaveGroup(string dmId) => DmRowMenu(dmId, id => id == "gdm-context-leave-channel", "desktop leave group", true);

        /// <summary>Home's row of the DM → its menu's item → (`confirm`: Discord's modal) → done once the row's link is gone.</summary>
        private string DmRowMenu(string dmId, Func<string, bool> item, string what, bool confirm) => WithShown(what, "not-shown", (h, ghost) =>
        {
            var href = "/channels/@me/" + dmId;
            if (!GoHome()) return "home-not-shown";
            var link = LinkWhere(p => p == href) ?? RevealUp(href);
            if (link == null) return "dm-not-found";
            var it = OpenMenuOn(h, link, item);
            if (it == null) return "item-not-available";
            if (!PostClick(h, it, what)) { CloseMenu(h); return "item-not-clicked"; }
            if (confirm && !ConfirmModal(h, what + " confirm")) return "confirm-failed";
            return WaitFor(() => LinkWhere(p => p == href) == null, 4000) ? "ok" : "unconfirmed";
        });

        /// <summary>
        /// People added through the open conversation's add popout. A group: done once its row counts more members → "ok:&lt;id&gt;". A 1:1 DM: Discord
        /// makes a new group with both and the names (the DM stays) → its new link → "ok:&lt;new id&gt;".
        /// </summary>
        public string AddToDm(string dmId, IList<string> names) => WithShown("desktop add to dm", "not-shown", (h, ghost) =>
        {
            const string what = "desktop add to dm";
            var href = "/channels/@me/" + dmId;
            if (NewMessageModal() != null) { PostKey(h, VK_ESCAPE); if (!WaitFor(() => NewMessageModal() == null, 1500)) return "modal-left-open"; }
            if (!OpenIn(href)) return "dm-not-open";
            var before = Dms().FirstOrDefault(d => d.Id == dmId);
            // the member list shows who is in a group: shown for the add's confirmation, hidden again after when it was hidden
            var opened = before?.IsGroup == true && MemberEntries().Count == 0 && ShowMembers(true);
            try { return AddPicked(h, what, dmId, names, before); }
            finally { if (opened) ShowMembers(false); }
        });

        private string AddPicked(IntPtr h, string what, string dmId, IList<string> names, DmInfo before)
        {
            var links = new HashSet<string>(Links().Select(l => PathOf(Href(l))).Where(p => p != null && p.StartsWith("/channels/@me/")));
            var button = HeaderAddToDm();
            if (button == null || !PostClick(h, button, what)) return "add-button-not-found";
            if (!WaitFor(() => NewMessageModal() != null, 2000)) return "picker-not-open";
            string Abort(string why) { PostKey(h, VK_ESCAPE); return why; }
            var users = new List<string>();
            var picked = PickPeople(h, what, names, users); if (picked != null) return Abort(picked);
            if (Tags() != names.Count && !(names.Count == 1 && ToggleOf(UserRow(users[0])) == true)) return Abort("wrong-people");
            var add = PickerConfirm();
            if (add == null || !PostClick(h, add, what + " confirm")) return Abort("add-button-not-found");
            string made = null;
            // a group: its row counts more members (web), or the people added have rows in its member list (desktop rows carry no count)
            Func<bool> done = before?.IsGroup == true
                ? (Func<bool>)(() => NewMessageModal() == null && ((Dms().FirstOrDefault(d => d.Id == dmId)?.MemberCount ?? 0) > before.MemberCount || users.All(u => MemberRow(u) != null)) && (made = dmId) != null)
                : () => NewMessageModal() == null && (made = NewDmLink(links)?.Substring("/channels/@me/".Length)) != null;
            // the confirm press right after a pick can be lost (picker still open, live after a dm.remove): once more
            if (!WaitFor(done, 2000) && NewMessageModal() != null && PickerConfirm() is AutomationElement again)
            { Log?.Invoke(what + ": picker still open after confirm — pressed again"); PostClick(h, again, what + " confirm"); }
            if (!WaitFor(done, 4000))
            {
                Log?.Invoke(what + $": unconfirmed; picker {(NewMessageModal() != null ? "open" : "closed")}, members {before?.MemberCount} → {Dms().FirstOrDefault(d => d.Id == dmId)?.MemberCount}");
                if (NewMessageModal() != null) PostKey(h, VK_ESCAPE);
                return "add-unconfirmed";
            }
            return "ok:" + made;
        }

        /// <summary>The open group's member row whose avatar is "&lt;username&gt;[, Status]" → its menu's removal (the owner's only) → done once the row is gone.</summary>
        public string RemoveFromGroup(string dmId, string username) => WithShown("desktop remove from group", "not-shown", (h, ghost) =>
        {
            const string what = "desktop remove from group";
            if (!OpenIn("/channels/@me/" + dmId)) return "dm-not-open";
            AutomationElement row = null;
            // the rows exist only while Discord shows the member list: shown for the removal, hidden again after when it was hidden
            var opened = MemberEntries().Count == 0 && ShowMembers(true);
            try
            {
                if (!WaitFor(() => (row = MemberRow(username)) != null, 2000)) return "member-not-found";
                return RemoveRow(h, row, username, what);
            }
            finally { if (opened) ShowMembers(false); }
        });

        private string RemoveRow(IntPtr h, AutomationElement row, string username, string what)
        {
            var seen = new List<string>();
            var item = OpenMenuOn(h, row, id => { if (!seen.Contains(id)) seen.Add(id); return id == RemoveFromGroupItem; });
            if (item == null) { Log?.Invoke(what + ": no removal in the menu (not the owner?): " + string.Join(" ", seen)); return "remove-not-available"; }
            if (!PostClick(h, item, what)) { CloseMenu(h); return "item-not-clicked"; }
            return WaitFor(() => MemberRow(username) == null, 4000) ? "ok" : "remove-unconfirmed";
        }
        internal const string RemoveFromGroupItem = "user-context-remove";

        /// <summary>A group DM member row (`member__` Group / `member_` ListItem) whose avatar Image names `username` (one row, else none).</summary>
        private AutomationElement MemberRow(string username)
        {
            var rows = _win.FindAllDescendants(_cf.ByControlType(ControlType.Group).Or(_cf.ByControlType(ControlType.ListItem))).Where(e => HasClass(e, "member_")).ToList();
            var hits = rows.Where(r => string.Equals(N(r.FindFirstDescendant(_cf.ByControlType(ControlType.Image))).Split(',')[0].Trim(), username, StringComparison.OrdinalIgnoreCase)).ToList();
            return hits.Count == 1 ? hits[0] : null;
        }
    }
}

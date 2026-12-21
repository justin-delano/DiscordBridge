using System;
using System.Collections.Generic;
using System.Linq;
using FlaUI.Core.AutomationElements;
using FlaUI.Core.Definitions;

namespace DiscordBridge
{
    public sealed partial class DesktopDiscord
    {
        /// <summary>
        /// A DM or a new group DM through Discord's "New Message" modal: Home's DM-list header button (`privateChannelRecipientsInviteButtonIconContainer__`,
        /// the one without `moreButton__`) opens it; search = the ComboBox under `bodyControls__`; friend rows = CheckBoxes `#user-row-&lt;n&gt;` whose avatar
        /// Image is named "&lt;username&gt;, &lt;Status&gt;" (virtualized: each name is typed into the search first); chosen people sit in `tagList_`; create =
        /// the `actionBar__`'s `primary_` button. Language-free.
        /// </summary>
        public string CreateGroupDm(IList<string> names) => names.Count < 2 ? "needs-two-names" : NewMessage("desktop group dm", names);

        /// <summary>A 1:1 DM with anyone the modal lists (friends and server members), new or existing: `ok:&lt;dm id&gt;`.</summary>
        public string StartDm(string name) => NewMessage("desktop dm", new[] { name });

        private string NewMessage(string what, IList<string> names) => WithShown(what, "not-shown", (h, ghost) =>
        {
            if (NewMessageModal() != null || ConfirmGroupModal() != null)
            {   // left open by the user or an earlier run: the new picker would sit under it
                PostKey(h, VK_ESCAPE); PostKey(h, VK_ESCAPE);
                if (!WaitFor(() => NewMessageModal() == null && ConfirmGroupModal() == null, 1500)) return "modal-left-open";
            }
            if (!GoHome()) return "home-not-shown";
            var dmsBefore = new HashSet<string>(Links().Select(l => PathOf(Href(l))).Where(p => p.StartsWith("/channels/@me/")));
            var open = NewMessageButton();
            if (open == null || !PostClick(h, open, "desktop new message")) return "new-message-button-not-found";
            if (!WaitFor(() => NewMessageModal() != null, 2000)) return "modal-not-open";
            string Abort(string why) { PostKey(h, VK_ESCAPE); return why; }
            var users = new List<string>();
            var picked = PickPeople(h, what, names, users); if (picked != null) return Abort(picked);
            if (Tags() != names.Count) return Abort("wrong-people");   // exactly the people asked for, before anything is created
            var create = PickerConfirm();
            if (create == null || !PostClick(h, create, what + " create")) return Abort("create-button-not-found");
            // A group with exactly these people already exists → Discord asks first ("Confirm New Group": `bodyControls__` without a search, the
            // existing groups as buttons under `bodyInner__`; Cancel / Create in `actionBar__`) → open the existing one, as dm.start opens an existing DM.
            // Done: a DM link that was not there (new group: no message rows yet, so the rows' path stays empty), or the selected DM row.
            string made = null; AutomationElement confirm = null;
            // one person: Discord opens their DM, new or existing → the selected DM row, checked to be theirs (its avatar's username)
            Func<string> done = users.Count == 1 ? (Func<string>)(() => string.Equals(SelectedDmUser(), users[0], StringComparison.OrdinalIgnoreCase) ? SelectedDm() : null) : () => NewDmLink(dmsBefore);
            if (!WaitFor(() => (confirm = ConfirmGroupModal()) != null || NewMessageModal() == null && (made = done()) != null, 4000)) return Unconfirmed();
            if (confirm != null)
            {
                var existing = confirm.FindAllDescendants(_cf.ByControlType(ControlType.Group)).FirstOrDefault(g => HasClass(g, "bodyInner__"))?.FindFirstDescendant(_cf.ByControlType(ControlType.Button));
                if (existing == null) { Log?.Invoke(what + ": confirm shows no existing group"); return Unconfirmed(); }
                if (!PostClick(h, existing, "desktop open existing group")) { Log?.Invoke(what + $": click on '{N(existing)}' refused"); return Unconfirmed(); }
                if (!WaitFor(() => ConfirmGroupModal() == null && NewMessageModal() == null && (made = SelectedDm()) != null, 3000)) return Unconfirmed();
                Log?.Invoke(what + ": these people already had a group; opened it");
            }
            return "ok:" + made.Substring("/channels/@me/".Length);
            string Unconfirmed()
            {
                Log?.Invoke(what + $": unconfirmed; new message {(NewMessageModal() != null ? "open" : "closed")}, confirm {(ConfirmGroupModal() != null ? "open" : "closed")}, selected {SelectedDm() ?? "none"}");
                PostKey(h, VK_ESCAPE); PostKey(h, VK_ESCAPE);   // never leave Discord's modals open (the confirm sits on top of the picker)
                return "create-unconfirmed";
            }
        });

        /// <summary>
        /// Each name picked in the open people picker (New Message, or a conversation's add popout: the same `bodyControls__` search, `user-row-<n>`
        /// rows, `tagList_`): username first, a 1:1 DM's display name only when no row carries it as a username. Null once all are picked (`users`
        /// = the usernames), else the reason; the caller closes the picker.
        /// </summary>
        private string PickPeople(IntPtr h, string what, IList<string> names, List<string> users)
        {
            foreach (var name in names)
            {
                // username first; a DM's display name only when no row carries it as a username (the picker rows show usernames only)
                var tags = Tags(); AutomationElement row = null; string user = null;
                foreach (var candidate in new[] { name, UsernameOf(name) }.Distinct(StringComparer.OrdinalIgnoreCase))
                {
                    var err = Search(h, candidate); if (err != null) return err;
                    if ((row = UserRow(candidate)) != null) { user = candidate; break; }
                }
                if (row == null)
                {
                    var rows = NewMessageModal()?.FindAllDescendants(_cf.ByControlType(ControlType.CheckBox)).Select(r => $"'{N(r)}' / '{N(r.FindFirstDescendant(_cf.ByControlType(ControlType.Image)))}'");
                    Log?.Invoke(what + $": {name} not found; search '{Value(ModalSearch())}', rows: {string.Join(" | ", rows ?? new string[0])}");
                    return "not-found:" + name;
                }
                if (!PostClick(h, row, "desktop pick " + user)) return "pick-refused:" + user;
                // picked = a new chip in `tagList_`, or the row's own checkbox ticked (Discord's state: the add popout's chip came late or not at all)
                if (!WaitFor(() => Tags() == tags + 1 || ToggleOf(UserRow(user)) == true, 1500))
                {
                    Log?.Invoke(what + $": pick {user} unconfirmed: tags {tags} → {Tags()}, row '{N(row)}' toggle {ToggleOf(UserRow(user))}, tag list: {TagDump()}");
                    return "pick-unconfirmed:" + user;
                }
                users.Add(user);
            }
            return null;
        }
        /// <summary>The picker's confirm: the New Message modal's `actionBar__` > `primary_`, else the add popout's `primary_` beside its search
        /// (its `actionBar__` holds only the invite link's Copy, `lookFilled_ colorBrand_`).</summary>
        private AutomationElement PickerConfirm()
        {
            var m = NewMessageModal(); if (m == null) return null;
            var groups = m.FindAllDescendants(_cf.ByControlType(ControlType.Group));
            AutomationElement In(string cls) => groups.FirstOrDefault(g => HasClass(g, cls))?.FindAllDescendants(_cf.ByControlType(ControlType.Button)).FirstOrDefault(b => HasClass(b, "primary_"));
            return In("actionBar__") ?? In("bodyControls__");
        }
        /// <summary>
        /// The header's "Create Message" button. It scrolls away with the DM list (virtualized: absent once the list is scrolled down) → the list's
        /// first rendered row is scrolled into view (UIA scroll request, focus kept) until the button renders or the top row stops changing.
        /// </summary>
        private AutomationElement NewMessageButton()
        {
            AutomationElement Find() => _win.FindAllDescendants(_cf.ByControlType(ControlType.Button)).FirstOrDefault(b => HasClass(b, "privateChannelRecipientsInviteButtonIconContainer__") && !HasClass(b, "moreButton__"));
            var button = Find(); string top = null;
            for (var i = 0; button == null && i < 20; i++)
            {
                var first = DmList()?.FindFirstChild(); var name = N(first);
                if (first == null || name == top) break;
                top = name; ScrollTo(first, "desktop dm list top");
                WaitFor(() => (button = Find()) != null || N(DmList()?.FindFirstChild()) != top, 800);
            }
            return button;
        }
        /// <summary>The DM row Discord shows as open (`interactiveSelected_` inside a `dm__` ListItem): its link's path, null when none.</summary>
        private string SelectedDm()
        {
            var row = _win.FindAllDescendants(_cf.ByControlType(ControlType.ListItem)).FirstOrDefault(r => HasClass(r, "dm__")
                && r.FindAllDescendants(_cf.ByControlType(ControlType.Group)).Any(g => HasClass(g, "interactiveSelected_")));
            var p = PathOf(Href(row?.FindFirstDescendant(_cf.ByControlType(ControlType.Hyperlink)))) ?? "";
            return p.StartsWith("/channels/@me/") ? p : null;
        }
        /// <summary>
        /// `text` alone in the modal's search, its results settled: the box empty first (posted Backspaces queue behind characters already posted:
        /// Rewrite), then typed; done once the box holds exactly `text` and the row count held still. A row picked while keystrokes were still
        /// arriving matched part-way (a prefix already lists the person) and the click was lost in the re-render ("pick-unconfirmed", 2 in 4).
        /// </summary>
        private string Search(IntPtr h, string text)
        {
            AutomationElement search = null;
            if (!WaitFor(() => (search = ModalSearch()) != null, 1500)) return "search-not-found";   // the modal renders its body after its frame
            var typed = Bare(Value(search));
            if (typed.Length > 0)
            {
                for (var i = 0; i < typed.Length + 1; i++) PostKey(h, VK_BACK);
                if (!WaitFor(() => Bare(Value(ModalSearch())).Length == 0, 1500)) return "search-not-cleared";
            }
            if (!TypeInto(h, search, text)) return "search-not-focused";
            if (!WaitFor(() => Bare(Value(ModalSearch())) == Bare(text), 2000)) return "search-not-typed";
            Steady(() => NewMessageModal()?.FindAllDescendants(_cf.ByControlType(ControlType.CheckBox)).Length ?? -1, 2000);
            return null;
        }
        /// <summary>The open DM row's avatar username ("&lt;username&gt;, &lt;Status&gt;"); null for a group (no avatar Image) or none open.</summary>
        private string SelectedDmUser()
        {
            var row = _win.FindAllDescendants(_cf.ByControlType(ControlType.ListItem)).FirstOrDefault(r => HasClass(r, "dm__")
                && r.FindAllDescendants(_cf.ByControlType(ControlType.Group)).Any(g => HasClass(g, "interactiveSelected_")));
            var img = N(row?.FindFirstDescendant(_cf.ByControlType(ControlType.Image)));
            return string.IsNullOrEmpty(img) ? null : img.Split(',')[0].Trim();
        }
        /// <summary>A 1:1 DM row named exactly `name` (Home's DM list): its avatar's "&lt;username&gt;, &lt;Status&gt;" label → the username. Otherwise `name` as given.</summary>
        private string UsernameOf(string name)
        {
            var hits = _win.FindAllDescendants(_cf.ByControlType(ControlType.ListItem)).Where(r => HasClass(r, "dm__") && N(r) == name)
                           .Select(r => N(r.FindFirstDescendant(_cf.ByControlType(ControlType.Image))).Split(',')[0].Trim()).Where(u => u.Length > 0).Distinct().ToList();
            return hits.Count == 1 ? hits[0] : name;
        }
        /// <summary>The modal Window whose `bodyControls__` holds the search ComboBox ("Confirm New Group" has `bodyControls__` too, without a search).</summary>
        private AutomationElement NewMessageModal() => ModalWithBody(true);
        private AutomationElement ConfirmGroupModal() => ModalWithBody(false);
        private AutomationElement ModalWithBody(bool search) =>
            _win.FindAllDescendants(_cf.ByControlType(ControlType.Window)).FirstOrDefault(w => w.FindAllDescendants(_cf.ByControlType(ControlType.Group))
                .FirstOrDefault(g => HasClass(g, "bodyControls__")) is AutomationElement body && (body.FindFirstDescendant(_cf.ByControlType(ControlType.ComboBox)) != null) == search);
        private string NewDmLink(HashSet<string> before) => Links().Select(l => PathOf(Href(l)) ?? "").FirstOrDefault(p => p.StartsWith("/channels/@me/") && !before.Contains(p));
        private AutomationElement ModalSearch() =>
            NewMessageModal()?.FindAllDescendants(_cf.ByControlType(ControlType.Group)).FirstOrDefault(g => HasClass(g, "bodyControls__"))?.FindFirstDescendant(_cf.ByControlType(ControlType.ComboBox));
        private string TagDump()
        {
            var list = TagList();
            return list == null ? "none" : $"{list.ControlType} '{N(list)}': " + string.Join(" | ", list.FindAllDescendants().Take(20).Select(c => $"{c.ControlType} '{N(c)}' <{ClassOf(c)}>"));
        }
        /// <summary>People chosen so far: the named children of `tagList_`.</summary>
        private int Tags()
        {
            var list = TagList();
            return list == null ? -1 : list.FindAllChildren().Count(c => !string.IsNullOrWhiteSpace(N(c)));
        }
        /// <summary>`tagList_` by class, whatever its control type (a Group while empty).</summary>
        private AutomationElement TagList() => NewMessageModal()?.FindAllDescendants().FirstOrDefault(e => HasClass(e, "tagList_"));
        /// <summary>The row whose avatar label names `name` as its username ("&lt;username&gt;, &lt;Status&gt;"); rows of several people → none.</summary>
        private string Username(AutomationElement row) => N(row.FindFirstDescendant(_cf.ByControlType(ControlType.Image))).Split(',')[0].Trim();
        /// <summary>The open New Message modal's rows (`#user-row-&lt;n&gt;` CheckBoxes) as their avatar usernames, as `UserRow` matches them ("" for a
        /// row without avatar); null when the modal is not open (never opened here).</summary>
        internal List<string> NewMessageShown()
        {
            var modal = _win == null ? null : NewMessageModal();
            return modal?.FindAllDescendants(_cf.ByControlType(ControlType.CheckBox)).Where(r => Id(r).StartsWith("user-row-")).Select(Username).ToList();
        }
        /// <summary>`NewMessageShown` over a recorded tree.</summary>
        internal static List<string> NewMessageRowsIn(Node root) =>
            LocateNewMessage(root)?.Desc().Where(r => r.Type == ControlType.CheckBox && r.Id.StartsWith("user-row-"))
                .Select(r => (r.First(x => x.Type == ControlType.Image)?.Name ?? "").Split(',')[0].Trim()).ToList();
        /// <summary>`NewMessageModal()` in a recorded tree: the Window whose first `bodyControls__` Group holds a ComboBox.</summary>
        private static Node LocateNewMessage(Node root) => root.Desc().FirstOrDefault(w => w.Type == ControlType.Window
            && w.Desc().FirstOrDefault(g => g.Type == ControlType.Group && g.Has("bodyControls__")) is Node body && body.First(x => x.Type == ControlType.ComboBox) != null);
        private AutomationElement UserRow(string name)
        {
            var rows = NewMessageModal()?.FindAllDescendants(_cf.ByControlType(ControlType.CheckBox)).Where(r => Id(r).StartsWith("user-row-")).ToList() ?? new List<AutomationElement>();
            bool ByUser(AutomationElement r) { var img = N(r.FindFirstDescendant(_cf.ByControlType(ControlType.Image))); return img.StartsWith(name + ",", StringComparison.OrdinalIgnoreCase) || string.Equals(img, name, StringComparison.OrdinalIgnoreCase); }
            var hits = rows.Where(ByUser).ToList();
            // one person can show twice (a server's member row and their own): the same username = the same person
            return hits.Select(Username).Distinct(StringComparer.OrdinalIgnoreCase).Count() == 1 ? hits[0] : null;
        }
    }
}

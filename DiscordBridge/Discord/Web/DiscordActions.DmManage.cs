using System.Collections.Generic;
using System.Threading.Tasks;
using Newtonsoft.Json;

namespace DiscordBridge
{
    /// <summary>A DM's own housekeeping: Close DM, Leave Group, Add Friends to DM, Remove From Group (the app's hooks: DesktopDiscord.DmManage).</summary>
    public sealed partial class DiscordActions
    {
        private readonly HashSet<string> _goneDms = new HashSet<string>();
        public bool TakeGoneDm(string dmId) { lock (_goneDms) return _goneDms.Remove(dmId ?? ""); }

        public Task<string> CloseDmAsync(UserGesture g, string dmId) => DmRowMenuAsync(g, dmId, Scripts.IdSel("user-context-close-dm"), "close dm", false);
        public Task<string> LeaveGroupAsync(UserGesture g, string dmId) => DmRowMenuAsync(g, dmId, Scripts.IdSel("gdm-context-leave-channel"), "leave group", true);

        /// <summary>Home's row of the DM (revealed in its virtualized list) → right-click → the menu item `itemSel` → (`confirm`: Discord's modal) →
        /// done once the row's link is gone.</summary>
        private Task<string> DmRowMenuAsync(UserGesture g, string dmId, string itemSel, string what, bool confirm) => Guard.Act(g, async () =>
        {
            var path = "/channels/@me/" + dmId; var link = "a[href=\"" + path + "\"]";
            await CloseMenusAsync();
            if (await _host.EvalAsync(Scripts.IsHome()) != "true" && !await GoHomeInnerAsync()) return "\"home-not-shown\"";
            if (await _host.EvalAsync(Scripts.LinkIs(path)) != "true" && !await RevealDmRowAsync(dmId, 80)) return "\"dm-not-found\"";
            var row = await StillAsync(Scripts.CenterOf(link));
            if (!row.ok) return "\"dm-not-found\"";
            await _host.RightClickAtAsync(row.x, row.y);
            var item = await StillAsync(Scripts.CenterOfLayer(itemSel));
            if (!item.ok) { Log?.Invoke(what + ": not in the row's menu: " + await _host.EvalAsync(Scripts.MenuIds())); await CloseMenusAsync(); return "\"item-not-available\""; }
            await _host.ClickAtAsync(item.x, item.y);
            if (confirm && !await ConfirmModalAsync(what + " confirm")) return "\"confirm-failed\"";
            return await UntilJsAsync("!(" + Scripts.LinkIs(path) + ")", 4000) ? "\"ok\"" : "\"unconfirmed\"";
        });

        /// <summary>
        /// People added through the conversation header's add button (icon action `addToDm`, the same icon in a DM and a group) → the people picker
        /// → its `primary_`. A group: done once its row counts more members → "ok:&lt;id&gt;"; a 1:1 DM: Discord makes a new group (the DM stays) and
        /// opens it → "ok:&lt;new id&gt;".
        /// </summary>
        public Task<string> AddToDmAsync(UserGesture g, string dmId, IList<string> names) => Guard.Act(g, async () =>
        {
            var path = "/channels/@me/" + dmId;
            if (await _host.EvalAsync(Scripts.NoGroupModal()) != "true") { await _host.PressEscapeAsync(); if (!await UntilJsAsync(Scripts.NoGroupModal(), 1500)) return "\"modal-left-open\""; }
            if (!await OpenPathAsync(path)) return "\"dm-not-open\"";
            var before = int.Parse(await _host.EvalAsync(Scripts.DmMemberCount(path)));
            async Task<string> Abort(string why) { await _host.PressEscapeAsync(); return "\"" + why + "\""; }
            if (!await ClickIconAsync("addToDm")) return "\"add-button-not-found\"";
            if (!await UntilJsAsync(Scripts.NewMessageOpen(), 2000)) return await Abort("picker-not-open");
            var users = new List<string>();
            var picked = await PickPeopleAsync(names, users); if (picked != null) return await Abort(picked);
            if (await _host.EvalAsync(Scripts.NewMessageTags()) != users.Count.ToString()) return await Abort("wrong-people");
            if (!await ClickStillAsync(Scripts.CenterOfNewMessageCreate())) return await Abort("add-button-not-found");
            string now = null;
            var ok = await Wait.UntilAsync(async () =>
            {
                if (await _host.EvalAsync(Scripts.NoGroupModal()) != "true") return false;
                now = JsonConvert.DeserializeObject<string>(await _host.EvalAsync("location.pathname"));
                return before > 0 ? int.Parse(await _host.EvalAsync(Scripts.DmMemberCount(path))) > before : now != path && now.StartsWith("/channels/@me/");
            }, 4000);
            if (!ok) { Log?.Invoke("add to dm: unconfirmed at " + now + ", members " + before + " → " + await _host.EvalAsync(Scripts.DmMemberCount(path))); return await Abort("add-unconfirmed"); }
            return "\"ok:" + (before > 0 ? dmId : now.Substring("/channels/@me/".Length)) + "\"";
        });

        /// <summary>The open group's member row (`MembersRoot`; Discord's member list shown first, hidden again after) → its menu's removal (the owner's
        /// only) → done once the row is gone.</summary>
        public Task<string> RemoveFromGroupAsync(UserGesture g, string dmId, string username) => Guard.Act(g, async () =>
        {
            if (!await OpenPathAsync("/channels/@me/" + dmId)) return "\"dm-not-open\"";
            await CloseMenusAsync();
            var shown = await _host.EvalAsync(Scripts.MemberListOpen()) == "true";
            if (!shown && !(await ClickIconAsync("memberList") && await UntilJsAsync(Scripts.MemberListOpen(), 2000))) return "\"member-list-not-shown\"";
            try
            {
                var row = await StillAsync(Scripts.CenterOfGroupMember(username));
                if (!row.ok) { Log?.Invoke("remove from group: " + row.why); return "\"member-not-found\""; }
                await _host.RightClickAtAsync(row.x, row.y);
                var item = await StillAsync(Scripts.CenterOfLayer(Scripts.IdSel(DesktopDiscord.RemoveFromGroupItem)));
                if (!item.ok) { Log?.Invoke("remove from group: no removal in the menu (not the owner?): " + await _host.EvalAsync(Scripts.MenuIds())); await CloseMenusAsync(); return "\"remove-not-available\""; }
                await _host.ClickAtAsync(item.x, item.y);
                return await Wait.UntilAsync(async () => !(await CenterAsync(Scripts.CenterOfGroupMember(username))).ok, 4000) ? "\"ok\"" : "\"remove-unconfirmed\"";
            }
            finally { if (!shown) await ClickIconAsync("memberList"); }
        });
    }
}

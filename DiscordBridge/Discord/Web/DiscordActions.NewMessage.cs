using System;
using System.Linq;
using System.Threading.Tasks;
using Newtonsoft.Json;

namespace DiscordBridge
{
    /// <summary>Discord's "New Message" modal: a DM with anyone, a new group DM.</summary>
    public sealed partial class DiscordActions
    {
        /// <summary>
        /// A DM or a new group DM through Discord's "New Message" modal, the app's hooks (DesktopDiscord.NewMessage): Home's DM-list header button →
        /// each name typed into the search, the row whose avatar label is that username picked (username first; a 1:1 DM's display name maps to its
        /// username through the DM row only when no row carries the name as a username), exactly those people in `tagList_` before Create. One person:
        /// Discord opens their DM, new or existing. Same people as an existing group → Discord asks ("Confirm New Group") → that group opens.
        /// Returns "ok:&lt;id&gt;".
        /// </summary>
        public Task<string> CreateGroupDmAsync(UserGesture g, System.Collections.Generic.IList<string> names) =>
            names == null || names.Count < 2 ? Task.FromResult("\"needs-two-names\"") : NewMessageAsync(g, names);

        public Task<string> StartDmAsync(UserGesture g, string username) => NewMessageAsync(g, new[] { (username ?? "").Trim().TrimStart('@') });

        private Task<string> NewMessageAsync(UserGesture g, System.Collections.Generic.IList<string> names) => Guard.Act(g, async () =>
        {
            if (await _host.EvalAsync(Scripts.NoGroupModal()) != "true")
            {   // left open earlier; a click while it closes did not open a new one ("modal-not-open")
                await _host.PressEscapeAsync(); await _host.PressEscapeAsync();
                if (!await UntilJsAsync(Scripts.NoGroupModal(), 1500)) return "\"modal-left-open\"";
            }
            if (await _host.EvalAsync(Scripts.IsHome()) != "true") await GoHomeInnerAsync();
            var before = JsonConvert.DeserializeObject<string>(await _host.EvalAsync("location.pathname"));
            async Task<string> Abort(string why) { await _host.PressEscapeAsync(); await _host.PressEscapeAsync(); return "\"" + why + "\""; }
            if (!(await CenterAsync(Scripts.CenterOfNewMessageButton())).ok) await _host.EvalAsync(Scripts.ScrollDmListTop());
            // still first, like every click here: right after a page boot the header was still laying out and the click opened nothing ("modal-not-open")
            if (!await ClickStillAsync(Scripts.CenterOfNewMessageButton())) return "\"new-message-button-not-found\"";
            if (!await UntilJsAsync(Scripts.NewMessageOpen(), 2000)) return await Abort("modal-not-open");
            var users = new System.Collections.Generic.List<string>();
            var picked = await PickPeopleAsync(names, users); if (picked != null) return await Abort(picked);
            if (await _host.EvalAsync(Scripts.NewMessageTags()) != users.Count.ToString()) return await Abort("wrong-people");   // exactly these, before anything is created
            if (!await ClickStillAsync(Scripts.CenterOfNewMessageCreate())) return await Abort("create-button-not-found");
            // done when the page shows a DM other than before, no modal left; or Discord asks first → open the existing group
            string path = null;
            // one person: their DM (new or existing, maybe the one already open) = the DM row at the path names them
            async Task<bool> Shown()
            {
                path = JsonConvert.DeserializeObject<string>(await _host.EvalAsync("location.pathname"));
                if (await _host.EvalAsync(Scripts.NoGroupModal()) != "true" || !path.StartsWith("/channels/@me/")) return false;
                return users.Count == 1 ? string.Equals(JsonConvert.DeserializeObject<string>(await _host.EvalAsync(Scripts.DmUserAt(path))), users[0], StringComparison.OrdinalIgnoreCase) : path != before;
            }
            if (!await Wait.UntilAsync(async () => await Shown() || await _host.EvalAsync(Scripts.ConfirmGroupOpen()) == "true", 4000))
            {
                Log?.Invoke("new message: unconfirmed at " + path + "; dialogs: " + await _host.EvalAsync("[...document.querySelectorAll('[role=dialog]')].map(d=>d.innerText.slice(0,120)).join(' || ')"));
                return await Abort("create-unconfirmed");
            }
            if (await _host.EvalAsync(Scripts.ConfirmGroupOpen()) == "true")
            {
                if (!await ClickStillAsync(Scripts.CenterOfExistingGroup())) return await Abort("existing-group-not-found");
                if (!await Wait.UntilAsync(async () => { await Shown(); return await _host.EvalAsync(Scripts.NoGroupModal()) == "true" && path.StartsWith("/channels/@me/"); }, 3000)) return await Abort("create-unconfirmed");
                Log?.Invoke("group dm: these people already had a group; opened it");
            }
            return "\"ok:" + path.Substring("/channels/@me/".Length) + "\"";
        });

        /// <summary>
        /// Each name picked in the open people picker (New Message, or a conversation's add popout: same `bodyControls_` search, `user-row-&lt;n&gt;`
        /// rows, `tagList_`). Null once all are picked (`users` = the usernames), else the reason; the caller closes the picker.
        /// </summary>
        private async Task<string> PickPeopleAsync(System.Collections.Generic.IList<string> names, System.Collections.Generic.List<string> users)
        {
            foreach (var n in names)
            {
                var tags = int.Parse(await _host.EvalAsync(Scripts.NewMessageTags()));
                string user = null; Center r = null;
                var mapped = JsonConvert.DeserializeObject<string>(await _host.EvalAsync(Scripts.UsernameOf(n))) ?? n;
                foreach (var candidate in new[] { n, mapped }.Distinct(StringComparer.OrdinalIgnoreCase))
                {
                    if (!await ClickStillAsync(Scripts.CenterOfNewMessageSearch())) return "search-not-found";
                    // right after a page load Discord's search answers "No results found." for a friend it lists unfiltered (found
                    // seconds later): an empty result is asked again, up to ~6 s; a name that matches other people is not
                    var sw = System.Diagnostics.Stopwatch.StartNew();
                    do
                    {
                        await _host.PressCtrlAAsync(); await _host.InsertTextAsync(candidate);
                        r = await StillAsync(Scripts.CenterOfNewMessageRow(candidate), 35);
                    } while (!r.ok && sw.ElapsedMilliseconds < 6000 && await _host.EvalAsync(Scripts.NewMessageRowCount()) == "0");
                    if (r.ok) { user = candidate; break; }
                }
                if (user == null)
                {
                    var last = await CenterAsync(Scripts.CenterOfNewMessageRow(n));
                    Log?.Invoke("new message: no still row for " + n + " (now: " + (last.ok ? "at " + last.x + "," + last.y : last.why) + "; search '" + await _host.EvalAsync(Scripts.NewMessageSearchValue()) + "', tags " + await _host.EvalAsync(Scripts.NewMessageTags()) + ")");
                    return "not-found:" + n;
                }
                await _host.ClickAtAsync(r.x, r.y);
                if (!await Wait.UntilAsync(async () => await _host.EvalAsync(Scripts.NewMessageTags()) == (tags + 1).ToString(), 1500)) return "pick-unconfirmed:" + user;
                // Discord empties the search after a pick; the next name typed before that showed no rows ("not-found", 2 in 3)
                if (!await Wait.UntilAsync(async () => JsonConvert.DeserializeObject<string>(await _host.EvalAsync(Scripts.NewMessageSearchValue())) == "", 1500)) return "search-not-cleared";
                await SteadyAsync(Scripts.NewMessageRowCount(), 1500);   // and re-lists everyone: typed into that re-render, the next search showed nothing
                users.Add(user);
            }
            return null;
        }
    }
}

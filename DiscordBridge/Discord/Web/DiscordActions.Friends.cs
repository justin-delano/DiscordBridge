using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Newtonsoft.Json.Linq;

namespace DiscordBridge
{
    public sealed partial class DiscordActions
    {
        private async Task<bool> FriendsPageInnerAsync()
        {
            if (await _host.EvalAsync(Scripts.IsHome()) != "true" && !await GoHomeInnerAsync()) return false;
            return await _host.EvalAsync(Scripts.IsFriendsPage()) == "true"
                || await ClickRenderedAsync(Selectors.FriendsLink, "friends link", Scripts.Click(Selectors.FriendsLink)) && await UntilJsAsync(Scripts.IsFriendsPage(), 3000);
        }

        /// <summary>
        /// The Friends page on that tab; false when Discord does not render it (Pending/Blocked while empty). Tabs carry no key until selected:
        /// Online and All are the first two, Pending then Blocked follow (each only when non-empty), Add Friend (`addFriend__`) last — a press
        /// counts once the tab's panel `&lt;key&gt;-tab` exists.
        /// </summary>
        public Task<bool> OpenFriendsAsync(UserGesture g, FriendsTab tab = FriendsTab.All) => Guard.Act(g, () => FriendsTabInnerAsync(tab));
        private async Task<bool> FriendsTabInnerAsync(FriendsTab tab)
        {
            if (!await FriendsPageInnerAsync()) return false;
            var panel = Scripts.Present("#" + tab.PanelId());
            if (await _host.EvalAsync(panel) == "true") return true;
            int n; int.TryParse(await _host.EvalAsync(Scripts.FriendsListTabCount()), out n);
            IEnumerable<int> order = tab == FriendsTab.Online ? new[] { 0 } : tab == FriendsTab.All ? new[] { 1 }
                : tab == FriendsTab.Pending ? Enumerable.Range(2, System.Math.Max(0, n - 2)) : Enumerable.Range(2, System.Math.Max(0, n - 2)).Reverse();
            foreach (var i in order.Where(i => i < n))
                for (var attempt = 0; attempt < 2; attempt++)
                {   // right after an Add Friend refusal the first press is lost (both tiers): again while the same panel stays
                    var before = await _host.EvalAsync(Scripts.FriendsPanelId());
                    if (await TrustedClickAsync(Scripts.CenterOfFriendsTab(i), "friends tab " + i) && await UntilJsAsync(panel, 1500)) return true;
                    if (await _host.EvalAsync(Scripts.FriendsPanelId()) != before) break;   // another tab took it: not this one
                }
            Log?.Invoke("friends: no " + tab.Key() + " tab (" + n + " list tabs)");
            return false;
        }

        /// <summary>
        /// A friend request through the Add Friend form: the username typed into `addFriendInput_`, the form's submit pressed. Refused =
        /// `errorWithBg_` on the input wrapper with Discord's message in the next node (shown as is); sent = `successWithBg_` (**spike**).
        /// </summary>
        public Task<string> AddFriendAsync(UserGesture g, string username) => Guard.Act(g, async () =>
        {
            username = (username ?? "").Trim().TrimStart('@');
            if (username.Length == 0) return "no-username";
            if (!await FriendsPageInnerAsync()) return "no-friends-page";
            var panel = Scripts.Present("#" + FriendsTabs.AddFriendPanel);
            if (await _host.EvalAsync(panel) != "true" && !(await TrustedClickAsync(Scripts.CenterOf(Scripts.AddFriendTab), "add friend tab") && await UntilJsAsync(panel, 1500))) return "no-form";
            if (!await ClickStillAsync(Scripts.CenterOfLayer(Scripts.AddFriendInput)) || !await UntilJsAsync(Scripts.FocusedIs(Scripts.AddFriendInput), 1000)) return "no-form";
            await _host.PressCtrlAAsync(); await _host.InsertTextAsync(username);
            JObject st = null;
            async Task<JObject> state() { var s = await _host.EvalAsync(Scripts.AddFriendState()); return s == null || s == "null" ? null : JObject.Parse(s); }
            if (!await Wait.UntilAsync(async () => (st = await state())?.Value<string>("value") == username, 1500)) return "typing-unconfirmed";
            if (!await ClickStillAsync(Scripts.CenterOfLayer(Scripts.AddFriendSubmit))) return "no-submit";
            var done = await Wait.UntilAsync(async () => { st = await state(); return st != null && (st.Value<bool>("err") || st.Value<bool>("ok") || st.Value<bool>("captcha") || st.Value<string>("dialog") != null); }, 5000);
            Log?.Invoke("add friend: " + (st?.ToString(Newtonsoft.Json.Formatting.None) ?? "no form"));
            if (!done) return "unconfirmed";
            // Discord answers inline, in a "Friend request failed" dialog, or with a captcha (after several requests): never solved here — closed,
            // the user sends it from Discord. A modal left open swallows every later press.
            if (await _host.EvalAsync(Scripts.NoModal()) != "true") await EscapeJsAsync(Scripts.NoModal(), "add friend modal", 3, 800);   // the inline error can come with the dialog
            if (st.Value<bool>("captcha")) return "captcha";
            if (st.Value<string>("dialog") != null) return "error:" + st.Value<string>("dialog");
            return st.Value<bool>("ok") ? "ok" : "error:" + (st.Value<string>("msg") ?? "");
        });
    }
}

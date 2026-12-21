using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Newtonsoft.Json;

namespace DiscordBridge
{
    /// <summary>The screens a language pass reads (a DM, a server channel, row menus, the Friends page, settings) and what each yields.</summary>
    public sealed partial class LanguagePackGenerator
    {
        /// <summary>
        /// Go to a sidebar link. Links exist only while their sidebar is open (DM and Friends links on Home, channel links on that server),
        /// so open that sidebar first (Home button / server icon), then click; last resort is a real navigation (full reload, ~2.5 s).
        /// </summary>
        private async Task<bool> GoAsync(string href)
        {
            if (href == null) return false;
            if (await _host.EvalAsync(Scripts.ClickLink(href)) == "true") return await LandedAsync(href, 3000);
            var m = System.Text.RegularExpressions.Regex.Match(href, @"^/channels/(@me|\d+)");
            var side = !m.Success ? null : m.Groups[1].Value == "@me" ? _reader.Selectors.HomeButton : "[data-list-item-id=\"guildsnav___" + m.Groups[1].Value + "\"]";
            var c = side == null ? null : JsonConvert.DeserializeObject<Pt>(await _host.EvalAsync(Scripts.CenterOf(side)));
            if (c != null && c.ok)
            {
                await _host.ClickAtAsync(c.x, c.y);
                // the sidebar list renders asynchronously; up to ~4 s
                if (await Wait.UntilAsync(async () => await AtAsync(href) || await _host.EvalAsync(Scripts.ClickLink(href)) == "true", 4000))
                    return await LandedAsync(href, 3000);   // the sidebar click already landed there, or the link was clicked
            }
            _host.Navigate("https://discord.com" + href); await LandedAsync(href, 10000);
            Log?.Invoke("navigated to " + href + " (no sidebar link)");
            return true;
        }

        private async Task<bool> AtAsync(string href) => await _host.EvalAsync("location.pathname") == JsonConvert.SerializeObject(href);
        /// <summary>The page at `href` and done rendering it.</summary>
        private async Task<bool> LandedAsync(string href, int capMs) { var at = await Wait.UntilAsync(() => AtAsync(href), capMs); await _host.RenderedAsync(); return at; }

        private async Task DumpScreenAsync(Pack pack, Selectors sel, string href, bool hover)
        {
            if (href != null && !await GoAsync(href)) return;
            await Wait.UntilAsync(async () => await _host.EvalAsync(Scripts.F("return q(S.MessageItems).length>0")) == "true", 3200);   // messages render after the route change
            if (!hover) { Merge(pack, sel, JsonConvert.DeserializeObject<Dump>(await _host.EvalAsync(DumpJs))); return; }
            // the hover toolbar (reply / add reaction / edit / delete) sometimes misses the first hover right after a route change: one retry
            for (var attempt = 0; attempt < 2; attempt++)
            {
                await _reader.HoverLastMessageAsync();   // waits for the toolbar
                var d = JsonConvert.DeserializeObject<Dump>(await _host.EvalAsync(DumpJs));
                Merge(pack, sel, d);
                var toolbar = d?.buttons?.Any(b => sel.Icons.Where(kv => kv.Key == "reply" || kv.Key == "addReaction").Any(kv => kv.Value.Contains(b.sig))) ?? false;
                if (toolbar || attempt == 1) { if (!toolbar) Log?.Invoke("hover toolbar not seen on " + href); break; }
            }
            await _reader.HoverLastMessageAsync(shift: true); Merge(pack, sel, JsonConvert.DeserializeObject<Dump>(await _host.EvalAsync(DumpJs)));
        }

        /// <summary>Right-click a sidebar row (channel or DM) → menu item texts → Escape. Same row every language, so positions hold. The row must be in the current sidebar (navigate there first).</summary>
        private async Task DumpRowMenuAsync(Pack pack, string href, string group, (string key, string english)[] terms)
        {
            if (href == null) return;
            if (!await GoAsync(href)) return;
            var c = JsonConvert.DeserializeObject<Pt>(await _host.EvalAsync(Scripts.CenterOf("a[href=\"" + href + "\"]")));
            if (c == null || !c.ok) { Log?.Invoke(group + ": row link not on screen"); return; }
            await _host.RightClickAtAsync(c.x, c.y);
            async Task<string> Items() => await _host.EvalAsync(Scripts.MenuItemTexts());
            if (await Wait.UntilAsync(async () => (await Items()).Length > 2, 1500)) await Wait.SteadyAsync(Items, 1000, 100);   // "[]" = no menu yet
            var items = JsonConvert.DeserializeObject<List<string>>(await _host.EvalAsync(Scripts.MenuItemTexts())) ?? new List<string>();
            if (items.Count == 0) Log?.Invoke(group + ": nothing opened — " + (await _host.EvalAsync(Scripts.F("return q('[role=\"menu\"]').length+' menus, '+q('[role^=\"menuitem\"]').length+' items, '+q('[class*=\"contextMenu\"],[class*=\"menu_\"]').length+' menu-like';"))).Trim('"'));
            await _host.PressEscapeAsync(); await Wait.UntilAsync(async () => await _host.EvalAsync("!document.querySelector('[role=\"menu\"]')") == "true", 1500);
            Harvest(pack, group, items, terms);
        }

        /// <summary>Friends page: tab texts, the sidebar "Friends" link, DM-list header texts, and the first row's button labels (All tab).</summary>
        private async Task DumpFriendsAsync(Pack pack, Selectors sel)
        {
            if (!await GoAsync("/channels/@me")) return;
            Merge(pack, sel, JsonConvert.DeserializeObject<Dump>(await _host.EvalAsync(DumpJs)));   // header icons: createDm ("New Group DM")
            var tabs = JsonConvert.DeserializeObject<List<string>>(await _host.EvalAsync(Scripts.F("return q(S.FriendsTabs).filter(vis).map(txt);"))) ?? new List<string>();
            Harvest(pack, "friendsTabs", tabs, FriendsTabTerms);
            var link = JsonConvert.DeserializeObject<List<string>>(await _host.EvalAsync(Scripts.F("return q('a[href=\"/channels/@me\"]').map(txt);"))) ?? new List<string>();
            Harvest(pack, "friendsLink", link, FriendsLinkTerms);
            var side = JsonConvert.DeserializeObject<List<string>>(await _host.EvalAsync(Scripts.DmSidebarTexts())) ?? new List<string>();
            Harvest(pack, "dmSidebar", side, DmSidebarTerms);

            var all = JsonConvert.DeserializeObject<Pt>(await _host.EvalAsync(Scripts.FriendsTabCenter(1)));
            if (all != null && all.ok) { await _host.ClickAtAsync(all.x, all.y); await Wait.UntilAsync(async () => await _host.EvalAsync("!!document.getElementById('all-tab')") == "true", 2000); await _host.RenderedAsync(); }   // the shown panel's id names the tab
            Merge(pack, sel, JsonConvert.DeserializeObject<Dump>(await _host.EvalAsync(DumpJs)));   // the All tab renders offline friends: the offline word
            var row = JsonConvert.DeserializeObject<Pt>(await _host.EvalAsync(Scripts.FirstFriendRowButtons()));
            if (row != null && row.ok)
            {
                await _host.HoverAtAsync(row.x, row.y);
                await Wait.UntilAsync(async () => ((row = JsonConvert.DeserializeObject<Pt>(await _host.EvalAsync(Scripts.FirstFriendRowButtons())))?.labels?.Count ?? 0) > 0, 1500);   // the hovered row's buttons
                if ((row?.labels?.Count ?? 0) == 0)
                    Log?.Invoke("friend row: no labeled buttons — " + (await _host.EvalAsync(Scripts.F("const r=q(S.FriendItems).find(vis); if(!r) return 'no row'; return (r.getAttribute('data-list-item-id')||'?')+' tag='+r.tagName+' labeled='+q('[aria-label]',r).length+' buttons='+q('[role=\"button\"],button',r).length+' html='+r.outerHTML.slice(0,300).replace(/\\s+/g,' ');"))).Trim('"'));
                Harvest(pack, "friendRow", row?.labels ?? new List<string>(), FriendRowTerms);
            }
            else Log?.Invoke("friend row: none found (" + Scripts.F("return q(S.FriendItems).length") + ")");
        }

        /// <summary>The member list button's other state ("Show Member List" / "Hide Member List"): press, dump, press back. Call on a server channel.</summary>
        private async Task DumpMemberListToggleAsync(Pack pack, Selectors sel)
        {
            var shown = await _reader.MemberListShownAsync();
            if (!await _reader.EnsureMemberListAsync(!shown)) { Log?.Invoke("member list: no toggle"); return; }
            Merge(pack, sel, JsonConvert.DeserializeObject<Dump>(await _host.EvalAsync(DumpJs)));
            await _reader.EnsureMemberListAsync(shown);
        }

        /// <summary>A server's channel sidebar, read only (no join, no channel opened): its rows' "(kind)" words, e.g. "(voice channel)".</summary>
        private async Task DumpServerRowsAsync(Pack pack, Selectors sel, string guild)
        {
            var g = JsonConvert.DeserializeObject<Pt>(await _host.EvalAsync(Scripts.CenterOf("[data-list-item-id=\"guildsnav___" + guild + "\"]")));
            if (g == null || !g.ok) { Log?.Invoke("kinds server " + guild + ": not in the column"); return; }
            await _host.ClickAtAsync(g.x, g.y);
            await Wait.UntilAsync(async () => await _host.EvalAsync("location.pathname.startsWith('/channels/" + guild + "/')") == "true", 4000);
            await _host.RenderedAsync();   // the channel list renders after the route change
            Merge(pack, sel, JsonConvert.DeserializeObject<Dump>(await _host.EvalAsync(DumpJs)));
        }

        private static string SwitchStateJs(int i) => Scripts.F("const c=q1(S.UserPanel); const b=c?q('[role=\"switch\"]',c)[" + i + "]:null; return b?b.getAttribute('aria-checked')||'':'';");
        private async Task<bool> SwitchOnAsync(int i) => await _host.EvalAsync(SwitchStateJs(i)) == "\"true\"";
        /// <summary>The user panel's switch i (0 mute, 1 deafen) to `on`; true once its aria-checked says so.</summary>
        private async Task<bool> SetSwitchAsync(int i, bool on)
        {
            if (await SwitchOnAsync(i) == on) return true;
            var c = JsonConvert.DeserializeObject<Pt>(await _host.EvalAsync(Scripts.CenterOfNthSwitchIn(_reader.Selectors.UserPanel, i)));
            if (c == null || !c.ok) { Log?.Invoke("user panel switch " + i + " not found"); return false; }
            await _host.ClickAtAsync(c.x, c.y);
            return await Wait.UntilAsync(async () => await SwitchOnAsync(i) == on, 2000);
        }

        /// <summary>
        /// The call view's labels, last first: an unanswered 1:1 call ends with its two tiles, the bar's buttons before them (the header in
        /// front varies with who is online or in voice; the bar's mute reads Mute or Unmute). Positions fixed in the English pass.
        /// </summary>
        private const string CallBarJs = @"Array.from(document.querySelectorAll('[class*=""callContainer_""] [aria-label]')).map(e=>e.getAttribute('aria-label')).reverse()";
        private static readonly (string key, string english)[] CallBarTerms = { ("camera", "Turn On Camera"), ("shareScreen", "Share Your Screen"), ("disconnect", "Disconnect") };

        /// <summary>
        /// A call in the DM `callDm` (the test accounts' DM; it rings the other account), muted and deafened before the call and checked again
        /// inside it (hung up at once when either is off); never camera or share. Reads the call bar's camera / share / disconnect labels by
        /// position (fixed in the English pass), then hangs up and puts the switches back. An unanswered call's tiles carry no Muted/Deafened word.
        /// </summary>
        private async Task DumpCallAsync(Pack pack, string callDm)
        {
            if (!await GoAsync(callDm)) return;
            await Wait.UntilAsync(async () => await _host.EvalAsync(Scripts.IconPresent("call")) == "true", 4000);
            await Wait.UntilAsync(async () => await _host.EvalAsync("!document.querySelector('[class*=\"pointerCover_\"]')") == "true", 3000);   // right after an open a pointerCover_ layer swallows the first click (the call never started)
            // the last pass's hang-up can still be settling: a call view read then was shifted by one (zh-CN read "More Options" as Disconnect)
            if (!await Wait.UntilAsync(async () => await _host.EvalAsync(Scripts.VoiceConnected()) != "true", 5000)) { Log?.Invoke("call: still connected from before: no call"); return; }
            bool wasMuted = await SwitchOnAsync(0), wasDeaf = await SwitchOnAsync(1);
            if (!await SetSwitchAsync(0, true) || !await SetSwitchAsync(1, true)) { Log?.Invoke("call: could not mute and deafen first: no call"); return; }
            var gesture = UserGesture.FromUi("language packs");
            try
            {
                if (!await _actions.StartDmCallAsync(gesture)) { Log?.Invoke("call: not connected"); return; }
                // starting a call clears self-mute/deafen; set them again while it only rings (nobody answered: nothing is heard), else hang up
                if (!await SetSwitchAsync(0, true) || !await SetSwitchAsync(1, true)) { Log?.Invoke("call: could not mute and deafen inside the call: hanging up"); return; }
                List<string> bar = null;
                await Wait.UntilAsync(async () => (bar = JsonConvert.DeserializeObject<List<string>>(await _host.EvalAsync(CallBarJs)) ?? new List<string>()).Count > 4, 4000);
                Harvest(pack, "callBar", bar ?? new List<string>(), CallBarTerms);
                foreach (var t in CallBarTerms) { string w; if (pack.Terms.TryGetValue(t.key, out w)) { pack.Terms.Remove(t.key); Add(pack.Actions, t.key, w); } }
            }
            finally
            {
                if (await _host.EvalAsync(Scripts.VoiceConnected()) == "true" && !await _actions.LeaveVoiceAsync(gesture)) Log?.Invoke("call: hang-up failed — disconnect by hand");
                await SetSwitchAsync(1, wasDeaf); await SetSwitchAsync(0, wasMuted);
            }
        }

        /// <summary>Settings: every row by id, then the Voice &amp; Video and Language &amp; Time panels' fields by anchor key.</summary>
        private async Task DumpSettingsAsync(Pack pack)
        {
            if (!await SettingsNav.OpenAsync(_host, Log)) return;
            foreach (var t in JsonConvert.DeserializeObject<List<Tab>>(await _host.EvalAsync(Scripts.SettingsTabs())) ?? new List<Tab>())
                if (!string.IsNullOrEmpty(t.id) && !string.IsNullOrWhiteSpace(t.label)) pack.SettingsRows[t.id] = Short(t.label);
            foreach (var rowKey in new[] { SettingsNav.VoiceVideoRow, SettingsNav.LanguageRow })
            {
                if (!await SettingsNav.ClickRowAsync(_host, rowKey)) continue;
                if (await Wait.UntilAsync(async () => (await _host.EvalAsync(Scripts.SettingsAnchors())).Length > 2, 2000)) await _host.RenderedAsync(1500, 150);
                foreach (var a in JsonConvert.DeserializeObject<List<Anchor>>(await _host.EvalAsync(Scripts.SettingsAnchors())) ?? new List<Anchor>())
                    if (!string.IsNullOrEmpty(a.key) && !pack.SettingsFields.ContainsKey(a.key)) pack.SettingsFields[a.key] = a.label;
            }
            await SettingsNav.CloseAsync(_host);
        }

        /// <summary>English pass: remember where each English anchor sits among `candidates`; every pass: read the term at that position.</summary>
        private void Harvest(Pack pack, string group, List<string> candidates, (string key, string english)[] terms)
        {
            var english = (pack.Locale ?? "").StartsWith("en", StringComparison.OrdinalIgnoreCase);
            foreach (var t in terms)
            {
                var slot = group + "/" + t.key;
                if (english && !_termIndex.ContainsKey(slot))
                {
                    var i = candidates.FindIndex(c => string.Equals(c?.Trim(), t.english, StringComparison.OrdinalIgnoreCase));
                    if (i >= 0) _termIndex[slot] = i; else Log?.Invoke($"term {t.key}: '{t.english}' not among {group} [{string.Join(" | ", candidates.Take(8))}]");
                }
                int idx;
                if (_termIndex.TryGetValue(slot, out idx) && idx < candidates.Count && !string.IsNullOrWhiteSpace(candidates[idx])) pack.Terms[t.key] = candidates[idx].Trim();
            }
        }

        /// <summary>
        /// The "(kind)" group of a channel row's label "[unread, ]name(kind)[, N mentions]": the token holding the row's name, minus the name,
        /// ending in its last bracket group — ASCII or full-width (zh-CN writes "名称（文字频道）", no space). A name's own brackets
        /// ("Squad (PA+DB)") stay out because the name is cut first. Null when there is none.
        /// </summary>
        internal static string KindSuffix(string label, string name)
        {
            if (string.IsNullOrEmpty(label)) return null;
            var tokens = label.Split(new[] { ", ", "，", "、" }, StringSplitOptions.None);
            var tok = (!string.IsNullOrEmpty(name) ? tokens.FirstOrDefault(t => t.Contains(name)) : null) ?? tokens.FirstOrDefault(t => t.EndsWith(")") || t.EndsWith("）"));
            if (tok == null) return null;
            var rest = !string.IsNullOrEmpty(name) && tok.Contains(name) ? tok.Substring(tok.LastIndexOf(name, StringComparison.Ordinal) + name.Length) : tok;
            rest = rest.Trim();
            var close = rest.EndsWith(")") ? '(' : rest.EndsWith("）") ? '（' : '\0';
            if (close == '\0') return null;
            var open = rest.LastIndexOf(close);
            return open < 0 ? null : rest.Substring(open).Trim();
        }

        private static string UnreadToken(string label, string name)
        {
            var i = label.IndexOf(", " + name, StringComparison.Ordinal);
            if (i <= 0) return null;
            var end = i + 2 + name.Length;
            if (end != label.Length && label[end] != ',') return null;
            var t = label.Substring(0, i).Trim();
            return t.Length > 0 && !t.Any(char.IsDigit) && t.IndexOf(',') < 0 ? t : null;
        }

        private static string Short(string label) => (label ?? "").Split('\n')[0].Trim();

        private static void Add(Dictionary<string, List<string>> d, string k, string v)
        {
            if (string.IsNullOrEmpty(v)) return;
            List<string> l; if (!d.TryGetValue(k, out l)) d[k] = l = new List<string>();
            if (!l.Contains(v)) l.Add(v);
        }

        private void Merge(Pack pack, Selectors sel, Dump dump)
        {
            if (dump == null) return;
            if (string.IsNullOrEmpty(pack.Locale)) pack.Locale = dump.lang;
            foreach (var b in dump.buttons)
            {
                Add(pack.RawBySignature, b.sig + "|" + b.role, b.label);
                foreach (var kv in sel.Icons) if (kv.Value.Contains(b.sig)) Add(pack.Actions, kv.Key, b.label);
            }
            // the user panel's switches are mute [0] and deafen [1] in every language; their labels stay the same in both states
            if (dump.switches.Count >= 2) { Add(pack.Actions, "mute", dump.switches[0]); Add(pack.Actions, "deafen", dump.switches[1]); }
            var english = (pack.Locale ?? "").StartsWith("en", StringComparison.OrdinalIgnoreCase);
            foreach (var r in dump.rows)
            {
                // the "(kind)" token of "[unread, ]name (kind)[, N mentions]"; an unread row must not yield "unread" as a suffix (it did once)
                var suffix = KindSuffix(r.label, r.name);
                if (suffix == null) continue;
                // English pass: the row id's kind from Discord's English suffix; later passes read the same row ids
                if (english && !string.IsNullOrEmpty(r.id) && !_rowKinds.ContainsKey(r.id))
                {
                    var k = sel.LearnChannelKinds.FirstOrDefault(kv => kv.Value.Any(l => string.Equals(l, suffix, StringComparison.OrdinalIgnoreCase))).Key;
                    if (k != null) _rowKinds[r.id] = k;
                }
                string kind;
                if (string.IsNullOrEmpty(r.id) || !_rowKinds.TryGetValue(r.id, out kind)) kind = string.IsNullOrEmpty(r.sig) ? null : sel.ChannelIcons.FirstOrDefault(kv => kv.Value.Contains(r.sig)).Key;
                if (kind != null) Add(pack.ChannelKinds, kind, suffix);
            }
            // a guild row's label "<Unread messages>, <name>[, N mentions]": the digit-free token before the server's own name
            var unread = dump.guilds.SelectMany(g => g.labels.Select(l => UnreadToken(l, g.name))).Where(t => t != null).GroupBy(t => t).OrderByDescending(x => x.Count()).FirstOrDefault()?.Key;
            if (unread != null && !pack.Terms.ContainsKey("unreadMessages")) pack.Terms["unreadMessages"] = unread;
            foreach (var s in dump.statuses)
            {
                // Only "<name><comma> <Status>" labels count (friend/member/DM rows); the part after the last comma-like separator
                // (",", "、", "，", "،") is the status word. Labels without one ("4 Members", "User status and settings") are not statuses.
                var i = s.label.LastIndexOfAny(new[] { ',', '、', '，', '،' });
                if (i < 0) continue;
                var word = s.label.Substring(i + 1).Trim();
                if (word.Length > 0 && !word.Any(char.IsDigit)) Add(pack.Statuses, s.status, word);
            }
        }
    }
}

using System;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using Newtonsoft.Json;

namespace DiscordBridge
{
    /// <summary>A page script's point to press (`Scripts.CenterOf…`): `ok` false with `why` when nothing fit; `label` what lies there.</summary>
    internal sealed class Center { public bool ok { get; set; } public double x { get; set; } public double y { get; set; } public string why { get; set; } public string label { get; set; } }

    /// <summary>User-triggered actions on the web session. Trusted DevTools input; buttons found by icon signature.</summary>
    public sealed partial class DiscordActions
    {
        private readonly DiscordHost _host;
        private Selectors _selectors;
        public Selectors Selectors { get { return _selectors; } set { _selectors = value ?? Selectors.Default(); var _ = _host.PushSelectorsAsync(_selectors); } }
        public event Action<string> Log;

        public DiscordActions(DiscordHost host, Selectors selectors = null) { _host = host; _selectors = selectors ?? Selectors.Default(); }

        private sealed class Newest { public bool found { get; set; } public string id { get; set; } public bool reply { get; set; } }
        private async Task<double> NumAsync(string js) { double v; return double.TryParse(await _host.EvalAsync(js), System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out v) ? v : 0; }
        private async Task<Center> CenterAsync(string js) => JsonConvert.DeserializeObject<Center>(await _host.EvalAsync(js)) ?? new Center();

        /// <summary>Scrolls the channel sidebar until the row (id, else name) is rendered; false at the end of the list. Each step waits for React to render.</summary>
        private async Task<bool> RevealChannelRowAsync(string key)
        {
            for (var i = 0; i < 60; i++)
            {
                var rows = await _host.EvalAsync(Scripts.ChannelRowsKey());
                var r = (await _host.EvalAsync(Scripts.RevealChannelRow(key, i))).Trim('"');
                if (r == "found") return true;
                if (r == "end") { Log?.Invoke("sidebar row not rendered anywhere: " + key); return false; }
                await Wait.UntilAsync(async () => await _host.EvalAsync(Scripts.ChannelRowsKey()) != rows, 600);   // the step rendered its rows
            }
            return false;
        }

        /// <summary>Scrolls Home's DM list (step 0 = its top) until the DM's link renders, at most `steps` steps; false at the end of the list.</summary>
        private bool _dmListEnd;
        private async Task<bool> RevealDmRowAsync(string dmId, int steps)
        {
            _dmListEnd = false;
            for (var i = 0; i < steps; i++)
            {
                var rows = await _host.EvalAsync(Scripts.DmRowsKey());
                var r = (await _host.EvalAsync(Scripts.RevealDmRow(dmId, i))).Trim('"');
                if (r == "found") return true;
                if (r == "end") { _dmListEnd = true; return false; }
                await Wait.UntilAsync(async () => await _host.EvalAsync(Scripts.DmRowsKey()) != rows, 600);   // the step rendered its rows
            }
            return await _host.EvalAsync(Scripts.LinkIs("/channels/@me/" + dmId)) == "true";
        }

        /// <summary>`RevealDmRowAsync` for any virtualized list: `target` rendered after its scroller (found from `anchor`, a row) moved at most `steps` times.</summary>
        private async Task<bool> RevealRowAsync(string target, string anchor, string what, int steps = 80)
        {
            for (var i = 0; i < steps; i++)
            {
                var rows = await _host.EvalAsync(Scripts.RowsKey(anchor));
                var r = (await _host.EvalAsync(Scripts.RevealRow(target, anchor, i))).Trim('"');
                if (r == "found") return true;
                if (r == "end") { Log?.Invoke(what + ": not rendered anywhere"); return false; }
                await Wait.UntilAsync(async () => await _host.EvalAsync(Scripts.RowsKey(anchor)) != rows, 600);   // the step rendered its rows
            }
            return false;
        }

        private Task<bool> UntilJsAsync(string js, int capMs) => Wait.UntilAsync(async () => await _host.EvalAsync(js) == "true", capMs);

        private async Task<bool> TrustedClickAsync(string centerJs, string what, string fallbackClickJs = null, int modifiers = 0)
        {
            var c = await CenterAsync(centerJs);
            if (c.ok) { await _host.ClickAtAsync(c.x, c.y, modifiers); Log?.Invoke($"trusted click {what} @({c.x:0},{c.y:0}){(string.IsNullOrWhiteSpace(c.label) ? "" : " [" + c.label.Trim() + "]")}"); return true; }
            if (fallbackClickJs != null) { var r = await _host.EvalAsync(fallbackClickJs); Log?.Invoke($"{what}: center failed ({c.why ?? "not found"}), element.click() -> {r}"); return r == "true"; }
            Log?.Invoke($"{what}: not found ({c.why ?? "no element"})");
            return false;
        }

        private Task<bool> ClickIconAsync(string a) => TrustedClickAsync(Scripts.CenterOfIcon(a), "icon '" + a + "'", Scripts.ClickIcon(a));

        /// <summary>
        /// A conversation by its sidebar link: rendered, else after Home or its server (a cheap click when that sidebar holds it), else through the
        /// quick switcher (Discord Desktop goes the same way). True once the page is there. Never a navigation: it reloaded the page, which then
        /// booted for seconds and the next command found no server rail (guild.open "not found").
        /// </summary>
        private async Task<bool> OpenPathAsync(string path)
        {
            if (await _host.EvalAsync(Scripts.PathIs(path)) == "true") return true;
            var ok = await _host.EvalAsync(Scripts.ClickLink(path)) == "true";
            if (!ok && await SidebarOfAsync(path)) ok = await _host.EvalAsync(Scripts.ClickLink(path)) == "true";
            // a server's sidebar is virtualized: its row scrolled into view (the switcher lists no forum and no unfollowed post)
            var m = System.Text.RegularExpressions.Regex.Match(path, @"^/channels/\d+/(\d+)$");
            if (!ok && m.Success && await RevealChannelRowAsync(m.Groups[1].Value)) ok = await _host.EvalAsync(Scripts.ClickLink(path)) == "true";
            // Home's DM list scrolled down renders no newest DMs (a user's log: 48 opens of an active DM failed at once): its top first, the switcher,
            // then the whole list
            var dm = System.Text.RegularExpressions.Regex.Match(path, @"^/channels/@me/(\d+)$");
            if (!ok && dm.Success)
            {
                var id = dm.Groups[1].Value;
                if (await RevealDmRowAsync(id, 1)) ok = await _host.EvalAsync(Scripts.ClickLink(path)) == "true";
                else if (await SwitchAsync(path)) return true;
                else if (await RevealDmRowAsync(id, 80)) ok = await _host.EvalAsync(Scripts.ClickLink(path)) == "true";
                else if (_dmListEnd) { lock (_goneDms) _goneDms.Add(id); Log?.Invoke("dm " + id + ": not in the DM list (closed or left)"); }   // the whole list walked, the switcher had no row
                if (!ok) return false;
            }
            if (!ok) return await SwitchAsync(path);
            return await UntilJsAsync(Scripts.PathIs(path), 3000);
        }

        /// <summary>Shows the sidebar that lists `path` (Home for a DM, else its server); true once that sidebar's links render.</summary>
        private async Task<bool> SidebarOfAsync(string path)
        {
            var m = System.Text.RegularExpressions.Regex.Match(path, @"^/channels/(\d+|@me)/"); if (!m.Success) return false;
            var g = m.Groups[1].Value; var under = "/channels/" + g + "/";
            if (g == "@me") { if (await _host.EvalAsync(Scripts.IsHome()) == "true" || !await ClickRenderedAsync(Selectors.HomeButton, "home")) return false; }
            else if (await _host.EvalAsync(Scripts.PathUnder(under)) == "true" || !await RevealGuildAsync(g) || !await ClickRenderedAsync("[data-list-item-id=\"guildsnav___" + g + "\"]", "guild " + g)) return false;
            return await UntilJsAsync(Scripts.LinkUnder(under), 2000);
        }

        // ----- navigation -----
        public Task<bool> GoHomeAsync(UserGesture g) => Guard.Act(g, async () => await _host.EvalAsync(Scripts.IsHome()) == "true" || await GoHomeInnerAsync());
        /// <summary>Home's button, until the page is Home; false when the button never rendered.</summary>
        private async Task<bool> GoHomeInnerAsync() => await ClickRenderedAsync(Selectors.HomeButton, "home", Scripts.Click(Selectors.HomeButton)) && await UntilJsAsync(Scripts.IsHome(), 3000);
        /// <summary>A trusted click once `sel` renders (3 s at most: a page still booting has no server rail yet).</summary>
        private async Task<bool> ClickRenderedAsync(string sel, string what, string fallbackClickJs = null)
        {
            if (!await UntilJsAsync("!!document.querySelector(" + JsonConvert.SerializeObject(sel) + ")", 3000)) { Log?.Invoke(what + ": not rendered"); return false; }
            return await TrustedClickAsync(Scripts.CenterOf(sel), what, fallbackClickJs);
        }
        /// <summary>The server's rail entry rendered: a page still booting gets 3 s for its rail, then the rail scrolls (many servers).</summary>
        private async Task<bool> RevealGuildAsync(string guildId)
        {
            const string rail = "[data-list-item-id^=\"guildsnav___\"]";
            await UntilJsAsync("!!document.querySelector(" + JsonConvert.SerializeObject(rail) + ")", 3000);
            var target = "[data-list-item-id=\"guildsnav___" + guildId + "\"]";
            if (await _host.EvalAsync(Scripts.Present(target)) != "true" && VoiceStore.Shared.Web is string dir
                && GuildFolders.Read(dir)?.FirstOrDefault(f => f.IsFolder && f.Guilds.Contains(guildId))?.Id is string folder)
                await PressFolderAsync(folder, expand: true, () => UntilJsAsync(Scripts.Present(target), 1500));   // a closed folder renders none of its servers: opened, left open
            return await RevealRowAsync("[data-list-item-id=\"guildsnav___" + guildId + "\"]", rail, "guild " + guildId);
        }
        /// <summary>Open / close a server folder (its button `guildsnav___&lt;folder id&gt;`, `aria-expanded`); done once the button shows the other state.</summary>
        public Task<bool> ToggleFolderAsync(UserGesture g, string folderId) => Guard.Act(g, async () =>
        {
            var sel = FolderButton(folderId);
            if (!await UntilJsAsync("!!document.querySelector(" + JsonConvert.SerializeObject(sel) + ")", 3000)) { Log?.Invoke("folder " + folderId + ": not rendered"); return false; }
            var open = await _host.EvalAsync("document.querySelector(" + JsonConvert.SerializeObject(sel) + ").getAttribute('aria-expanded')==='true'") == "true";
            return await PressFolderAsync(folderId, !open, () => UntilJsAsync(Scripts.Present(FolderButton(folderId, !open)), 1500));
        });
        private static string FolderButton(string folderId, bool? expanded = null) =>
            "[data-list-item-id=\"guildsnav___" + folderId + "\"]" + (expanded == null ? "[aria-expanded]" : "[aria-expanded=\"" + (expanded.Value ? "true" : "false") + "\"]");
        /// <summary>Presses the folder while it shows the other state than `expand`, until `done` (a press right after a scroll is lost: once more).</summary>
        private async Task<bool> PressFolderAsync(string folderId, bool expand, Func<Task<bool>> done)
        {
            var from = FolderButton(folderId, !expand);
            for (var i = 0; i < 2 && await _host.EvalAsync(Scripts.Present(from)) == "true"; i++)
                if (await TrustedClickAsync(Scripts.CenterOf(from), "folder " + folderId) && await done()) return true;
            return await done();
        }
        public Task<bool> OpenDmAsync(UserGesture g, string dmId) => Guard.Act(g, () => OpenPathAsync("/channels/@me/" + dmId));
        public Task<bool> OpenChannelAsync(UserGesture g, string guildId, string channelId) => Guard.Act(g, () => OpenPathAsync("/channels/" + guildId + "/" + channelId));
        /// <summary>Expand / collapse a channel group in the web session (its header row, DevTools click).</summary>
        public Task<bool> ToggleCategoryAsync(UserGesture g, string categoryId) => Guard.Act(g, async () => await RevealChannelRowAsync(categoryId) &&
            await TrustedClickAsync(Scripts.CenterOf("[data-list-item-id=\"channels___" + categoryId + "\"]"), "category " + categoryId, Scripts.Click("[data-list-item-id=\"channels___" + categoryId + "\"]")));
        /// <summary>
        /// A thread in full view: its sidebar link or the switcher (followed threads), else its card on the forum page (`forum` given; the switcher
        /// does not list unfollowed forum posts), whose side panel's title then shows it in full view. The card is paged into view through the
        /// forum's list (`page`, the posts pager) until it renders.
        /// </summary>
        public Task<bool> OpenPostAsync(UserGesture g, string guildId, string threadId, string forum = null, Func<Task<bool>> page = null) => Guard.Act(g, async () =>
        {
            var path = "/channels/" + guildId + "/" + threadId;
            var now = await PathNowAsync();
            if (now == path) return true;
            if (SidePanel.Match(now) is Match side && side.Success && side.Groups[1].Value == threadId) return await FullViewAsync(threadId) != null;
            // shortest first: its card on the forum page shown, its rendered link, its forum then the card, else the sidebar walk and the switcher
            if (await CardShownAsync(threadId)) return await PressCardAsync(threadId) && await FullViewAsync(threadId) != null;
            if (await _host.EvalAsync(Scripts.ClickLink(path)) == "true") return await UntilJsAsync(Scripts.PathIs(path), 3000);
            if (forum == null) return await OpenPathAsync(path);
            return await CardOnForumAsync(guildId, forum, threadId, page) && await FullViewAsync(threadId) != null;
        });
        /// <summary>A post beside its forum (Discord's card press: `/channels/&lt;g&gt;/&lt;forum&gt;/threads/&lt;post&gt;`), the forum page first.</summary>
        public Task<bool> OpenPostBesideAsync(UserGesture g, string guildId, string forum, string threadId, Func<Task<bool>> page = null) => Guard.Act(g, async () =>
        {
            var now = await PathNowAsync(); var forumPath = "/channels/" + guildId + "/" + forum;
            if (now == forumPath + "/threads/" + threadId) return true;
            if ((now == forumPath || now.StartsWith(forumPath + "/threads/")) && await CardShownAsync(threadId)) return await PressCardAsync(threadId);
            return await CardOnForumAsync(guildId, forum, threadId, page);
        });
        /// <summary>The side panel left: its title (full view, the thread's own path) or its Close (the parent's path). False without a panel.</summary>
        public Task<bool> LeavePanelAsync(UserGesture g, bool full) => Guard.Act(g, async () =>
        {
            var now = await PathNowAsync(); var m = SidePanel.Match(now);
            if (!m.Success) { Log?.Invoke("side panel: none open (" + now + ")"); return false; }
            if (full) return await FullViewAsync(m.Groups[1].Value) != null;
            var parent = now.Substring(0, now.IndexOf("/threads/", StringComparison.Ordinal));
            return await ClickStillAsync(Scripts.CenterOfPanelClose()) && await Wait.UntilAsync(async () => await PathNowAsync() == parent, 2000);
        });
        private static string CardOf(string threadId) => "[data-item-id=\"" + threadId + "\"]";   // the card (its focusTarget_ child has no box)
        private async Task<bool> CardShownAsync(string threadId) => await _host.EvalAsync("!!document.querySelector(" + JsonConvert.SerializeObject(CardOf(threadId)) + ")") == "true";
        /// <summary>A card pressed: Discord opens the post beside its forum; done = the side panel's path names it.</summary>
        private async Task<bool> PressCardAsync(string threadId) => await ClearChatLayerAsync() && await TrustedClickAsync(Scripts.CenterOf(CardOf(threadId)), "post card " + threadId)
            && await Wait.UntilAsync(async () => SidePanel.Match(await PathNowAsync()) is Match m && m.Success && m.Groups[1].Value == threadId, 3000);
        /// <summary>
        /// A forum opened from a post's full view keeps that post's chat layer over the cards (live: still there 16 s later, a card press landed in
        /// it) until the forum's link is pressed again: pressed once more. False while the layer stays.
        /// </summary>
        private async Task<bool> ClearChatLayerAsync()
        {
            var path = await PathNowAsync();
            if (SidePanel.IsMatch(path) || await _host.EvalAsync(Scripts.ChatLayerShown()) != "true") return true;
            Log?.Invoke("forum page: a post's chat layer still covers it, its link pressed again");
            return await _host.EvalAsync(Scripts.ClickLink(path)) == "true" && await UntilJsAsync("!(" + Scripts.ChatLayerShown() + ")", 2000);
        }
        private async Task<bool> CardOnForumAsync(string guildId, string forum, string threadId, Func<Task<bool>> page)
        {
            if (!await OpenPathAsync("/channels/" + guildId + "/" + forum)) return false;
            for (var i = 0; i < 8 && !await UntilJsAsync("!!document.querySelector(" + JsonConvert.SerializeObject(CardOf(threadId)) + ")", i == 0 ? 2500 : 300); i++)
                if (page == null || !await page()) break;   // the next page of cards (the list is virtualized)
            return await PressCardAsync(threadId);
        }
        public Task<bool> OpenGuildAsync(UserGesture g, string guildId) => Guard.Act(g, async () =>
        {
            var sel = "[data-list-item-id=\"guildsnav___" + guildId + "\"]"; var there = Scripts.PathUnder("/channels/" + guildId + "/");
            if (!await RevealGuildAsync(guildId) || !await ClickRenderedAsync(sel, "guild " + guildId, Scripts.Click(sel + " [role], " + sel))) return false;
            if (await UntilJsAsync(there, 2000)) return true;
            // done = the page path (the click alone said done while the page stayed on the old server for 12 s, live): once more, then it must be there
            Log?.Invoke("guild " + guildId + ": not there after the click — pressed again");
            return await TrustedClickAsync(Scripts.CenterOf(sel), "guild " + guildId) && await UntilJsAsync(there, 3000);
        });

        public Task<bool> OpenFriendDmAsync(UserGesture g, string userId) => Guard.Act(g, async () =>
        {
            var row = "[data-list-id=\"people\"] [data-list-item-id$=\"___" + userId + "\"]";
            // the row lives on Discord's Friends page (All lists everyone; Online only who is online), and the list is virtualized
            if (await _host.EvalAsync(Scripts.Present(row)) != "true" && !await FriendsTabInnerAsync(FriendsTab.All)) return false;
            return await RevealRowAsync(row, "[data-list-id=\"people\"] [role=listitem]", "friend " + userId) &&
                   await TrustedClickAsync(Scripts.CenterOfFriend(userId), "friend " + userId) && await UntilJsAsync(Scripts.InDm(), 3000);   // the DM opened
        });

        public Task<string> LoadOlderMessagesAsync(UserGesture g) => Guard.Act(g, async () => { var r = await _host.EvalAsync(Scripts.ScrollChatToTop()); Log?.Invoke("scroll-top " + r); return r; });

        /// <summary>Escape = channel read, Shift+Escape = server read (Discord shortcuts).</summary>
        public Task<bool> MarkReadAsync(UserGesture g, bool wholeServer = false) => Guard.Act(g, async () =>
        {
            if (!wholeServer && await ElsewhereAsync() != null) return false;
            await _host.EvalAsync(Scripts.FocusComposer());
            if (wholeServer) await _host.PressShiftEscapeAsync(); else await _host.PressEscapeAsync();
            Log?.Invoke(wholeServer ? "marked server read" : "marked channel read");
            return true;
        });

        private async Task<T> JsonAsync<T>(string js) where T : class => JsonConvert.DeserializeObject<T>(await _host.EvalAsync(js));
    }
}

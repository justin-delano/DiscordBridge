using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Newtonsoft.Json;

namespace DiscordBridge
{
    /// <summary>
    /// Generates word packs for every Discord language from one account, automatically, using only language-free hooks:
    ///   the settings gear opens User Settings; the Language &amp; Time row is `settings-sidebar___language_and_time_panel`; each
    ///   language is picked by its NATIVE name ("Deutsch", "日本語" — constants in every locale); &lt;html lang&gt; reports the
    ///   locale code. Per language we visit a DM and a server channel (recorded as hrefs), hover the newest message, and record
    ///   icon signature → label for every clickable, plus channel-row suffixes and status words. Signature → action is known
    ///   from the English LEARN, so action → label falls out for every language exactly.
    /// UI terms for the plugin's own localization come from three more screens: the Friends page (tabs, sidebar link, DM-list
    /// header, row buttons), a channel's context menu (Mark As Read) and two settings panels (fields by `data-nav-anchor-key`,
    /// rows by `settings-sidebar___` id). Positional hooks (tab index, menu index…) are fixed once in the English pass, which
    /// therefore runs first, and read at the same position in every other language.
    /// Output: labels.&lt;locale&gt;.json per language + labels.all.json. These feed the desktop (UIA) backend and Localization\*.xaml.
    /// WARNING: Discord's language is an ACCOUNT setting — the run flips it for a few minutes and restores it. Use a test account.
    /// </summary>
    public sealed partial class LanguagePackGenerator
    {
        private readonly DiscordHost _host;
        private readonly DiscordReader _reader;
        private readonly DiscordActions _actions;   // the call step's call/hang-up; null = no call step
        public event Action<string> Log;

        /// <summary>Discord's native language names as shown in its own Language list (all locales).</summary>
        public static readonly string[] NativeNames =
        {
            "Dansk", "Deutsch", "English, UK", "English, US", "Español", "Español, LATAM", "Français", "Hrvatski", "Italiano", "Lietuviškai",
            "Magyar", "Nederlands", "Norsk", "Polski", "Português do Brasil", "Română", "Suomi", "Svenska", "Tiếng Việt", "Türkçe",
            "Čeština", "Ελληνικά", "български", "Русский", "Українська", "हिंदी", "ไทย", "中文", "日本語", "繁體中文", "한국어"
        };
        /// <summary>Alternative spellings Discord has used for a native name; a run accepts either. Hindi: anusvara (हिंदी) vs conjunct (हिन्दी).</summary>
        private static readonly Dictionary<string, string[]> Spellings = new Dictionary<string, string[]> { { "हिंदी", new[] { "हिन्दी" } } };
        private static string[] SpellingsOf(string native) { string[] alt; return Spellings.TryGetValue(native, out alt) ? new[] { native }.Concat(alt).ToArray() : new[] { native }; }
        private const string EnglishUs = "English, US";

        public sealed class Pack
        {
            public string Locale { get; set; }
            public string NativeName { get; set; }
            /// <summary>action → labels seen on buttons whose icon signature belongs to that action.</summary>
            public Dictionary<string, List<string>> Actions { get; set; } = new Dictionary<string, List<string>>();
            /// <summary>kind → label suffixes seen on channel rows of that (learned) kind, e.g. "(voice channel)".</summary>
            public Dictionary<string, List<string>> ChannelKinds { get; set; } = new Dictionary<string, List<string>>();
            /// <summary>status mask id (online/idle/dnd/offline) → words from the labeled ancestor.</summary>
            public Dictionary<string, List<string>> Statuses { get; set; } = new Dictionary<string, List<string>>();
            /// <summary>UI terms for the plugin (friends, friendsOnline, directMessages, message, markAsRead, call…), read at positions fixed in the English pass.</summary>
            // tools/gen-localization-xaml.py turns the packs into Localization\<playnite code>.xaml: LOCDiscordBridge_<ElementName> (short, only when
            // Discord's English is one word), LOCDiscordBridge_<ElementName>_Long (Discord's phrase), LOCDiscordBridge_Status_<status>. The map
            // element → pack key lives there. en_US.xaml is hand-written and holds every key; Playnite merges it first, so untranslated keys show English.
            public Dictionary<string, string> Terms { get; set; } = new Dictionary<string, string>();
            /// <summary>Settings fields by `data-nav-anchor-key` (input_device_setting…) → label, from the Voice &amp; Video and Language &amp; Time panels.</summary>
            public Dictionary<string, string> SettingsFields { get; set; } = new Dictionary<string, string>();
            /// <summary>Settings rows by `settings-sidebar___` key → text.</summary>
            public Dictionary<string, string> SettingsRows { get; set; } = new Dictionary<string, string>();
            /// <summary>Everything seen: sig|role → labels. In memory only: labels carry user names ("Message &lt;friend&gt;") and the packs ship with the plugin.</summary>
            [JsonIgnore] public Dictionary<string, List<string>> RawBySignature { get; set; } = new Dictionary<string, List<string>>();
        }

        public LanguagePackGenerator(DiscordHost host, DiscordReader reader, DiscordActions actions = null) { _host = host; _reader = reader; _actions = actions; }

        // ---- page scripts (language-free) ----
        /// <summary>Icon signatures and labels on screen (the prelude's `sig`, as the runtime learns them).</summary>
        private static readonly string DumpJs = Scripts.F(@"
            const rowName=row=>txt(q1(S.RowName,row));
            const buttons=q(S.Clickables||'button,[role=button]').map(b=>({sig:sig(b), label:b.getAttribute('aria-label')||'', role:b.getAttribute('role')||b.tagName.toLowerCase()})).filter(x=>x.sig&&x.label);
            const rows=q(S.ChannelRows||'[data-list-item-id^=""channels___""]').filter(r=>!r.hasAttribute('aria-expanded')).map(r=>{ const l=(r.getAttribute('aria-label')||(q1('[aria-label]',r)||{getAttribute:()=>''}).getAttribute('aria-label')||''); return {sig:sig(r), label:l, name:rowName(r), id:(r.getAttribute('data-list-item-id')||'').replace('channels___','')}; }).filter(x=>x.label);
            const guilds=q(S.GuildItems).map(g=>({name:(g.getAttribute('data-dnd-name')||'').trim(), labels:[g].concat(q('[aria-label]',g)).map(e=>e.getAttribute('aria-label')||'').filter(Boolean)})).filter(x=>x.name);
            const switches=q('[role=""switch""]',q1(S.UserPanel)||document.createElement('div')).map(e=>e.getAttribute('aria-label')||'');
            const statuses=q(S.StatusMask||'[mask*=""status-""]').map(m=>{ const mm=(m.getAttribute('mask')||'').match(/status-(online|idle|dnd|offline|streaming|invisible)/i); const anc=m.closest('[aria-label]'); return mm&&anc?{status:mm[1].toLowerCase(), label:anc.getAttribute('aria-label')}:null; }).filter(Boolean);
            return {lang:document.documentElement.lang||'', buttons, rows, statuses, guilds, switches};");

        // The language control is either a rendered list of native names (radios/options) or, in the settings modal, a dropdown whose
        // closed face shows only the current language. Both count as "this panel has the language list".
        private const string LangItemsSel = "'[role=\"radio\"],[role=\"option\"],[role=\"menuitemradio\"],label,li'";
        private const string LangFaceSel = "'[role=\"combobox\"],[role=\"button\"],button,[class*=\"select\"]'";
        private const string LangListJs = @"(()=>{ const names=" + "NATIVE" + @"; const vis=e=>e.getBoundingClientRect().height>0;
            const items=Array.from(document.querySelectorAll(" + LangItemsSel + @")).filter(vis).map(e=>(e.textContent||'').trim()).filter(t=>names.includes(t));
            if(items.length) return items;
            const face=Array.from(document.querySelectorAll(" + LangFaceSel + @")).filter(vis).map(e=>(e.textContent||'').trim()).filter(t=>t.length<40&&names.some(n=>t===n||t.includes(n)));
            return face; })()";

        // The option is whichever visible element's own text is the native name (deepest such element); the click goes to its nearest
        // role-bearing ancestor (radio/option/menuitem…) when there is one. Tag-agnostic: options in the modal need not be li/label.
        private static string ClickLangJs(string native) => "(()=>{ const wants=" + JsonConvert.SerializeObject(SpellingsOf(native)) + @"; const vis=e=>e.getBoundingClientRect().height>0;
            const all=Array.from(document.querySelectorAll('*')).filter(e=>vis(e)&&wants.includes((e.textContent||'').trim()));
            const leaf=all.find(e=>!Array.from(e.children).some(c=>wants.includes((c.textContent||'').trim()))); if(!leaf) return {ok:false};
            const it=leaf.closest('[role=""radio""],[role=""option""],[role=""menuitemradio""],[role=""menuitem""],[role=""menuitemcheckbox""],li,label,button')||leaf;
            it.scrollIntoView({block:'center'}); const r=it.getBoundingClientRect(); return {ok:true,x:r.left+r.width/2,y:r.top+r.height/2}; })()";
        /// <summary>Center of the closed dropdown face showing some native name (to open it); {ok:false} when the panel has none.</summary>
        internal static string FaceJs() => (@"(()=>{ const names=" + "NATIVE" + @"; const vis=e=>e.getBoundingClientRect().height>0;
            const f=Array.from(document.querySelectorAll(" + LangFaceSel + @")).filter(vis).find(e=>{ const t=(e.textContent||'').trim(); return t.length<40&&names.some(n=>t===n||t.includes(n)); });
            if(!f) return {ok:false}; f.scrollIntoView({block:'center'}); const r=f.getBoundingClientRect(); return {ok:true,x:r.left+r.width/2,y:r.top+r.height/2}; })()").Replace("NATIVE", JsonConvert.SerializeObject(NativeNames));
        /// <summary>Diagnostic: every visible element whose text is a native name, with tag and role, so a log shows what the option list is made of.</summary>
        private static string DiagJs() => (@"(()=>{ const names=" + "NATIVE" + @"; const vis=e=>e.getBoundingClientRect().height>0;
            return JSON.stringify(Array.from(document.querySelectorAll('*')).filter(e=>vis(e)&&names.includes((e.textContent||'').trim())&&!Array.from(e.children).some(c=>names.includes((c.textContent||'').trim())))
              .slice(0,12).map(e=>e.tagName.toLowerCase()+(e.getAttribute('role')?'[role='+e.getAttribute('role')+']':'')+':'+(e.textContent||'').trim()+' <'+((e.closest('[role]')||{getAttribute:()=>''}).getAttribute('role')||'-')+'>')); })()").Replace("NATIVE", JsonConvert.SerializeObject(NativeNames));
        private const string CurrentLinksJs = "(()=>({ path:location.pathname, dm:(document.querySelector('a[href^=\"/channels/@me/\"]')||{}).getAttribute?.('href')||null, ch:(document.querySelector('a[href^=\"/channels/\"]:not([href^=\"/channels/@me\"])')||{}).getAttribute?.('href')||null }))()";

        private sealed class Dump
        {
            public string lang { get; set; } public List<Btn> buttons { get; set; } = new List<Btn>(); public List<Row> rows { get; set; } = new List<Row>(); public List<St> statuses { get; set; } = new List<St>();
            public List<Guild> guilds { get; set; } = new List<Guild>(); public List<string> switches { get; set; } = new List<string>();
        }
        private sealed class Guild { public string name { get; set; } public List<string> labels { get; set; } = new List<string>(); }
        private sealed class Btn { public string sig { get; set; } public string label { get; set; } public string role { get; set; } }
        private sealed class Row { public string sig { get; set; } public string label { get; set; } public string name { get; set; } public string id { get; set; } }
        private sealed class St { public string status { get; set; } public string label { get; set; } }
        private sealed class Pt { public bool ok { get; set; } public double x { get; set; } public double y { get; set; } public List<string> labels { get; set; } }
        private sealed class Tab { public int i { get; set; } public double x { get; set; } public double y { get; set; } public string label { get; set; } public string id { get; set; } }
        private sealed class Anchor { public string key { get; set; } public string label { get; set; } }

        // ---- UI terms: English anchor → position, fixed in the English pass, read per language ----
        // (key, English text as Discord shows it). Used only to find the position once; never matched at runtime.
        private static readonly (string key, string english)[] FriendsTabTerms = { ("friendsOnline", "Online"), ("friendsAll", "All"), ("friendsPending", "Pending"), ("friendsBlocked", "Blocked"), ("addFriend", "Add Friend") };
        private static readonly (string key, string english)[] FriendsLinkTerms = { ("friends", "Friends") };
        private static readonly (string key, string english)[] DmSidebarTerms = { ("directMessages", "Direct Messages") };
        private static readonly (string key, string english)[] FriendRowTerms = { ("message", "Message") };   // labels carry the friend's name; the script strips it. "Open conversation with <name>" keeps a language-specific preposition after stripping, so it is not a usable term.
        private static readonly (string key, string english)[] ChannelMenuTerms = { ("markAsRead", "Mark As Read") };
        private static readonly (string key, string english)[] DmMenuTerms = { ("call", "Start a Call"), ("markAsRead", "Mark As Read") };   // DM row context menu
        private readonly Dictionary<string, int> _termIndex = new Dictionary<string, int>();
        /// <summary>Channel row id → kind, from the English pass's "(kind)" suffix (LearnChannelKinds); every pass reads the same rows' suffixes. Kinds without a learned icon get their words this way.</summary>
        private readonly Dictionary<string, string> _rowKinds = new Dictionary<string, string>();

        /// <summary>
        /// Run the whole cycle. Preconditions: logged in; one DM conversation and one server text channel visited in this
        /// session (their hrefs are read from the sidebar); the newest message in the DM is yours (edit icon).
        /// </summary>
        /// <param name="callDm">`/channels/@me/&lt;dm&gt;`: the pass's DM, and the call step calls in it, muted and deafened first (Disconnect, Share,
        /// Camera from the call bar); it rings the other side. Null skips the call.</param>
        /// <param name="kindsGuilds">Servers (ids, comma-separated) whose sidebars are read (nothing joined or opened) for more "(kind)" words; null skips it.</param>
        public async Task<List<Pack>> GenerateAllAsync(string outDir, IEnumerable<string> onlyNatives = null, string callDm = null, string kindsGuilds = null)
        {
            Directory.CreateDirectory(outDir);
            var packs = new List<Pack>();
            var sel = _reader.Selectors;
            _termIndex.Clear(); _rowKinds.Clear();
            if (callDm != null && _actions == null) { Log?.Invoke("call step needs DiscordActions: skipped"); callDm = null; }

            // remember where we are, and a DM + a server channel to visit per language
            var links = JsonConvert.DeserializeObject<Dictionary<string, string>>(await _host.EvalAsync(CurrentLinksJs)) ?? new Dictionary<string, string>();
            string dmHref, chHref;
            links.TryGetValue("dm", out dmHref); links.TryGetValue("ch", out chHref);
            if (callDm != null) dmHref = callDm;   // the DM whose newest message is ours (edit/delete icons) and the only one we call in
            var kinds = (kindsGuilds ?? "").Split(new[] { ',' }, StringSplitOptions.RemoveEmptyEntries);
            if (chHref == null && kinds.Length > 0) chHref = await FirstChannelOfAsync(kinds[0]);
            // Only links in the current sidebar are visible: on Home there is no channel link, on a server no DM link. Fetch the missing one.
            if (chHref == null)
            {
                var guild = (await _host.EvalAsync(Scripts.F("const g=q(S.GuildItems).find(e=>!/___home$/.test(e.getAttribute('data-list-item-id')||'')); return g?g.getAttribute('data-list-item-id').replace('guildsnav___',''):'';"))).Trim('"');
                var gc = string.IsNullOrEmpty(guild) ? null : JsonConvert.DeserializeObject<Pt>(await _host.EvalAsync(Scripts.CenterOf("[data-list-item-id=\"guildsnav___" + guild + "\"]")));
                if (gc != null && gc.ok)
                {
                    await _host.ClickAtAsync(gc.x, gc.y);
                    var linkJs = "(document.querySelector('a[href^=\"/channels/" + guild + "/\"]')||{}).getAttribute?.('href')||''";
                    await Wait.UntilAsync(async () => (await _host.EvalAsync(linkJs)).Trim('"') != "", 5000);   // the sidebar renders after the route change
                    chHref = (await _host.EvalAsync(linkJs)).Trim('"');
                    if (chHref == "") chHref = null;
                }
            }
            if (dmHref == null)
            {
                var hc = JsonConvert.DeserializeObject<Pt>(await _host.EvalAsync(Scripts.CenterOf(_reader.Selectors.HomeButton)));
                if (hc != null && hc.ok)
                {
                    await _host.ClickAtAsync(hc.x, hc.y); await Wait.UntilAsync(async () => await _host.EvalAsync("!!document.querySelector('a[href^=\"/channels/@me/\"]')") == "true", 3000);
                    dmHref = (await _host.EvalAsync("(document.querySelector('a[href^=\"/channels/@me/\"]')||{}).getAttribute?.('href')||''")).Trim('"');
                    if (dmHref == "") dmHref = null;
                }
            }
            Log?.Invoke($"dm={dmHref} channel={chHref}");
            if (dmHref == null) Log?.Invoke("no DM found: DM-side labels (call, reply, edit, delete) stay empty");
            if (chHref == null) Log?.Invoke("no server channel found: channel-side labels (pins, member list, Mark As Read) stay empty");

            var originalLang = await _reader.GetPageLanguageAsync();
            var originalNative = await DetectNativeAsync();
            // An aborted run leaves the account in some other language; the marker remembers the real original until a restore succeeds.
            var restoreFile = Path.Combine(outDir, ".restore-language");
            if (File.Exists(restoreFile))
            {
                var prev = File.ReadAllText(restoreFile).Trim();
                if (NativeNames.Contains(prev)) { Log?.Invoke($"previous run did not restore the language: restoring to {prev} at the end"); originalNative = prev; }
            }
            else if (originalNative != null) File.WriteAllText(restoreFile, originalNative);
            var changed = false;

            // English first: it fixes the positions of the UI terms for every other language.
            var natives = (onlyNatives ?? NativeNames).ToList();
            if (natives.Contains(EnglishUs)) natives = new[] { EnglishUs }.Concat(natives.Where(n => n != EnglishUs)).ToList();
            else Log?.Invoke("English, US not in the list: UI terms (Terms) are skipped, packs get Actions/ChannelKinds/Statuses only");

            foreach (var native in natives)
            {
                try
                {
                    if (native != "__current__")
                    {
                        var wasLocale = await _reader.GetPageLanguageAsync();
                        if (!await SelectLanguageAsync(native)) { Log?.Invoke("could not open the language panel or select " + native + "; aborting"); break; }
                        changed = true;
                        await Wait.UntilAsync(async () => await _reader.GetPageLanguageAsync() != wasLocale, 5000);   // the page re-renders in the new language
                        await _host.RenderedAsync();
                    }
                    var pack = new Pack { NativeName = native == "__current__" ? (originalNative ?? "current") : native, Locale = await _reader.GetPageLanguageAsync() };
                    Log?.Invoke($"=== {native} ({pack.Locale})");

                    await DumpScreenAsync(pack, sel, dmHref, hover: true);     // DM header (call buttons) + message toolbar + user panel
                    await DumpScreenAsync(pack, sel, chHref, hover: true);     // channel header (pins, member list) + channel rows + statuses
                    await DumpMemberListToggleAsync(pack, sel);                // the member list button's other label (Show/Hide)
                    foreach (var g in kinds) await DumpServerRowsAsync(pack, sel, g);   // "(voice channel)" and other kinds, read only
                    if (callDm != null) await DumpCallAsync(pack, callDm);     // the call bar's camera / share / disconnect
                    await DumpRowMenuAsync(pack, chHref, "channelMenu", ChannelMenuTerms);   // Mark As Read
                    await DumpRowMenuAsync(pack, dmHref, "dmMenu", DmMenuTerms);            // Call (one word; the header button says "Start Voice Call")
                    await DumpFriendsAsync(pack, sel);                         // tabs, sidebar link, DM-list header, row buttons, createDm icon
                    await DumpSettingsAsync(pack);                             // Voice & Video + Language & Time fields, all rows
                    packs.Add(pack);
                    File.WriteAllText(Path.Combine(outDir, "labels." + (pack.Locale ?? native) + ".json"), JsonConvert.SerializeObject(pack, Formatting.Indented));
                    Log?.Invoke($"    {pack.Actions.Count} actions, {pack.Terms.Count} terms, {pack.SettingsFields.Count} settings fields, {pack.SettingsRows.Count} settings rows");
                }
                catch (Exception ex) { Log?.Invoke(native + ": " + ex.Message); }
            }

            // restore the user's language (only if we changed it)
            if (changed)
            {
                if (originalNative == null) Log?.Invoke("could not restore language automatically (original native name unknown: " + originalLang + ")");
                else if (await SelectLanguageAsync(originalNative)) { try { File.Delete(restoreFile); } catch { } Log?.Invoke("language restored to " + originalNative); }
                else Log?.Invoke("could not restore " + originalNative + "; the next run will retry (marker kept)");
                await _host.PressEscapeAsync();
            }

            File.WriteAllText(Path.Combine(outDir, "labels.all.json"), JsonConvert.SerializeObject(packs, Formatting.Indented));
            Log?.Invoke($"wrote {packs.Count} packs to {outDir}");
            return packs;
        }

        /// <summary>The first channel link of a server's sidebar (server icon pressed, links waited for); null when none renders.</summary>
        private async Task<string> FirstChannelOfAsync(string guild)
        {
            var c = JsonConvert.DeserializeObject<Pt>(await _host.EvalAsync(Scripts.CenterOf("[data-list-item-id=\"guildsnav___" + guild + "\"]")));
            if (c == null || !c.ok) return null;
            await _host.ClickAtAsync(c.x, c.y);
            var js = "(document.querySelector('a[href^=\"/channels/" + guild + "/\"]')||{}).getAttribute?.('href')||''";
            await Wait.UntilAsync(async () => (await _host.EvalAsync(js)).Trim('"') != "", 5000);
            var h = (await _host.EvalAsync(js)).Trim('"');
            return h == "" ? null : h;
        }

        private string ListJs => LangListJs.Replace("NATIVE", JsonConvert.SerializeObject(NativeNames));

        /// <summary>The native name the language panel currently shows (the checked radio, or the dropdown face).</summary>
        private async Task<string> DetectNativeAsync()
        {
            if (!await OpenLanguagePanelAsync()) return null;
            var shown = JsonConvert.DeserializeObject<List<string>>(await _host.EvalAsync(ListJs)) ?? new List<string>();
            await SettingsNav.CloseAsync(_host);
            return NativeNames.OrderByDescending(n => n.Length).FirstOrDefault(n => shown.Any(s => s == n || s.Contains(n)));
        }

        /// <summary>Open User Settings (gear) and the Language &amp; Time panel by row id; falls back to scanning rows by text. False closes settings again.</summary>
        private async Task<bool> OpenLanguagePanelAsync()
        {
            if (!await SettingsNav.OpenAsync(_host, Log)) return false;
            if (await SettingsNav.ClickRowAsync(_host, SettingsNav.LanguageRow) && await Wait.UntilAsync(async () => (await _host.EvalAsync(ListJs)).Length > 4, 3000)) return true;
            Log?.Invoke("settings row " + SettingsNav.LanguageRow + " not found or without the language list; scanning rows");
            var tabs = JsonConvert.DeserializeObject<List<Tab>>(await _host.EvalAsync(Scripts.SettingsTabs())) ?? new List<Tab>();
            var dialogs = int.Parse(await _host.EvalAsync(Scripts.DialogCount()));
            foreach (var t in tabs)
            {
                if (t.id == SettingsNav.LogoutRow || string.IsNullOrWhiteSpace(t.label)) continue;
                if (!await SettingsNav.ClickTabAsync(_host, t.label)) continue;
                await _host.RenderedAsync(2000);
                if (int.Parse(await _host.EvalAsync(Scripts.DialogCount())) > dialogs)
                { await _host.PressEscapeAsync(); await Wait.UntilAsync(async () => int.Parse(await _host.EvalAsync(Scripts.DialogCount())) <= dialogs, 1500); continue; }   // nested confirm: back out
                if ((await _host.EvalAsync(ListJs)).Length > 4) { Log?.Invoke($"language panel = row '{t.label}' ({t.id})"); return true; }
            }
            await SettingsNav.CloseAsync(_host);
            return false;
        }

        private async Task<bool> SelectLanguageAsync(string native)
        {
            if (!await OpenLanguagePanelAsync()) return false;
            var pt = JsonConvert.DeserializeObject<Pt>(await _host.EvalAsync(ClickLangJs(native)));
            if (pt == null || !pt.ok)
            {
                // dropdown: open it. The option list is virtualized (about a dozen rendered around the current language), so type the
                // name into the combobox to filter, and failing that page the listbox from the top until the option renders.
                var face = JsonConvert.DeserializeObject<Pt>(await _host.EvalAsync(FaceJs()));
                if (face != null && face.ok)
                {
                    await _host.ClickAtAsync(face.x, face.y); await Wait.UntilAsync(async () => (await _host.EvalAsync(Scripts.ListboxOptions())).Length > 2, 2000);   // "[]" = no list yet
                    // the combobox input holds the current language's label (and anything typed earlier), which filters the list; clear it
                    if (await _host.EvalAsync(Scripts.F("const i=q('input[role=\"combobox\"]').find(vis); return !!(i&&i.value);")) == "true")
                    { await _host.PressCtrlAAsync(); await _host.PressKeyAsync("Backspace", "Backspace", 8); await _host.RenderedAsync(1500, 150); }   // the list re-filters
                    pt = JsonConvert.DeserializeObject<Pt>(await _host.EvalAsync(ClickLangJs(native)));
                    // The list opens centerd on the current language and renders only a window of options. Scroll the edge option into
                    // view (the browser picks the right scroller) until the edge stops changing: upward first (English is near the top),
                    // then downward (हिन्दी … 한국어 are at the end). Typing into the combobox is not an option: it filters on the
                    // current-language labels, not the native names, and leaves text behind.
                    foreach (var up in new[] { true, false })
                    {
                        string lastEdge = null;
                        for (var i = 0; (pt == null || !pt.ok) && i < 40; i++)
                        {
                            var edge = await _host.EvalAsync(Scripts.F("const o=q('[role=\"listbox\"] [role=\"option\"]').filter(vis); if(!o.length) return 'none'; const e=" + (up ? "o[0]" : "o[o.length-1]") + "; const k=txt(e).slice(0,60); e.scrollIntoView({block:" + (up ? "'end'" : "'start'") + "}); return k;"));
                            await _host.RenderedAsync(1500, 100);   // the virtualized list renders the scrolled-to options
                            pt = JsonConvert.DeserializeObject<Pt>(await _host.EvalAsync(ClickLangJs(native)));
                            if (edge == "\"none\"" || edge == lastEdge) break;
                            lastEdge = edge;
                        }
                    }
                }
                else Log?.Invoke("language panel: no dropdown face showing a native name");
            }
            if (pt == null || !pt.ok)
            {
                Log?.Invoke("native name not in list: " + native + " — rendered options: " + (await _host.EvalAsync(Scripts.F("return q('[role=\"listbox\"] [role=\"option\"]').filter(vis).map(e=>txt(e).slice(0,30)).join(' | ');"))).Trim('"') + " — native-name elements: " + JsonConvert.DeserializeObject<string>(await _host.EvalAsync(DiagJs())));
                await _host.PressEscapeAsync(); await SettingsNav.CloseAsync(_host);
                return false;                                              // abort: a pack dumped now would carry the wrong language
            }
            await _host.ClickAtAsync(pt.x, pt.y);
            await SettingsNav.CloseVerifiedAsync(_host);
            return true;
        }
    }
}

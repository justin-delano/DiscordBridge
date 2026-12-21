using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Newtonsoft.Json;

namespace DiscordBridge
{
    /// <summary>Reads from the web session. Lists are paged; messages merge by snowflake id; the poll is one script call.</summary>
    public sealed class DiscordReader
    {
        private readonly DiscordHost _host;
        private readonly ReadCache _reads = new ReadCache();
        private Selectors _selectors;
        public Selectors Selectors
        {
            get { return _selectors; }
            set { _selectors = value ?? Selectors.Default(); var _ = _host.PushSelectorsAsync(_selectors); }
        }
        public event Action<string> Log;

        public int StepDelayMs { get; set; } = 150;
        public int StepsPerPage { get; set; } = 2;
        public int OlderMessagesDelayMs { get; set; } = 1200;
        /// <summary>Upper bound on messages kept per conversation (oldest dropped). Themes page back with OlderMessagesAsync anyway.</summary>
        public int MaxMessagesKept { get; set; } = 600;

        public DiscordReader(DiscordHost host, Selectors selectors = null)
        {
            _host = host;
            Selectors = selectors ?? Selectors.Default();
        }

        /// <summary>Re-push selectors into the page (call once after InitializeAsync, and after RecreateAsync).</summary>
        public Task SyncSelectorsAsync() => _host.PushSelectorsAsync(_selectors);

        private async Task<T> Read<T>(string key, string js, bool force)
        {
            var version = _host.ReadVersion;
            var json = await _reads.Read(version, key, () => _host.EvalAsync(js), force);
            if (version != _host.ReadVersion) throw new OperationCanceledException("web-session-changed");
            if (string.IsNullOrEmpty(json) || json == "null") return default(T);
            return JsonConvert.DeserializeObject<T>(json);
        }

        // ---------- session ----------
        public Task<bool> IsLoggedInAsync(bool force = false) => Read<bool>("login", Scripts.IsLoggedIn(), force);
        public async Task<string> GetPageLanguageAsync() => (await _host.EvalAsync(Scripts.PageLanguage())).Trim('"');
        public async Task<bool> IsHomeAsync() => await _host.EvalAsync(Scripts.IsHome()) == "true";
        public async Task<bool> IsFriendsPageAsync() => await _host.EvalAsync(Scripts.IsFriendsPage()) == "true";
        public async Task<List<ServerInfo>> GetServersAsync(bool force = false) => await Read<List<ServerInfo>>("servers", Scripts.Servers(), force) ?? new List<ServerInfo>();

        // ---------- in-view reads (cheap; never scroll) ----------
        public async Task<List<DmInfo>> GetDmsAsync(bool force = false) => await Read<List<DmInfo>>("dms", Scripts.Dms(), force) ?? new List<DmInfo>();
        public async Task<List<ChannelInfo>> GetChannelsAsync(string guildId, bool force = false) => await Read<List<ChannelInfo>>("channels:" + guildId, Scripts.Channels(guildId), force) ?? new List<ChannelInfo>();
        public async Task<List<MemberInfo>> GetMembersAsync(bool force = false) => await Read<List<MemberInfo>>("members", Scripts.Members(), force) ?? new List<MemberInfo>();
        public async Task<List<FriendInfo>> GetFriendsInViewAsync() => await Read<List<FriendInfo>>("friends", Scripts.Friends(), true) ?? new List<FriendInfo>();
        public async Task<List<MessageInfo>> GetMessagesAsync(bool force = false) => await Read<List<MessageInfo>>("messages", Scripts.Messages(), force) ?? new List<MessageInfo>();
        public async Task<ComposerState> GetComposerStateAsync(bool force = false) => await Read<ComposerState>("composer", Scripts.ComposerState(), force) ?? new ComposerState { Reason = "no-composer" };
        public async Task<VoiceState> GetVoiceAsync(bool force = false) => await Read<VoiceState>("voice", Scripts.Voice(), force) ?? new VoiceState();

        /// <summary>ONE round trip for the light poll. Pass the newest message id you already have to get only newer ones.</summary>
        public async Task<PollResult> PollAsync(string lastMessageId, string openGuildId)
        {
            var json = await _host.EvalAsync(Scripts.PollSnapshot(lastMessageId, openGuildId));
            return (string.IsNullOrEmpty(json) || json == "null") ? new PollResult() : JsonConvert.DeserializeObject<PollResult>(json);
        }

        /// <summary>
        /// A dialog of Discord's own over the off-screen page swallows every press unseen. Seen live: the terms update (`[role=dialog]` over a
        /// `scrim_`, one `primary_` button; a server channel renders no rows under it, a DM does), then promo popovers (`popover_` /
        /// `popoverContentWithGradient_`, role=dialog, a Close button). Read here, told to the user by the view-model (`WebBlocked`); its
        /// buttons are never pressed for them (the terms dialog is the user's agreement).
        /// TODO (owner decides: an ungestured key): one Escape before the warning would close promos and accept nothing.
        /// </summary>
        public async Task<WebCover> CoverAsync()
        {
            var json = await _host.EvalAsync(Scripts.Cover());
            return (string.IsNullOrEmpty(json) || json == "null" ? null : JsonConvert.DeserializeObject<WebCover>(json)) ?? new WebCover();
        }

        /// <summary>Cheap probe of the selectors everything depends on. Problems are human-readable.</summary>
        public async Task<HealthInfo> HealthAsync()
        {
            var h = JsonConvert.DeserializeObject<HealthInfo>(await _host.EvalAsync(Scripts.Health())) ?? new HealthInfo();
            if (!h.LoggedIn) h.Problems.Add(h.Path.StartsWith("/login") ? "logged out (open the Discord panel to log in)" : "login marker not found");
            else
            {
                if (h.Guilds == 0) h.Problems.Add("no server rows (GuildItems selector)");
                if (h.UserPanel == 0) h.Problems.Add("user panel not found (UserPanel selector)");
                if (!h.MuteIcon) h.Problems.Add(Selectors.MissingIcons().Contains("mute") ? "mute icon not learned" : "mute icon not matching (Discord icon changed? re-learn)");
                if (h.Path.Contains("/channels/") && !h.Path.EndsWith("/@me") && h.Composer == 0 && h.Messages == 0) h.Problems.Add("conversation open but no messages/composer found (selectors)");
            }
            return h;
        }

        // ---------- paged lists ----------
        public sealed class ListPager<T>
        {
            internal Func<double, string> StepJs; internal Func<T, string> Key; internal string Name;
            /// <summary>How long the bottom may take to grow (server-fetched lists); 0 = the list is complete once rendered.</summary>
            internal int GrowWaitMs;
            public double Position { get; internal set; }
            public bool Done { get; internal set; }
            public int Pages { get; internal set; }
            public bool Canceled { get; set; }
            public HashSet<string> Seen { get; } = new HashSet<string>();
            public List<T> All { get; } = new List<T>();
            public List<T> Window { get; } = new List<T>();
            public bool AtTop { get; internal set; }
            public bool AtEnd { get; internal set; }
        }

        public ListPager<DmInfo> NewDmPager() => new ListPager<DmInfo> { StepJs = top => Scripts.DmsStep(Selectors, top), Key = d => d.Id, Name = "dms" };
        public ListPager<ChannelInfo> NewChannelPager(string g) => new ListPager<ChannelInfo> { StepJs = top => Scripts.ChannelsStep(Selectors, g, top), Key = c => c.Id, Name = "channels" };
        public ListPager<MemberInfo> NewMemberPager() => new ListPager<MemberInfo> { StepJs = top => Scripts.MembersStep(Selectors, top), Key = m => m.Id ?? m.Label, Name = "members", GrowWaitMs = 1500 };
        public ListPager<FriendInfo> NewFriendPager() => new ListPager<FriendInfo> { StepJs = top => Scripts.FriendsStep(Selectors, top), Key = f => f.Id, Name = "friends" };
        public ListPager<PostInfo> NewPostPager(string g, string c) => new ListPager<PostInfo> { StepJs = top => Scripts.PostsStep(Selectors, g, c, top), Key = p => p.Id, Name = "posts", GrowWaitMs = 2500 };

        private sealed class StepResult<T>
        {
            [JsonProperty("items")] public List<T> Items { get; set; } = new List<T>();
            [JsonProperty("top")] public double Top { get; set; }
            [JsonProperty("max")] public double Max { get; set; }
            [JsonProperty("step")] public double Step { get; set; }
            [JsonProperty("found")] public bool Found { get; set; }
            [JsonProperty("ready")] public bool Ready { get; set; }
            [JsonProperty("scroller")] public string Scroller { get; set; }
            [JsonProperty("anchor")] public string Anchor { get; set; }
        }

        private async Task<StepResult<T>> StepAsync<T>(ListPager<T> p, double scrollTo)
        {
            Func<Task<StepResult<T>>> read = async () => JsonConvert.DeserializeObject<StepResult<T>>(await _host.EvalAsync(p.StepJs(-1))) ?? new StepResult<T>();
            if (scrollTo < 0) return await read();
            await _host.EvalAsync(p.StepJs(scrollTo));
            // the scroll rendered its rows: the read unchanged for 150 ms (React renders in parts), read continuously; StepDelayMs is the cap
            StepResult<T> r = null;
            await Wait.SteadyAsync(async () => { r = await read(); return r.Items.Count + "|" + r.Top + "|" + r.Max + "|" + JsonConvert.SerializeObject(r.Items.LastOrDefault()); },
                Math.Max(StepDelayMs, 600), 150);
            return r ?? await read();
        }

        /// <summary>One page (~StepsPerPage viewports from the cursor); returns only unseen rows; sets Done at the end.</summary>
        public async Task<List<T>> NextPageAsync<T>(ListPager<T> p)
        {
            var fresh = new List<T>();
            p.Window.Clear(); p.AtTop = p.AtEnd = false;
            if (p.Done || p.Canceled) return fresh;
            var windowAt = new Dictionary<string, int>();
            Action<IEnumerable<T>> merge = items =>
            {
                foreach (var i in items)
                {
                    var k = p.Key(i) ?? "";
                    if (windowAt.TryGetValue(k, out var at)) p.Window[at] = i; else { windowAt[k] = p.Window.Count; p.Window.Add(i); }
                    if (p.Seen.Add(k)) { p.All.Add(i); fresh.Add(i); }
                }
            };

            var r = await StepAsync(p, p.Pages == 0 ? 0 : p.Position);
            p.AtTop = r.Ready && r.Top <= 1;
            merge(r.Items);
            if (!r.Found || r.Max <= 1) { p.AtEnd = r.Ready; p.Done = true; p.Pages++; Log?.Invoke($"{p.Name}: {(r.Found ? "fits in view" : "no scroller")} anchor={r.Anchor} scroller={r.Scroller}, {p.All.Count} rows"); return fresh; }

            for (var i = 0; i < StepsPerPage && !p.Canceled; i++)
            {
                if (r.Top >= r.Max - 1) { r = await GrowAsync(p, r); merge(r.Items); if (r.Top >= r.Max - 1) { p.Done = true; break; } }
                p.Position = r.Top + Math.Max(40, r.Step * 0.8);
                r = await StepAsync(p, p.Position);
                merge(r.Items);
            }
            p.Position = r.Top;
            if (!p.Done && r.Top >= r.Max - 1) { r = await GrowAsync(p, r); merge(r.Items); if (r.Top >= r.Max - 1) p.Done = true; }
            p.Pages++;
            p.AtEnd = !p.Canceled && r.Ready && r.Top >= r.Max - 1;
            Log?.Invoke($"{p.Name}: page {p.Pages} +{fresh.Count} (total {p.All.Count}) top={r.Top:0}/{r.Max:0} scroller={r.Scroller}{(p.Done ? " done" : "")}");
            return fresh;
        }

        /// <summary>
        /// At the bottom, lists that fetch from the server (forum posts: 8 posts, then "done" at 1376/1376 px; members) grow a moment
        /// after the scroll: re-read up to the pager's GrowWaitMs for a taller scroller before calling the list done.
        /// </summary>
        private async Task<StepResult<T>> GrowAsync<T>(ListPager<T> p, StepResult<T> at)
        {
            StepResult<T> grown = null;
            await Wait.UntilAsync(async () => p.Canceled || (grown = await StepAsync(p, -1)).Max > at.Max + 1, p.GrowWaitMs);
            return grown != null && grown.Max > at.Max + 1 ? grown : at;
        }

        public async Task<List<T>> GetPagesAsync<T>(ListPager<T> p, int maxPages)
        {
            for (var i = 0; i < maxPages && !p.Done && !p.Canceled; i++) await NextPageAsync(p);
            return p.All;
        }

        public Task<List<DmInfo>> GetAllDmsAsync(int maxPages = 10) => GetPagesAsync(NewDmPager(), maxPages);
        public Task<List<ChannelInfo>> GetAllChannelsAsync(string g, int maxPages = 10) => GetPagesAsync(NewChannelPager(g), maxPages);
        /// <summary>The sidebar's rendered channel rows, read where it is scrolled (one script, no step).</summary>
        public async Task<List<ChannelInfo>> RenderedChannelsAsync(string g) => (await StepAsync(NewChannelPager(g), -1)).Items;

        public async Task<List<MemberInfo>> GetAllMembersAsync(int maxPages = 3, bool autoShow = true)
        {
            var opened = autoShow && await EnsureMemberListAsync(true);
            var p = NewMemberPager();
            await GetPagesAsync(p, maxPages);
            if (p.All.Count == 0) Log?.Invoke("members diag: " + await _host.EvalAsync(Scripts.MembersDiag()));
            if (opened) await EnsureMemberListAsync(false);
            return p.All;
        }

        public async Task<bool> MemberListShownAsync() => await _host.EvalAsync("!!document.querySelector(" + JsonConvert.SerializeObject(Selectors.MembersRoot) + ")") == "true";
        public async Task<bool> EnsureMemberListAsync(bool show)
        {
            var present = await MemberListShownAsync();
            if (present == show) return false;
            if (show && await _host.EvalAsync("location.pathname.startsWith('/channels/@me/')") == "true" && await _host.EvalAsync(Scripts.IconPresent("memberList")) != "true") return false;
            var c = ParseCenter(await _host.EvalAsync(Scripts.CenterOfIcon("memberList")));
            if (c == null) { Log?.Invoke("memberList icon not learned/visible"); return false; }
            await _host.ClickAtAsync(c.Item1, c.Item2);
            await Wait.UntilAsync(async () => await MemberListShownAsync() == show, 1500);
            Log?.Invoke(show ? "members: opened the list" : "members: collapsed the list again");
            return true;
        }

        private static Tuple<double, double> ParseCenter(string json)
        {
            var c = JsonConvert.DeserializeObject<Dictionary<string, object>>(json);
            object ok;
            if (c == null || !c.TryGetValue("ok", out ok) || !(ok is bool) || !(bool)ok) return null;
            return Tuple.Create(Convert.ToDouble(c["x"]), Convert.ToDouble(c["y"]));
        }

        public Task<string> MembersDiagAsync() => _host.EvalAsync(Scripts.MembersDiag());

        // ---------- messages ----------
        public MessagePager NewMessagePager() => new MessagePager(MaxMessagesKept);

        public async Task<List<MessageInfo>> ReadMessagesAsync(MessagePager p) => p.Merge(await GetMessagesAsync(true));

        /// <summary>One older page (~50): scroll to top, wait, merge, then scroll back to the newest so polling keeps working.</summary>
        public async Task<List<MessageInfo>> OlderMessagesAsync(MessagePager p)
        {
            if (p.Exhausted) return new List<MessageInfo>();
            var before = await _host.EvalAsync(Scripts.MessagesKey());
            var up = await _host.EvalAsync(Scripts.ScrollChatToTop());
            // the older page rendered (the rendered rows changed), OlderMessagesDelayMs as the cap (nothing changes at the start of history)
            await Wait.UntilAsync(async () => await _host.EvalAsync(Scripts.MessagesKey()) != before, Math.Max(OlderMessagesDelayMs, 2500));
            var fresh = p.Merge(await GetMessagesAsync(true));
            p.EmptyPasses = fresh.Count == 0 ? p.EmptyPasses + 1 : 0;
            if (p.EmptyPasses >= 2) p.Exhausted = true;
            var top = await _host.EvalAsync(Scripts.MessagesKey());
            var down = await _host.EvalAsync(Scripts.ScrollChatToBottom());
            await Wait.UntilAsync(async () => await _host.EvalAsync(Scripts.MessagesKey()) != top, 1500);   // the newest rows back (the poll after the command reads them)
            Log?.Invoke($"messages: older +{fresh.Count} (total {p.All.Count}){(p.Exhausted ? " — start of history" : "")} up={up} down={down}");
            return fresh;
        }

        public Task<string> ScrollToPresentAsync() => _host.EvalAsync(Scripts.ScrollChatToBottom());

        public async Task<bool> PinsOpenAsync() => await _host.EvalAsync(Scripts.PinsOpen()) == "true";
        public async Task<List<MessageInfo>> GetPinnedAsync()
        {
            var json = await _host.EvalAsync(Scripts.PinnedMessages());
            if (string.IsNullOrEmpty(json) || json == "null") { Log?.Invoke("pins: popout not found (PinsPopout selector)"); return null; }
            return JsonConvert.DeserializeObject<List<MessageInfo>>(json) ?? new List<MessageInfo>();
        }

        /// <summary>Hover the newest rendered message (optionally with Shift, which reveals Delete) so its toolbar exists — used before LEARN.</summary>
        public async Task<bool> HoverLastMessageAsync(bool shift = false)
        {
            var msgs = await GetMessagesAsync(true); if (msgs.Count == 0) return false;
            var c = ParseCenter(await _host.EvalAsync(Scripts.CenterOfMessage(msgs[msgs.Count - 1].Id)));
            if (c == null) return false;
            await _host.HoverAtAsync(c.Item1, c.Item2, shift ? 8 : 0);
            var id = msgs[msgs.Count - 1].Id;
            async Task<int> Bar() { int.TryParse(await _host.EvalAsync(Scripts.HoverBarCount(id)), out var n); return n; }
            return await Wait.UntilAsync(async () => await Bar() > 0, 1500) && await Wait.SteadyAsync(Bar, 1000, 100);   // Shift re-renders the set
        }

        // ---------- learning / diagnostics ----------
        public async Task<bool?> GetIconStateAsync(string action)
        {
            var r = await _host.EvalAsync(Scripts.IconState(action));
            return r == "true" ? true : r == "false" ? (bool?)false : null;
        }

        public async Task<List<LearnResult>> LearnIconsAsync()
        {
            var results = await Read<List<LearnResult>>("learn", Scripts.LearnIcons(), true) ?? new List<LearnResult>();
            foreach (var r in results) if (r.Found) Selectors.AddIcon(r.Action, r.Signature, r.Color, r.State);
            await SyncSelectorsAsync();
            Log?.Invoke($"learned {results.Count(r => r.Found)}/{results.Count} buttons; missing: {string.Join(", ", Selectors.MissingIcons())}");
            var collisions = string.Join(", ", Selectors.IconCollisions());
            if (collisions.Length > 0) Log?.Invoke("note: shared signatures (resolved by color at runtime): " + collisions);
            return results;
        }

        public async Task<List<ChannelKindLearn>> LearnChannelKindsAsync()
        {
            var r = await Read<List<ChannelKindLearn>>("learnKinds", Scripts.LearnChannelKinds(), true) ?? new List<ChannelKindLearn>();
            foreach (var k in r) Selectors.AddChannelIcon(k.Kind, k.Signature);
            await SyncSelectorsAsync();
            Log?.Invoke($"learned channel kinds from {r.Count} rows: " + string.Join(", ", Selectors.ChannelIcons.Where(kv => kv.Value.Count > 0).Select(kv => kv.Key + "×" + kv.Value.Count)));
            return r;
        }

        public async Task<List<ControlDump>> DumpControlsAsync() => await Read<List<ControlDump>>("controls", Scripts.DumpControls(), true) ?? new List<ControlDump>();
        public async Task<List<LabelDump>> DumpLabelsAsync() => await Read<List<LabelDump>>("labels", Scripts.DumpLabels(), true) ?? new List<LabelDump>();
        public async Task<List<SelectorProbe>> ProbeAsync(string g) => await Read<List<SelectorProbe>>("probe", Scripts.Probe(g), true) ?? new List<SelectorProbe>();
        public Task<string> EvalRawAsync(string js) => _host.EvalAsync(js);
    }
}

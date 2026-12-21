using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Newtonsoft.Json;

namespace DiscordBridge
{
    public sealed partial class DiscordActions
    {
        private sealed class PickerHeader { public string text { get; set; } public int row { get; set; } public bool nitro { get; set; } public int cells { get; set; } public int custom { get; set; } }
        private sealed class PickerCell { public int row { get; set; } public string id { get; set; } public string name { get; set; } public bool animated { get; set; } public bool locked { get; set; } }
        private sealed class PickerToggle { public int row { get; set; } public string id { get; set; } }
        private sealed class PickerStep { public List<PickerHeader> headers { get; set; } public List<PickerCell> cells { get; set; } public List<PickerToggle> toggles { get; set; } public bool done { get; set; } public bool wait { get; set; } }

        /// <summary>
        /// Every server emoji this account sees, from Discord's own picker in the custom-status dialog (the account popout → OpenCustomStatusDialogAsync →
        /// StatusEmojiButton: there in any view, unlike a message box): the grid read from the top one viewport at a time (Scripts.EmojiPickerStep),
        /// a cell's server = the header whose first row is the nearest at or above it, `Usable` = not `lockedEmoji_` — in a status that means Nitro.
        /// Without Nitro a server section shows three rows, the last cell "View all server emoji"; expanded, "View less emoji" follows every
        /// emoji (row ≥ 3 of the section). A toggle within the first three rows is pressed once; Discord keeps the section expanded (never collapsed
        /// again, owner). Locked sections too (an account without Nitro: expanded 2 of 2;
        /// Discord Desktop opened its checkout there instead — a dialog opening stops the expands). Escape until the dialog is gone (nothing saved). Null when a step does not open.
        /// </summary>
        public Task<List<EmojiInfo>> ServerEmojisAsync(UserGesture g, System.IProgress<List<EmojiInfo>> report = null) => Guard.Act(g, async () =>
        {
            var total = System.Diagnostics.Stopwatch.StartNew(); long openMs = 0;
            await CloseMenusAsync();
            async Task<bool> Step(string sel, string what, string until)
            {
                if (!await ClickStillAsync(Scripts.CenterOf(sel))) { Log?.Invoke("server emojis: no " + what); return false; }
                if (await UntilJsAsync(until, 2000)) return true;
                Log?.Invoke("server emojis: " + what + " opened nothing"); return false;
            }
            // the status dialog first, as on desktop (owner): its picker lists every server's emojis, a channel's only what that channel allows;
            // the message box when it cannot open. Only the status route says who may use what (a status takes a server emoji only with Nitro)
            var status = await OpenAccountPopoutAsync(Scripts.StatusItem)
                && await OpenCustomStatusDialogAsync()
                && await Step(Scripts.StatusEmojiButton, "status emoji button", Scripts.PopoutOpen("#emoji-picker-tab-panel"));
            if (!status)
            {
                await CloseStatusAsync();
                var composer = (await CenterAsync(Scripts.CenterOf(Scripts.ComposerEmojiButton))).ok
                    && await Step(Scripts.ComposerEmojiButton, "message box emoji button", Scripts.PopoutOpen("#emoji-picker-tab-panel"));
                if (!composer) { await CloseStatusAsync(); return null; }
            }
            openMs = total.ElapsedMilliseconds;
            var steps = 0; var waits = 0; var expandClock = new System.Diagnostics.Stopwatch();
            try
            {
                var headers = new Dictionary<string, int>(); var cells = new Dictionary<string, PickerCell>();
                var seen = new HashSet<string>(); var expanded = 0; var expand = true;
                string ServerOf(int row) => headers.OrderBy(h => h.Value).LastOrDefault(h => h.Value <= row).Key;
                List<EmojiInfo> Build() => cells.Values.Select(c => new EmojiInfo
                {
                    Id = c.id, Name = c.name, Names = new List<string> { c.name }, Animated = c.animated, Server = ServerOf(c.row), Usable = status && !c.locked,
                    Category = "server:" + ServerOf(c.row), ImageUrl = Emoji.CustomUrl(c.id, c.animated),
                }).Where(e => e.Server != null).ToList();
                await _host.EvalAsync(Scripts.EmojiPickerTop());
                var waited = System.Diagnostics.Stopwatch.StartNew();
                for (var i = 0; i < 400; i++)
                {
                    var st = JsonConvert.DeserializeObject<PickerStep>(await _host.EvalAsync(Scripts.EmojiPickerStep(seen))); steps++;
                    if (st == null) return null;
                    if (st.wait)
                    {
                        if (waited.ElapsedMilliseconds > 2000) { Log?.Invoke("server emojis: the picker's rows never rendered after a scroll — stopped"); return null; }
                        i--; waits++; await Task.Delay(20); continue;
                    }
                    waited.Restart();
                    foreach (var h in st.headers) if (!headers.ContainsKey(h.text)) headers[h.text] = h.row;
                    var had = cells.Count;
                    foreach (var c in st.cells) cells[c.id] = c;
                    if (report != null && cells.Count > had) report.Report(Build());
                    foreach (var t in st.toggles ?? new List<PickerToggle>())
                    {
                        if (!seen.Add(t.id)) continue;
                        var section = ServerOf(t.row);
                        // "View less" (after ≥ 3 rows): never pressed
                        if (!expand || section == null || t.row - headers[section] > 2) continue;
                        expandClock.Start(); var ok = await ExpandAsync(t); expandClock.Stop();
                        if (!ok) { expand = false; continue; }
                        expanded++;
                        // rows below the toggle moved down: what was read there belongs to other rows now (read again as the grid goes on)
                        foreach (var k in headers.Where(x => x.Value > t.row).Select(x => x.Key).ToList()) headers.Remove(k);
                        foreach (var k in cells.Where(x => x.Value.row > t.row).Select(x => x.Key).ToList()) cells.Remove(k);
                        seen.RemoveWhere(x => x != t.id);
                    }
                    if (st.done || PastServerSections(headers, st.headers.Select(h => (h.text, h.nitro, h.cells, h.custom)))) break;
                }
                var list = Build();
                Log?.Invoke($"server emojis: {list.Count} in {list.Select(e => e.Server).Distinct().Count()} servers, {expanded} expanded ({(status ? "status dialog, " + list.Count(e => e.Usable) + " usable (Nitro)" : "message box")}); [perf] open {openMs} read {total.ElapsedMilliseconds - openMs} ms: {steps} steps, {waits} render waits, expand {expandClock.ElapsedMilliseconds}");
                return list;
            }
            finally { var c = total.ElapsedMilliseconds; await CloseStatusAsync(); Log?.Invoke($"[perf] web emojis {total.ElapsedMilliseconds} ms: close {total.ElapsedMilliseconds - c}"); }
        });

        /// <summary>
        /// Past the servers: a section below the first whose header has no Nitro class (server headers carry `activeNitroHeader_` /
        /// `inactiveNitroHeader_`, with Nitro or without) and whose rendered cells hold no server emoji (People, Nature, …: the rest of the grid
        /// is standard emojis). By each header's first row (`firstRows`): the section being scrolled through stays pinned at the top.
        /// </summary>
        internal static bool PastServerSections(IDictionary<string, int> firstRows, IEnumerable<(string text, bool nitro, int cells, int custom)> shown)
        {
            if (firstRows.Count == 0) return false;
            var first = firstRows.Values.Min();
            return shown.Any(h => firstRows.TryGetValue(h.text, out var row) && row > first && !h.nitro && h.cells > 0 && h.custom == 0);
        }

        /// <summary>
        /// Presses a section's "View all" cell; done once the cell holds an emoji. False (stop expanding) when it does not, or when a dialog
        /// opened besides the picker's own (Discord's Nitro offer: closed with one Escape). The grid ignores pointer input for a moment after
        /// it scrolled (live: a press 0.05–0.2 s after a scroll was lost, 0.3 s on worked), and the toggle shows no hover state → a free emoji
        /// cell is hovered until Discord marks it `emojiItemSelected_`, then the toggle is pressed.
        /// </summary>
        private async Task<bool> ExpandAsync(PickerToggle t)
        {
            var sel = Scripts.IdSel(t.id) + " button";
            var dialogs = await _host.EvalAsync(Scripts.DialogCount());
            var c = await StillAsync(Scripts.CenterOfUncovered(sel));
            if (!c.ok) { Log?.Invoke("server emojis: view all " + t.id + " not pressable: " + (await CenterAsync(Scripts.CenterOfUncovered(sel))).why); return false; }
            var probe = await CenterAsync(Scripts.PickerHoverTarget());
            if (!probe.ok || !await Wait.UntilAsync(async () => { await _host.HoverAtAsync(probe.x, probe.y); return await _host.EvalAsync(Scripts.PickerCellHovered(probe.label)) == "true"; }, 2000))
            { Log?.Invoke("server emojis: the grid takes no hover (" + (probe.why ?? probe.label) + ") — no more expands"); return false; }
            await _host.ClickAtAsync(c.x, c.y);
            var ok = await UntilJsAsync(Scripts.Present(sel + "[data-id]"), 2000);
            if (await _host.EvalAsync(Scripts.DialogCount()) != dialogs) { Log?.Invoke("server emojis: view all opened a dialog — closed, no more expands"); await _host.PressEscapeAsync(); return false; }
            if (!ok) Log?.Invoke("server emojis: view all " + t.id + " expanded nothing — no more expands");
            return ok;
        }

        /// <summary>The picker, then the status dialog, then the popout: one Escape per layer, each awaited (a second Escape queued with the first is lost).</summary>
        private async Task CloseStatusAsync()
        {
            foreach (var sel in new[] { "#emoji-picker-tab-panel", Scripts.CustomStatusInput })
                if (await _host.EvalAsync(Scripts.PopoutOpen(sel)) == "true") await EscapeJsAsync(Scripts.PopoutClosed(sel), "status layers", 1, 1000);
            await CloseAccountPopoutAsync();
        }
    }
}

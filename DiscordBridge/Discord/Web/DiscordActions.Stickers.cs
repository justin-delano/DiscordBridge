using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Newtonsoft.Json;

namespace DiscordBridge
{
    public sealed partial class DiscordActions
    {
        private sealed class StickerCellRead { public string id { get; set; } public string name { get; set; } public int format { get; set; } public string pack { get; set; } public string server { get; set; } public string description { get; set; } public bool sendable { get; set; } }
        private sealed class StickerStep { public List<StickerCellRead> cells { get; set; } public bool done { get; set; } public bool wait { get; set; } public int headless { get; set; } }
        private sealed class StickerFound { public bool found { get; set; } public bool sendable { get; set; } public bool done { get; set; } public bool wait { get; set; } }

        /// <summary>
        /// Every sticker of the message box's picker (Scripts.Stickers), the grid read from the top one viewport at a time, in the picker's order
        /// (server packs, then Discord's); `Usable` = sendable in the open conversation. Null when there is no message box or the picker does not open.
        /// </summary>
        public Task<List<StickerInfo>> StickersAsync(UserGesture g) => Guard.Act(g, async () =>
        {
            var total = System.Diagnostics.Stopwatch.StartNew();
            await CloseMenusAsync();
            if (!await OpenStickerPickerAsync("stickers")) return null;
            var steps = 0; var waits = 0; var headless = 0;
            try
            {
                var found = new Dictionary<string, StickerCellRead>(); var order = new List<string>();
                await _host.EvalAsync(Scripts.StickerPickerTop());
                var waited = System.Diagnostics.Stopwatch.StartNew(); var forced = 0;
                for (var i = 0; i < 400; i++)
                {
                    // rows that stay "not rendered" for 500 ms are all Discord renders there (a short pack's padding): read them and scroll on
                    var force = waited.ElapsedMilliseconds > 500;
                    var st = JsonConvert.DeserializeObject<StickerStep>(await _host.EvalAsync(Scripts.StickerPickerStep(force))); steps++;
                    if (st == null) return null;
                    if (st.wait) { i--; waits++; await Task.Delay(20); continue; }
                    if (force) forced++;
                    waited.Restart(); headless += st.headless;
                    foreach (var c in st.cells) { if (!found.ContainsKey(c.id)) order.Add(c.id); found[c.id] = c; }
                    if (st.done) break;
                }
                var list = order.Select(id => found[id]).Select(c => new StickerInfo
                {
                    Id = c.id, Name = c.name, Format = c.format, Pack = c.pack, ServerId = c.server, Description = c.description ?? "", Usable = c.sendable,
                    Url = StickerInfo.ImageOf(c.id, c.format),
                }).ToList();
                Log?.Invoke($"stickers: {list.Count} in {list.Select(s => s.Pack).Distinct().Count()} packs, {list.Count(s => !s.Usable)} not sendable here, {headless} cells read without their header, {forced} steps past a render wait; [perf] {total.ElapsedMilliseconds} ms: {steps} steps, {waits} render waits");
                return list;
            }
            finally { await CloseStickerPickerAsync(); }
        });

        /// <summary>
        /// The sticker's cell in the message box's picker (scrolled to from the top), pressed: Discord sends it at once. Refused while the box holds a
        /// draft (it would go along). Pressed once Discord marks the cell hovered. Done = a message newer than the last one holds that sticker.
        /// </summary>
        public Task<string> SendStickerAsync(UserGesture g, StickerInfo sticker) => Guard.Act(g, async () =>
        {
            var id = sticker?.Id; if (string.IsNullOrEmpty(id) || !id.All(char.IsDigit)) return "\"sticker-not-found\"";
            var away = await ElsewhereAsync(); if (away != null) return away;
            var state =JsonConvert.DeserializeObject<ComposerState>(await _host.EvalAsync(Scripts.ComposerState())) ?? new ComposerState();
            if (!state.Editable) { Log?.Invoke("sticker refused: " + state); return "\"cannot-send:" + state.Reason + "\""; }
            if (!await BoxFreeAsync()) return "\"composer-has-draft\"";
            await CloseMenusAsync();
            var newest = JsonConvert.DeserializeObject<string>(await _host.EvalAsync(Scripts.NewestMessageId())) ?? "";
            if (!await OpenStickerPickerAsync("sticker")) return "\"picker-not-open\"";
            var sent = false;
            try
            {
                await _host.EvalAsync(Scripts.StickerPickerTop());
                StickerFound f = null; var waited = System.Diagnostics.Stopwatch.StartNew();
                for (var i = 0; i < 400; i++)
                {
                    // as the read: a render wait unchanged for 500 ms is a short pack's padding → look and scroll on
                    f = JsonConvert.DeserializeObject<StickerFound>(await _host.EvalAsync(Scripts.StickerFind(id, waited.ElapsedMilliseconds > 500)));
                    if (f == null) return "\"picker-not-open\"";
                    if (f.wait) { i--; await Task.Delay(20); continue; }
                    waited.Restart();
                    if (f.found || f.done) break;
                }
                if (f == null || !f.found) { Log?.Invoke("sticker " + id + ": not in the picker"); return "\"sticker-not-found\""; }
                if (!f.sendable) return "\"sticker-not-sendable\"";
                var c = await StillAsync(Scripts.CenterOfUncovered(Scripts.StickerCell(id)));
                if (!c.ok) { Log?.Invoke("sticker " + id + ": cell not pressable: " + c.why); return "\"sticker-not-found\""; }
                // the grid ignores a press right after its scroll (live: a click on a rendered, uncovered cell sent nothing); hovered until Discord marks it
                if (!await Wait.UntilAsync(async () => { await _host.HoverAtAsync(c.x, c.y); return await _host.EvalAsync(Scripts.StickerInspected(id)) == "true"; }, 2000))
                { Log?.Invoke("sticker " + id + ": the grid takes no hover"); return "\"picker-not-ready\""; }
                await _host.ClickAtAsync(c.x, c.y); sent = true;
                return await UntilJsAsync(Scripts.StickerSent(id, newest), 4000) ? "\"ok(sticker)\"" : "\"sent-unconfirmed\"";
            }
            finally { if (!sent) await CloseStickerPickerAsync(); }
        });

        private async Task<bool> OpenStickerPickerAsync(string what)
        {
            // the message box shows a sticker button only at some widths/builds (the dashboard's web session had attach, gift, emoji, apps): else
            // the emoji button opens the same expression picker, whose Stickers tab (`#sticker-picker-tab`) shows the grid
            var direct = (await CenterAsync(Scripts.CenterOf(Scripts.StickerButton))).ok;
            var button = direct ? Scripts.StickerButton : Scripts.ComposerEmojiButton;
            if (!direct && !(await CenterAsync(Scripts.CenterOf(button))).ok) { Log?.Invoke(what + ": no message box sticker or emoji button"); return false; }
            if (!await ClickStillAsync(Scripts.CenterOf(button))) { Log?.Invoke(what + ": " + (direct ? "sticker" : "emoji") + " button not pressable"); return false; }
            if (!direct)
            {
                if (!await UntilJsAsync(Scripts.PopoutOpen(Scripts.StickerTab), 2000)) { Log?.Invoke(what + ": the expression picker has no Stickers tab"); await CloseMenusAsync(); return false; }
                if (!await ClickStillAsync(Scripts.CenterOf(Scripts.StickerTab))) { Log?.Invoke(what + ": Stickers tab not pressable"); await _host.PressEscapeAsync(); return false; }
            }
            if (await UntilJsAsync(Scripts.PopoutOpen(Scripts.StickerGrid), 2000)) return true;
            Log?.Invoke(what + ": " + (direct ? "the sticker button" : "the Stickers tab") + " opened no picker"); await _host.PressEscapeAsync(); return false;
        }
        /// <summary>One Escape, awaited (a sent sticker closes the picker itself).</summary>
        private async Task CloseStickerPickerAsync()
        {
            if (await _host.EvalAsync(Scripts.PopoutOpen(Scripts.StickerGrid)) == "true") await EscapeJsAsync(Scripts.PopoutClosed(Scripts.StickerGrid), "sticker picker", 1, 1000);
        }
    }
}

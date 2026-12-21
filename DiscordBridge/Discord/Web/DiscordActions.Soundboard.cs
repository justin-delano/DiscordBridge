using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Newtonsoft.Json;

namespace DiscordBridge
{
    public sealed partial class DiscordActions
    {
        private sealed class SoundCellRead { public string id { get; set; } public string name { get; set; } public string emoji { get; set; } public string section { get; set; } public bool locked { get; set; } }
        private sealed class SoundStep { public List<SoundCellRead> cells { get; set; } public bool done { get; set; } public bool wait { get; set; } public string section { get; set; } public bool locked { get; set; } }
        private sealed class SoundFound { public bool found { get; set; } public bool locked { get; set; } public bool done { get; set; } public bool wait { get; set; } }

        /// <summary>
        /// Every cell of the soundboard picker (Scripts.Soundboard), read from the top one viewport at a time, in Discord's order. A picker this read
        /// opened is closed again. Null out of voice or when the picker does not open.
        /// </summary>
        public Task<List<SoundInfo>> SoundsAsync(UserGesture g) => Guard.Act(g, async () =>
        {
            var total = System.Diagnostics.Stopwatch.StartNew();
            var opened = await OpenSoundboardAsync("sounds"); if (opened == null) return null;
            var steps = 0; var waits = 0;
            try
            {
                var list = new List<SoundInfo>(); var seen = new HashSet<string>();
                await _host.EvalAsync(Scripts.SoundboardTop());
                string carry = null; var carryLocked = false; var waited = System.Diagnostics.Stopwatch.StartNew();
                for (var i = 0; i < 200; i++)
                {
                    // rows that stay "not rendered" for 500 ms are all Discord renders there (as the sticker grid's short packs)
                    var st = JsonConvert.DeserializeObject<SoundStep>(await _host.EvalAsync(Scripts.SoundboardStep(waited.ElapsedMilliseconds > 500))); steps++;
                    if (st == null) return null;
                    if (st.wait) { i--; waits++; await Task.Delay(20); continue; }
                    waited.Restart();
                    SoundInfo.AddPage(list, seen, st.cells.Select(c => new SoundInfo { Id = c.id, Name = c.name, Emoji = c.emoji, Section = c.section, Locked = c.locked }), ref carry, ref carryLocked, st.section, st.locked);
                    if (st.done) break;
                }
                Log?.Invoke($"sounds: {list.Count} cells in {list.Select(s => s.Section).Distinct().Count()} sections, {list.Count(s => s.Locked)} locked; [perf] {total.ElapsedMilliseconds} ms: {steps} steps, {waits} render waits");
                return list;
            }
            finally { if (opened == true) await CloseSoundboardAsync(); }
        });

        /// <summary>
        /// The sound's cell (scrolled to from the top) pressed in its middle, never Preview (plays only for you) or Favorite. Done = Discord marks it
        /// playing. A picker this press opened is closed again.
        /// </summary>
        public Task<string> PlaySoundAsync(UserGesture g, SoundInfo sound) => Guard.Act(g, async () =>
        {
            var id = sound?.Id; if (string.IsNullOrEmpty(id) || !id.All(char.IsDigit)) return "\"sound-not-found\"";
            if (!(await CenterAsync(Scripts.SoundboardButton())).ok) return "\"not-in-voice\"";
            var opened = await OpenSoundboardAsync("sound"); if (opened == null) return "\"picker-not-open\"";
            try
            {
                await _host.EvalAsync(Scripts.SoundboardTop());
                SoundFound f = null; var waited = System.Diagnostics.Stopwatch.StartNew();
                for (var i = 0; i < 200; i++)
                {
                    f = JsonConvert.DeserializeObject<SoundFound>(await _host.EvalAsync(Scripts.SoundFind(id, waited.ElapsedMilliseconds > 500)));
                    if (f == null) return "\"picker-not-open\"";
                    if (f.wait) { i--; await Task.Delay(20); continue; }
                    waited.Restart();
                    if (f.found || f.done) break;
                }
                if (f == null || !f.found) { Log?.Invoke("sound " + id + ": not in the picker"); return "\"sound-not-found\""; }
                if (f.locked) return "\"sound-locked\"";
                var c = await StillAsync(Scripts.SoundPressPoint(id));
                if (!c.ok) { Log?.Invoke("sound " + id + ": cell not pressable: " + c.why); return "\"sound-not-found\""; }
                // as the sticker grid: a press right after a scroll can be lost; the hover also shows the overlay, whose middle plays
                await _host.HoverAtAsync(c.x, c.y);
                c = await StillAsync(Scripts.SoundPressPoint(id));
                if (!c.ok) { Log?.Invoke("sound " + id + ": cell not pressable after the hover: " + c.why); return "\"sound-not-found\""; }
                await _host.ClickAtAsync(c.x, c.y);
                return await UntilJsAsync(Scripts.SoundPlaying(id), 1500) ? "\"ok(sound)\"" : "\"unconfirmed\"";
            }
            finally { if (opened == true) await CloseSoundboardAsync(); }
        });

        /// <summary>The picker's Soundboard Volume: its header button opens a menu whose `user-context-user-volume` item holds a 0–100 slider.</summary>
        public Task<int?> SoundboardVolumeAsync(UserGesture g, int? set) => Guard.Act(g, async () =>
        {
            var opened = await OpenSoundboardAsync("soundboard volume"); if (opened == null) return (int?)null;
            try
            {
                if (!await ClickStillAsync(Scripts.SoundboardVolumeButton())) { Log?.Invoke("soundboard volume: no volume button"); return null; }
                if (!(await StillAsync(Scripts.CenterOfLayer(Scripts.IdSel(UserVolumeItem)))).ok) { Log?.Invoke("soundboard volume: no slider menu"); return null; }
                var s = await JsonAsync<SliderInfo>(Scripts.MenuSliderIn(0, UserVolumeItem));
                if (set != null && s != null && s.ok) s = await SetSliderAsync(UserVolumeItem, set.Value, "soundboard volume");
                return s != null && s.ok ? (int?)s.Percent(s.now) : null;
            }
            finally
            {
                await CloseMenusAsync();
                if (opened == true) await CloseSoundboardAsync();
            }
        });

        /// <summary>The picker open: true = this call opened it, false = it was open already, null = no soundboard button or it opened nothing.</summary>
        private async Task<bool?> OpenSoundboardAsync(string what)
        {
            await CloseMenusAsync();
            if (await _host.EvalAsync(Scripts.SoundboardOpen()) == "true") return false;
            var b = await CenterAsync(Scripts.SoundboardButton());
            if (!b.ok) { Log?.Invoke(what + ": no soundboard button (" + b.why + ")"); return null; }
            if (!await ClickStillAsync(Scripts.SoundboardButton())) { Log?.Invoke(what + ": soundboard button not pressable"); return null; }
            if (await UntilJsAsync(Scripts.SoundboardOpen(), 2000)) return true;
            Log?.Invoke(what + ": the soundboard button opened no picker"); await _host.PressEscapeAsync(); return null;
        }
        private async Task CloseSoundboardAsync()
        {
            if (await _host.EvalAsync(Scripts.SoundboardOpen()) == "true") await EscapeJsAsync("!(" + Scripts.SoundboardOpen() + ")", "soundboard", 2, 1000);
        }
    }
}

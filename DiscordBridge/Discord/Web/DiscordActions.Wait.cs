using System;
using System.Threading.Tasks;
using Newtonsoft.Json;

namespace DiscordBridge
{
    /// <summary>Page states read until they hold: an element at rest, a count that stopped growing.</summary>
    public sealed partial class DiscordActions
    {
        /// <summary>
        /// An element's center once it held still for two reads (menus and modals animate in; a click mid-animation is lost). Read inside the page
        /// (`Scripts.Still`, one DevTools call): each read through the UI dispatcher waited behind Playnite's work.
        /// </summary>
        private async Task<Center> StillAsync(string centerJs, int tries = 25)
        {
            try { return JsonConvert.DeserializeObject<Center>(await _host.EvalAwaitAsync(Scripts.Still(centerJs, tries))) ?? new Center(); }
            catch (JsonException) { return new Center(); }
        }
        /// <summary>A trusted click on the element once it held still (`StillAsync`): the point clicked, else `ok` false and the page's reason.</summary>
        private async Task<Center> ClickStillAtAsync(string centerJs, int tries = 25)
        {
            var c = await StillAsync(centerJs, tries); if (c.ok) await _host.ClickAtAsync(c.x, c.y);
            return c;
        }
        private async Task<bool> ClickStillAsync(string centerJs, int tries = 25) => (await ClickStillAtAsync(centerJs, tries)).ok;
        /// <summary>CDP Escape until `closed` (≤ `presses`, each awaited ≤ `ms`): one layer per Escape (the switcher clears its text on the first, closes on the next).</summary>
        private async Task<bool> EscapeAsync(Func<Task<bool>> closed, string what, int presses = 3, int ms = 600)
        {
            for (var i = 0; i < presses; i++) { if (await closed()) return true; await _host.PressEscapeAsync(); await Wait.UntilAsync(closed, ms); }
            if (await closed()) return true;
            Log?.Invoke(what + ": Escape did not close it"); return false;
        }
        private Task<bool> EscapeJsAsync(string closedJs, string what, int presses = 3, int ms = 600) => EscapeAsync(async () => await _host.EvalAsync(closedJs) == "true", what, presses, ms);

        /// <summary>A count that renders in parts: unchanged for `quietMs`, read continuously (not a fixed "let it render" sleep).</summary>
        private Task<bool> SteadyAsync(string countJs, int capMs, int quietMs = 250) => Wait.SteadyAsync(() => _host.EvalAsync(countJs), capMs, quietMs);
    }
}

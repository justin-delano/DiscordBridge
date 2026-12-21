using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Newtonsoft.Json;

namespace DiscordBridge
{
    /// <summary>
    /// The quick switcher (`Switcher`) in the web session, the same flow as Discord Desktop's: Home's search button (`SwitcherButton`), the query
    /// by `Input.insertText`, a trusted click on the one exact row. Escape clears the text first, closes on the next one.
    /// </summary>
    public sealed partial class DiscordActions
    {
        private sealed class SwitcherRow { public string label { get; set; } public string user { get; set; } }

        private async Task<string> SwitcherValueAsync() => JsonConvert.DeserializeObject<string>(await _host.EvalAsync(Scripts.SwitcherValue()));

        /// <summary>The switcher open (Home's button), a leftover query cleared, `query` typed; false (logged) otherwise.</summary>
        private async Task<bool> TypeInSwitcherAsync(string query, string what)
        {
            if (await SwitcherValueAsync() == null)
            {
                if (await _host.EvalAsync(Scripts.IsHome()) != "true" && !await GoHomeInnerAsync()) return false;   // the button lives on Home
                // Home's path changes before its sidebar renders: the button comes with the sidebar
                if (!await ClickRenderedAsync(Selectors.SwitcherButton, what + " open") || !await Wait.UntilAsync(async () => await SwitcherValueAsync() != null, 1500))
                { Log?.Invoke(what + ": did not open"); return false; }
            }
            if (!string.IsNullOrEmpty(await SwitcherValueAsync()) && !await EscapeAsync(async () => await SwitcherValueAsync() == "", "web switcher")) return false;   // a leftover query
            await _host.InsertTextAsync(query);
            if (!await Wait.UntilAsync(async () => await SwitcherValueAsync() == query, 1500)) { Log?.Invoke(what + ": typing-unconfirmed"); return false; }
            return true;
        }

        /// <summary>Opens `path` through the switcher; true once the page is there. Needs a target the view-model aimed (`Switcher.Aim`).</summary>
        private async Task<bool> SwitchAsync(string path)
        {
            var t = Switcher.TargetOf(path); if (t == null) return false;
            var what = "web switcher " + path; var sw = System.Diagnostics.Stopwatch.StartNew();
            Task<string> Value() => SwitcherValueAsync();
            try
            {
                if (!await TypeInSwitcherAsync(t.Query, what)) return false;
                List<SwitcherRow> rows = null; string last = null; var since = sw.ElapsedMilliseconds;
                await Wait.UntilAsync(async () =>
                {   // rows follow the text: the same rows in the same order for 250 ms (a count alone held still while Discord re-ordered them)
                    var json = await _host.EvalAsync(Scripts.SwitcherRows());
                    rows = JsonConvert.DeserializeObject<List<SwitcherRow>>(json) ?? new List<SwitcherRow>();
                    if (json != last) { last = json; since = sw.ElapsedMilliseconds; }
                    return sw.ElapsedMilliseconds - since >= 250;
                }, 1500);
                var pick = Switcher.Pick(rows.Select(r => r.label).ToList(), rows.Select(r => r.user).ToList(), t);
                if (pick < 0)
                {   // the rows' shape, never their names: parts, where the username sits, whether the avatar is the target's
                    var shapes = rows.Take(5).Select(r => (r.label ?? "").Split(new[] { ", " }, System.StringSplitOptions.None).Length + " parts"
                        + (t.Last != null && (r.label ?? "").EndsWith(", " + t.Last) ? ", ends with it" : t.Last != null && (r.label ?? "").StartsWith(t.Last + ", ") ? ", starts with it" : "")
                        + (t.UserId == null || r.user == null ? "" : r.user == t.UserId ? ", same id" : ", other id"));
                    Log?.Invoke($"{what}: no single exact row for '{BridgeLog.Text(t.Query)}' among {rows.Count} [{string.Join(" | ", shapes)}]"); return false;
                }
                if (!await TrustedClickAsync(Scripts.CenterOfSwitcherRow(rows[pick].label, rows[pick].user), what + " pick")) return false;
                var ok = await UntilJsAsync(Scripts.PathIs(path), 3000);
                Log?.Invoke($"{what}: {(ok ? "arrived" : "picked, path differs")} in {sw.ElapsedMilliseconds} ms");
                return ok;
            }
            finally { if (await Value() != null) await EscapeAsync(async () => await Value() == null, "web switcher"); }
        }
    }
}

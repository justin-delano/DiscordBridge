using System;
using System.Collections;
using System.Linq;
using System.Threading.Tasks;
using Newtonsoft.Json.Linq;

namespace DiscordBridge.Dashboard
{
    public partial class MainWindow
    {
        /// <summary>An action through the VM on one tier: status, foreground, the id it produced, the other tier's read-back, a VM check, cleanup.</summary>
        internal sealed partial class RegressRun
        {
            private async Task ActAsync(string scenario, string tier, JObject s, JObject a)
            {
                var raw = (string)a["do"]; var expect = (string)a["expect"];
                var cmd = Fill(raw); var tag = _lastTag;
                if (Unfilled(cmd) is string u) { Result(scenario, tier, raw, "blocked", "unknown " + u); return; }
                if (cmd.StartsWith("@"))
                {
                    var sp = await WatchedAsync(() => SpecialAsync(tier, cmd));
                    if (sp.focus != null) Result(scenario, tier, raw, "fail", "foreground moved: " + sp.focus, sp.ms);
                    else if (sp.value != null) Result(scenario, tier, raw, "blocked", sp.value);
                    return;
                }
                if (a["files"] != null) await DslAsync("attach.add:" + string.Join("|", a["files"].Values<string>().Select(f => System.IO.Path.Combine(RepoRoot, f))));
                var r = await DslAsync(cmd);
                var fails = new System.Collections.Generic.List<string>();
                if (Matches(r.status, expect) is string bad) fails.Add(bad);
                if (r.focus != null) fails.Add("foreground moved: " + r.focus);
                if (a["bind"] != null && fails.Count == 0)
                {   // "sent=newest:<text>": the newest row holding that text; "x=selected:<VM list>": the name of that list's selected item;
                    // "x=first:<VM list> <field>=<value> <out field>": that field of the list's first item matching; "sent=newestSticker": the newest
                    // row holding a sticker
                    var b = ((string)a["bind"]).Split(new[] { '=' }, 2); var spec = b[1];
                    var text = Fill(spec.Substring(spec.IndexOf(':') + 1).Replace("{tag}", tag));
                    var id = spec.StartsWith("newest:") ? await NewestReadAsync(tier, text) ?? await NewestAsync(text)
                           : spec.StartsWith("selected:") ? await SelectedNameAsync(text)
                           : spec.StartsWith("first:") ? await FirstFieldAsync(text)
                           : spec == "newestSticker" ? await NewestStickerAsync(tier) : null;
                    if (id == null) fails.Add("no row for " + a["bind"]); else _vars[b[0]] = id;
                }
                if (a["readback"] != null && fails.Count == 0 && (s["tiers"] == null || s["tiers"].Count() > 1))
                {
                    var why = await ReadBackAsync(Other(tier), ((string)a["readback"]).Replace("{tag}", tag));
                    if (why != null) fails.Add("read-back on " + Other(tier) + ": " + why);
                }
                if (a["check"] != null && fails.Count == 0) { var why = await CheckVmAsync(((string)a["check"]).Replace("{tag}", tag)); if (why != null) fails.Add("check: " + why); }
                var result = fails.Count == 0 ? "pass" : a["optional"] != null ? "blocked" : "fail";
                Result(scenario, tier, cmd, result, string.Join("; ", fails), r.ms, new JObject { ["status"] = r.status });
                foreach (var after in new[] { (string)a["then"], (string)a["cleanup"] }.Where(x => x != null))
                {
                    var c = Fill(after); if (Unfilled(c) != null) continue;
                    if (c.StartsWith("@")) { if (await SpecialAsync(tier, c) is string why) Note($"{scenario} {tier} after {raw}: {c} → {why}"); continue; }
                    var t = await DslAsync(c); if (!Succeeded(t.status)) Note($"{scenario} {tier} after {raw}: {c} → {t.status}");
                }
            }

            /// <summary>The `name` of the item marked `selected` in a VM list (InputDevices…), null when none is.</summary>
            private async Task<string> SelectedNameAsync(string prop)
            {
                var pi = typeof(BridgeViewModel).GetProperty(prop); if (pi == null) return null;
                var list = await _w.Dispatcher.InvokeAsync(() => JsonDiff.Shape((pi.GetValue(_w._vm) as IEnumerable)?.Cast<object>().ToList()));
                return (list as JArray)?.OfType<JObject>().FirstOrDefault(x => (bool?)x.GetValue("selected", StringComparison.OrdinalIgnoreCase) == true)?.GetValue("name", StringComparison.OrdinalIgnoreCase)?.ToString();
            }

            /// <summary>The newest row of the tier's page that holds a sticker (≤ 5 s): what sticker.pick sent.</summary>
            private async Task<string> NewestStickerAsync(string tier)
            {
                for (var i = 0; i < 10; i++)
                {
                    var rows = await ReadAsync(tier, "messages") as JArray;
                    // never a seed (the cleanup deletes what is bound): a row made in the last two minutes (snowflake time), not one of the seeds
                    var id = rows?.OfType<JObject>().LastOrDefault(m => (m["stickers"] as JArray)?.Count > 0)?["id"]?.ToString();
                    if (id != null && ulong.TryParse(id, out var v) && (v & 0x3FFFFF) != 0 && !_vars.Values.Contains(id)
                        && DateTimeOffset.UtcNow.ToUnixTimeMilliseconds() - (long)((v >> 22) + 1420070400000UL) < 120000) return id;
                    await Task.Delay(500);
                }
                return null;
            }

            /// <summary>"&lt;VM list&gt; &lt;field&gt;=&lt;value&gt; &lt;out field&gt;": the out field of the first item whose field holds that value (null: none).</summary>
            private async Task<string> FirstFieldAsync(string spec)
            {
                var p = spec.Split(' '); if (p.Length != 3 || !p[1].Contains("=")) return null;
                var pi = typeof(BridgeViewModel).GetProperty(p[0]); if (pi == null) return null;
                var kv = p[1].Split(new[] { '=' }, 2);
                var list = await _w.Dispatcher.InvokeAsync(() => JsonDiff.Shape((pi.GetValue(_w._vm) as IEnumerable)?.Cast<object>().ToList()));
                return (list as JArray)?.OfType<JObject>().FirstOrDefault(x => string.Equals(x.GetValue(kv[0], StringComparison.OrdinalIgnoreCase)?.ToString(), kv[1], StringComparison.OrdinalIgnoreCase))
                       ?.GetValue(p[2], StringComparison.OrdinalIgnoreCase)?.ToString();
            }

            /// <summary>The newest row holding `text` in the tier's own read (the VM's rows lagged).</summary>
            private async Task<string> NewestReadAsync(string tier, string text)
            {
                // the run keeps the VM's poll off: its pending row never resolves, so the page is read until the row shows (≤ 5 s)
                for (var i = 0; i < 10; i++)
                {
                    var rows = await ReadAsync(tier, "messages") as JArray;
                    var id = rows?.OfType<JObject>().LastOrDefault(m => ((string)m["text"] ?? "").Contains(text) && (bool?)m["pending"] != true)?["id"]?.ToString();
                    if (id != null && ulong.TryParse(id, out var v) && (v & 0x3FFFFF) != 0) return id;   // never Discord's sending row (nonce id)
                    await Task.Delay(500);
                }
                return null;
            }

            /// <summary>"&lt;reader&gt;[&lt;field&gt;=&lt;value&gt;] &lt;predicate&gt;" on a tier, retried while Discord delivers (≤ 8 s): what the other account sees.
            /// The bracket narrows a list to its item with that field (one message by id) before the predicate.</summary>
            private async Task<string> ReadBackAsync(string tier, string spec)
            {
                if (!ReadBack.TryParse(spec, Fill, out var rb)) return "bad read-back " + spec;
                string why = null;
                for (var i = 0; i < 12; i++)
                {
                    try { why = rb.Check(await ReadAsync(tier, rb.Reader)); }
                    catch (Exception ex) { why = ex.Message; }
                    if (why == null) return null;
                    await Task.Delay(700);
                }
                return why;
            }

            /// <summary>"&lt;VM property&gt; &lt;predicate&gt;" against the view model (Pinned, Voice, ShareSources…).</summary>
            private async Task<string> CheckVmAsync(string spec)
            {
                var sp = spec.IndexOf(' '); var prop = spec.Substring(0, sp); var text = Fill(spec.Substring(sp + 1));
                if (!Predicate.TryParse(text, out var p)) return "bad predicate " + text;
                var pi = typeof(BridgeViewModel).GetProperties().FirstOrDefault(x => string.Equals(x.Name, prop, StringComparison.OrdinalIgnoreCase));
                var column = string.Equals(prop, "ServerColumn", StringComparison.OrdinalIgnoreCase);
                if (pi == null && !column) return "no view-model property " + prop;
                for (var i = 0; i < 10; i++)
                {
                    var value = column ? await ServerColumnAsync() : await _w.Dispatcher.InvokeAsync(() => { var v = pi.GetValue(_w._vm); return JsonDiff.Shape(v is IEnumerable e && !(v is string) ? e.Cast<object>().ToList() : v); });
                    var why = p.Check(value, Fill); if (why == null) return null;
                    if (i == 9) return why;
                    await Task.Delay(500);
                }
                return null;
            }
            /// <summary>
            /// `ServerColumn`: the VM's server list against the column its data tier's poll reads now (`FollowColumn`'s comparison), as the keys
            /// on one side only ("+id" polled, "-id" shown) or "order" — empty when they agree. A desktop `name:` row matches a shown server by name.
            /// </summary>
            private async Task<JToken> ServerColumnAsync()
            {
                var web = await _w.Dispatcher.InvokeAsync(() => _w._vm.UsingWeb);
                var b = web ? (IDiscordBackend)_w._webBackend : _w._deskBackend;
                var r = web ? await _w.Dispatcher.InvokeAsync(() => b.PollAsync(null, null)).Task.Unwrap() : await b.PollAsync(null, null);
                return await _w.Dispatcher.InvokeAsync(() =>
                {
                    var shown = _w._vm.Servers.ToList();
                    var polled = r.Servers.Select(p => !p.Id.StartsWith("name:") ? p.Id : shown.FirstOrDefault(s => !s.IsFolder && s.Name == p.Id.Substring(5))?.Id ?? p.Id).ToList();
                    var ids = shown.Select(s => s.Id).ToList();
                    var diff = polled.Except(ids).Select(x => "+" + x).Concat(ids.Except(polled).Select(x => "-" + x)).ToList();
                    if (diff.Count == 0 && !polled.SequenceEqual(ids)) diff.Add("order");
                    return (JToken)new JArray(diff);
                });
            }
        }
    }
}

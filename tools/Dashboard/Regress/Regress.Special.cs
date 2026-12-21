using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Newtonsoft.Json.Linq;

namespace DiscordBridge.Dashboard
{
    public partial class MainWindow
    {
        /// <summary>
        /// Setup steps that are no DSL verb: a hover, the other account's session, and layers opened for a capture and left open (`Stage` on each
        /// tier: the opening half of a shipped action). Every staged layer is recorded and closed by `@escape` or, at the latest, the teardown.
        /// </summary>
        internal sealed partial class RegressRun
        {
            /// <summary>What a step left open: on which tier, for which tier's pass (`@webtype` stages on the web session for the desktop pass).</summary>
            private readonly List<(string owner, string on, string kind, string arg)> _staged = new List<(string, string, string, string)>();

            private static readonly string[] StageSteps = { "@hover", "@menu", "@forward", "@switcher", "@stage", "@accountPopout", "@settings", "@webtype", "@pins", "@reactors" };
            private static bool Stages(string cmd) => StageSteps.Any(v => cmd == v || cmd.StartsWith(v + ":"));

            /// <summary>Null = done, else why not.</summary>
            private async Task<string> SpecialAsync(string tier, string cmd)
            {
                var sep = cmd.IndexOf(':'); var verb = sep < 0 ? cmd : cmd.Substring(0, sep); var arg = sep < 0 ? "" : cmd.Substring(sep + 1);
                // the peer = the account the other tier runs (desktop jdd056 ↔ web jdd2): it answers, calls and leaves on its own session
                var peer = tier == "desktop" ? (IDiscordBackend)_w._webBackend : _w._deskBackend;
                Task<bool> OnPeer(Func<IDiscordBackend, Task<bool>> f) => peer is WebBackend ? Ui(() => f(peer)) : f(peer);
                switch (verb)
                {
                    case "@ringing":
                        // the peer's call reaches this tier a moment after its press: wait for the ring (≤ 10 s) before answering or dismissing it
                        for (var i = 0; i < 40; i++) { if ((bool?)(await ReadAsync(tier, "voice"))?["incomingCall"] == true) return null; await Task.Delay(250); }
                        return "no incoming call reached " + tier;
                    case "@absent":
                        // the tier's shown member list without that username (≤ 10 s): an add right after the person left the group was refused
                        // while Discord still listed them
                        for (var i = 0; i < 40; i++)
                        {
                            var rows = await ReadAsync(tier, "members") as JArray;
                            if (rows != null && !rows.OfType<JObject>().Any(m => string.Equals((string)m["id"], "user:" + arg, StringComparison.OrdinalIgnoreCase))) return null;
                            await Task.Delay(250);
                        }
                        return arg + " still listed on " + tier;
                    case "@hover": return tier == "web" && await Ui(() => _w._reader.HoverLastMessageAsync()) ? null : tier == "web" ? "hover failed" : "desktop has no hover state (posted hover does not hold)";
                    case "@escape": return await UnstageAsync(tier, all: false);
                    case "@peer":
                        switch (arg)
                        {
                            case "call": return await OnPeer(async b => await b.OpenDmAsync(_vars["dm"]) && await b.CallAsync()) ? null : "the peer's call did not start";
                            case "answer":
                                for (var i = 0; i < 20; i++) { if (await OnPeer(b => b.AnswerAsync())) return null; await Task.Delay(500); }
                                return "the peer saw no call to answer";
                            case "leave": return await OnPeer(b => b.LeaveVoiceAsync()) ? null : "the peer did not leave";
                        }
                        return "unknown peer step " + arg;
                    case "@menu": case "@forward":
                        {
                            if (arg != "last") return verb + " takes only 'last'";
                            var mid = await NewestRealIdAsync(tier); if (mid == null) return "no message row to open a menu on";
                            return await StageOnAsync(tier, tier, verb.Substring(1), mid);
                        }
                    case "@switcher": return await StageOnAsync(tier, tier, "switcher", arg);
                    case "@stage": return await StageOnAsync(tier, tier, "files", string.Join("|", arg.Split('|').Select(f => Path.Combine(RepoRoot, f))));
                    case "@accountPopout": return await StageOnAsync(tier, tier, "status", "");
                    case "@settings": return await StageOnAsync(tier, tier, "settings", arg);
                    case "@pins": return await StageOnAsync(tier, tier, "pins", "");
                    case "@fakemedia":
                        // the plugin's recorder takes the default microphone: only Chromium's fake one (a beep) in a run, never the owner's room
                        return (Environment.GetEnvironmentVariable("WEBVIEW2_ADDITIONAL_BROWSER_ARGUMENTS") ?? "").Contains("--use-fake-device-for-media-stream")
                            ? null : "the dashboard runs without Chromium's fake microphone: start it through tools\regress.ps1 (it would record the real one)";
                    case "@reactors": return await StageOnAsync(tier, tier, "reactors", arg);
                    case "@webtype":
                        // the web session (jdd2) types in the shared DM; Discord Desktop (jdd056) reads the typing
                        if (tier != "desktop") return "only the desktop tier reads the peer's typing (the web session is the peer)";
                        if (!await Ui(() => _w._webBackend.OpenDmAsync(_vars["dm"]))) return "the peer did not open the DM";
                        if (await StageOnAsync(tier, "web", "draft", arg) is string why) return why;
                        // Discord delivers the typing to the other account a moment later: ≤ 6 s for it to show before the reads (they decide)
                        for (var i = 0; i < 24; i++) { var c = await ReadAsync("desktop", "composer"); if ((c?["typing"] as JArray)?.Count > 0 || (bool?)c?["typingAny"] == true) break; await Task.Delay(250); }
                        return null;
                    default: return "unknown setup step " + verb;
                }
            }

            private async Task<string> StageOnAsync(string owner, string on, string kind, string arg)
            {
                var why = on == "web" ? await Ui(() => _w._actions.StageAsync(kind, arg)) : await Task.Run(() => _w.Desk().Stage(kind, arg));
                if (why == null) _staged.Add((owner, on, kind, arg));
                return why == null ? null : on + " " + kind + ": " + why;
            }

            /// <summary>Closes, newest first, what the tier's pass staged. `all` false (`@escape`) with nothing staged: one plain Escape on the web,
            /// a leftover context menu closed on desktop.</summary>
            private async Task<string> UnstageAsync(string tier, bool all)
            {
                var mine = _staged.Where(x => x.owner == tier).Reverse().ToList();
                if (mine.Count == 0 && !all)
                {
                    if (tier == "web") await Ui(async () => { await _w._host.PressEscapeAsync(); return true; });
                    else await Task.Run(() => _w.Desk().Unstage("menu", ""));
                }
                foreach (var x in mine)
                {
                    if (x.on == "web") await Ui(async () => { await _w._actions.UnstageAsync(x.kind, x.arg); return true; });
                    else await Task.Run(() => _w.Desk().Unstage(x.kind, x.arg));
                    _staged.Remove(x);
                }
                return null;
            }

            /// <summary>The tier's newest rendered message with a real id (Discord's own sending row has a nonce id: low 22 bits zero), never a system row
            /// (a pin's notice offers no Forward).</summary>
            private async Task<string> NewestRealIdAsync(string tier) => NewestReal(await ReadAsync(tier, "messages"));
            internal static string NewestReal(JToken rows) =>
                (rows as JArray)?.OfType<JObject>().Where(m => (bool?)m["system"] != true).Select(m => (string)m["id"]).LastOrDefault(id => ulong.TryParse(id, out var v) && (v & 0x3FFFFF) != 0);
        }
    }
}

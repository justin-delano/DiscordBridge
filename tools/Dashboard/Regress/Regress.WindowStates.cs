using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using Newtonsoft.Json.Linq;

namespace DiscordBridge.Dashboard
{
    public partial class MainWindow
    {
        /// <summary>
        /// The window-state family (scenarios.json `windowStates`): Discord Desktop put in each state without activation (the harness's `win`
        /// moves; parked = minimized, then the plugin's park), the steps run in Desktop mode through the VM, any foreground change fails the step;
        /// Discord's window back as it was at the end.
        /// </summary>
        internal sealed partial class RegressRun
        {
            private const string WindowStatesName = "window-states";

            [DllImport("user32.dll")] private static extern bool IsZoomed(IntPtr h);
            [DllImport("user32.dll")] private static extern bool IsWindow(IntPtr h);

            private static IntPtr DiscordMain() => Windows("Discord").FirstOrDefault(h => WinTitle(h).Length > 0 && Cls(h) == "Chrome_WidgetWin_1");

            /// <summary>visible | minimized | tray | parked (alpha 0, click-through: the plugin's sliver) | null without a window.</summary>
            private static string WindowState()
            {
                var h = DiscordMain(); if (h == IntPtr.Zero) return null;
                if (!IsWindowVisible(h)) return "tray";
                if (IsIconic(h)) return "minimized";
                const int layeredTransparent = 0x80000 | 0x20;
                return (GetWindowLong(h, GWL_EXSTYLE) & layeredTransparent) == layeredTransparent ? "parked" : "visible";
            }

            /// <summary>Discord into `state`; null, else why not. Unparked first (a parked window goes back minimized/tray).</summary>
            private async Task<string> EnterAsync(string state)
            {
                var r = await WatchedAsync(async () =>
                {
                    if (WindowState() == "parked") await _w._deskBackend.KeepLiveAsync(false);
                    switch (state)
                    {
                        case "covered": case "visible": await Task.Run(() => Win("Discord bottom")); break;   // shown under every window
                        case "minimized": await Task.Run(() => Win("Discord min")); break;
                        case "tray": await Task.Run(() => Win("Discord tray")); break;
                        case "parked": await Task.Run(() => Win("Discord min")); await _w._deskBackend.KeepLiveAsync(true); break;
                        default: return "unknown window state " + state;
                    }
                    return null;
                });
                if (r.focus != null) return "foreground moved: " + r.focus;
                if (r.value != null) return r.value;
                var now = WindowState(); var want = state == "covered" ? "visible" : state;
                return now == want ? null : $"the window is {now ?? "gone"}, not {want}";
            }

            private async Task WindowStatesAsync()
            {
                const string S = WindowStatesName;
                var spec = (JObject)_manifest["windowStates"]; if (spec == null) return;
                if (Process.GetProcessesByName("Playnite.DesktopApp").Concat(Process.GetProcessesByName("Playnite.FullscreenApp")).Any())
                { Result(S, "desktop", "start", "blocked", "Playnite is running: its park would adopt Discord's window"); return; }
                var start = WindowState();
                if (start == null) { Result(S, "desktop", "start", "blocked", "Discord Desktop has no window"); return; }
                // a shown window comes back exactly: its rectangle and its z-order slot (the ghost's rule), read before anything moves
                var main = DiscordMain(); GetWindowRect(main, out var rect); var slot = DesktopDiscord.ZSlotAbove(main);
                if (start == "visible" && IsZoomed(main))
                {   // a maximized window back from minimized/tray restores maximized only through an activating show (the ghost's 24 ms foreground)
                    Result(S, "desktop", "start", "blocked", "Discord is maximized: no way back to maximized without activation is known — un-maximize it for this family");
                    return;
                }
                await ModeAsync("desktop");
                if (start == "parked") await _w._deskBackend.KeepLiveAsync(false);
                var under = start == "parked" ? WindowState() : start;   // what the parked window was before its park
                Note($"window states: Discord starts {start}{(start == "parked" ? " (from " + under + ")" : "")}");
                try
                {
                    foreach (var state in spec["states"].Values<string>())
                    {
                        if (Cancel.IsCancellationRequested) break;
                        var entered = await EnterAsync(state);
                        if (entered != null) { Result(S, "desktop", state, entered.StartsWith("foreground") ? "fail" : "blocked", entered); continue; }
                        foreach (var raw in spec["steps"].Values<string>()) await StateStepAsync(state, raw);
                        _vars.Remove("sent");
                        var after = WindowState(); var want = state == "covered" ? "visible" : state;
                        Result(S, "desktop", state + " kept", after == want ? "pass" : "fail", after == want ? null : $"the window ended {after ?? "gone"}, not {want}");
                    }
                }
                finally
                {
                    var why = await EnterAsync(start == "parked" ? under : start == "visible" ? "covered" : start);
                    if (why == null && start == "visible") why = await PutBackAsync(main, rect, slot);
                    if (why == null && start == "parked") { await _w._deskBackend.KeepLiveAsync(true); why = WindowState() == "parked" ? null : "not parked again"; }
                    Result(S, "desktop", "restore " + start, why == null ? "pass" : "fail", why);
                }
            }

            /// <summary>A shown window to its old rectangle, right under the window that was above it (zero: the top of the normal band), unactivated.</summary>
            private async Task<string> PutBackAsync(IntPtr h, RECT rect, IntPtr slot)
            {
                if (slot != IntPtr.Zero && !IsWindow(slot)) return "the window above Discord is gone: z-order slot lost";
                var r = await WatchedAsync(() => Task.Run(() => SetWindowPos(h, slot, rect.L, rect.T, rect.R - rect.L, rect.B - rect.T, 0x10 /*NOACTIVATE*/)));
                if (r.focus != null) return "foreground moved: " + r.focus;
                if (!r.value) return "SetWindowPos failed";
                GetWindowRect(h, out var now);
                if (now.L != rect.L || now.T != rect.T || now.R != rect.R || now.B != rect.B) return $"rect {now.L},{now.T},{now.R - now.L}x{now.B - now.T}, was {rect.L},{rect.T},{rect.R - rect.L}x{rect.B - rect.T}";
                var after = DesktopDiscord.ZSlotAbove(h);
                return after == slot ? null : $"z-order slot {Desc(after)}, was {Desc(slot)}";
            }

            /// <summary>One step in one state; a `msg.send` binds {sent} to its row, as an action's `bind: sent=newest:{tag}`.</summary>
            private async Task StateStepAsync(string state, string raw)
            {
                var cmd = Fill(raw); var tag = _lastTag;
                if (Unfilled(cmd) is string u) { Result(WindowStatesName, "desktop", state + " " + raw, "blocked", "unknown " + u); return; }
                var r = await DslAsync(cmd);
                var fails = new List<string>();
                if (!Succeeded(r.status)) fails.Add("status '" + r.status + "'");
                if (r.focus != null) fails.Add("foreground moved: " + r.focus);
                if (fails.Count == 0 && cmd.StartsWith("msg.send:"))
                {
                    var id = await NewestAsync(tag) ?? await NewestReadAsync("desktop", tag);
                    if (id == null) fails.Add("no row for the sent message"); else _vars["sent"] = id;
                }
                Result(WindowStatesName, "desktop", state + " " + cmd, fails.Count == 0 ? "pass" : "fail", string.Join("; ", fails), r.ms, new JObject { ["status"] = r.status });
            }
        }
    }
}

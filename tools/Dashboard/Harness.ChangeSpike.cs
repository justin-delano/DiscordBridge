using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;
using Accessibility;
using Newtonsoft.Json;

namespace DiscordBridge.Dashboard
{
    /// <summary>
    /// Spike, read-only: `changespike &lt;ms&gt;` hooks Discord's page WinEvents (OBJID_CLIENT, as DesktopDiscord.Changes) for `ms`, then resolves each
    /// distinct event's object (AccessibleObjectFromEvent → IA2 attributes up the parents) to the first region marker: which part of the page
    /// changed, and what resolving costs. Nothing is pressed, shown or moved.
    /// </summary>
    public partial class MainWindow
    {
        private delegate void WinEventProc(IntPtr hook, uint ev, IntPtr hwnd, int obj, int child, uint thread, uint time);
        [DllImport("user32.dll")] private static extern IntPtr SetWinEventHook(uint min, uint max, IntPtr mod, WinEventProc proc, uint pid, uint tid, uint flags);
        [DllImport("user32.dll")] private static extern bool UnhookWinEvent(IntPtr hook);
        [DllImport("user32.dll")] private static extern int GetMessage(out MSG msg, IntPtr hwnd, uint min, uint max);
        [DllImport("user32.dll")] private static extern bool PostThreadMessage(uint tid, uint msg, IntPtr w, IntPtr l);
        [DllImport("kernel32.dll")] private static extern uint GetCurrentThreadId();
        [DllImport("oleacc.dll")] private static extern int AccessibleObjectFromEvent(IntPtr hwnd, int obj, int child, out IAccessible acc, out object varChild);
        [StructLayout(LayoutKind.Sequential)] private struct MSG { public IntPtr h; public uint m; public IntPtr w, l; public uint t; public int x, y; }

        /// <summary>Region markers, nearest first wins: id or class-token prefix → region.</summary>
        private static readonly (string key, string region)[] Regions =
        {
            ("#chat-messages", "messages"), ("form_", "composer"), ("panels_", "userpanel"), ("#channels", "channels"), ("membersWrap_", "members"),
            ("members_", "members"), ("privateChannels_", "dms"), ("guilds_", "servers"), ("layerContainer_", "layer"), ("callContainer_", "call"),
            ("subtitleContainer_", "header"), ("chat_", "chat-other"), ("sidebar_", "sidebar-other"), ("#app-mount", "app"),
        };

        private System.Threading.Tasks.Task<string> _spike;
        /// <summary>`changespike start &lt;ms&gt;` runs in the background (the pipe stays free for sends meanwhile); `changespike` answers its result.</summary>
        private string ChangeSpike(string arg)
        {
            if (arg.StartsWith("start")) { var a = arg.Substring(5).Trim(); _spike = System.Threading.Tasks.Task.Run(() => SpikeRun(a)); return "{\"started\":true}"; }
            return _spike == null ? "{\"error\":\"none started\"}" : _spike.Wait(30000) ? _spike.Result : "{\"error\":\"still running\"}";
        }
        private string SpikeRun(string arg)
        {
            var ms = int.TryParse(arg, out var n) ? n : 5000;
            var pids = new HashSet<int>(Process.GetProcessesByName("Discord").Select(p => p.Id));
            var events = new ConcurrentQueue<(uint ev, IntPtr hwnd, int child, long at)>(); var sw = Stopwatch.StartNew();
            WinEventProc proc = (h, ev, w, obj, child, th, t) => { if (obj == -4 && events.Count < 5000) events.Enqueue((ev, w, child, sw.ElapsedMilliseconds)); };
            uint tid = 0; var ready = new ManualResetEventSlim();
            var thread = new Thread(() =>
            {
                tid = GetCurrentThreadId();
                var hooks = pids.Select(pid => SetWinEventHook(0x8002, 0x800E, IntPtr.Zero, proc, (uint)pid, 0, 0)).ToList();
                ready.Set();
                while (GetMessage(out _, IntPtr.Zero, 0, 0) > 0) { }
                foreach (var hk in hooks) UnhookWinEvent(hk);
            }) { IsBackground = true };
            thread.Start(); ready.Wait();
            Thread.Sleep(ms);   // dev spike: the observation window itself
            PostThreadMessage(tid, 0x0012 /*WM_QUIT*/, IntPtr.Zero, IntPtr.Zero); thread.Join(2000);
            GC.KeepAlive(proc);

            var all = events.ToList();
            var distinct = all.GroupBy(e => (e.hwnd, e.child)).Select(g => g.First()).ToList();
            var regions = new Dictionary<string, int>(); var costs = new List<long>(); var depths = new List<int>(); var samples = new List<string>();
            foreach (var e in distinct.Take(400))
            {
                var t = Stopwatch.StartNew(); string region = "unresolved"; var depth = 0; var chain = new List<string>();
                try
                {
                    if (AccessibleObjectFromEvent(e.hwnd, -4, e.child, out var acc, out _) == 0 && acc != null)
                        for (var a = acc; a != null && depth < 60; a = Ia2.Parent(a), depth++)
                        {
                            var at = Ia2.Attributes(a);
                            at.TryGetValue("id", out var id); at.TryGetValue("class", out var cls);
                            if (chain.Count < 4) chain.Add((cls ?? "").Split(' ')[0] + (string.IsNullOrEmpty(id) ? "" : "#" + id));
                            var hit = Regions.FirstOrDefault(r => r.key.StartsWith("#") ? id == r.key.Substring(1) || r.key == "#chat-messages" && (id ?? "").StartsWith("chat-messages") : Ia2.HasClass(at, r.key));
                            if (hit.region != null) { region = hit.region; break; }
                        }
                }
                catch (Exception ex) { region = "error " + ex.GetType().Name; }
                costs.Add(t.ElapsedMilliseconds); depths.Add(depth);
                regions[region] = regions.TryGetValue(region, out var c) ? c + 1 : 1;
                if (samples.Count < 25) samples.Add($"{e.at}ms ev{e.ev:X} → {region} d{depth} [{string.Join(" < ", chain)}]");
            }
            costs.Sort(); depths.Sort();
            return JsonConvert.SerializeObject(new
            {
                events = all.Count, distinct = distinct.Count, regions,
                resolveMs = costs.Count == 0 ? null : new { median = costs[costs.Count / 2], p90 = costs[(int)(costs.Count * 0.9)], max = costs[costs.Count - 1], total = costs.Sum() },
                depthMedian = depths.Count == 0 ? 0 : depths[depths.Count / 2], samples
            });
        }
    }
}

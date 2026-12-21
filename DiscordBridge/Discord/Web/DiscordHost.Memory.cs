using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using Microsoft.Web.WebView2.Core;
using Newtonsoft.Json.Linq;

namespace DiscordBridge
{
    /// <summary>The web session's memory in MB: working set / commit per process kind, the page's script heap and DOM size.</summary>
    public sealed class WebMemory
    {
        public int RendererWs { get; set; }
        public int RendererCommit { get; set; }
        public int Renderers { get; set; }
        public int GpuWs { get; set; }
        public int GpuCommit { get; set; }
        public int BrowserWs { get; set; }
        public int BrowserCommit { get; set; }
        public int OtherWs { get; set; }
        public int OtherCommit { get; set; }
        public int HeapUsed { get; set; }
        public int HeapTotal { get; set; }
        public int Nodes { get; set; }
        public int Documents { get; set; }
        public int Listeners { get; set; }
        public bool Low { get; set; }
        public int TotalWs => RendererWs + GpuWs + BrowserWs + OtherWs;
        public int TotalCommit => RendererCommit + GpuCommit + BrowserCommit + OtherCommit;
        public override string ToString() =>
            $"renderer {RendererWs}/{RendererCommit}{(Renderers > 1 ? " (" + Renderers + ")" : "")} gpu {GpuWs}/{GpuCommit} browser {BrowserWs}/{BrowserCommit} other {OtherWs}/{OtherCommit} MB (working set/commit)"
          + $" | heap {HeapUsed} of {HeapTotal}, nodes {Nodes}, listeners {Listeners} | target {(Low ? "low" : "normal")}";
    }

    public sealed partial class DiscordHost
    {
        /// <summary>
        /// WebView2's memory target for this page: Low makes the browser give memory back (caches purged, working sets trimmed; pages come back
        /// by page fault) while scripts keep running — for a page nobody looks at. Kept across a recreate.
        /// </summary>
        public bool LowMemory
        {
            get => _lowMemory;
            set
            {
                if (_lowMemory == value) return;
                _lowMemory = value;
                View.Dispatcher.Invoke(() => { if (IsReady && View.CoreWebView2 != null) ApplyMemoryTarget(View.CoreWebView2); });
            }
        }
        private bool _lowMemory;
        private void ApplyMemoryTarget(CoreWebView2 cw)
        {
            var want = _lowMemory ? CoreWebView2MemoryUsageTargetLevel.Low : CoreWebView2MemoryUsageTargetLevel.Normal;
            try { if (cw.MemoryUsageTargetLevel != want) { cw.MemoryUsageTargetLevel = want; Log?.Invoke("memory target " + (_lowMemory ? "low" : "normal")); } }
            catch (Exception ex) { Log?.Invoke("memory target: " + ex.Message); }
        }

        /// <summary>What the session's processes hold right now; null while it does not run. Process counters are read by pid (a Process object's
        /// memory properties snapshot every process: 150–220 ms each from Playnite).</summary>
        public async Task<WebMemory> MemoryAsync()
        {
            if (_disposed || !IsReady) return null;
            var view = View;
            var procs = await view.Dispatcher.InvokeAsync(() =>
            {
                var list = new List<KeyValuePair<int, CoreWebView2ProcessKind>>();
                var cw = ReferenceEquals(view, View) ? view.CoreWebView2 : null; if (cw == null) return list;
                foreach (var p in cw.Environment.GetProcessInfos()) list.Add(new KeyValuePair<int, CoreWebView2ProcessKind>(p.ProcessId, p.Kind));
                return list;
            });
            if (procs.Count == 0) return null;
            var m = new WebMemory { Low = _lowMemory };
            await Task.Run(() =>
            {
                foreach (var p in procs)
                {
                    if (!Counters(p.Key, out var ws, out var commit)) continue;
                    switch (p.Value)
                    {
                        case CoreWebView2ProcessKind.Renderer: m.RendererWs += ws; m.RendererCommit += commit; m.Renderers++; break;
                        case CoreWebView2ProcessKind.Gpu: m.GpuWs += ws; m.GpuCommit += commit; break;
                        case CoreWebView2ProcessKind.Browser: m.BrowserWs += ws; m.BrowserCommit += commit; break;
                        default: m.OtherWs += ws; m.OtherCommit += commit; break;
                    }
                }
            });
            try
            {
                await CdpAsync("Performance.enable", "{}");
                foreach (var t in (JObject.Parse(await CdpAsync("Performance.getMetrics", "{}"))["metrics"] as JArray) ?? new JArray())
                {
                    var v = (double?)t["value"] ?? 0;
                    switch ((string)t["name"])
                    {
                        case "JSHeapUsedSize": m.HeapUsed = (int)(v / 1048576); break;
                        case "JSHeapTotalSize": m.HeapTotal = (int)(v / 1048576); break;
                        case "Nodes": m.Nodes = (int)v; break;
                        case "Documents": m.Documents = (int)v; break;
                        case "JSEventListeners": m.Listeners = (int)v; break;
                    }
                }
                await CdpAsync("Performance.disable", "{}");
            }
            catch (Exception ex) when (ex is InvalidOperationException || ex is OperationCanceledException || ex is COMException) { }   // the page left meanwhile: the process counters stand
            return m;
        }

        private static bool Counters(int pid, out int wsMb, out int commitMb)
        {
            wsMb = commitMb = 0;
            var h = OpenProcess(0x1000 /*PROCESS_QUERY_LIMITED_INFORMATION*/, false, pid); if (h == IntPtr.Zero) return false;
            try
            {
                var c = new MemoryCounters { cb = (uint)Marshal.SizeOf(typeof(MemoryCounters)) };
                if (!GetProcessMemoryInfo(h, ref c, c.cb)) return false;
                wsMb = (int)((ulong)c.WorkingSetSize / 1048576); commitMb = (int)((ulong)c.PrivateUsage / 1048576);   // x86 caller: sizes above 4 GB arrive capped
                return true;
            }
            finally { CloseHandle(h); }
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct MemoryCounters
        {
            public uint cb, PageFaultCount;
            public UIntPtr PeakWorkingSetSize, WorkingSetSize, QuotaPeakPagedPoolUsage, QuotaPagedPoolUsage, QuotaPeakNonPagedPoolUsage, QuotaNonPagedPoolUsage, PagefileUsage, PeakPagefileUsage, PrivateUsage;
        }
        [DllImport("kernel32.dll")] private static extern IntPtr OpenProcess(uint access, bool inherit, int pid);
        [DllImport("kernel32.dll")] private static extern bool CloseHandle(IntPtr h);
        [DllImport("psapi.dll")] private static extern bool GetProcessMemoryInfo(IntPtr h, ref MemoryCounters c, uint cb);
    }
}

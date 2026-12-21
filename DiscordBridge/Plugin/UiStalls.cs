using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Reflection;
using System.Threading;
using System.Windows.Threading;

namespace DiscordBridge
{
    /// <summary>
    /// Playnite's UI thread, watched: a ping posted at Normal every 100 ms that waits ≥ 250 ms → "[perf] ui stall N ms during <open spans>"
    /// (every stall in the first two minutes, ≥ 1 s after), and every dispatcher operation ≥ 100 ms → "[perf] ui op N ms <async method>"
    /// (any plugin's: a stall of another extension names its type). Type and method names only, never data.
    /// Playnite builds every extension and runs every OnApplicationStarted without returning to the dispatcher: the first ping waits for all
    /// of it (a user's 6–12 s "stall" began with our constructor) → `Stage` names that wait; our own share is the "[perf] start" lines.
    /// </summary>
    internal static class UiStalls
    {
        private const int PingMs = 100, StallMs = 250, LateStallMs = 1000, OpMs = 100, EarlyMs = 120000, StackMs = 5000, StacksPerRun = 5;
        private static int _stacks;
        private static Dispatcher _ui;
        private static readonly Stopwatch Since = new Stopwatch();
        private static readonly Stack<(DispatcherOperation op, long start)> Running = new Stack<(DispatcherOperation, long)>();
        private static readonly Action Ping = () => { };
        /// <summary>What the UI thread is busy with as a whole (Playnite's start), named on a stall whose ping was posted during it; null = none.</summary>
        public static volatile string Stage;

        public static void Start(Dispatcher ui)
        {
            if (ui == null || _ui != null) return;
            _ui = ui; Since.Start();
            ui.Hooks.OperationStarted += (s, e) => Running.Push((e.Operation, Since.ElapsedMilliseconds));
            ui.Hooks.OperationCompleted += (s, e) => Ended(e.Operation);
            ui.Hooks.OperationAborted += (s, e) => Ended(e.Operation);
            new Thread(Watch) { IsBackground = true, Name = "DiscordBridge ui watch", Priority = ThreadPriority.AboveNormal }.Start();
        }

        private static void Ended(DispatcherOperation op)
        {
            while (Running.Count > 0)
            {   // an aborted or nested operation may never report its own end: unwind to this one
                var (o, start) = Running.Pop();
                if (o != op) continue;
                var ms = Since.ElapsedMilliseconds - start;
                if (ms >= OpMs) BridgeLog.Instance.Info("[perf] ui op " + ms + " ms " + Describe(op) + " (" + op.Priority + ")");
                return;
            }
        }

        private static void Watch()
        {
            while (!_ui.HasShutdownStarted)
            {
                Thread.Sleep(PingMs);   // the probe's own cadence, not a wait for state
                var sw = Stopwatch.StartNew(); var stage = Stage;
                DispatcherOperation op;
                try { op = _ui.BeginInvoke(DispatcherPriority.Normal, Ping); } catch { return; }
                string spans = null;   // read once: read until one opened, a start's stall named the span opened at its end ("desktop attach 10")
                var stacked = stage != null;   // Playnite's start: its own work, not ours
                while (op.Status == DispatcherOperationStatus.Pending)
                {
                    Thread.Sleep(10);
                    if (spans == null && sw.ElapsedMilliseconds >= StallMs) spans = BridgeLog.OpenSpans();   // taken while it lasts: a span may close at its end
                    if (!stacked && sw.ElapsedMilliseconds >= StackMs) { stacked = true; LogStack(sw.ElapsedMilliseconds); }
                    if (_ui.HasShutdownStarted) return;
                }
                var ms = sw.ElapsedMilliseconds;
                if (ms >= (Since.ElapsedMilliseconds < EarlyMs ? StallMs : LateStallMs))
                    BridgeLog.Instance.Info("[perf] ui stall " + ms + " ms during " + (stage != null ? stage : string.IsNullOrEmpty(spans) ? "no span" : spans));
            }
        }

        /// <summary>
        /// A stall past 5 s: the UI thread's managed stack, once per stall, at most 5 per run. A 122 s stall after a click on a call's video logged
        /// no "ui op" (the block was outside any operation the hooks saw end) and no span: only its stack can name it. Suspend + StackTrace is
        /// .NET Framework's one way to read another thread's stack; the thread is resumed in `finally`. Frames are type + method names only.
        /// </summary>
        private static void LogStack(long ms)
        {
            if (++_stacks > StacksPerRun) return;
            var t = _ui.Thread; StackTrace trace = null; string error = null;
#pragma warning disable 618
            try
            {
                t.Suspend();
                try { trace = new StackTrace(t, false); }
                finally { t.Resume(); }
            }
            catch (Exception ex) { error = ex.GetType().Name + ": " + ex.Message; }
#pragma warning restore 618
            if (trace == null) { BridgeLog.Instance.Info("[perf] ui stall stack after " + ms + " ms: unreadable (" + error + ")"); return; }
            var frames = new List<string>();
            foreach (var f in trace.GetFrames() ?? new StackFrame[0])
            {
                var m = f.GetMethod(); if (m == null) continue;
                frames.Add((m.DeclaringType == null ? "" : Machine(m.DeclaringType) + ".") + m.Name);
                if (frames.Count == 60) { frames.Add("…"); break; }
            }
            BridgeLog.Instance.Info("[perf] ui stall stack after " + ms + " ms: " + string.Join(" < ", frames));
        }

        // DispatcherOperation keeps its delegate private; an await's continuation is a post whose state holds MoveNextRunner → the state machine
        private static readonly FieldInfo MethodField = typeof(DispatcherOperation).GetField("_method", BindingFlags.Instance | BindingFlags.NonPublic);
        private static readonly FieldInfo TickField = typeof(DispatcherTimer).GetField("Tick", BindingFlags.Instance | BindingFlags.NonPublic);
        private static readonly FieldInfo ArgsField = typeof(DispatcherOperation).GetField("_args", BindingFlags.Instance | BindingFlags.NonPublic);

        private static string Describe(DispatcherOperation op)
        {
            try
            {
                var d = MethodField?.GetValue(op) as Delegate;
                var args = ArgsField?.GetValue(op);
                return Name(args, 0) ?? Name(d, 0) ?? "?";
            }
            catch { return "?"; }
        }

        private static string Name(object o, int depth)
        {
            if (o == null || depth > 4) return null;
            if (o is System.Runtime.CompilerServices.IAsyncStateMachine) return Machine(o.GetType());
            if (o is DispatcherTimer timer)
            {   // FireTick's target: name the Tick handlers (whoever owns the timer), never the dispatcher's own fields
                var tick = TickField?.GetValue(timer) as Delegate;
                return tick == null ? "DispatcherTimer (no handler)" : "tick " + string.Join(" + ", Array.ConvertAll(tick.GetInvocationList(), h => Name(h, depth + 1) ?? h.Method.Name)) + " every " + timer.Interval.TotalMilliseconds + " ms";
            }
            if (o is Dispatcher) return null;
            if (o is Delegate d)
            {
                var inner = Name(d.Target, depth + 1);
                if (inner != null) return inner;
                var m = d.Method; if (m.DeclaringType == typeof(UiStalls)) return null;
                return m.DeclaringType?.FullName == null ? m.Name : Machine(m.DeclaringType) + "." + m.Name;
            }
            if (o is object[] arr) { foreach (var a in arr) { var n = Name(a, depth + 1); if (n != null) return n; } return null; }
            var t = o.GetType();
            if (t.Namespace?.StartsWith("System") != true) return null;
            foreach (var f in t.GetFields(BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public))
            {   // MoveNextRunner.m_stateMachine, ContinuationWrapper.m_continuation, AwaitTaskContinuation.m_action, a closure's captured action
                if (f.FieldType.IsValueType || f.FieldType == typeof(string)) continue;
                var n = Name(f.GetValue(o), depth + 1); if (n != null) return n;
            }
            return null;
        }

        /// <summary>`Ns.Type+&lt;BootedAsync&gt;d__12` → "Type.BootedAsync"; other types by full name.</summary>
        private static string Machine(Type t)
        {
            var n = t.Name;
            if (n.StartsWith("<") && t.DeclaringType != null) { var end = n.IndexOf('>'); return t.DeclaringType.FullName + "." + n.Substring(1, end - 1); }
            if (n.StartsWith("<") && t.DeclaringType == null) return n;
            return t.FullName;
        }
    }
}

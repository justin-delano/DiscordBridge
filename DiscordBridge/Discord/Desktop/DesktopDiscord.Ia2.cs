using System;
using System.Collections.Generic;
using System.Linq;
using Accessibility;

namespace DiscordBridge
{
    public sealed partial class DesktopDiscord
    {
        /// <summary>
        /// MSAA root of the web content (`Ia2`), null when Chromium offers none: the render widget's (`Chrome_RenderWidgetHostHWND`) when that
        /// child window exists, else the document node under the top-level window's (Discord also runs without the legacy child window).
        /// Kept per window and thread while it answers (the fallback walk reads ~6 levels of the window's MSAA tree): an MSAA object used from
        /// another thread than the one that obtained it can fail its casts (InvalidCastException in `get_accRole`).
        /// </summary>
        internal IAccessible Ia2Root()
        {
            var main = MainHwnd();
            var thread = System.Threading.Thread.CurrentThread.ManagedThreadId;
            lock (_ia2RootLock) if (_ia2Root != null && _ia2RootOf == main && _ia2RootThread == thread && Ia2.Role(_ia2Root) != 0) return _ia2Root;
            var root = FindIa2Root(main);
            lock (_ia2RootLock) { _ia2Root = root; _ia2RootOf = main; _ia2RootThread = thread; }
            return root;
        }
        private readonly object _ia2RootLock = new object();
        private IAccessible _ia2Root; private IntPtr _ia2RootOf; private int _ia2RootThread;
        private IAccessible FindIa2Root(IntPtr main)
        {
            var legacy = Children(main).FirstOrDefault(c => c.Item2 == "Chrome_RenderWidgetHostHWND")?.Item1 ?? IntPtr.Zero;
            if (legacy != IntPtr.Zero) return Ia2.Root(legacy);
            var level = new List<IAccessible>(); var top = Ia2.Root(main); if (top != null) level.Add(top);
            for (var depth = 0; depth < 8 && level.Count > 0; depth++)
            {
                var next = new List<IAccessible>();
                foreach (var a in level)
                    foreach (var k in Ia2.Children(a)) { if (Ia2.Role(k) == Ia2.RoleDocument) return k; next.Add(k); }
                level = next;
            }
            return null;
        }
    }
}

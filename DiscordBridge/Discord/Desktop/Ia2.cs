using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using Accessibility;

namespace DiscordBridge
{
    /// <summary>
    /// MSAA + IAccessible2 on Chromium's web content (root: `DesktopDiscord.Ia2Root`). IA2 object attributes carry the DOM's `src` (every
    /// `img`), `id`, `class` and `tag`; UIA exposes none of `src` (and `LegacyIAccessible.GetIAccessible()` is null). Reads only, no focus.
    /// Each call crosses into Discord's browser process (~0.6–1 ms; the whole tree ≈ 1,250 nodes, 0.4–2.4 s) → every walk is scoped.
    /// </summary>
    internal static class Ia2
    {
        [ComImport, Guid("6d5140c1-7436-11ce-8034-00aa006009fa"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface IServiceProvider { [PreserveSig] int QueryService(ref Guid s, ref Guid r, out IntPtr o); }
        [DllImport("oleacc.dll")] private static extern int AccessibleObjectFromWindow(IntPtr h, uint id, ref Guid iid, [MarshalAs(UnmanagedType.Interface)] out object acc);
        [DllImport("oleacc.dll")] private static extern int AccessibleChildren(IAccessible acc, int start, int count, [Out, MarshalAs(UnmanagedType.LPArray, SizeParamIndex = 4)] object[] kids, out int got);
        [UnmanagedFunctionPointer(CallingConvention.StdCall)] private delegate int GetBstr(IntPtr self, [MarshalAs(UnmanagedType.BStr)] out string s);
        private static readonly Guid IidAccessible = new Guid("618736e0-3c3d-11cf-810c-00aa00389b71"), IidAccessible2 = new Guid("E89F726E-C4F4-4c19-BB19-B647D7FA8478");
        public const int RoleGraphic = 40, RoleDocument = 15, RoleText = 41, RoleLink = 30;
        /// <summary>A snapshot node whose role was not read (`DesktopDiscord.SnapIa`): an element that is neither text, graphic nor link.</summary>
        public const int RoleUnread = -1;
        private const int Self = 0;   // CHILDID_SELF
        /// <summary>
        /// A node that no longer answers: COMException (it left the tree) or InvalidCastException — the runtime's cast of an MSAA object used
        /// outside the apartment that obtained it (seen as `get_accRole` failing in the media read). Either way the caller finds the node again.
        /// </summary>
        private static bool Gone(Exception ex) => ex is COMException || ex is InvalidCastException;

        /// <summary>The render widget's document root (OBJID_CLIENT), null when Chromium offers none.</summary>
        public static IAccessible Root(IntPtr renderWidget)
        {
            var iid = IidAccessible;
            try { return renderWidget != IntPtr.Zero && AccessibleObjectFromWindow(renderWidget, 0xFFFFFFFC, ref iid, out var o) == 0 ? o as IAccessible : null; }
            catch (Exception ex) when (Gone(ex)) { return null; }
        }

        /// <summary>IAccessible2::get_attributes (vtable slot 45), raw: `key:value;` pairs with `\` escapes.</summary>
        public static string Raw(IAccessible acc)
        {
            if (!(acc is IServiceProvider sp)) return null;
            var g = IidAccessible2;
            try
            {
                if (sp.QueryService(ref g, ref g, out var p) != 0 || p == IntPtr.Zero) return null;
                try { var fn = Marshal.ReadIntPtr(Marshal.ReadIntPtr(p), 45 * IntPtr.Size); return ((GetBstr)Marshal.GetDelegateForFunctionPointer(fn, typeof(GetBstr)))(p, out var a) == 0 ? a : null; }
                finally { Marshal.Release(p); }
            }
            catch (Exception ex) when (Gone(ex)) { return null; }   // the node left the tree
        }

        public static Dictionary<string, string> Attributes(IAccessible acc) => Parse(Raw(acc));

        private static readonly Guid IidAccessibleText = new Guid("24FD2FFB-3AAD-4a08-8335-A3AD89C0FB4B");
        [UnmanagedFunctionPointer(CallingConvention.StdCall)] private delegate int GetTextAttributes(IntPtr self, int offset, out int start, out int end, [MarshalAs(UnmanagedType.BStr)] out string s);

        /// <summary>IAccessibleText::get_attributes (vtable slot 4) at `offset`, raw: Chromium's computed text style of the run there
        /// (`color:rgb(r\,g\,b);font-weight:…`); null when the node offers no IAccessibleText.</summary>
        public static string TextAttributes(IAccessible acc, int offset = 0)
        {
            if (!(acc is IServiceProvider sp)) return null;
            var s = IidAccessible2; var t = IidAccessibleText;
            try
            {
                if (sp.QueryService(ref s, ref t, out var p) != 0 || p == IntPtr.Zero) return null;
                try { var fn = Marshal.ReadIntPtr(Marshal.ReadIntPtr(p), 4 * IntPtr.Size); return ((GetTextAttributes)Marshal.GetDelegateForFunctionPointer(fn, typeof(GetTextAttributes)))(p, offset, out _, out _, out var a) == 0 ? a : null; }
                finally { Marshal.Release(p); }
            }
            catch (Exception ex) when (Gone(ex)) { return null; }
        }

        /// <summary>`key:value;key:value` with `\:` `\;` `\=` `\,` `\\` escapes (IA2 object attributes) → map; later keys win.</summary>
        public static Dictionary<string, string> Parse(string raw)
        {
            var map = new Dictionary<string, string>(StringComparer.Ordinal);
            if (string.IsNullOrEmpty(raw)) return map;
            var key = new StringBuilder(); var value = new StringBuilder(); var inValue = false;
            void Flush() { if (key.Length > 0) map[key.ToString()] = value.ToString(); key.Clear(); value.Clear(); inValue = false; }
            for (var i = 0; i < raw.Length; i++)
            {
                var c = raw[i];
                if (c == '\\' && i + 1 < raw.Length) { (inValue ? value : key).Append(raw[++i]); continue; }
                if (c == ';') { Flush(); continue; }
                if (c == ':' && !inValue) { inValue = true; continue; }
                (inValue ? value : key).Append(c);
            }
            Flush();
            return map;
        }

        public static int Role(IAccessible acc) { try { return acc.get_accRole(Self) is int r ? r : 0; } catch (Exception ex) when (Gone(ex)) { return 0; } }
        public static string Name(IAccessible acc) { try { return acc.get_accName(Self); } catch (Exception ex) when (Gone(ex)) { return null; } }
        public static string Value(IAccessible acc) { try { return acc.get_accValue(Self); } catch (Exception ex) when (Gone(ex)) { return null; } }
        public static IAccessible Parent(IAccessible acc) { try { return acc.accParent as IAccessible; } catch (Exception ex) when (Gone(ex)) { return null; } }
        /// <summary>The focused node under `acc` (MSAA accFocus), null when none or a simple child id.</summary>
        public static IAccessible Focus(IAccessible acc) { try { return acc.accFocus as IAccessible; } catch (Exception ex) when (Gone(ex)) { return null; } }

        /// <summary>Screen rectangle (x, y, w, h); null when the node is gone.</summary>
        public static int[] Location(IAccessible acc)
        {
            try { acc.accLocation(out var x, out var y, out var w, out var h, Self); return new[] { x, y, w, h }; }
            catch (Exception ex) when (Gone(ex)) { return null; }
        }

        public static List<IAccessible> Children(IAccessible acc)
        {
            var list = new List<IAccessible>();
            try
            {
                var n = acc.accChildCount; if (n <= 0) return list;
                var kids = new object[n]; if (AccessibleChildren(acc, 0, n, kids, out var got) != 0) return list;
                for (var i = 0; i < got; i++) if (kids[i] is IAccessible k) list.Add(k);   // Chromium returns objects; an int is a simple element
            }
            catch (Exception ex) when (Gone(ex)) { }
            return list;
        }

        /// <summary>The deepest node Chromium hit-tests at a screen point (its cached tree, no rendering), null when none.</summary>
        public static IAccessible HitTest(IAccessible root, int x, int y)
        {
            try
            {
                IAccessible at = root;
                for (var i = 0; i < 64; i++)
                {
                    var hit = at.accHitTest(x, y);
                    if (!(hit is IAccessible next) || ReferenceEquals(next, at)) return at;
                    at = next;
                }
                return at;
            }
            catch (Exception ex) when (Gone(ex)) { return null; }
        }

        /// <summary>`at` when it is a graphic, else its graphic descendants down to `depth` levels, in document order.</summary>
        public static IEnumerable<IAccessible> Graphics(IAccessible at, int depth)
        {
            if (at == null) yield break;
            if (Role(at) == RoleGraphic) { yield return at; yield break; }
            if (depth <= 0) yield break;
            foreach (var k in Children(at)) foreach (var g in Graphics(k, depth - 1)) yield return g;
        }

        /// <summary>
        /// The image Chromium hit-tests at a screen point (or one ≤ 2 levels under the hit node) whose accName passes `name` — the caller's identity
        /// check against the element it already knows (UIA name), so a neighbour or an overlay is never taken; its attributes, else null.
        /// </summary>
        public static Dictionary<string, string> ImageAt(IAccessible root, int x, int y, Func<string, bool> name)
        {
            foreach (var g in Graphics(HitTest(root, x, y), 2)) if (name(Name(g))) return Attributes(g);
            return null;
        }

        /// <summary>The page's layers down to the chat column, outermost first (as `DesktopDiscord.CallScopes`).</summary>
        private static readonly string[] ToChat = { "app_", "layers_", "baseLayer_", "container_", "base_", "page_", "chat_" };

        /// <summary>
        /// The elements whose children are message rows (`id` = `chat-messages-…`), by structure alone — no screen point: down `ToChat` (each layer
        /// ≤ 4 levels under the one before; a layer not found = the search goes on from the last one found), then breadth-first, never into a
        /// row list. A thread beside its parent gives two. `spent` ends the walk early.
        /// </summary>
        internal static List<T> ChatLists<T>(T root, Func<T, List<T>> kids, Func<T, Dictionary<string, string>> at, Func<bool> spent) where T : class
        {
            var from = root;
            foreach (var token in ToChat)
            {
                T found = null; var level = new List<T> { from };
                for (var depth = 0; depth < 4 && found == null && level.Count > 0 && !spent(); depth++)
                {
                    var next = new List<T>();
                    foreach (var n in level) { next.AddRange(kids(n)); if ((found = next.FirstOrDefault(k => HasClass(at(k), token))) != null) break; }
                    level = next;
                }
                if (found == null) continue;
                from = found;
            }
            var lists = new List<T>(); var queue = new Queue<T>(); queue.Enqueue(from);
            while (queue.Count > 0 && !spent())
            {
                var n = queue.Dequeue(); var ks = kids(n);
                if (ks.Any(k => at(k).TryGetValue("id", out var id) && id.StartsWith("chat-messages-"))) lists.Add(n);
                else foreach (var k in ks) queue.Enqueue(k);
            }
            return lists;
        }

        /// <summary>Depth-first: `visit` every node; `descend` decides whether its children are walked. `cap` bounds the nodes read.</summary>
        public static int Walk(IAccessible from, Func<IAccessible, Dictionary<string, string>, bool> descend, Action<IAccessible, Dictionary<string, string>> visit, int cap = 4000)
        {
            var count = 0;
            void Go(IAccessible o, int depth)
            {
                if (depth > 80 || ++count > cap) return;
                var at = Attributes(o); visit?.Invoke(o, at);
                if (descend == null || descend(o, at)) foreach (var k in Children(o)) Go(k, depth + 1);
            }
            if (from != null) Go(from, 0);
            return count;
        }

        /// <summary>The class attribute's tokens contain one starting with `prefix` (CSS module names: `name_hash`).</summary>
        public static bool HasClass(Dictionary<string, string> at, string prefix)
        {
            return at != null && at.TryGetValue("class", out var cls) && DesktopDiscord.HasClass(cls, prefix);
        }

        /// <summary>An element's `src`; null without one or for a `data:` placeholder (`MediaUrls.Real`): the next image in the subtree is the file.</summary>
        public static string Src(Dictionary<string, string> at) => at != null && at.TryGetValue("src", out var s) && MediaUrls.Real(s).Length > 0 ? s : null;
    }
}

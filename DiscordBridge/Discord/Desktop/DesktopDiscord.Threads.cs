using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;
using FlaUI.Core.AutomationElements;
using FlaUI.Core.Definitions;

namespace DiscordBridge
{
    /// <summary>
    /// Threads of a text channel, the web's classes (Scripts.Threads): the box under a message = a Button child of `message-accessories-&lt;mid&gt;` with
    /// a `cta_` Group; a press opens Discord's side panel (`/channels/&lt;g&gt;/&lt;parent&gt;/threads/&lt;thread&gt;`), the panel's title (`titleWrapper_`, the last
    /// one) shows it in full view. The header's Threads button = the `iconWrapper_` Button with an `icon_` token; its popout's `list_` Group holds
    /// section Texts (Discord's words) and row Buttons (`container_`, a `threadNameLine_` Text = the name; no id). Posted clicks only (no focus).
    /// </summary>
    public sealed partial class DesktopDiscord
    {
        private static readonly Regex SidePanel = new Regex(@"^/channels/\d+/\d+/threads/(\d+)", RegexOptions.Compiled);

        /// <summary>The box under `messageId` pressed, then the side panel's title: the thread's path in full view, null when a step did not land.</summary>
        public string OpenThread(string messageId) => WithShown("desktop thread", (string)null, (h, ghost) =>
        {
            AutomationElement Box()
            {
                try { return Row(messageId)?.FindAllDescendants(_cf.ByControlType(ControlType.Button)).FirstOrDefault(b => b.FindAllChildren().Any(c => HasClass(c, "cta_"))); }
                catch { return null; }
            }
            string side = null;
            var opened = false;
            for (var i = 0; i < 2 && !opened; i++)   // a press right after PostClick scrolled the row into view can be lost: once more
            {
                if (!PostClick(h, Box(), "desktop thread box " + messageId)) return null;
                opened = WaitFor(() => SidePanel.IsMatch(side = DocumentPath() ?? ""), i == 0 ? 1200 : 2000);
            }
            if (!opened) { Log?.Invoke("desktop thread box " + messageId + ": no side panel"); return null; }
            return FullView(h, SidePanel.Match(side).Groups[1].Value);
        });

        private string FullView(IntPtr h, string thread)
        {
            AutomationElement Title() { try { return _win.FindAllDescendants(_cf.ByControlType(ControlType.Button)).LastOrDefault(b => HasClass(b, "titleWrapper_")); } catch { return null; } }
            if (!PostClick(h, Title(), "desktop thread panel title")) return null;
            string path = null;
            var ok = WaitFor(() => { path = DocumentPath() ?? ""; return path.EndsWith("/" + thread) && !SidePanel.IsMatch(path); }, 2000);
            Log?.Invoke("desktop thread " + thread + (ok ? " in full view" : ": still " + path));
            return ok ? path : null;
        }

        /// <summary>The thread or post Discord shows in its side panel (path `/channels/&lt;g&gt;/&lt;parent&gt;/threads/&lt;id&gt;`); null without one.</summary>
        public string PanelThread() { var m = SidePanel.Match(DocumentPath() ?? ""); return m.Success ? m.Groups[1].Value : null; }
        private AutomationElement PanelTitle() { try { return _win.FindAllDescendants(_cf.ByControlType(ControlType.Button)).LastOrDefault(b => HasClass(b, "titleWrapper_")); } catch { return null; } }
        /// <summary>The panel header (`container_ themed_`, the title's control-view parent) holds `iconWrapper_` Buttons [More (ExpandCollapse), Close].</summary>
        private AutomationElement PanelClose()
        {
            try
            {
                var title = PanelTitle(); var head = title == null ? null : _uia.TreeWalkerFactory.GetControlViewWalker().GetParent(title);
                return head?.FindAllChildren(_cf.ByControlType(ControlType.Button)).LastOrDefault(b => HasClass(b, "iconWrapper_") && !b.Patterns.ExpandCollapse.IsSupported);
            }
            catch { return null; }
        }
        /// <summary>The side panel left by its title (`full`: done = the thread's own path) or its Close (done = the parent's path).</summary>
        public bool LeavePanel(bool full)
        {
            if (!Ready()) return false;
            var path = DocumentPath() ?? ""; var m = SidePanel.Match(path);
            if (!m.Success) { Log?.Invoke("desktop side panel: none open (" + path + ")"); return false; }
            var thread = m.Groups[1].Value; var parent = path.Substring(0, path.IndexOf("/threads/", StringComparison.Ordinal));
            return Press(full ? PanelTitle() : PanelClose(), "desktop side panel " + (full ? "full view" : "close"),
                () => { var p = DocumentPath() ?? ""; return full ? p.EndsWith("/" + thread) && !SidePanel.IsMatch(p) : p == parent; }, 2000);
        }

        private AutomationElement ThreadsButton()
        {
            try { return _win.FindAllDescendants(_cf.ByControlType(ControlType.Button)).FirstOrDefault(b => HasClass(b, "iconWrapper_") && HasClass(b, "icon_")); }
            catch { return null; }
        }
        /// <summary>The popout's first row (a `container_` Button over a `threadNameLine_` Text); null while the popout is closed.</summary>
        private AutomationElement ThreadsList()
        {
            try { return _win.FindAllDescendants(_cf.ByControlType(ControlType.Button)).FirstOrDefault(b => HasClass(b, "container_") && ThreadName(b) != null); }
            catch { return null; }
        }
        private string ThreadName(AutomationElement row)
        {
            try { var t = row.FindAllChildren().FirstOrDefault(c => c.ControlType == ControlType.Text && HasClass(c, "threadNameLine_")); return t == null ? null : N(t); }
            catch { return null; }
        }
        /// <summary>`ThreadName` over a node: its control-view child Text `threadNameLine_`.</summary>
        private static string ThreadName(Node row) => row.Kids.FirstOrDefault(c => c.Type == ControlType.Text && c.Has("threadNameLine_"))?.Name;
        /// <summary>The rows in order with the section above each: the first row's raw siblings are the section headers (a Text: the web's
        /// `sectionHeader_` div holds only text) and rows.</summary>
        private List<(string name, string section, AutomationElement row)> ThreadRows()
        {
            var out_ = new List<(string, string, AutomationElement)>(); var first = ThreadsList(); if (first == null) return out_;
            try
            {
                var raw = _uia.TreeWalkerFactory.GetRawViewWalker(); var parent = raw.GetParent(first);
                var kids = new List<AutomationElement>();
                for (var c = raw.GetFirstChild(parent); c != null; c = raw.GetNextSibling(c)) kids.Add(c);
                foreach (var r in ThreadRowsOf(SnapOf(parent))) if (r.at < kids.Count) out_.Add((r.name, r.section, kids[r.at]));
            }
            catch (Exception ex) { Log?.Invoke("desktop threads: " + ex.Message); }
            return out_;
        }
        /// <summary>`ThreadRows` over the rows' raw parent: each row's name, section and raw child index.</summary>
        private static List<(string name, string section, int at)> ThreadRowsOf(Node parent)
        {
            var out_ = new List<(string, string, int)>(); if (parent == null) return out_;
            var section = "";
            for (var i = 0; i < parent.Raw.Count; i++)
            {
                var c = parent.Raw[i];
                if (c.Type == ControlType.Text) section = c.Name;
                else if (c.Type == ControlType.Button && ThreadName(c) is string name) out_.Add((name, section, i));
            }
            return out_;
        }
        /// <summary>The open popout's rows as rendered (one state: no press, no paging); empty while it is closed.</summary>
        internal List<ChannelInfo> RenderedThreads() => Ready() ? ThreadRows().Select(r => ChannelInfo.Listed(r.name, r.section)).ToList() : new List<ChannelInfo>();
        /// <summary>`RenderedThreads` over a recorded window tree.</summary>
        internal static List<ChannelInfo> ParseThreads(Node root) => ThreadRowsOf(LocateThreadRows(root)).Select(r => ChannelInfo.Listed(r.name, r.section)).ToList();
        /// <summary>`ThreadsList()`'s raw parent in a recorded tree: the first control-view `container_` Button with a thread name.</summary>
        private static Node LocateThreadRows(Node root)
        {
            var first = root.First(b => b.Type == ControlType.Button && b.Has("container_") && ThreadName(b) != null);
            return first == null ? null : RawPairs(root).First(p => ReferenceEquals(p.node, first)).parent;
        }
        /// <summary>The popout shows: its button expanded (aria-expanded; a channel without threads opens an empty popout, which read as closed by
        /// rows — pressed again, or left open over the window: the web's own run left it open), or its rows.</summary>
        private bool ThreadsShown()
        {
            var b = ThreadsButton();
            return b != null && ExpandOf(Prop<object>(b, _uia.PropertyLibrary.ExpandCollapse.ExpandCollapseState)) == ExpandCollapseState.Expanded || ThreadsList() != null;
        }
        private bool OpenThreadsPopout(IntPtr h)
        {
            if (ThreadsShown()) return true;
            for (var i = 0; i < 2; i++)   // a press right after a scroll or a ghost show can be lost
            {
                if (!PostClick(h, ThreadsButton(), "desktop threads button")) return false;
                if (WaitFor(ThreadsShown, 2000)) return true;
            }
            Log?.Invoke("desktop threads: popout did not open"); return false;
        }
        private void CloseThreadsPopout(IntPtr h)
        {
            if (!ThreadsShown()) return;
            PostKey(h, VK_ESCAPE);
            if (!WaitFor(() => !ThreadsShown(), 1000)) Log?.Invoke("desktop threads: Escape did not close the popout");
        }
        /// <summary>Scrolls the popout's last row into view; true once more rows render (Discord loads older threads at the end).</summary>
        private bool ThreadsMore()
        {
            var rows = ThreadRows(); if (rows.Count == 0 || !ScrollTo(rows[rows.Count - 1].row, "desktop threads page")) return false;
            return WaitFor(() => ThreadRows().Count > rows.Count, 2000);
        }

        /// <summary>The open channel's Threads popout read after `pages` pages, closed again; null without a Threads button.</summary>
        public List<ChannelInfo> Threads(int pages) => WithShown("desktop threads", (List<ChannelInfo>)null, (h, ghost) =>
        {
            if (!OpenThreadsPopout(h)) return null;
            try
            {
                WaitFor(() => ThreadsList() != null, 1500);   // rows arrive from Discord's server after the popout shows (none: a channel without threads)
                var last = -1; WaitFor(() => { var n = ThreadRows().Count; var same = n == last; last = n; return same && n > 0; }, 1500);
                for (var i = 0; i < pages && ThreadsMore(); i++) { }
                return ThreadRows().Select(r => ChannelInfo.Listed(r.name, r.section)).ToList();
            }
            finally { Abort.Cleanup(() => CloseThreadsPopout(h)); }
        });

        /// <summary>The popout's row named exactly `name` pressed (after up to `pages` pages): the thread's path in full view; null when absent or ambiguous.</summary>
        public string OpenListedThread(string name, int pages) => WithShown("desktop thread pick", (string)null, (h, ghost) =>
        {
            if (!OpenThreadsPopout(h)) return null;
            var last = -1; WaitFor(() => { var n = ThreadRows().Count; var same = n == last; last = n; return same && n > 0; }, 1500);
            var before = DocumentPath();
            for (var i = 0; ; i++)
            {
                var hits = ThreadRows().Where(r => r.name == name).ToList();
                if (hits.Count > 1) { Log?.Invoke("desktop threads: " + hits.Count + " named " + name); CloseThreadsPopout(h); return null; }
                if (hits.Count == 1) { if (!PostClick(h, hits[0].row, "desktop thread row " + name)) { CloseThreadsPopout(h); return null; } break; }
                if (i >= pages || !ThreadsMore()) { Log?.Invoke("desktop threads: none named " + name); CloseThreadsPopout(h); return null; }
            }
            string path = null;
            if (!WaitFor(() => (path = DocumentPath()) != before, 2000))
            {   // a press right after the popout scrolled is lost (live, both tiers): once more
                var again = ThreadRows().Where(r => r.name == name).ToList();
                Log?.Invoke("desktop threads: " + name + " pressed, the page did not move" + (again.Count == 1 ? " — pressed again" : ""));
                if (again.Count != 1 || !PostClick(h, again[0].row, "desktop thread row " + name) || !WaitFor(() => (path = DocumentPath()) != before, 2000)) { CloseThreadsPopout(h); return null; }
            }
            var side = SidePanel.Match(path ?? "");
            return side.Success ? FullView(h, side.Groups[1].Value) : path;
        });
    }
}

using System;
using System.Collections.Generic;
using System.Linq;
using FlaUI.Core;
using FlaUI.Core.AutomationElements;
using FlaUI.Core.Conditions;
using FlaUI.Core.Definitions;

namespace DiscordBridge
{
    /// <summary>
    /// Snapshots: an element's whole subtree read in one UIA round trip (a CacheRequest: subtree, raw view, no live references) and kept as
    /// `Node`s; every property a parser reads must be in the request. Also the one-call reads of every ListItem id and Hyperlink href.
    /// </summary>
    public sealed partial class DesktopDiscord
    {
        internal sealed class Node
        {
            public ControlType Type; public string Name = "", Id = "", Value = "", Help = "", Class = ""; public bool? Toggle; public bool Control = true;
            /// <summary>Screen rectangle; read only by `SnapWithRects` (empty otherwise).</summary>
            public System.Drawing.Rectangle Rect;
            /// <summary>SelectionItem.IsSelected; null without the pattern. A radio (a single-choice poll answer) has no Toggle.</summary>
            public bool? Picked;
            /// <summary>Null when the element has no ExpandCollapse pattern.</summary>
            public ExpandCollapseState? Expand;
            /// <summary>Chromium's ARIA role (UIA AriaRole: "strong", "emphasis", "code", "blockquote", "heading", "deletion"…; computed role names, no words) and
            /// a heading's level (UIA HeadingLevel, 1–9; 0 = none): the formatting tags UIA's ClassName cannot show. **spike** (formatting).</summary>
            public string Role = ""; public int Level;
            /// <summary>Raw view (what the raw tree walker sees).</summary>
            public List<Node> Raw = new List<Node>();
            /// <summary>Control view, what FindAllChildren/FindFirstDescendant search: raw children, a non-control element replaced by its own control children.
            /// The raw view has nameless Groups between a message group and its content, which made the parser skip text.</summary>
            public List<Node> Kids => _kids ?? (_kids = Raw.SelectMany(k => k.Control ? new[] { k } : (IEnumerable<Node>)k.Kids).ToList());
            private List<Node> _kids;
            /// <summary>Preorder over the control view, like UIA's FindFirst/FindAll over descendants.</summary>
            public IEnumerable<Node> Desc() { foreach (var k in Kids) { yield return k; foreach (var d in k.Desc()) yield return d; } }
            public Node First(Func<Node, bool> p) => Desc().FirstOrDefault(p);
            /// <summary>A CSS module token (`username_`), never the hash.</summary>
            public bool Has(string token) => HasClass(Class, token);
        }

        private CacheRequest _rowsRequest, _rectsRequest;
        private CacheRequest RowsRequest() => _rowsRequest ?? (_rowsRequest = SubtreeRequest(false));
        /// <summary>A whole subtree's properties in one call, without live elements; `rects` adds each element's rectangle.</summary>
        private CacheRequest SubtreeRequest(bool rects)
        {
            var cr = new CacheRequest { TreeScope = TreeScope.Element | TreeScope.Descendants, AutomationElementMode = AutomationElementMode.None, TreeFilter = TrueCondition.Default };
            var p = _uia.PropertyLibrary;
            cr.Add(p.Element.ControlType); cr.Add(p.Element.Name); cr.Add(p.Element.AutomationId); cr.Add(p.Element.HelpText); cr.Add(p.Element.IsControlElement); cr.Add(p.Element.ClassName);
            cr.Add(p.Element.AriaRole); cr.Add(p.Element.HeadingLevel); cr.Add(p.Value.Value); cr.Add(p.Toggle.ToggleState); cr.Add(p.ExpandCollapse.ExpandCollapseState); cr.Add(p.SelectionItem.IsSelected); cr.Add(p.Element.AriaProperties);
            if (rects) cr.Add(p.Element.BoundingRectangle);
            return cr;
        }
        /// <summary>UIA's HeadingLevel ids (HeadingLevel_None 80050, HeadingLevel1 80051 … 9) or FlaUI's enum → 1–9; 0 = none.</summary>
        private static int HeadingOf(object v) { int i; try { i = v == null ? 0 : Convert.ToInt32(v); } catch { return 0; } return i >= 80051 && i <= 80059 ? i - 80050 : i >= 1 && i <= 9 ? i : 0; }
        /// <summary>A cached ExpandCollapseState arrives as a plain int (no pattern: UIA's "not supported" object).</summary>
        private static ExpandCollapseState? ExpandOf(object v) => v is ExpandCollapseState s ? s : v is int i && i >= 0 && i <= 3 ? (ExpandCollapseState)i : (ExpandCollapseState?)null;
        /// <summary>An element found live, read again with its whole subtree in one call.</summary>
        private Node SnapOf(AutomationElement e)
        {
            if (e == null) return null;
            using (RowsRequest().Activate()) { var c = e.FindFirst(TreeScope.Element, TrueCondition.Default); return c == null ? null : Snap(c); }
        }
        /// <summary>`SnapOf` plus each element's rectangle (a grid whose cells are hit-tested or scrolled to).</summary>
        private Node SnapWithRects(AutomationElement e)
        {
            if (e == null) return null;
            using ((_rectsRequest ?? (_rectsRequest = SubtreeRequest(true))).Activate()) { var c = e.FindFirst(TreeScope.Element, TrueCondition.Default); return c == null ? null : Snap(c, true); }
        }
        /// <summary>Preorder over the raw view.</summary>
        private static IEnumerable<Node> RawAll(Node n) { foreach (var k in n.Raw) { yield return k; foreach (var d in RawAll(k)) yield return d; } }
        private static Node RawFirst(Node n, Func<Node, bool> p) => RawAll(n).FirstOrDefault(p);
        /// <summary>Raw-view descendants with their raw parent (the tree walker's `Parent`).</summary>
        private static IEnumerable<(Node node, Node parent)> RawPairs(Node n) { foreach (var k in n.Raw) { yield return (k, n); foreach (var p in RawPairs(k)) yield return p; } }
        private static T Cached<T>(Func<T> read, T fallback) { try { return read(); } catch { return fallback; } }
        /// <summary>Pattern properties read as properties: `Patterns.X.PatternOrDefault` asks for the pattern's availability, which is not cached.</summary>
        private static T Prop<T>(AutomationElement e, FlaUI.Core.Identifiers.PropertyId id) { try { return e.FrameworkAutomationElement.TryGetPropertyValue<T>(id, out var v) ? v : default(T); } catch { return default(T); } }
        /// <summary>UIA AriaProperties' "pressed=…" (aria-pressed): true / false, null without one ("mixed" too).</summary>
        internal static bool? Pressed(string aria)
        {
            var m = System.Text.RegularExpressions.Regex.Match(aria ?? "", @"(^|;)pressed=(true|false)(;|$)");
            return m.Success ? m.Groups[2].Value == "true" : (bool?)null;
        }
        private Node Snap(AutomationElement e) => Snap(e, false);
        private Node Snap(AutomationElement e, bool rects)
        {
            var n = new Node
            {
                Type = Cached(() => e.Properties.ControlType.ValueOrDefault, ControlType.Unknown), Name = Cached(() => e.Properties.Name.ValueOrDefault, null) ?? "",
                Id = Cached(() => e.Properties.AutomationId.ValueOrDefault, null) ?? "", Help = Cached(() => e.Properties.HelpText.ValueOrDefault, null) ?? "", Class = Cached(() => e.Properties.ClassName.ValueOrDefault, null) ?? "",
                Value = Prop<string>(e, _uia.PropertyLibrary.Value.Value) ?? "",
                // cached: an int, like ExpandCollapseState. A role=button with aria-pressed (a reaction pill) has no Toggle pattern: its ARIA
                // properties carry "pressed=true|false" (structural, no words)
                Toggle = Prop<object>(e, _uia.PropertyLibrary.Toggle.ToggleState) is object ts ? (ts is ToggleState t ? t != ToggleState.Off : ts is int ti ? ti != 0 : (bool?)null) : Pressed(Prop<string>(e, _uia.PropertyLibrary.Element.AriaProperties)),
                Expand = ExpandOf(Prop<object>(e, _uia.PropertyLibrary.ExpandCollapse.ExpandCollapseState)),
                Picked = Prop<object>(e, _uia.PropertyLibrary.SelectionItem.IsSelected) is object ps ? (ps is bool pb ? pb : ps is int pi ? pi != 0 : (bool?)null) : null,
                Control = Cached(() => e.Properties.IsControlElement.ValueOrDefault, true),
                Role = Prop<string>(e, _uia.PropertyLibrary.Element.AriaRole) ?? "", Level = HeadingOf(Prop<object>(e, _uia.PropertyLibrary.Element.HeadingLevel)),
            };
            if (rects) n.Rect = Cached(() => e.Properties.BoundingRectangle.ValueOrDefault, System.Drawing.Rectangle.Empty);
            foreach (var c in Cached(() => e.CachedChildren, new AutomationElement[0])) n.Raw.Add(Snap(c, rects));
            return n;
        }

        private CacheRequest _idRequest;
        /// <summary>Every ListItem's AutomationId in one call (a live `Id(x)` per row was one round trip each).</summary>
        private IEnumerable<string> ListItemIds()
        {
            if (_idRequest == null) { _idRequest = new CacheRequest { TreeScope = TreeScope.Element, AutomationElementMode = AutomationElementMode.None }; _idRequest.Add(_uia.PropertyLibrary.Element.AutomationId); }
            using (_idRequest.Activate())
                return _win.FindAllDescendants(_cf.ByControlType(ControlType.ListItem)).Select(li => Cached(() => li.Properties.AutomationId.ValueOrDefault, null) ?? "").ToList();
        }
        private CacheRequest _classRequest;
        private CacheRequest ClassRequest()
        {
            if (_classRequest != null) return _classRequest;
            // Full: the found elements stay live (searched again, read, clicked) — without it every live call on them failed (E_FAIL / COMException:
            // call tiles' FindFirstDescendant, the ringing Join button's box)
            var cr = new CacheRequest { TreeScope = TreeScope.Element, AutomationElementMode = AutomationElementMode.Full }; cr.Add(_uia.PropertyLibrary.Element.ClassName);
            return _classRequest = cr;
        }
        private CacheRequest _memberRequest;
        /// <summary>ClassRequest + ControlType: the member panel's rows and headers told apart in one search.</summary>
        private CacheRequest MemberRequest()
        {
            if (_memberRequest != null) return _memberRequest;
            var cr = new CacheRequest { TreeScope = TreeScope.Element, AutomationElementMode = AutomationElementMode.Full }; cr.Add(_uia.PropertyLibrary.Element.ClassName); cr.Add(_uia.PropertyLibrary.Element.ControlType);
            return _memberRequest = cr;
        }
        private CacheRequest _hrefRequest, _linkRequest;
        /// <summary>The first Hyperlink whose href's path matches, from one cached search (a live Value read per link cost two calls each, in 50 ms loops).</summary>
        private AutomationElement LinkWhere(Func<string, bool> path)
        {
            if (!Ready()) return null;
            if (_linkRequest == null) { _linkRequest = new CacheRequest { TreeScope = TreeScope.Element, AutomationElementMode = AutomationElementMode.Full }; _linkRequest.Add(_uia.PropertyLibrary.Value.Value); }
            try { using (_linkRequest.Activate()) return _win.FindAllDescendants(_cf.ByControlType(ControlType.Hyperlink)).FirstOrDefault(l => path(PathOf(Prop<string>(l, _uia.PropertyLibrary.Value.Value) ?? ""))); }
            catch { return null; }
        }
        /// <summary>Every Hyperlink's href in one call.</summary>
        private List<string> LinkHrefs()
        {
            if (_win == null) return new List<string>();
            if (_hrefRequest == null) { _hrefRequest = new CacheRequest { TreeScope = TreeScope.Element, AutomationElementMode = AutomationElementMode.None }; _hrefRequest.Add(_uia.PropertyLibrary.Value.Value); }
            using (_hrefRequest.Activate())
                return _win.FindAllDescendants(_cf.ByControlType(ControlType.Hyperlink)).Select(l => Prop<string>(l, _uia.PropertyLibrary.Value.Value) ?? "").Where(h => h.Length > 0).ToList();
        }
    }
}

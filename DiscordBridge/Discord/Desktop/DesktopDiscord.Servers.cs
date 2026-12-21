using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;
using FlaUI.Core.AutomationElements;
using FlaUI.Core.Conditions;
using FlaUI.Core.Definitions;

namespace DiscordBridge
{
    /// <summary>The server column (servers and folders) and Home.</summary>
    public sealed partial class DesktopDiscord
    {
        /// <summary>A server row's name: its `listItem__`'s hidden description Text (bare, no unread or call token), else the label's tokens minus the pack's unread term and counts.</summary>
        private string NameOf(GuildRow r) => r.Name ?? GuildNameOf(r.Label);
        private string GuildNameOf(string label)
        {
            var toks = Tokens(label);
            _terms.TryGetValue("unreadMessages", out var um);
            var name = toks.FirstOrDefault(t => !string.Equals(t.Trim(), um, StringComparison.OrdinalIgnoreCase) && !Regex.IsMatch(t.Trim(), @"^\d")) ?? toks[0];
            if (toks.Length > 1 && !ReferenceEquals(name, toks[0])) WordFallback("unreadMessages");
            return name;
        }
        public List<ServerInfo> Servers()
        {
            var out_ = new List<ServerInfo>();
            if (!Ready()) return out_;
            try
            {
                var (column, stacked) = Column(); var rows = column.Where(r => !r.IsFolder).ToList();
                // ids from the stored order only while a name has none yet (each read costs a Local Storage scan)
                var stored = stacked && rows.Any(r => GuildIdOf(NameOf(r)) == null) ? StoredOrderIds(column) : null;
                List<GuildFolders.Folder> storedFolders = null; var folders = stacked ? FolderIds(column, out storedFolders) : null;
                ServersOf(column, r => ImageUrlOf(r.El), stored, folders, out_);
                if (folders != null) GuildFolders.Fill(out_, storedFolders);
            }
            catch (Exception ex) { Log?.Invoke("servers: " + ex.Message); }
            return out_;
        }
        /// <summary>`Servers()` over a recorded window: ids only as already known, no folder rows (the stored-order and folder scans read Local
        /// Storage: live-only).</summary>
        internal List<ServerInfo> ParseServers(Node root)
        {
            var out_ = new List<ServerInfo>();
            ServersOf(ColumnOf(root).rows, r => ImageUrlOf(r.Node), null, null, out_);
            return out_;
        }
        /// <summary>The column's servers and folders; `stored` = the stored order's id per server row, learned where the icon gives none (null:
        /// none); `folders` = each folder button's id (null: folders left out).</summary>
        private void ServersOf(List<GuildRow> column, Func<GuildRow, string> iconOf, List<string> stored, Dictionary<GuildRow, string> folders, List<ServerInfo> out_)
        {
            var i = 0;
            foreach (var r in column)
            {
                if (r.IsFolder)
                {
                    if (folders?[r] is string fid) out_.Add(new ServerInfo { Id = "folder:" + fid, IsFolder = true, FolderId = fid, Expanded = r.Expanded == true, Mentions = r.Mentions ?? 0, Unread = r.Mentions > 0 });
                    continue;
                }
                var icon = iconOf(r); var gid = IdFromUrl(icon, "icons");
                var name = NameOf(r); var toks = Tokens(r.Label); var mentions = r.Mentions ?? MentionsOf(toks, name);
                if (gid == null && stored?[i] != null) Learn(gid = stored[i], name);
                i++;
                gid = gid ?? GuildIdOf(name);   // known (learned, stored, or from the web session)
                out_.Add(new ServerInfo { Id = gid ?? "name:" + name, Name = name, Label = r.Label, IconUrl = icon, Mentions = mentions, Unread = r.Mentions > 0 || UnreadOf(toks, name), Selected = r.Selected,
                                          FolderId = r.Folder == null ? null : folders?[r.Folder] });
            }
        }

        /// <summary>Badges only (the poll): no icon reads, no stored-order scan; a server whose id is not known yet is keyed by name like `Servers()`.</summary>
        public List<UnreadRow> ServerBadges()
        {
            var out_ = new List<UnreadRow>();
            if (!Ready()) return out_;
            try { var column = Column().rows; BadgesOf(column, column.Any(r => r.IsFolder) ? FolderIds(column, out _) : null, out_); }
            catch (Exception ex) { Log?.Invoke("server badges: " + ex.Message); }
            return out_;
        }
        internal List<UnreadRow> ParseServerBadges(Node root) { var out_ = new List<UnreadRow>(); BadgesOf(ColumnOf(root).rows, null, out_); return out_; }
        private void BadgesOf(List<GuildRow> column, Dictionary<GuildRow, string> folders, List<UnreadRow> out_)
        {
            foreach (var r in column)
            {
                if (r.IsFolder) { if (folders?[r] is string fid) out_.Add(new UnreadRow { Id = "folder:" + fid, Mentions = r.Mentions ?? 0, Unread = r.Mentions > 0, Collapsed = r.Expanded == null ? (bool?)null : !r.Expanded.Value }); continue; }
                var name = NameOf(r); var toks = Tokens(r.Label); var mentions = r.Mentions ?? MentionsOf(toks, name);
                out_.Add(new UnreadRow { Id = GuildIdOf(name) ?? "name:" + name, Mentions = mentions, Unread = mentions > 0 || UnreadOf(toks, name) });
            }
        }

        /// <summary>
        /// DMs with unread messages, from their pills in the server column (`#guild-list-unread-dms` > Group > `wrapper__` > Text "&lt;name&gt; , N
        /// &lt;words&gt;"): rendered whatever Discord shows, unlike the DM list. No id in UIA → `name:&lt;display name&gt;`, the VM maps it to the one DM so named.
        /// </summary>
        public List<UnreadRow> UnreadDmPills() => UnreadDmPills(out _);
        /// <summary>`read` = Discord answered (an absent stack = no unread DM); false = not ready or the read threw: absent pills say nothing.</summary>
        public List<UnreadRow> UnreadDmPills(out bool read)
        {
            var out_ = new List<UnreadRow>(); read = false;
            if (!Ready()) return out_;
            try
            {
                var stack = _win.FindFirstDescendant(_cf.ByAutomationId("guild-list-unread-dms"));
                var pills = stack == null ? out_ : ParseDmPills(SnapOf(stack));
                read = true; return pills;
            }
            catch (Exception ex) { Log?.Invoke("dm pills: " + ex.Message); }
            return out_;
        }
        /// <summary>`UnreadDmPills()` over the `#guild-list-unread-dms` node (null: none).</summary>
        internal static List<UnreadRow> ParseDmPills(Node stack)
        {
            var out_ = new List<UnreadRow>(); if (stack == null) return out_;
            // each pill's label is a token list; the bare name beside it is its tooltip (one token)
            foreach (var t in stack.Desc().Where(x => x.Type == ControlType.Text))
            {
                var toks = Tokens(t.Name); if (toks.Length < 2) continue;
                var name = toks[0].Trim(); var n = MentionsOf(toks, toks[0]);
                if (name.Length > 0) out_.Add(new UnreadRow { Id = "name:" + name, Unread = true, Mentions = Math.Max(n, 1) });
            }
            return out_;
        }
        /// <summary>`UnreadDmPills()`'s search in a recorded tree (control view, as FindFirstDescendant).</summary>
        private static Node LocateDmPills(Node root) => root?.First(x => x.Id == "guild-list-unread-dms");

        /// <summary>A server (or, in `Column`, a folder button: `IsFolder`, `Expanded` null = unknown).</summary>
        internal sealed class GuildRow { public AutomationElement El; public Node Node; public string Label; public string Name; public bool Selected; public int? Mentions; public bool IsFolder; public bool? Expanded; public GuildRow Folder; }
        /// <summary>The server column's servers, either build (`Column` without its folder buttons).</summary>
        internal List<GuildRow> GuildRows() => Column().rows.Where(r => !r.IsFolder).ToList();
        /// <summary>
        /// The server column top to bottom, either build. Older apps: `TreeItem`s with SelectionItem named "[Unread messages, ]name[, N mentions]".
        /// App 1.0.9266 (`stacked`): no tree items but folder buttons — each server is a `wrapper__` Group with Invoke inside the
        /// tree's `stack_` Group (Home sits before it, outside), name = its Text, open = the `selected__` token, mentions = a `numberBadge_` in its
        /// `listItem__` row; unread without mentions is not exposed there. Servers inside a closed folder are not rendered (either build).
        /// </summary>
        private (List<GuildRow> rows, bool stacked) Column()
        {
            var tree = _win.FindFirstDescendant(_cf.ByControlType(ControlType.Tree));
            var stack = ServerStack(tree);
            var rows = stack == null ? new List<GuildRow>() : StackRows(stack);
            if (rows.Count > 0) return (rows, true);
            foreach (var it in (tree ?? _win).FindAllDescendants(_cf.ByControlType(ControlType.TreeItem)))
            {
                var label = N(it); if (string.IsNullOrEmpty(label) || IsNavRow(label) || IsFolder(it) || IsDmPillOrHome(it)) continue;
                var sel = false; try { sel = it.Patterns.SelectionItem.IsSupported && it.Patterns.SelectionItem.Pattern.IsSelected.Value; } catch { }
                rows.Add(new GuildRow { El = it, Label = label, Selected = sel });
            }
            return (rows, false);
        }
        /// <summary>The server column's `stack_` Group under the guild tree (app 1.0.9266; null before), from one class-cached search.</summary>
        private AutomationElement ServerStack(AutomationElement tree)
        {
            if (tree == null) return null;
            // the unread-DM pills sit in a `stack_` Group too (#guild-list-unread-dms, inside Home): it listed a DM as a server
            if (_stackRequest == null) { _stackRequest = new FlaUI.Core.CacheRequest { TreeScope = TreeScope.Element, AutomationElementMode = AutomationElementMode.Full }; _stackRequest.Add(_uia.PropertyLibrary.Element.ClassName); _stackRequest.Add(_uia.PropertyLibrary.Element.AutomationId); }
            using (_stackRequest.Activate()) return tree.FindAllDescendants(_cf.ByControlType(ControlType.Group)).FirstOrDefault(g => HasClass(g, "stack_") && Cached(() => g.Properties.AutomationId.ValueOrDefault, "") != "guild-list-unread-dms");
        }
        /// <summary>
        /// The stack read once with its subtree (a live read per row was a class read per Group, a parent climb and a badge search per server):
        /// `wrapper__` Groups = servers, `folderButton__` TreeItems = folders, in document order = top to bottom (an open folder's servers follow
        /// its button). The elements stay live for clicks (Full mode); every cached value is read inside the activation.
        /// </summary>
        private List<GuildRow> StackRows(AutomationElement stack)
        {
            using (ColumnRequest().Activate())
            {
                var root = stack.FindFirst(TreeScope.Element, TrueCondition.Default); if (root == null) return new List<GuildRow>();
                // the cached subtree as Nodes (the requested properties only), each mapped back to its live element for clicks
                var live = new Dictionary<Node, AutomationElement>();
                Node Conv(AutomationElement e)
                {
                    var n = new Node
                    {
                        Type = Cached(() => e.Properties.ControlType.ValueOrDefault, ControlType.Unknown), Name = Cached(() => e.Properties.Name.ValueOrDefault, null) ?? "",
                        Id = Cached(() => e.Properties.AutomationId.ValueOrDefault, null) ?? "", Class = Cached(() => e.Properties.ClassName.ValueOrDefault, null) ?? "",
                        Expand = ExpandOf(Prop<object>(e, _uia.PropertyLibrary.ExpandCollapse.ExpandCollapseState)),
                    };
                    live[n] = e;
                    foreach (var k in Cached(() => e.CachedChildren, new AutomationElement[0])) n.Raw.Add(Conv(k));
                    return n;
                }
                var rows = ParseStack(Conv(root));
                foreach (var r in rows) r.El = live[r.Node];
                return rows;
            }
        }
        /// <summary>
        /// A server row's description: its name, after the server's badge when it has one (a user's column: Image "&lt;badge&gt;", a nested
        /// `hiddenVisually_` = the badge's tooltip "&lt;badge title&gt;", its description, two counts; then the name as a direct Text). The first
        /// Text anywhere was the tooltip's title: every such server read as one name ("Community Server"), opened the wrong row and got another's
        /// channels. Folder servers hold their name in a `guildTooltipWrapper_` Group. The first Text outside a nested description.
        /// </summary>
        private static Node OwnText(Node hidden)
        {
            Node Go(Node n)
            {
                foreach (var k in n.Raw)
                {
                    if (k.Has("hiddenVisually_")) continue;
                    if (k.Type == ControlType.Text && k.Name.Length > 0) return k;
                    if (Go(k) is Node t) return t;
                }
                return null;
            }
            return Go(hidden);
        }
        /// <summary>
        /// A server's button box: the innermost `wrapper__` Group. Discord's newer class format names its outer box (`wrapper_cc5dd2` before,
        /// raw, around it twice) `wrapper_hqZPsU` — a `wrapper__` hook takes both (`HasClass`), and each server read twice. The DM pills inside
        /// Home's box are not servers (`guild-list-unread-dms`, skipped by the walk).
        /// </summary>
        private static bool ServerWrapper(Node e) => e.Type == ControlType.Group && e.Has("wrapper__") && !InnerWrapper(e);
        private static bool InnerWrapper(Node n)
        {
            foreach (var k in n.Raw)
            {
                if (k.Id == "guild-list-unread-dms") continue;
                if (k.Type == ControlType.Group && k.Has("wrapper__") || InnerWrapper(k)) return true;
            }
            return false;
        }
        /// <summary>`StackRows` over the stack's raw subtree: rows carry their `Node`, no element.</summary>
        private List<GuildRow> ParseStack(Node stack)
        {
            var rows = new List<GuildRow>();
            string TextOf(Node e) => RawFirst(e, d => d.Type == ControlType.Text)?.Name ?? "";
            // an open folder holds its servers under its button (`folderButton__` TreeItem): they carry it as `Folder`
            void Go(Node e, Node listItem, GuildRow folder, bool home = false)
            {
                if (e.Id == "guild-list-unread-dms") return;   // DM pills, not servers
                home = home || e.Has("tutorialContainer_");    // Home's row (the onboarding tooltip anchor): the column walked from its outer stack holds it
                if (e.Has("listItem__")) listItem = e;
                if (e.Type == ControlType.TreeItem && e.Has("folderButton__"))
                {
                    var open = e.Expand == ExpandCollapseState.Expanded ? true : e.Expand == ExpandCollapseState.Collapsed ? false : (bool?)null;
                    // a closed folder's badge: the `numberBadge_` beside its button (an open one shows none; its servers carry theirs)
                    var badge = open == false && listItem != null ? RawFirst(listItem, d => d.Has("numberBadge_")) : null;
                    rows.Add(folder = new GuildRow { Node = e, IsFolder = true, Expanded = open, Mentions = badge == null ? (int?)null : Num(badge.Name.Length > 0 ? badge.Name : TextOf(badge)) });
                }
                else if (ServerWrapper(e))
                {
                    // a server's `listItem__` holds a `hiddenVisually_` description Text with the bare name (the wrapper's own label adds tokens:
                    // "<name>, Voice call active"); Home, Add a Server (`circleIconButton_`) and Discover hold none and sit outside the stack
                    var label = TextOf(e); var hidden = listItem?.Raw.FirstOrDefault(d => d.Has("hiddenVisually_"));   // the row's own, never a DM pill's inside Home
                    var name = hidden == null ? null : OwnText(hidden)?.Name;
                    var nav = RawFirst(e, d => d.Has("circleIconButton_")) != null;
                    if (label.Length > 0 && !nav && !home && (name != null || !IsNavRow(label)))
                    {
                        var badge = listItem == null ? null : RawFirst(listItem, d => d.Has("numberBadge_"));
                        int? mentions = badge == null ? (int?)null : Num(badge.Name.Length > 0 ? badge.Name : TextOf(badge));
                        rows.Add(new GuildRow { Node = e, Label = label, Name = name, Selected = e.Has("selected__"), Mentions = mentions, Folder = folder });
                    }
                }
                foreach (var k in e.Raw) Go(k, listItem, folder, home);
            }
            Go(stack, null, null);
            return rows;
        }
        /// <summary>
        /// `Column()` in a recorded tree: the Tree (control view), its `stack_` Group (raw view, as the class-cached search), else the older
        /// build's TreeItems (control view) with SelectionItem (`Picked` null = no pattern = a folder).
        /// </summary>
        private (List<GuildRow> rows, bool stacked) ColumnOf(Node root)
        {
            if (root == null) return (new List<GuildRow>(), false);
            var tree = root.First(x => x.Type == ControlType.Tree);
            // the servers' stack is a control element inside the column's raw `stack_ scroller_` (which holds Home too): the control view first, as live
            var stack = tree == null ? null : tree.First(g => g.Type == ControlType.Group && g.Has("stack_") && g.Id != "guild-list-unread-dms") ?? RawFirst(tree, g => g.Type == ControlType.Group && g.Has("stack_") && g.Id != "guild-list-unread-dms");
            var rows = stack == null ? new List<GuildRow>() : ParseStack(stack);
            if (rows.Count > 0) return (rows, true);
            foreach (var it in (tree ?? root).Desc().Where(x => x.Type == ControlType.TreeItem))
            {
                var label = it.Name; if (label.Length == 0 || IsNavRow(label) || it.Picked == null || IsDmPillOrHome(root, it)) continue;
                rows.Add(new GuildRow { Node = it, Label = label, Selected = it.Picked == true });
            }
            return (rows, false);
        }
        /// <summary>`IsDmPillOrHome` in a recorded tree: raw ancestors up to the window, control-view descendants.</summary>
        private static bool IsDmPillOrHome(Node root, Node it)
        {
            foreach (var a in Ancestors(root, it)) { if (a.Id == "guild-list-unread-dms") return true; if (a.Type == ControlType.Window) break; }
            return it.First(d => d.Id == "guild-list-unread-dms") != null;
        }
        private FlaUI.Core.CacheRequest _columnRequest, _stackRequest;
        private FlaUI.Core.CacheRequest ColumnRequest()
        {
            if (_columnRequest != null) return _columnRequest;
            var cr = new FlaUI.Core.CacheRequest { TreeScope = TreeScope.Element | TreeScope.Descendants, AutomationElementMode = AutomationElementMode.Full, TreeFilter = TrueCondition.Default };
            var p = _uia.PropertyLibrary;
            cr.Add(p.Element.ControlType); cr.Add(p.Element.Name); cr.Add(p.Element.ClassName); cr.Add(p.Element.AutomationId); cr.Add(p.ExpandCollapse.ExpandCollapseState);
            return _columnRequest = cr;
        }

        /// <summary>
        /// The older guild tree (flattened in UIA: tree items have no children, no icon, no id) also lists Home ("Direct Messages", pack term
        /// directMessages), "Add a Server" and "Discover" (LEARN labels addServer / discover). The stacked column needs none of it: Home and the
        /// nav buttons sit outside the servers' `stack_`, and a server row carries its hidden name Text.
        /// </summary>
        private bool IsNavRow(string name)
        {
            var n = GuildNameOf(name);
            if (_terms.TryGetValue("directMessages", out var dm) && string.Equals(n, dm, StringComparison.OrdinalIgnoreCase)) { WordFallback("directMessages"); return true; }
            foreach (var key in new[] { "addServer", "discover" })
                if (_words.TryGetValue(key, out var labels) && labels.Any(l => string.Equals(n, l, StringComparison.OrdinalIgnoreCase))) { WordFallback(key); return true; }
            return false;
        }
        /// <summary>
        /// DMs with unread messages or a call sit in the server bar as TreeItems inside `#guild-list-unread-dms`, which is itself inside Home's
        /// TreeItem — whose name then doubles ("Direct Messages Direct Messages" was listed as a server). Structural, any language.
        /// </summary>
        private bool IsDmPillOrHome(AutomationElement it) =>
            HasAncestor(it, a => Id(a) == "guild-list-unread-dms") || it.FindFirstDescendant(_cf.ByAutomationId("guild-list-unread-dms")) != null;
        /// <summary>
        /// Older apps: server folders are tree items without SelectionItem (name = the folder's servers joined). Invoke expands the folder and
        /// takes focus, so folders are neither listed nor pressed; a folder the user expanded in Discord lists its servers as normal items.
        /// </summary>
        private static bool IsFolder(AutomationElement it) { try { return !it.Patterns.SelectionItem.IsSupported; } catch { return false; } }
        /// <summary>
        /// Home = the server tree's first item (there is no /channels/@me link while a server is open); a TreeItem or a Group depending on the
        /// build ("desktop home: not found" made every dm.open from a server view fail when only TreeItems were looked for). Done when DM links render; pressed again once when none did.
        /// </summary>
        public bool GoHome()
        {
            if (!Ready()) return false;
            if (DmLinks() > 0) return true;
            var tree = _win.FindFirstDescendant(_cf.ByControlType(ControlType.Tree));
            var kinds = _cf.ByControlType(ControlType.TreeItem).Or(_cf.ByControlType(ControlType.Group));
            // the tree's first named item (TreeItem, or a Group on some builds); never `#guild-list-unread-dms`, the DM-pill stack inside Home, also named
            // "Direct Messages" — its center is a pill, so the click was refused as covered (a DM ringing)
            // app 1.0.9266: unnamed `wrapper__` Groups, the server column a `stack_` Group named "Servers" — the first named Group would be that
            // whole column (its center: some server). Home = the tree's first `wrapper__`: it comes before the stack (document order)
            var home = ServerStack(tree) != null
                ? tree.FindAllDescendants(_cf.ByControlType(ControlType.Group)).FirstOrDefault(g => HasClass(g, "wrapper__"))
                : tree != null
                ? tree.FindAllDescendants(kinds).FirstOrDefault(e => N(e).Length > 0 && Id(e) != "guild-list-unread-dms")
                : _win.FindAllDescendants(kinds).FirstOrDefault(e => _terms.TryGetValue("directMessages", out var dm) && string.Equals(GuildNameOf(N(e)), dm, StringComparison.OrdinalIgnoreCase));
            var h = MainHwnd();
            bool Shown() => DmLinks() > 0;
            if (home == null || h == IntPtr.Zero || DiscordInFront(h)) return Press(home, "desktop home") && WaitFor(Shown, 1500);
            // a press right after the call re-laid out was lost (dms.list:home after voice.stopshare; the same press took 252 ms a minute
            // later): once more while no DM link shows, in the same showing
            return WithShown("desktop home", false, (_, ghost) => GhostClick(() => home, "desktop home", Shown, 1500) || Shown() || GhostClick(() => home, "desktop home again", Shown, 1500));
        }
        private int DmLinks() => Ready() ? LinkHrefs().Count(x => PathOf(x).StartsWith("/channels/@me/")) : 0;
    }
}

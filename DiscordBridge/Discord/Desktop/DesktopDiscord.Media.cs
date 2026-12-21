using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using Accessibility;

namespace DiscordBridge
{
    /// <summary>
    /// Message images from Chromium's IA2 tree (`RowMedia`): UIA names an attachment "Image" and a custom emoji ":name:" but carries no address;
    /// IA2 gives each row's `img src` under its own ids. Rows are read once per shape (`MediaSig`: text, edited, slots, pills) and kept by id;
    /// a row the store already holds complete in the same shape is taken from there (`RowMedia.From`: no IA2 after a restart); a poll reads at
    /// most `budgetMs` of new rows, newest first, and asks for another poll while rows are left.
    /// </summary>
    public sealed partial class DesktopDiscord
    {
        private readonly Dictionary<string, (string sig, RowMedia media)> _media = new Dictionary<string, (string, RowMedia)>();
        /// <summary>Rows the store was asked about this run (one lookup per id).</summary>
        private readonly HashSet<string> _mediaStored = new HashSet<string>();
        private Dictionary<string, IAccessible> _ia2Rows;
        /// <summary>The element holding the rendered rows; rendered rows the last search did not find (a search or pins panel's rows, rows under a
        /// call view: no hit test reaches them) and when that search ran.</summary>
        private IAccessible _ia2List; private readonly HashSet<string> _ia2Absent = new HashSet<string>(); private DateTime _ia2SearchedAt;
        private static string MediaSig(MessageInfo m) => $"{m.Text?.Replace("\n", "").Length}|{m.Edited}|{m.Attachments.Count}|{string.Join(",", m.Reactions.Select(r => r.Emoji))}|{(m.RoleIconShown || !string.IsNullOrEmpty(m.RoleIconUrl) ? "R" : "")}";

        /// <summary>Completes `rows` (the open conversation, oldest first) with what IA2 shows, or what `stored` (a message by id) holds; worker thread.</summary>
        internal void Media(List<MessageInfo> rows, int budgetMs, Func<string, MessageInfo> stored = null)
        {
            if (rows == null || rows.Count == 0) return;
            var need = new List<(MessageInfo m, string sig)>();
            foreach (var m in rows)
            {
                var sig = MediaSig(m); (string sig, RowMedia media) had;
                lock (_media)
                    if (!_media.TryGetValue(m.Id, out had) && stored != null && _mediaStored.Add(m.Id)
                        && stored(m.Id) is MessageInfo s && MediaSig(s) == sig && RowMedia.From(s, m.EmbedsShown, m.FormatsUnsure) is RowMedia known)
                        Keep(m.Id, had = (sig, known));
                if (had.sig == sig && !Expired(m.Id, had.media) && !MissesEmbeds(m, had.media) && !BlankDue(m.Id)) had.media.ApplyTo(m); else need.Add((m, sig));
            }
            if (need.Count == 0) return;
            var clock = Stopwatch.StartNew(); var read = 0; var waiting = 0;
            try
            {
                var lis = Ia2RowsFor(need.Select(x => x.m.Id).ToList()); if (lis == null) return;
                for (var i = need.Count - 1; i >= 0 && clock.ElapsedMilliseconds < budgetMs; i--)
                {
                    var (m, sig) = need[i]; if (!lis.TryGetValue(m.Id, out var li)) continue;
                    var snap = SnapIa(li, 0); if (snap.Role == 0) { lock (_media) _ia2Rows = null; break; }   // gone since it was found: next poll
                    var media = RowMedia.Of(snap, m.Id); read++;
                    media.ApplyTo(m);
                    // Discord loads an image when its row comes into view: read before that, the slot has no src yet — kept, that shape was never
                    // read again (one image of a page came seconds after its neighbors, from the cache rules). Read again while blank, ≤ 10 polls
                    var empty = m.Attachments.Any(a => a.Type == "image" && string.IsNullOrEmpty(a.Url));   // a GIF's `video` never has one in IA2
                    var blank = empty && Blank(m.Id);
                    if (blank) waiting++; else lock (_media) { Keep(m.Id, (sig, media)); if (empty) _mediaBlankAt[m.Id] = DateTime.UtcNow; else _mediaBlankAt.Remove(m.Id); }
                    need.RemoveAt(i);
                }
            }
            catch (Exception ex) { Log?.Invoke($"desktop media: {ex.GetType().Name}: {ex.Message} {ex.StackTrace?.Split('\n').FirstOrDefault()?.Trim()}"); }   // the frame: a rare cast error, not reproduced
            if (read > 0) Log?.Invoke($"desktop media: {read} rows in {clock.ElapsedMilliseconds} ms, {need.Count} left" + (waiting > 0 ? $", {waiting} images not loaded yet" : ""));
            if ((need.Count > 0 || waiting > 0) && read > 0) Changed?.Invoke();   // the rest on the next poll
        }
        private void Keep(string id, (string, RowMedia) media) { if (_media.Count > 3000) { _media.Clear(); _mediaStored.Clear(); _mediaReread.Clear(); _mediaBlank.Clear(); _mediaBlankAt.Clear(); } _media[id] = media; }
        /// <summary>A read with an image slot still blank: true (read again) for its first `MediaBlankReads` reads, then it is kept and read again
        /// once per `Consts.MediaRetrySeconds` (`BlankDue`; kept for the whole run before: a picture Discord loaded later never got its address).</summary>
        private bool Blank(string id) { lock (_media) { _mediaBlank.TryGetValue(id, out var n); _mediaBlank[id] = n + 1; return n < MediaBlankReads; } }
        private readonly Dictionary<string, int> _mediaBlank = new Dictionary<string, int>();
        private const int MediaBlankReads = 10;
        private readonly Dictionary<string, DateTime> _mediaBlankAt = new Dictionary<string, DateTime>();
        private bool BlankDue(string id)
        {
            lock (_media)
            {
                if (!_mediaBlankAt.TryGetValue(id, out var at) || DateTime.UtcNow - at < TimeSpan.FromSeconds(DiscordBridgePlugin.Consts.MediaRetrySeconds)) return false;
                _mediaBlankAt[id] = DateTime.UtcNow; return true;   // a read the budget cut is asked again a period later
            }
        }
        /// <summary>
        /// A kept read holding a link that failed to load (an expired signature, `MediaUrls`): IA2 is read again once per failed link — Discord's
        /// row shows the link it has now; the same link again stays (no loop), and the cache rules or the web fill may still replace it.
        /// </summary>
        private bool Expired(string id, RowMedia media)
        {
            var bad = media.Links().Where(MediaUrls.Failed).ToList();
            lock (_media) return bad.Count > 0 && _mediaReread.Add(id + "|" + string.Join("|", bad));
        }
        private readonly HashSet<string> _mediaReread = new HashSet<string>();
        /// <summary>
        /// A kept read holding fewer embeds than the row now renders (`EmbedsShown`: an IA2 read before Discord rendered its `inlineMediaEmbed_`):
        /// IA2 is read again once per rendered count; the same count again stays.
        /// </summary>
        private bool MissesEmbeds(MessageInfo m, RowMedia media)
        {
            lock (_media) return m.EmbedsShown is int n && media.Embeds.Count < n && _mediaReread.Add(m.Id + "|embeds " + n);
        }

        /// <summary>
        /// Row nodes covering `need`. The rows' nodes outlive a poll; a new row joins the kept list element (its children again, ~1 ms per row);
        /// the search (~70–250 ms, Discord Desktop without its legacy render widget) runs only when that element has left the tree or a row is
        /// in neither, and for rows it did not find again after `Consts.MediaRetrySeconds` (each poll re-searched for them before: ~0.6 s).
        /// </summary>
        private Dictionary<string, IAccessible> Ia2RowsFor(List<string> need)
        {
            Dictionary<string, IAccessible> lis; IAccessible list; bool retry;
            lock (_media)
            {
                lis = _ia2Rows; list = _ia2List;
                retry = DateTime.UtcNow - _ia2SearchedAt > TimeSpan.FromSeconds(DiscordBridgePlugin.Consts.MediaRetrySeconds) && need.Any(_ia2Absent.Contains);
            }
            bool Covers(Dictionary<string, IAccessible> map) { lock (_media) return !retry && need.All(id => map.ContainsKey(id) || _ia2Absent.Contains(id)); }
            if (lis != null && Covers(lis) && (lis.Count == 0 || Ia2.Role(lis.Values.First()) != 0)) return lis;
            if (list != null && Ia2.Role(list) != 0 && Covers(lis = RowsUnder(list))) { lock (_media) _ia2Rows = lis; return lis; }
            var root = Ia2Root(); if (root == null) return null;
            lis = Ia2Rows(root, need, out list);
            lock (_media)
            {
                _ia2Rows = lis; _ia2List = list; _ia2SearchedAt = DateTime.UtcNow;
                _ia2Absent.Clear(); _ia2Absent.UnionWith(need.Where(id => !lis.ContainsKey(id)));
            }
            return lis;
        }

        /// <summary>
        /// The rendered rows' IA2 nodes by message id: the node Chromium hit-tests inside a row that lies in the window (UIA boxes from one cached
        /// search; rendered rows reach far outside the viewport, and Discord may show a channel scrolled to its first unread), up to that row's
        /// `chat-messages-` element, whose parent's children are every rendered row. ≤ 6 tries. No row hit (the test answered the empty `layerContainer_` over the page, seen at scale 1; a user at 1.5: 112
        /// searches, one found a row; no picture got an address while Discord sat parked) → the row lists by structure (`Ia2.ChatLists`,
        /// ≤ `WalkMs`), the one holding the most of `need`.
        /// </summary>
        private Dictionary<string, IAccessible> Ia2Rows(IAccessible root, List<string> need, out IAccessible list)
        {
            list = null; string tried = null;
            var win = _win.BoundingRectangle;
            if (_boxRequest == null)
            {
                _boxRequest = new FlaUI.Core.CacheRequest { TreeScope = FlaUI.Core.Definitions.TreeScope.Element, AutomationElementMode = FlaUI.Core.Definitions.AutomationElementMode.None };
                _boxRequest.Add(_uia.PropertyLibrary.Element.AutomationId); _boxRequest.Add(_uia.PropertyLibrary.Element.BoundingRectangle);
            }
            List<System.Drawing.Rectangle> boxes;
            using (_boxRequest.Activate())
                boxes = _win.FindAllDescendants(_cf.ByControlType(FlaUI.Core.Definitions.ControlType.ListItem))
                            .Where(li => Cached(() => li.Properties.AutomationId.ValueOrDefault, null)?.StartsWith("chat-messages-") == true)
                            .Select(li => System.Drawing.Rectangle.Intersect(Cached(() => li.Properties.BoundingRectangle.ValueOrDefault, System.Drawing.Rectangle.Empty), win))
                            .Where(r => r.Width > 0 && r.Height > 0).OrderByDescending(r => r.Height).Take(6).ToList();
            foreach (var r in boxes)
            {
                var at = Ia2.HitTest(root, r.X + r.Width / 2, r.Y + r.Height / 2);
                if (tried == null) tried = $"({r.X + r.Width / 2},{r.Y + r.Height / 2}) in {win.X},{win.Y} {win.Width}x{win.Height} hit {Shape(at)}";
                for (var hop = 0; at != null && hop < 16; hop++, at = Ia2.Parent(at))
                {
                    if (!Ia2.Attributes(at).TryGetValue("id", out var id) || !id.StartsWith("chat-messages-")) continue;
                    list = Ia2.Parent(at);
                    return RowsUnder(list);
                }
            }
            var clock = Stopwatch.StartNew();
            var best = Ia2.ChatLists(root, Ia2.Children, Ia2.Attributes, () => clock.ElapsedMilliseconds > WalkMs)
                          .Select(l => (l, rows: RowsUnder(l))).OrderByDescending(x => x.rows.Keys.Count(need.Contains)).ThenByDescending(x => x.rows.Count).FirstOrDefault();
            Log?.Invoke($"desktop media: no row hit-tests inside the window: {tried ?? "no row box in it"}, window dpi {GetDpiForWindow(MainHwnd())}, system {GetDpiForSystem()}; "
                      + (best.l == null ? $"no row list by structure in {clock.ElapsedMilliseconds} ms" : $"{best.rows.Count} rows by structure in {clock.ElapsedMilliseconds} ms"));
            if (best.l == null) return new Dictionary<string, IAccessible>();
            list = best.l; return best.rows;
        }
        private const int WalkMs = 2500;   // 530–550 ms here (292 elements' children), once per conversation: the list element is kept
        /// <summary>A node as structure only (tag, id, class): for the log.</summary>
        private static string Shape(IAccessible a)
        {
            if (a == null) return "nothing";
            var at = Ia2.Attributes(a); at.TryGetValue("tag", out var tag); at.TryGetValue("id", out var id); at.TryGetValue("class", out var cls);
            return $"<{tag}> #{id} .{cls} role {Ia2.Role(a)}";
        }
        [System.Runtime.InteropServices.DllImport("user32.dll")] private static extern uint GetDpiForWindow(IntPtr h);
        [System.Runtime.InteropServices.DllImport("user32.dll")] private static extern uint GetDpiForSystem();
        private FlaUI.Core.CacheRequest _boxRequest;
        /// <summary>The `chat-messages-` children of the rows' list element by message id.</summary>
        private static Dictionary<string, IAccessible> RowsUnder(IAccessible list)
        {
            var map = new Dictionary<string, IAccessible>();
            foreach (var li in Ia2.Children(list))
                if (Ia2.Attributes(li).TryGetValue("id", out var lid) && lid.StartsWith("chat-messages-")) map[lid.Substring(lid.LastIndexOf('-') + 1)] = li;
            return map;
        }

        /// <summary>
        /// A row's IA2 subtree in memory (each read crosses into Discord's browser process, ~0.5–1 ms). The attributes come first and spare the
        /// role read: Chromium tags every element, a text node has no `tag` (text, its name kept), an `img` without an ARIA role is a graphic;
        /// the role is read only for links, ARIA roles and nodes without attributes (gone: role 0). Never descended: images (the header `h3` is:
        /// its role icon), timestamps (`time`), reaction counts, the add-reaction button, and visually hidden labels outside embeds (`article`) — none holds an
        /// image or text the rows use.
        /// </summary>
        private static IaNode SnapIa(IAccessible a, int depth, bool embed = false, bool content = false)
        {
            var n = new IaNode { At = Ia2.Attributes(a) };
            content |= n.Attr("id").StartsWith("message-content-");
            var tag = n.Attr("tag");
            n.Role = tag.Length == 0 ? (n.At.Count == 0 ? Ia2.Role(a) : Ia2.RoleText)
                   : tag == "img" && !n.At.ContainsKey("xml-roles") ? Ia2.RoleGraphic
                   : tag == "a" || tag == "img" || tag.StartsWith("::") || n.At.ContainsKey("xml-roles") ? Ia2.Role(a) : Ia2.RoleUnread;
            if (n.Role == Ia2.RoleText)
            {
                n.Name = Ia2.Name(a);
                // Chromium prunes <u> from both trees: an underline shows only in the run's computed text style (IAccessibleText attributes)
                if (content && (Ia2.TextAttributes(a) ?? "").Contains("text-underline-style:")) n.At["text-underline"] = "1";
                return n;
            }
            if (n.Role == Ia2.RoleGraphic || n.Role == Ia2.RoleLink) n.Name = Ia2.Name(a);
            if (n.Role == Ia2.RoleLink) n.Value = Ia2.Value(a);
            if (n.Role == 0 || depth > 30 || tag == "img" || tag == "time" || n.Has("reactionCount_") || n.Has("reactionBtn_") || !embed && n.Has("hiddenVisually_")) return n;
            embed |= tag == "article";
            foreach (var k in Ia2.Children(a)) n.Kids.Add(SnapIa(k, depth + 1, embed, content));
            return n;
        }
    }
}

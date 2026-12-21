using System;
using System.Collections.Generic;
using System.Linq;
using FlaUI.Core.AutomationElements;
using FlaUI.Core.Definitions;

namespace DiscordBridge
{
    public sealed partial class DesktopDiscord
    {
        /// <summary>
        /// Every server emoji the app's picker lists, by posted clicks and keys in one showing. The picker: the custom-status dialog's first,
        /// else the message box's `emojiButton_`; the status dialog (user panel `accountPopoutButtonWrapper__` → the status bubble `outer_`, a Button while no status is set;
        /// with one, the popout's `custom-status_` Edit = the one with ExpandCollapse, never Clear: `CustomStatusButton`). Grid `#emoji-picker-grid`
        /// (DataGrid) > section headers (`header_` Buttons, named as the section) and cells `#emoji-picker-grid-&lt;col&gt;-&lt;row&gt;` > Button
        /// ":name: from &lt;server&gt;". A cell's server = the header nearest above it that is a server (`ReadPicker`; the category column's
        /// `categoryItemGuildCategory_`, the server column, learned names): "Top Emoji in …" and "Frequently Used" are not servers. No ids in UIA: each cell's id = its IA2 image's `src` (`PickerImage`).
        /// Usable only on the status route (its `lockedEmoji_` = no Nitro); in a channel's picker every server emoji carried it. Escape per layer.
        /// </summary>
        public List<EmojiInfo> ServerEmojis(IProgress<List<EmojiInfo>> report = null) => WithShown("desktop server emojis", (List<EmojiInfo>)null, (h, ghost) =>
        {
            var status = false; var phase = System.Diagnostics.Stopwatch.StartNew(); long openMs = 0, readMs = 0;
            try
            {
                // the status dialog first: its picker lists every server's emojis; a channel's lists only that server's without Nitro (
                // Playnite's message box showed Playnite alone, the status dialog Hollow Knight and Guitar too). The message box when it cannot open
                if (StatusInput() != null || AccountPopout() != null) CloseAccountLayers(h);   // left open by an earlier stopped command
                if (!(status = OpenStatusPicker(h)))
                {
                    CloseAccountLayers(h);
                    if (!OpenComposerPicker(h)) return null;
                }
                openMs = phase.ElapsedMilliseconds;
                var list = ReadPicker(h, status, report); readMs = phase.ElapsedMilliseconds - openMs;
                return list;
            }
            finally
            {
                // the picker by Escape, then the status dialog (its Close: Escape can leave it open) and the popout
                Abort.Cleanup(() => Escape(h, () => PickerGrid() == null, "desktop server emojis", 1, 1000));
                CloseAccountLayers(h);
                Log?.Invoke($"[perf] desktop emojis {phase.ElapsedMilliseconds} ms: open {openMs} read {readMs} close {phase.ElapsedMilliseconds - openMs - readMs}");
            }
        });

        private AutomationElement PickerGrid() => _win.FindFirstDescendant(_cf.ByAutomationId("emoji-picker-grid"));
        private AutomationElement StatusInput() => _win.FindFirstDescendant(_cf.ByAutomationId("custom-status-input"));
        private AutomationElement AccountPopout() => _win.FindAllDescendants(_cf.ByControlType(ControlType.Window)).FirstOrDefault(w => HasClass(w, "accountPopout_"));

        private bool OpenComposerPicker(IntPtr h)
        {
            var button = _win.FindAllDescendants(_cf.ByControlType(ControlType.Button)).FirstOrDefault(b => HasClass(b, "emojiButton_"));
            if (button == null) { Log?.Invoke("desktop server emojis: no message box here"); return false; }
            return PostClick(h, button, "desktop emoji button") && WaitFor(() => PickerGrid() != null, 2000);
        }

        private bool OpenStatusPicker(IntPtr h)
        {
            var account = _win.FindAllDescendants(_cf.ByControlType(ControlType.Group)).FirstOrDefault(g => HasClass(g, "accountPopoutButtonWrapper__"));
            if (account == null) { Log?.Invoke("desktop server emojis: no account button"); return false; }
            if (!PostClick(h, account, "desktop account popout")) return false;
            AutomationElement bubble = null;
            if (!WaitFor(() => (bubble = AccountPopout()?.FindAllDescendants().FirstOrDefault(e => HasClass(e, "outer_"))) != null, 2000)) { Log?.Invoke("desktop server emojis: no status bubble"); return false; }
            var open = bubble;
            if (bubble.ControlType != ControlType.Button)
            {   // a status is set: its Edit (ExpandCollapse; Clear beside it has only Invoke)
                open = CustomStatusButton(true);
                if (open == null) { Log?.Invoke("desktop server emojis: a custom status is set and no Edit button — not pressed"); return false; }
            }
            if (open == bubble) { if (!PostClick(h, open, "desktop status editor")) return false; }
            else if (!FocusAndEnter(h, open))
            {   // Edit shows only while the bubble is hovered, and posted input keeps no hover: Tab through the popout until UIA reports Edit itself
                // focused, then Enter — never Enter on anything else (Clear sits beside it)
                Log?.Invoke("desktop server emojis: Edit custom status never had the focus — not pressed"); return false;
            }
            if (!WaitFor(() => StatusInput() != null, 2000)) { Log?.Invoke($"desktop server emojis: '{N(open)}' opened no status dialog; windows: {string.Join(" | ", _win.FindAllDescendants(_cf.ByControlType(ControlType.Window)).Select(w => N(w) + " <" + ClassOf(w) + ">"))}"); return false; }
            var dialog = StatusInput(); for (var i = 0; i < 12 && dialog != null && dialog.ControlType != ControlType.Window; i++) dialog = _uia.TreeWalkerFactory.GetRawViewWalker().GetParent(dialog);
            var button = dialog?.FindAllDescendants(_cf.ByControlType(ControlType.Button)).FirstOrDefault(b => HasClass(b, "emojiButton_"));
            if (button == null) { Log?.Invoke("desktop server emojis: the status dialog has no emoji button"); return false; }
            if (!PostClick(h, button, "desktop status emoji button")) return false;
            if (!WaitFor(() => PickerGrid() != null, 2000)) { Log?.Invoke("desktop server emojis: the status emoji button opened no picker"); return false; }
            return true;
        }

        /// <summary>Posted Tab until `target` reports keyboard focus (≤ 25), then posted Enter; false (nothing pressed) when it never does.</summary>
        private bool FocusAndEnter(IntPtr h, AutomationElement target)
        {
            bool Focused() { try { return target.Properties.HasKeyboardFocus.ValueOrDefault; } catch { return false; } }
            for (var i = 0; i < 25 && !Focused(); i++) { PostKey(h, 0x09 /*VK_TAB*/); WaitFor(Focused, 150); }
            if (!Focused()) return false;
            PostKey(h, VK_RETURN); return true;
        }

        /// <summary>
        /// The grid renders the rows in its viewport and ~2 above it, none below (the last one ends at the viewport's edge, so ScrollItem on it
        /// scrolls nothing; IA2 scrollTo/scrollToPoint answer S_OK and scroll nothing either; the Scroll pattern takes the foreground; posted
        /// wheel and PageDown do nothing). Discord's own keyboard navigation pages it: the picker opens with the search box focused, a posted Down
        /// moves the focus into the grid and then one row per key, and the grid scrolls to keep the focused row in view. A key posted before
        /// Discord moved the focus for the previous one repeats that move (ten at once went one row) → one key per focus change (~50 ms, read
        /// as IA2's focused cell id), the rendered rows read (one UIA snapshot, IA2 per new server cell) every few keys (`EmojiReadEvery`).
        /// Never Enter (it would pick the focused emoji). Stops at the first section after the servers; rows no read saw leave their section out.
        /// A section is a server when its header's wrapper carries `activeNitroHeader_`/`inactiveNitroHeader_` (standard sections carry neither)
        /// or its name is a server's (the picker's category column at the start and the end, the server column, learned names).
        /// Without Nitro a server section shows three rows, the last cell "View all server emoji" (an `emojiItem_` Button without an image);
        /// expanded, "View less emoji" follows every emoji (row ≥ 3 of the section). A toggle within the first three rows is pressed once
        /// (`Expand`); Discord keeps the section expanded for later pickers (never collapsed again, owner). Only once a row below it renders
        /// and nothing covers it (`Uncovered`): a click on the header's Nitro gift button opened Discord's checkout. Any window opening is closed
        /// and stops the expands.
        /// </summary>
        private List<EmojiInfo> ReadPicker(IntPtr h, bool status, IProgress<List<EmojiInfo>> report)
        {
            var servers = new HashSet<string>();
            try { foreach (var r in GuildRows()) servers.Add(NameOf(r)); } catch { }
            lock (_guildNames) foreach (var n in _guildNames.Values) servers.Add(n);
            var found = new Dictionary<string, (string section, string name, bool locked, string id, bool animated)>();
            var ia2 = Ia2Root(); var ia2Clock = new System.Diagnostics.Stopwatch(); var collectClock = new System.Diagnostics.Stopwatch(); var waitClock = new System.Diagnostics.Stopwatch(); var expandClock = new System.Diagnostics.Stopwatch();
            var headers = new Dictionary<string, int>();   // section → its first row
            var read = new HashSet<string>();   // cell ids read: the rows stay where they are, each pass reads only the new ones
            var toggles = new HashSet<string>(); (string id, int row)? collapsed = null; var expand = true; var expanded = 0; var lowest = -1;
            var cells = new List<(int row, Node button)>(); var rows = new HashSet<int>(); var missed = 0; var passMisses = 0; var passDeferred = 0; var snapHeaders = 0; var stalls = 0; var gridRect = System.Drawing.Rectangle.Empty;   // the last snapshot's cells; every row rendered so far; cells IA2 did not answer
            int RowOf(string id) => PickerRow(id);
            string SectionOf(int row) => headers.Where(x => x.Value <= row).OrderBy(x => x.Value).Select(x => x.Key).LastOrDefault();
            void Column() { try { foreach (var e in _win.FindFirstDescendant(_cf.ByAutomationId("emoji-picker-tab-panel"))?.FindAllDescendants() ?? new AutomationElement[0]) if (HasClass(e, "categoryItemGuildCategory_") && N(e).Length > 0) servers.Add(N(e)); } catch { } }
            List<EmojiInfo> Build(IEnumerable<(string section, string name, bool locked, string id, bool animated)> of) => of.Where(x => IsServer(x.section))
                .Select(x => new EmojiInfo { Id = x.id, Animated = x.animated, Name = x.name, Names = new List<string> { x.name }, Server = x.section, Category = "server:" + x.section, Usable = status && !x.locked })
                .ToList();
            var reported = 0;
            void Collect()
            {
                collectClock.Start(); try { CollectOnce(); } catch (Exception ex) { Log?.Invoke("desktop server emojis: read " + ex.Message); }   // an element gone mid-read (0x80040201): the next pass reads again
                finally { collectClock.Stop(); }
                var ids = found.Values.Count(x => x.id != null && IsServer(x.section));
                if (report != null && ids > reported) { reported = ids; report.Report(Build(found.Values)); }
            }
            void CollectOnce()
            {
                var grid = SnapWithRects(PickerGrid()); if (grid == null) return; gridRect = grid.Rect;
                var pending = new List<string>(); string current = null; lowest = -1; cells.Clear(); passMisses = 0; passDeferred = 0; snapHeaders = 0;
                var images = new List<(string cell, string key, string section, string name, bool locked, System.Drawing.Rectangle rect, string label)>();
                foreach (var it in PickerItems(grid))
                {
                    if (it.Cell == null)
                    {
                        pending.Add(it.Header); snapHeaders++;
                        if (it.Nitro) servers.Add(it.Header);
                        continue;
                    }
                    var id = it.Cell; var row = it.Row;
                    lowest = Math.Max(lowest, row); rows.Add(row);
                    var b = it.Button;
                    cells.Add((row, b));
                    // the current section's header stays pinned at the top (sticky) over its later rows: a header's row = the smallest row after it;
                    // the cells after a header are its section's either way
                    foreach (var p in pending) if (!headers.TryGetValue(p, out var seen) || row < seen) headers[p] = row;
                    if (pending.Count > 0) current = pending.Last();
                    pending.Clear();
                    var section = current ?? SectionOf(row); if (section == null || read.Contains(id)) continue;
                    var label = b.Name; var (code, custom, locked) = PickerCell(b);
                    if (code != null)
                    {
                        var key = section + "/" + code;
                        found[key] = (section, code.Trim(':'), locked, null, false);
                        // no image id for the first section when it is no server (Frequently Used: its server emojis come again under their server)
                        if (custom && (IsServer(section) || !headers.TryGetValue(section, out var first) || first > 0))
                        {   // a cell reaching below the grid's box (the row entering at the bottom) waits for a later pass; the grid renders rows above
                            // its UIA box too (shown: hit-tested like the rest)
                            if (b.Rect.Bottom > gridRect.Bottom) { if (IsServer(section)) passDeferred++; continue; }
                            images.Add((id, key, section, code.Trim(':'), locked, b.Rect, label)); continue;
                        }
                    }
                    else if (expand && IsViewAll(b) && !toggles.Contains(id))
                    {   // "View all" (within the section's first three rows): read again once expanded; a second one waits for the first
                        if (collapsed != null) continue;
                        toggles.Add(id);
                        if (IsServer(section) && row - headers[section] <= 2) { collapsed = (id, row); continue; }
                    }
                    read.Add(id);
                }
                // IA2 crosses into Discord's browser process per call (~3 ms a cell): four at a time
                ia2Clock.Start();
                var ids = new (string id, bool animated)[images.Count];
                System.Threading.Tasks.Parallel.For(0, images.Count, new System.Threading.Tasks.ParallelOptions { MaxDegreeOfParallelism = 4 }, i => ids[i] = PickerImage(ia2, images[i].rect, images[i].label));
                ia2Clock.Stop();
                for (var i = 0; i < images.Count; i++)
                {
                    var c = images[i];
                    // a cell under the sticky header (or still moving) hit-tests as something else: read again next pass
                    if (ids[i].id == null) { missed++; passMisses++; continue; }
                    found[c.key] = (c.section, c.name, c.locked, ids[i].id, ids[i].animated); read.Add(c.cell);
                }
            }
            bool IsServer(string section) => servers.Contains(section);
            // past the servers = a section that is no server, below the first section (Frequently Used) and below every server section seen
            bool PastServers()
            {
                var ordered = headers.OrderBy(x => x.Value).ToList(); if (ordered.Count < 2) return false;
                var lastServer = ordered.Where(x => IsServer(x.Key)).Select(x => x.Value).DefaultIfEmpty(-1).Max();
                return ordered.Skip(1).Any(x => !IsServer(x.Key) && x.Value > lastServer);
            }
            var focused = new FlaUI.Core.Conditions.PropertyCondition(_uia.PropertyLibrary.Element.HasKeyboardFocus, true);
            string Focused() { try { return Id(PickerGrid()?.FindFirstDescendant(focused)); } catch { return ""; } }
            // after a click the grid itself holds the focus: Down then scrolls one row and no cell is focused → progress = the first rendered row
            string Position() { var f = Focused(); if (f.Length > 0) return f; try { return "row:" + N(PickerGrid()?.FindFirstDescendant(_cf.ByControlType(ControlType.DataItem))); } catch { return ""; } }
            // the focused cell through IA2 (accFocus + its attributes, ~2 ms; the UIA focus search ~40 ms): its `id`; else (the search box, the grid
            // itself after a click) the UIA position
            string FastPosition()
            {
                var f = ia2 == null ? null : Ia2.Focus(ia2);
                return f != null && Ia2.Attributes(f).TryGetValue("id", out var id) && id.StartsWith("emoji-picker-grid-") ? id : Position();
            }
            var clock = System.Diagnostics.Stopwatch.StartNew(); var keys = 0; var since = 0; var extra = 0; stalls = 0;
            Column(); Collect();
            for (var k = 0; k < 600 && !Abort.Requested; k++)
            {
                // past the servers, the last server rows still missing an id (entering at the bottom, IA2 misses) take a few more keys
                var past = PastServers();
                if (past && (passMisses + passDeferred == 0 || extra++ >= 6)) break;
                var before = FastPosition();
                NoModifier("desktop server emojis");   // Chromium ORs the key state into posted keys; a partial read is not stored as the whole
                PostKey(h, VK_DOWN); keys++; since++;
                waitClock.Start(); var moved = WaitFor(() => FastPosition() != before, 1000, 10); waitClock.Stop();
                if (!moved) { if (++stalls > 1) break; continue; }   // the last row, or a key lost: once more
                stalls = 0;
                // a key scrolls one row, two where it crosses a section header: a row entering at the bottom stays in view for (rows shown - 4)
                // keys inside a section, 3 keys where headers follow each other (live: one read every 6 keys lost a row among 1–2-row sections).
                // A cell IA2 missed is read again at the next key
                if (!past && since < EmojiReadEvery(cells.Select(c => c.row).Distinct().Count(), snapHeaders) && collapsed == null && passMisses == 0) continue;
                since = 0; Collect();
                if (collapsed is (string cid, int crow) && lowest > crow && Uncovered(ia2, cid))
                {
                    collapsed = null;
                    expandClock.Start(); expand = Expand(h, cid); expandClock.Stop(); if (!expand) continue;
                    expanded++;
                    // rows below the toggle moved down: what was read there belongs to other rows now (read again as the grid goes on)
                    foreach (var s in headers.Where(x => x.Value > crow).Select(x => x.Key).ToList()) headers.Remove(s);
                    read.RemoveWhere(x => RowOf(x) >= crow); toggles.RemoveWhere(x => RowOf(x) > crow);
                    Collect();
                }
                else if (collapsed is (string gone, _) && PickerGrid()?.FindFirstDescendant(_cf.ByAutomationId(gone)) == null)
                {   // scrolled past while covered
                    Log?.Invoke("desktop server emojis: view all " + gone + " never uncovered"); collapsed = null;
                }
            }
            if (since > 0) Collect();
            Column();   // the category column follows the grid's section (names for an account whose headers carry no Nitro class)
            // rows never read (a gap) leave their sections out: a partial section is not stored as the whole (the VM keeps the stored one)
            var partial = new HashSet<string>(EmojiGapRows(rows).Select(SectionOf).Where(x => x != null));
            if (partial.Count > 0) Log?.Invoke("desktop server emojis: rows missing in " + string.Join(", ", partial) + " — left out");
            var list = Build(found.Values.Where(x => !partial.Contains(x.section)));
            Log?.Invoke($"desktop server emojis: {list.Count} in {list.Select(e => e.Server).Distinct().Count()} servers, {list.Count(e => e.Id != null)} ids, {expanded} expanded ({(status ? "status dialog" : "message box")}; {keys} keys, rows {(rows.Count == 0 ? "none" : rows.Min() + "–" + rows.Max())}, {missed} IA2 misses, {clock.ElapsedMilliseconds} ms: wait {waitClock.ElapsedMilliseconds} collect {collectClock.ElapsedMilliseconds} (IA2 {ia2Clock.ElapsedMilliseconds}) expand {expandClock.ElapsedMilliseconds}; sections: {string.Join(" | ", headers.OrderBy(x => x.Value).Select(x => x.Key + "@" + x.Value + (IsServer(x.Key) ? " " + list.Count(e => e.Server == x.Key) : "*")))})");
            return list;
        }

        /// <summary>Keys between two picker reads: (rows shown - 4) inside one section, 3 once a second header shows (the sticky one is the first).</summary>
        internal static int EmojiReadEvery(int rowsShown, int headersShown) => headersShown >= 2 ? Math.Min(3, Math.Max(1, rowsShown - 4)) : Math.Max(1, rowsShown - 4);

        /// <summary>Rows from 0 to the highest one seen that no read saw (keys that scrolled past a row between two reads).</summary>
        internal static List<int> EmojiGapRows(ICollection<int> rows)
        {
            var gaps = new List<int>(); var last = rows.Count == 0 ? -1 : rows.Max();
            for (var r = 0; r <= last; r++) if (!rows.Contains(r)) gaps.Add(r);
            return gaps;
        }

        /// <summary>
        /// The cell's button is what Chromium hit-tests at its center (IA2, the node or one of its 3 nearest ancestors named as the UIA button) and
        /// no `wishlistButton_` ("Get Nitro" gift button in a section header, shown once the grid scrolls; it opens the checkout) overlaps it.
        /// UIA's own hit test answered the cell under it.
        /// </summary>
        private bool Uncovered(Accessibility.IAccessible ia2, string id)
        {
            try
            {
                var grid = PickerGrid(); var b = grid?.FindFirstDescendant(_cf.ByAutomationId(id))?.FindFirstDescendant(_cf.ByControlType(ControlType.Button));
                if (b == null || ia2 == null) return false;
                var r = b.BoundingRectangle; var name = N(b); if (r.Width <= 0 || name.Length == 0) return false;
                if (grid.FindAllDescendants(_cf.ByControlType(ControlType.Button)).Any(w => HasClass(w, "wishlistButton_") && w.BoundingRectangle.IntersectsWith(r))) return false;
                var at = Ia2.HitTest(ia2, (int)(r.X + r.Width / 2), (int)(r.Y + r.Height / 2));
                for (var i = 0; i < 4 && at != null; i++, at = Ia2.Parent(at)) if (Ia2.Name(at) == name) return true;
                return false;
            }
            catch (Exception) { return false; }
        }

        /// <summary>Posted click on a section's "View all" cell; done once the cell holds an emoji image. False when it does not or a window opened.</summary>
        private bool Expand(IntPtr h, string id)
        {
            var button = PickerGrid()?.FindFirstDescendant(_cf.ByAutomationId(id))?.FindFirstDescendant(_cf.ByControlType(ControlType.Button));
            if (button == null) { Log?.Invoke("desktop server emojis: view all " + id + " gone — no more expands"); return false; }
            List<string> Windows() { try { return _win.FindAllDescendants(_cf.ByControlType(ControlType.Window)).Select(w => N(w) + " <" + ClassOf(w) + "> #" + Id(w)).ToList(); } catch { return new List<string>(); } }
            bool Filled() { try { return PickerGrid()?.FindFirstDescendant(_cf.ByAutomationId(id))?.FindFirstDescendant(_cf.ByControlType(ControlType.Button))?.FindFirstDescendant() != null; } catch { return false; } }
            var windows = Windows();
            if (!PostClick(h, button, "desktop emoji view all")) return false;
            var ok = WaitFor(Filled, 2000);
            var opened = Windows().Except(windows).ToList();
            if (opened.Count > 0)
            {   // closed with one Escape, awaited (the picker underneath stays)
                Log?.Invoke("desktop server emojis: view all opened " + string.Join(" | ", opened) + " — closed, no more expands");
                Escape(h, () => !Windows().Except(windows).Any(), "desktop server emojis", 1, 1500); return false;
            }
            if (!ok) Log?.Invoke("desktop server emojis: view all " + id + " expanded nothing — no more expands");
            return ok;
        }

        /// <summary>
        /// A picker cell's emoji id: the image Chromium hit-tests at the cell's center whose IA2 accName equals the cell's UIA name (":name: from
        /// &lt;server&gt;", the same string on both APIs), its `src` = `cdn.discordapp.com/emojis/&lt;id&gt;.webp?size=56[&amp;animated=true]` — locked cells
        /// too. Any other image or address → no id (exact or nothing).
        /// </summary>
        private static (string id, bool animated) PickerImage(Accessibility.IAccessible ia2, System.Drawing.Rectangle r, string name)
        {
            if (ia2 == null) return (null, false);
            try
            {
                if (name.Length == 0 || r.Width <= 0) return (null, false);
                var at = Ia2.ImageAt(ia2, r.X + r.Width / 2, r.Y + r.Height / 2, n => n == name);
                var id = Emoji.CustomId(Ia2.Src(at), out var animated);
                return (id, animated);
            }
            catch (Exception) { return (null, false); }
        }
    }
}

using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using FlaUI.Core.AutomationElements;
using FlaUI.Core.Definitions;
using Newtonsoft.Json;

namespace DiscordBridge.Dashboard
{
    /// <summary>
    /// Posted-input spikes on Discord Desktop (desktop parity). Each runs inside one ghost showing and samples the foreground every 5 ms.
    ///   probe rmsg [message id]      right-click a message (newest by default), dump the context menu, close it
    ///   probe rcomposer              right-click the composer, dump its menu, close it
    ///   probe type top|legacy &lt;text&gt;  posted click on the composer, posted WM_CHAR to the top window / Chromium's child, read the value back
    ///   probe composer               the composer's surroundings (types, classes, ids): where the send button sits
    ///   probe esc [automation id]    Escape until that element is gone (default: a custom-status dialog a stopped command left open)
    /// </summary>
    public partial class MainWindow
    {
        private string Probe(string arg)
        {
            var sp = arg.IndexOf(' '); var what = sp < 0 ? arg : arg.Substring(0, sp); var rest = sp < 0 ? "" : arg.Substring(sp + 1);
            var d = Desk(); if (d.Root == null) return "{\"error\":\"Discord Desktop not attached\"}";
            var fg = new List<string>(); var before = GetForegroundWindow(); var stop = false;
            var sampler = new Thread(() => { var last = before; while (!Volatile.Read(ref stop)) { var f = GetForegroundWindow(); if (f != last) { fg.Add(Desc(f)); last = f; } Thread.Sleep(5); } }) { IsBackground = true };
            sampler.Start();
            object result;
            try { result = d.Shown("probe " + what, (object)new { error = "not shown" }, (h, ghost) => { try { return Run(d, h, ghost, what, rest); } catch (Exception e) { return new { error = e.ToString() }; } }); }
            finally { Thread.Sleep(300); Volatile.Write(ref stop, true); sampler.Join(); }
            return JsonConvert.SerializeObject(new { probe = what, fgBefore = Desc(before), fgChanges = fg, result });
        }

        private object Run(DesktopDiscord d, IntPtr h, bool ghost, string what, string rest)
        {
            var cf = d.Cf; var root = d.Root;
            AutomationElement Composer() => root.FindAllDescendants(cf.ByControlType(ControlType.Edit)).LastOrDefault();
            switch (what)
            {
                case "rmsg":
                    {
                        var rows = root.FindAllDescendants(cf.ByControlType(ControlType.ListItem)).Where(x => Aid(x).StartsWith("chat-messages-")).ToList();
                        var row = rest.Length > 0 ? rows.FirstOrDefault(x => Aid(x).EndsWith("-" + rest)) : rows.LastOrDefault();
                        if (row == null) return new { error = "no message row" };
                        var body = row.FindFirstChild(cf.ByControlType(ControlType.Group)) ?? row;
                        return Menu(d, h, ghost, body, Aid(row));
                    }
                case "act":   // probe act <message id> <menu item id> [text]: the message menu's item, then what it needs (reply/edit: text + Enter; delete: dump the dialog)
                    {
                        var p = rest.Split(new[] { ' ' }, 3); if (p.Length < 2) return new { error = "probe act <mid> <item id> [text]" };
                        var mid = p[0]; var itemId = p[1]; var text = p.Length > 2 ? p[2] : null;
                        AutomationElement Row() => root.FindAllDescendants(cf.ByControlType(ControlType.ListItem)).FirstOrDefault(x => Aid(x).EndsWith("-" + mid));
                        var row = Row(); if (row == null) return new { error = "no message row" };
                        if (!d.Post(h, row.FindFirstChild(cf.ByControlType(ControlType.Group)) ?? row, "probe right-click", true)) return new { error = "right-click refused" };
                        AutomationElement menu = null; var sw = System.Diagnostics.Stopwatch.StartNew();
                        while (sw.ElapsedMilliseconds < 1500 && (menu = d.OpenMenu()) == null) Thread.Sleep(50);
                        if (menu == null) return new { error = "no menu" };
                        Thread.Sleep(250);
                        var item = d.OpenMenu()?.FindFirstDescendant(cf.ByAutomationId(itemId));
                        if (item == null) { DesktopDiscord.PostKey(h, 27); return new { error = "no item " + itemId }; }
                        if (!d.Post(h, item, "probe menu " + itemId))
                        {
                            var r = item.BoundingRectangle; var hit = root.Automation.FromPoint(new System.Drawing.Point((int)(r.X + r.Width / 2), (int)(r.Y + r.Height / 2)));
                            var hitDesc = hit == null ? null : $"[{hit.ControlType}] '{hit.Name}' <{DesktopDiscord.ClassOf(hit)}> #{Aid(hit)} {hit.BoundingRectangle} pid {hit.Properties.ProcessId.ValueOrDefault}";
                            var mr = d.OpenMenu()?.BoundingRectangle.ToString();
                            DesktopDiscord.PostKey(h, 27); return new { error = "item click refused", item = r.ToString(), menu = mr, hit = hitDesc };
                        }
                        Thread.Sleep(500);
                        string Done(Func<MessageInfo, bool> ok) { var w = System.Diagnostics.Stopwatch.StartNew(); MessageInfo m = null; while (w.ElapsedMilliseconds < 4000 && (m = d.Messages().LastOrDefault(ok)) == null) Thread.Sleep(100); return m == null ? null : JsonConvert.SerializeObject(m); }
                        switch (itemId)
                        {
                            case "message-reply":
                                {
                                    var ed = Composer(); var around = new List<string>(); var walker = root.Automation.TreeWalkerFactory.GetRawViewWalker();
                                    var a = ed; for (var i = 0; i < 4 && a != null && walker.GetParent(a) != null; i++) a = walker.GetParent(a);
                                    if (a != null) Dump(a, 0, around, walker);
                                    if (text == null) { DesktopDiscord.PostKey(h, 27); return new { ghost, around }; }
                                    if (!d.Post(h, ed, "probe composer focus")) return new { error = "focus click refused", around };
                                    Thread.Sleep(150); DesktopDiscord.PostChars(h, text); Thread.Sleep(150); DesktopDiscord.PostKey(h, 13);
                                    return new { ghost, sent = Done(m => m.Text == text && (ulong.Parse(m.Id) & 0x3FFFFF) != 0), around = around.Where(l => l.IndexOf("reply", StringComparison.OrdinalIgnoreCase) >= 0) };
                                }
                            case "message-edit":
                                {
                                    var ed = Row()?.FindFirstDescendant(cf.ByControlType(ControlType.Edit)); if (ed == null) { DesktopDiscord.PostKey(h, 27); return new { error = "no inline editor" }; }
                                    var was = Value(ed); if (text == null) { DesktopDiscord.PostKey(h, 27); return new { ghost, was }; }
                                    for (var i = 0; i < was.TrimEnd('\n').Length + 2; i++) { DesktopDiscord.PostKey(h, 8); Thread.Sleep(10); }   // caret sits at the end
                                    DesktopDiscord.PostChars(h, text); Thread.Sleep(150); var typed = Value(ed); DesktopDiscord.PostKey(h, 13);
                                    return new { ghost, was, typed, saved = Done(m => m.Id == mid && m.Text == text) };
                                }
                            case "message-add-reaction":   // what opens: a submenu or the picker; with text, type it into the picker's search
                                {
                                    Thread.Sleep(300);
                                    var picker = root.FindAllDescendants().FirstOrDefault(e => DesktopDiscord.ClassOf(e).Contains("emojiPicker") || Aid(e).StartsWith("emoji-picker"));
                                    var lines = new List<string>(); var cw = root.Automation.TreeWalkerFactory.GetControlViewWalker();
                                    if (picker == null) { var m = d.OpenMenu(); if (m != null) Dump(m, 0, lines, cw); DesktopDiscord.PostKey(h, 27); return new { ghost, picker = false, menu = lines }; }
                                    var search = picker.FindFirstDescendant(cf.ByControlType(ControlType.ComboBox));
                                    if (text == null || search == null) { Dump(picker, 0, lines, cw); DesktopDiscord.PostKey(h, 27); return new { ghost, picker = true, search = search != null, lines }; }
                                    // search by the shortcode's name, then the grid cell whose Button carries exactly ":<name>:" among its shortcodes
                                    d.Post(h, search, "probe picker search"); Thread.Sleep(150);
                                    DesktopDiscord.PostChars(h, text); var code = ":" + text + ":";
                                    AutomationElement cell = null; var w2 = System.Diagnostics.Stopwatch.StartNew();
                                    while (w2.ElapsedMilliseconds < 2000 && cell == null)
                                    {
                                        Thread.Sleep(150);
                                        var grid = root.FindFirstDescendant(cf.ByAutomationId("emoji-picker-grid"));
                                        cell = grid?.FindAllDescendants(cf.ByControlType(ControlType.Button)).FirstOrDefault(b => (b.Name ?? "").Split(' ').Contains(code) && !DesktopDiscord.ClassOf(b.FindFirstChild()).Contains("lockedEmoji_"));
                                    }
                                    if (cell == null) { DesktopDiscord.PostKey(h, 27); return new { error = "no cell " + code, typed = Value(search) }; }
                                    var name = cell.Name; var clicked = d.Post(h, cell, "probe picker " + code); Thread.Sleep(600);
                                    return new { ghost, typed = Value(search), cell = name, clicked, pickerOpen = root.FindFirstDescendant(cf.ByAutomationId("emoji-picker-tab-panel")) != null, reactions = d.Messages().FirstOrDefault(m => m.Id == mid)?.Reactions.Count };
                                }
                            default:
                                {
                                    var dlg = new List<string>(); var cw = root.Automation.TreeWalkerFactory.GetControlViewWalker();
                                    foreach (var w in root.FindAllDescendants(cf.ByControlType(ControlType.Window))) Dump(w, 0, dlg, cw);
                                    if (dlg.Count == 0) foreach (var b in root.FindAllDescendants(cf.ByControlType(ControlType.Button)).Where(b => DesktopDiscord.ClassOf(b).Contains("button")).Take(30)) dlg.Add($"[Button] '{b.Name}' <{DesktopDiscord.ClassOf(b)}>");
                                    if (text != "confirm") { DesktopDiscord.PostKey(h, 27); return new { ghost, dialog = dlg }; }
                                    var del = root.FindAllDescendants(cf.ByControlType(ControlType.Window)).Select(w => w.FindAllDescendants(cf.ByControlType(ControlType.Button)).FirstOrDefault(b => DesktopDiscord.ClassOf(b).Split(' ').Any(c => c.StartsWith("critical-primary_") || c.StartsWith("primary_")))).FirstOrDefault(b => b != null);
                                    if (del == null) { DesktopDiscord.PostKey(h, 27); return new { error = "no critical-primary button", dialog = dlg }; }
                                    if (!d.Post(h, del, "probe confirm")) { DesktopDiscord.PostKey(h, 27); return new { error = "confirm click refused" }; }
                                    Thread.Sleep(800);
                                    return new { ghost, confirmed = DesktopDiscord.ClassOf(del), stillShown = d.Messages().Any(m => m.Id == mid) };
                                }
                        }
                    }
                case "replybar":   // probe replybar <message id>: arm a reply, the mention toggle (classes, ARIA, patterns) before and after a posted click, click back, Escape
                    {
                        var mid = rest.Trim();
                        var row = root.FindAllDescendants(cf.ByControlType(ControlType.ListItem)).FirstOrDefault(x => Aid(x).EndsWith("-" + mid)); if (row == null) return new { error = "no message row" };
                        if (!d.Post(h, row.FindFirstChild(cf.ByControlType(ControlType.Group)) ?? row, "probe right-click", true)) return new { error = "right-click refused" };
                        AutomationElement menu = null; var sw = System.Diagnostics.Stopwatch.StartNew();
                        while (sw.ElapsedMilliseconds < 1500 && (menu = d.OpenMenu()) == null) Thread.Sleep(50);
                        var item = menu?.FindFirstDescendant(cf.ByAutomationId("message-reply")); if (item == null) { DesktopDiscord.PostKey(h, 27); return new { error = "no reply item" }; }
                        Thread.Sleep(250); d.Post(h, item, "probe reply");
                        AutomationElement Toggle() { var img = root.FindAllDescendants(cf.ByControlType(ControlType.Image)).FirstOrDefault(x => DesktopDiscord.ClassOf(x).Contains("mentionIcon_")); return img?.Parent; }
                        sw.Restart(); AutomationElement t = null; while (sw.ElapsedMilliseconds < 1500 && (t = Toggle()) == null) Thread.Sleep(50);
                        if (t == null) { DesktopDiscord.PostKey(h, 27); return new { error = "no mention toggle (a DM has none)" }; }
                        string Desc(AutomationElement e)
                        {
                            string P(Func<string> f) { try { return f() ?? ""; } catch { return "?"; } }
                            var lines = new List<string> { $"[{e.ControlType}] '{P(() => e.Name)}' <{DesktopDiscord.ClassOf(e)}> aria='{P(() => e.Properties.AriaProperties.ValueOrDefault)}' role='{P(() => e.Properties.AriaRole.ValueOrDefault)}' help='{P(() => e.Properties.HelpText.ValueOrDefault)}' toggle={P(() => e.Patterns.Toggle.IsSupported.ToString())} invoke={P(() => e.Patterns.Invoke.IsSupported.ToString())}" };
                            foreach (var k in e.FindAllDescendants()) lines.Add($"  [{k.ControlType}] '{P(() => k.Name)}' <{DesktopDiscord.ClassOf(k)}> aria='{P(() => k.Properties.AriaProperties.ValueOrDefault)}'");
                            return string.Join(" | ", lines);
                        }
                        var before = Desc(t);
                        var off = d.SetReplyPing(h, false); var after = Toggle() is AutomationElement t2 ? Desc(t2) : "gone";   // the shipped path, both ways
                        var on = d.SetReplyPing(h, true); var back = Toggle() is AutomationElement t3 ? Desc(t3) : "gone";
                        DesktopDiscord.PostKey(h, 27);
                        return new { ghost, before, off, after, on, back };
                    }
                case "pillstate":   // probe pillstate <message id>: each reaction pill's ARIA properties, Toggle pattern and state, classes (is it yours?)
                    {
                        var rx = root.FindFirstDescendant(cf.ByAutomationId("message-reactions-" + rest)); if (rx == null) return new { error = "no reactions" };
                        string P(Func<string> f) { try { return f() ?? ""; } catch (Exception ex) { return "!" + ex.GetType().Name; } }
                        return new { pills = rx.FindAllDescendants(cf.ByControlType(ControlType.Button)).Select(b => $"'{P(() => b.Name)}' <{DesktopDiscord.ClassOf(b)}> aria='{P(() => b.Properties.AriaProperties.ValueOrDefault)}' toggle={P(() => b.Patterns.Toggle.IsSupported ? b.Patterns.Toggle.Pattern.ToggleState.Value.ToString() : "none")} parent=<{P(() => DesktopDiscord.ClassOf(root.Automation.TreeWalkerFactory.GetRawViewWalker().GetParent(b)))}>").ToList() };
                    }
                case "pill":   // probe pill <message id>: posted click on the message's first reaction pill (toggles our reaction)
                    {
                        var rx = root.FindFirstDescendant(cf.ByAutomationId("message-reactions-" + rest)); if (rx == null) return new { error = "no reactions" };
                        var walker = root.Automation.TreeWalkerFactory.GetRawViewWalker();
                        var pill = rx.FindFirstDescendant(cf.ByControlType(ControlType.Image)); while (pill != null && !walker.GetParent(pill).Equals(rx)) pill = walker.GetParent(pill);
                        return pill == null ? (object)new { error = "no pill" } : new { ghost, clicked = d.Post(h, pill, "probe pill") };
                    }
                case "rlink":   // probe rlink <href>: right-click the sidebar link with that href (a DM / channel row), dump its menu
                    {
                        var link = root.FindAllDescendants(cf.ByControlType(ControlType.Hyperlink)).FirstOrDefault(l => { try { return l.Patterns.Value.Pattern.Value.Value == rest || (l.Patterns.Value.Pattern.Value.Value ?? "").EndsWith(rest); } catch { return false; } });
                        return link == null ? (object)new { error = "no link " + rest } : Menu(d, h, ghost, link, rest);
                    }
                case "popout":   // probe popout <exact button name>: posted click, then where message rows sit (ancestor classes per distinct container), click again
                    {
                        var btn = root.FindFirstDescendant(cf.ByName(rest).And(cf.ByControlType(ControlType.Button))); if (btn == null) return new { error = "no button " + rest };
                        var pats = string.Join(",", btn.GetSupportedPatterns().Select(x => x.Name)); var btnCls = DesktopDiscord.ClassOf(btn);
                        string Key(AutomationElement e) { try { return $"[{e.ControlType}] '{(e.Name ?? "").Substring(0, Math.Min(50, (e.Name ?? "").Length))}' <{DesktopDiscord.ClassOf(e)}> #{Aid(e)}"; } catch { return "(gone)"; } }
                        var before = new HashSet<string>(root.FindAllDescendants().Select(Key));
                        if (!d.Post(h, btn, "probe popout")) return new { error = "click refused" };
                        Thread.Sleep(900);
                        var walker = root.Automation.TreeWalkerFactory.GetRawViewWalker(); var chains = new Dictionary<string, int>();
                        foreach (var li in root.FindAllDescendants(cf.ByControlType(ControlType.ListItem)).Where(x => Aid(x).StartsWith("chat-messages-")))
                        {
                            var parts = new List<string>(); var a = walker.GetParent(li);
                            for (var i = 0; i < 7 && a != null; i++, a = walker.GetParent(a)) parts.Add($"{a.ControlType}<{string.Join(" ", DesktopDiscord.ClassOf(a).Split(' ').Take(2))}>{(Aid(a).Length > 0 ? "#" + Aid(a) : "")}");
                            var k = string.Join(" / ", parts); chains[k] = chains.TryGetValue(k, out var n) ? n + 1 : 1;
                        }
                        var popLines = root.FindAllDescendants().Select(Key).Where(k => !before.Contains(k)).ToList();   // what the click added
                        var expanded = (object)null; try { expanded = btn.Patterns.ExpandCollapse.Pattern.ExpandCollapseState.Value.ToString(); } catch { }
                        d.Post(h, root.FindFirstDescendant(cf.ByName(rest).And(cf.ByControlType(ControlType.Button))) ?? btn, "probe popout close"); Thread.Sleep(300);
                        return new { ghost, button = btnCls, pats, expanded, chains = chains.Select(kv => kv.Value + " × " + kv.Key), pop = popLines.Take(70) };
                    }
                case "settings":   // probe settings [id to click]: posted click on the user panel's gear, optionally a row by AutomationId, dump ids/classes, Escape ×2
                    {
                        var gear = d.Button("settings"); if (gear == null) return new { error = "no settings button" };
                        string Key(AutomationElement e) { try { return $"[{e.ControlType}] '{(e.Name ?? "").Substring(0, Math.Min(40, (e.Name ?? "").Length))}' <{string.Join(" ", DesktopDiscord.ClassOf(e).Split(' ').Take(3))}> #{Aid(e)}"; } catch { return "(gone)"; } }
                        var before = new HashSet<string>(root.FindAllDescendants().Select(Key));
                        if (!d.Post(h, gear, "probe settings")) return new { error = "click refused" };
                        Thread.Sleep(1200);
                        if (rest.Length > 0) { var row = root.FindFirstDescendant(cf.ByAutomationId(rest)) ?? root.FindFirstDescendant(cf.ByName(rest).And(cf.ByControlType(ControlType.Hyperlink))); if (row == null) return new { error = "no " + rest }; d.Post(h, row, "probe settings row"); Thread.Sleep(1000); }
                        var added = root.FindAllDescendants().Select(Key).Where(k => !before.Contains(k)).ToList();
                        var hrefs = root.FindAllDescendants(cf.ByControlType(ControlType.Hyperlink)).Where(x => DesktopDiscord.ClassOf(x).Contains("item_")).Select(x => { string v = ""; try { v = x.Patterns.Value.IsSupported ? x.Patterns.Value.Pattern.Value.Value : "-"; } catch { } return x.Name + " => " + v; }).ToList();
                        var interesting = added.Where(k => !k.EndsWith("#") || k.Contains("<item_") || k.Contains("select") || k.Contains("ComboBox")).Take(150).ToList();
                        DesktopDiscord.PostKey(h, 27); Thread.Sleep(400); DesktopDiscord.PostKey(h, 27); Thread.Sleep(400);
                        return new { ghost, added = added.Count, hrefs, interesting };
                    }
                case "clickclass":   // probe clickclass <class token> [n]: posted click on the n-th (0) element whose class has that token; what it opens stays open
                    {
                        var parts = rest.Split(' '); var n = parts.Length > 1 && int.TryParse(parts[1], out var k) ? k : 0;
                        var el = root.FindAllDescendants().Where(e => DesktopDiscord.ClassOf(e).Split(' ').Any(t => t.StartsWith(parts[0]))).Skip(n).FirstOrDefault();
                        if (el == null) return new { error = "no element with class " + parts[0] };
                        return new { ghost, clicked = $"[{el.ControlType}] '{el.Name}' <{DesktopDiscord.ClassOf(el)}>", ok = d.Post(h, el, "probe click " + parts[0]) };
                    }
                case "dblword":   // probe dblword <message id> [once]: a posted double-click (once: single click) on the row's first paragraph; the
                                  // document's selection after it (Chromium selects the word only for a press with click count 2 = what fires dblclick)
                    {
                        var parts = rest.Split(' ');
                        var row = root.FindAllDescendants(cf.ByControlType(ControlType.ListItem)).FirstOrDefault(e => Aid(e).EndsWith("-" + parts[0]));
                        // the paragraph = the row's longest Text (the header's author name opens a profile; the date has an id)
                        var text = row?.FindAllDescendants(cf.ByControlType(ControlType.Text)).Where(e => !Aid(e).StartsWith("message-")).OrderByDescending(e => (e.Name ?? "").Length).FirstOrDefault();
                        if (text == null) return new { error = "no text in message " + parts[0] };
                        var doc = root.FindFirstDescendant(cf.ByControlType(ControlType.Document));
                        string Sel() { try { return string.Join("|", doc.Patterns.Text.Pattern.GetSelection().Select(r => r.GetText(200))); } catch (Exception e) { return "(" + e.GetType().Name + ")"; } }
                        var before = Sel();
                        var ok = d.Post(h, text, "probe dblword", twice: parts.Length < 2 || parts[1] != "once");
                        Thread.Sleep(600);
                        var after = Sel();
                        return new { ghost, posted = ok, textChars = (text.Name ?? "").Length, selectionBefore = before.Length, selectionAfter = after.Length, oneWord = after.Trim().Length > 0 && !after.Trim().Contains(' ') };
                    }
                case "chain":   // probe chain <class or id>... : in one showing, wait for each (≤ 2 s) and post a click on it; then dump every Window (left open)
                    {
                        AutomationElement Find(string tok) => tok.StartsWith("name:") ? root.FindFirstDescendant(cf.ByName(tok.Substring(5).Replace('_', ' '))) : root.FindAllDescendants().FirstOrDefault(e => Aid(e) == tok || DesktopDiscord.ClassOf(e).Split(' ').Any(t => t.StartsWith(tok)));   // name:A_B = the exact name "A B" (spikes only)
                        var done = new List<string>();
                        foreach (var tok in rest.Split(' ').Where(t => t.Length > 0))
                        {
                            AutomationElement el = null; var sw = System.Diagnostics.Stopwatch.StartNew();
                            while (sw.ElapsedMilliseconds < 2000 && (el = Find(tok)) == null) Thread.Sleep(50);
                            if (el == null) return new { ghost, done, error = "not found: " + tok };
                            Thread.Sleep(300);   // dev probe: let it finish animating
                            el = Find(tok); done.Add($"{tok}: [{el.ControlType}] '{el.Name}' clicked={d.Post(h, el, "probe chain " + tok)}");
                        }
                        Thread.Sleep(700);
                        var lines = new List<string>(); foreach (var w in root.FindAllDescendants(cf.ByControlType(ControlType.Window))) Dump(w, 0, lines, root.Automation.TreeWalkerFactory.GetControlViewWalker());
                        return new { ghost, done, windows = lines.Take(160) };
                    }
                case "switcher":   // probe switcher [keep] <query>: Home, Home's search button, posted chars, dump the modal (raw: ids, classes); Escape unless keep
                    {
                        var keep = rest.StartsWith("keep "); var query = keep ? rest.Substring(5) : rest;
                        var pick = -1; if (query.StartsWith("pick:")) { var sp3 = query.IndexOf(' '); pick = int.Parse(query.Substring(5, sp3 - 5)); query = query.Substring(sp3 + 1); }
                        var log = new List<string>(); var sw = System.Diagnostics.Stopwatch.StartNew();
                        var raw = root.Automation.TreeWalkerFactory.GetRawViewWalker();
                        bool Has(AutomationElement e, string tok) => DesktopDiscord.ClassOf(e).Split(' ').Any(t => t.StartsWith(tok));
                        bool Until(Func<bool> f, int ms) => Wait.Until(f, ms, 40);
                        bool Dms() => root.FindAllDescendants(cf.ByControlType(ControlType.Hyperlink)).Any(l => (Value(l) ?? "").Contains("/channels/@me/"));
                        if (!Dms())
                        {
                            var tree = root.FindFirstDescendant(cf.ByControlType(ControlType.Tree));
                            var home = tree?.FindAllDescendants(cf.ByControlType(ControlType.Group)).FirstOrDefault(g => Has(g, "wrapper__"));
                            log.Add($"home click={(home != null && d.Post(h, home, "probe home"))}");
                            log.Add($"home dms={Until(Dms, 2000)} @{sw.ElapsedMilliseconds}");
                        }
                        // the DM sidebar's `searchBar_` Group (raw view only: nameless) holds one Button
                        var btn = root.FindAllDescendants(cf.ByControlType(ControlType.Button)).FirstOrDefault(b => Has(raw.GetParent(b), "searchBar_"));
                        if (btn != null) log.Add($"button '{btn.Name}' <{DesktopDiscord.ClassOf(btn)}>");
                        if (btn == null) return new { ghost, log, error = "no search button" };
                        var wins = root.FindAllDescendants(cf.ByControlType(ControlType.Window)).Length;
                        log.Add($"button click={d.Post(h, btn, "probe switcher")} @{sw.ElapsedMilliseconds}");
                        AutomationElement Input() => root.FindAllDescendants().FirstOrDefault(e => (e.ControlType == ControlType.Edit || e.ControlType == ControlType.ComboBox) && e.BoundingRectangle.Width > 0 && IsUnder(e, "quickswitcher"));
                        bool IsUnder(AutomationElement e, string tok) { for (var p = e; p != null; p = raw.GetParent(p)) if (DesktopDiscord.ClassOf(p).IndexOf(tok, StringComparison.OrdinalIgnoreCase) >= 0 || Aid(p).IndexOf(tok, StringComparison.OrdinalIgnoreCase) >= 0) return true; return false; }
                        var opened = Until(() => root.FindAllDescendants(cf.ByControlType(ControlType.Window)).Length > wins || Input() != null, 2000);
                        log.Add($"modal={opened} @{sw.ElapsedMilliseconds}");
                        var input = Input() ?? root.FindAllDescendants(cf.ByControlType(ControlType.Window)).LastOrDefault()?.FindAllDescendants().FirstOrDefault(e => e.ControlType == ControlType.Edit || e.ControlType == ControlType.ComboBox);
                        log.Add(input == null ? "no input" : $"input [{input.ControlType}] '{input.Name}' <{DesktopDiscord.ClassOf(input)}> #{Aid(input)} value='{Value(input)}'");
                        if (input != null && query.Length > 0)
                        {
                            DesktopDiscord.PostChars(h, query);
                            log.Add($"typed holds={Until(() => Value(Input() ?? input) == query, 1500)} value='{Value(Input() ?? input)}' @{sw.ElapsedMilliseconds}");
                            if (Value(Input() ?? input) != query)
                            {
                                log.Add($"focus click={d.Post(h, input, "probe switcher input")}"); Thread.Sleep(150);
                                DesktopDiscord.PostChars(h, query);
                                log.Add($"retyped holds={Until(() => (Value(Input() ?? input) ?? "").EndsWith(query), 1500)} value='{Value(Input() ?? input)}' @{sw.ElapsedMilliseconds}");
                            }
                            Thread.Sleep(500);   // dev probe: results settle
                        }
                        var top = input; for (var i = 0; i < 12 && top != null; i++) { var p = raw.GetParent(top); if (p == null || p.ControlType == ControlType.Window || DesktopDiscord.ClassOf(p).IndexOf("quickswitcher", StringComparison.OrdinalIgnoreCase) >= 0) { top = p ?? top; break; } top = p; }
                        var lines = new List<string>(); if (top != null) Dump(top, 0, lines, raw);
                        // each result row through IA2 (ids, image src): hit-test its center, up to the `result__` node, its subtree's attributes
                        var ia = d.Ia2Root();
                        foreach (var row in (top?.FindAllDescendants(cf.ByControlType(ControlType.ListItem)) ?? new AutomationElement[0]).Take(6))
                        {
                            var r = row.BoundingRectangle; var n = ia == null ? null : Ia2.HitTest(ia, (int)(r.X + r.Width / 2), (int)(r.Y + r.Height / 2));
                            for (var i = 0; i < 8 && n != null && !Ia2.HasClass(Ia2.Attributes(n), "result__"); i++) n = Ia2.Parent(n);
                            lines.Add($"IA2 row '{row.Name}': {(n == null ? "none" : "")}");
                            void Go(Accessibility.IAccessible a, int dp) { if (dp > 7 || lines.Count > 400) return; var at = Ia2.Attributes(a); lines.Add(new string(' ', dp * 2 + 2) + $"r{Ia2.Role(a)} '{Ia2.Name(a)}' " + string.Join(";", at.Where(x => x.Key == "tag" || x.Key == "id" || x.Key == "class" || x.Key == "src" || x.Key.StartsWith("data")).Select(x => x.Key + ":" + x.Value))); foreach (var k in Ia2.Children(a)) Go(k, dp + 1); }
                            if (n != null) Go(n, 0);
                        }
                        if (pick >= 0)
                        {
                            var row = top?.FindAllDescendants(cf.ByControlType(ControlType.ListItem)).Skip(pick).FirstOrDefault();
                            var was = d.CurrentPath(); log.Add($"pick '{row?.Name}' click={(row != null && d.Post(h, row, "probe switcher pick"))} @{sw.ElapsedMilliseconds}");
                            log.Add($"path changed={Until(() => d.CurrentPath() != was, 3000)} '{d.CurrentPath()}' gone={Input() == null} @{sw.ElapsedMilliseconds}");
                        }
                        else if (!keep)
                        {
                            DesktopDiscord.PostKey(h, 27); log.Add($"escape gone={Until(() => Input() == null, 3000)} @{sw.ElapsedMilliseconds}");
                            if (Input() != null) { var legacy = DesktopDiscord.Children(h).FirstOrDefault(c => c.Item2 == "Chrome_RenderWidgetHostHWND")?.Item1 ?? IntPtr.Zero; if (legacy != IntPtr.Zero) DesktopDiscord.PostKey(legacy, 27); log.Add($"legacy escape gone={Until(() => Input() == null, 3000)} @{sw.ElapsedMilliseconds}"); }
                        }
                        return new { ghost, log, modal = lines };
                    }
                case "esc":   // probe esc [automation id]: posted Escape (≤ 3) in one showing until the element is gone (default the custom-status dialog's input)
                    {
                        var id = string.IsNullOrEmpty(rest) ? "custom-status-input" : rest;
                        bool Open() { try { return root.FindFirstDescendant(cf.ByAutomationId(id)) != null; } catch { return false; } }
                        var log = new List<string> { "open=" + Open() };
                        for (var i = 0; i < 3 && Open(); i++) { DesktopDiscord.PostKey(h, 27); log.Add("escape gone=" + Wait.Until(() => !Open(), 1500, 40)); }
                        if (Open() && id == "custom-status-input") { d.CloseAccountLayers(h); log.Add("account layers closed gone=" + !Open()); }   // Escape can leave it open: its Close
                        return new { ghost, log };
                    }
                case "rname":   // probe rname <exact name> [submenu item id]: right-click the element, optionally hover a submenu parent, dump, Escape
                    {
                        var sp2 = rest.IndexOf(" #"); var nm = sp2 < 0 ? rest : rest.Substring(0, sp2); var sub = sp2 < 0 ? null : rest.Substring(sp2 + 2);
                        var el = nm.StartsWith("tree:") ? root.FindAllDescendants(cf.ByControlType(ControlType.TreeItem)).FirstOrDefault(t => (t.Name ?? "").Contains(nm.Substring(5)))
                               : root.FindFirstDescendant(cf.ByName(nm).And(cf.ByControlType(ControlType.Button))) ?? root.FindFirstDescendant(cf.ByName(nm));
                        if (el == null) return new { error = "not found " + nm };
                        if (!d.Post(h, el, "probe right-click", true)) return new { error = "right-click refused" };
                        Thread.Sleep(600);
                        if (sub != null)
                        {
                            var parent = d.OpenMenu()?.FindFirstDescendant(cf.ByAutomationId(sub));
                            if (parent != null) { d.Hover(h, parent); Thread.Sleep(400); if (root.FindAllDescendants(cf.ByControlType(ControlType.Menu)).Length < 2) { d.Post(h, parent, "probe submenu click"); Thread.Sleep(500); } }
                        }
                        var lines = new List<string>(); foreach (var m in root.FindAllDescendants(cf.ByControlType(ControlType.Menu))) Dump(m, 0, lines, root.Automation.TreeWalkerFactory.GetControlViewWalker());
                        foreach (var rb in root.FindAllDescendants(cf.ByControlType(ControlType.RadioButton)).Take(3))
                        {
                            string sel = "?"; try { sel = rb.Patterns.SelectionItem.IsSupported ? "sel=" + rb.Patterns.SelectionItem.Pattern.IsSelected.Value : rb.Patterns.Toggle.IsSupported ? "tog=" + rb.Patterns.Toggle.Pattern.ToggleState.Value : "none"; } catch { }
                            lines.Add($"RADIO {rb.Name} | {string.Join(",", rb.GetSupportedPatterns().Select(x => x.Name))} | {sel} | kids: {string.Join(" / ", rb.FindAllDescendants().Select(k => k.ControlType + ":" + k.Name + "<" + DesktopDiscord.ClassOf(k) + ">"))}");
                        }
                        DesktopDiscord.PostKey(h, 27); Thread.Sleep(200); DesktopDiscord.PostKey(h, 27);
                        return new { ghost, lines = lines.Take(120) };
                    }
                case "rcomposer":
                    {
                        var ed = Composer(); if (ed == null) return new { error = "no composer" };
                        return Menu(d, h, ghost, ed, "composer");
                    }
                case "type":
                    {
                        var ts = rest.IndexOf(' '); if (ts < 0) return new { error = "probe type top|legacy <text>" };
                        var how = rest.Substring(0, ts); var text = rest.Substring(ts + 1);
                        var ed = Composer(); if (ed == null) return new { error = "no composer" };
                        var children = DesktopDiscord.Children(h);
                        var target = how == "legacy" ? children.FirstOrDefault(c => c.Item2 == "Chrome_RenderWidgetHostHWND")?.Item1 ?? IntPtr.Zero : h;
                        if (target == IntPtr.Zero) return new { error = "no legacy child", children = children.Select(c => c.Item2) };
                        var was = Value(ed);
                        if (!d.Post(h, ed, "probe composer focus")) return new { error = "focus click refused" };
                        Thread.Sleep(150);
                        DesktopDiscord.PostChars(target, text);
                        Thread.Sleep(400);
                        return new { ghost, target = how, children = children.Select(c => c.Item2), before = was, after = Value(Composer()) };
                    }
                case "composer":
                    {
                        var ed = Composer(); if (ed == null) return new { error = "no composer" };
                        var walker = d.Root.Automation.TreeWalkerFactory.GetRawViewWalker();
                        var a = ed; for (var i = 0; i < 5 && walker.GetParent(a) != null; i++) a = walker.GetParent(a);
                        var lines = new List<string>(); Dump(a, 0, lines, walker);
                        return lines;
                    }
                case "pastefiles":   // probe pastefiles <path>[|<path>…]: the files on the clipboard (restored after), right-click the composer, its paste item by id, dump the composer's surroundings
                    {
                        var ed = Composer(); if (ed == null) return new { error = "no composer" };
                        using (var clip = ClipboardLoan.Files(rest.Split('|')))
                        {
                            if (clip.Error != null) return new { error = clip.Error };
                            if (!d.Post(h, ed, "probe right-click composer", true)) return new { error = "right-click refused" };
                            AutomationElement menu = null; var sw = System.Diagnostics.Stopwatch.StartNew();
                            while (sw.ElapsedMilliseconds < 1500 && (menu = d.OpenMenu()) == null) Thread.Sleep(50);
                            if (menu == null) return new { error = "no menu" };
                            Thread.Sleep(300);
                            var items = d.OpenMenu().FindAllDescendants(cf.ByControlType(ControlType.MenuItem)).Select(m => Aid(m) + " enabled=" + m.IsEnabled).ToList();
                            var paste = d.OpenMenu().FindAllDescendants(cf.ByControlType(ControlType.MenuItem)).FirstOrDefault(m => Aid(m).EndsWith("-paste"));
                            if (paste == null) { DesktopDiscord.PostKey(h, 27); return new { ghost, error = "no paste item", items }; }
                            if (!d.Post(h, paste, "probe paste")) { DesktopDiscord.PostKey(h, 27); return new { ghost, error = "paste click refused", items }; }
                            var walker = d.Root.Automation.TreeWalkerFactory.GetRawViewWalker();
                            sw.Restart(); while (sw.ElapsedMilliseconds < 3000 && !root.FindAllDescendants().Any(x => DesktopDiscord.ClassOf(x).Contains("channelAttachmentArea"))) Thread.Sleep(100);
                            var trayMs = sw.ElapsedMilliseconds;
                            var a = Composer(); for (var i = 0; i < 7 && a != null && walker.GetParent(a) != null; i++) a = walker.GetParent(a);
                            var lines = new List<string>(); if (a != null) Dump(a, 0, lines, walker);
                            var dialogs = root.FindAllDescendants(cf.ByControlType(ControlType.Window)).Select(w => Aid(w) + " " + DesktopDiscord.ClassOf(w)).ToList();
                            return new { ghost, items, trayMs, dialogs, lines = lines.Take(150) };
                        }
                    }
                case "pastetext":   // probe pastetext <composer|edit|forward>|<text, \n = newline>: the text on the clipboard (restored after), right-click that editor, its paste item by id, the editor's value after
                    {
                        var bar = rest.IndexOf('|'); var target = bar < 0 ? "composer" : rest.Substring(0, bar); var text = (bar < 0 ? rest : rest.Substring(bar + 1)).Replace("\\n", "\n");
                        var walker = d.Root.Automation.TreeWalkerFactory.GetRawViewWalker();
                        bool InRow(AutomationElement e) { for (var (a, i) = (walker.GetParent(e), 0); a != null && i < 12; a = walker.GetParent(a), i++) if (Aid(a).StartsWith("chat-messages-")) return true; return false; }
                        AutomationElement Editor()
                        {
                            switch (target)
                            {
                                case "edit": return root.FindAllDescendants(cf.ByControlType(ControlType.Edit)).FirstOrDefault(InRow);
                                case "forward": return root.FindAllDescendants(cf.ByControlType(ControlType.Window)).SelectMany(w => w.FindAllDescendants(cf.ByControlType(ControlType.Edit))).FirstOrDefault(e => DesktopDiscord.ClassOf(e).Contains("slateTextArea_"));
                                default: return Composer();
                            }
                        }
                        var ed = Editor(); if (ed == null) return new { error = "no editor: " + target };
                        var before = Value(ed);
                        using (var clip = ClipboardLoan.Text(text))
                        {
                            if (clip.Error != null) return new { error = clip.Error };
                            if (!d.Post(h, ed, "probe right-click " + target, true)) return new { error = "right-click refused" };
                            AutomationElement menu = null; var sw = System.Diagnostics.Stopwatch.StartNew();
                            while (sw.ElapsedMilliseconds < 1500 && (menu = d.OpenMenu()) == null) Thread.Sleep(50);
                            if (menu == null) return new { error = "no menu" };
                            Thread.Sleep(300);
                            var menuId = Aid(d.OpenMenu());
                            var items = d.OpenMenu().FindAllDescendants(cf.ByControlType(ControlType.MenuItem)).Select(m => Aid(m) + " enabled=" + m.IsEnabled).ToList();
                            var paste = d.OpenMenu().FindAllDescendants(cf.ByControlType(ControlType.MenuItem)).FirstOrDefault(m => Aid(m) == "textarea-context-paste");
                            if (paste == null) { DesktopDiscord.PostKey(h, 27); return new { ghost, error = "no paste item", menuId, items }; }
                            if (!d.Post(h, paste, "probe paste")) { DesktopDiscord.PostKey(h, 27); return new { ghost, error = "paste click refused", menuId, items }; }
                            sw.Restart(); string v = null; while (sw.ElapsedMilliseconds < 3000 && !DesktopDiscord.Holds(v = Value(Editor()), text)) Thread.Sleep(100);
                            var landedMs = sw.ElapsedMilliseconds;
                            var dialogs = root.FindAllDescendants(cf.ByControlType(ControlType.Window)).Select(w => Aid(w) + " " + DesktopDiscord.ClassOf(w)).ToList();
                            return new { ghost, menuId, items, before, landedMs, holds = DesktopDiscord.Holds(v, text), value = v, codes = string.Join(" ", (v ?? "").Select(ch => ((int)ch).ToString("X4"))), dialogs };
                        }
                    }
                case "value": { var v = Value(Composer()) ?? ""; return new { ghost, value = v, codes = string.Join(" ", v.Select(ch => ((int)ch).ToString("X4"))) }; }
                case "send":   // probe send <text>: focus click, posted characters, posted Enter; done when a row with the text renders under a real id
                    {
                        var ed = Composer(); if (ed == null) return new { error = "no composer" };
                        if (!d.Post(h, ed, "probe composer focus")) return new { error = "focus click refused" };
                        Thread.Sleep(150);
                        DesktopDiscord.PostChars(h, rest);
                        Thread.Sleep(200); var typed = Value(Composer());
                        DesktopDiscord.PostKey(h, 13);
                        var sw = System.Diagnostics.Stopwatch.StartNew(); MessageInfo row = null;
                        while (sw.ElapsedMilliseconds < 4000 && (row = d.Messages().LastOrDefault(m => m.Text == rest && (ulong.Parse(m.Id) & 0x3FFFFF) != 0)) == null) Thread.Sleep(100);
                        return new { ghost, typed, sentId = row?.Id, ms = sw.ElapsedMilliseconds, after = Value(Composer()) };
                    }
                case "rkeysat":   // probe rkeysat <href | tree:<name part> | name:<exact name>> <vk,vk,…>: right-click it, post each key (400 ms apart), dump every menu and radio, Escape ×2 (nothing pressed)
                    {
                        var sp4 = rest.LastIndexOf(' '); var at = rest.Substring(0, sp4);
                        var el = at.StartsWith("tree:") ? root.FindAllDescendants(cf.ByControlType(ControlType.TreeItem)).FirstOrDefault(t => (t.Name ?? "").Contains(at.Substring(5)))
                               : at.StartsWith("name:") ? root.FindFirstDescendant(cf.ByName(at.Substring(5)))
                               : root.FindAllDescendants(cf.ByControlType(ControlType.Hyperlink)).FirstOrDefault(l => { try { return (l.Patterns.Value.Pattern.Value.Value ?? "").EndsWith(at); } catch { return false; } });
                        if (el == null) return new { error = "not found " + at };
                        if (!d.Post(h, el, "probe right-click", true)) return new { error = "right-click refused" };
                        Thread.Sleep(600);
                        foreach (var k in rest.Substring(sp4 + 1).Split(',')) { DesktopDiscord.PostKey(h, int.Parse(k)); Thread.Sleep(400); }
                        var lines = new List<string>(); foreach (var m in root.FindAllDescendants(cf.ByControlType(ControlType.Menu))) Dump(m, 0, lines, root.Automation.TreeWalkerFactory.GetControlViewWalker());
                        foreach (var rb in root.FindAllDescendants(cf.ByControlType(ControlType.RadioButton)))
                        {
                            string sel = "?"; try { sel = rb.Patterns.SelectionItem.IsSupported ? "sel=" + rb.Patterns.SelectionItem.Pattern.IsSelected.Value : rb.Patterns.Toggle.IsSupported ? "tog=" + rb.Patterns.Toggle.Pattern.ToggleState.Value : "none"; } catch { }
                            lines.Add($"RADIO #{rb.Properties.AutomationId.ValueOrDefault} {rb.Name} | {sel}");
                        }
                        DesktopDiscord.PostKey(h, 27); Thread.Sleep(300); DesktopDiscord.PostKey(h, 27); Thread.Sleep(300); DesktopDiscord.PostKey(h, 27);
                        return new { ghost, lines = lines.Take(80) };
                    }
                case "rkeys":   // probe rkeys <exact button name> <vk,vk,…>: right-click it, post each key (400 ms apart), dump every menu, Escape ×2
                    {
                        var sp3 = rest.LastIndexOf(' '); var nm = rest.Substring(0, sp3);
                        var el = root.FindFirstDescendant(cf.ByName(nm).And(cf.ByControlType(ControlType.Button)));
                        if (el == null) return new { error = "not found " + nm };
                        if (!d.Post(h, el, "probe right-click", true)) return new { error = "right-click refused" };
                        Thread.Sleep(600);
                        foreach (var k in rest.Substring(sp3 + 1).Split(',')) { DesktopDiscord.PostKey(h, int.Parse(k)); Thread.Sleep(400); }
                        var lines = new List<string>(); foreach (var m in root.FindAllDescendants(cf.ByControlType(ControlType.Menu))) Dump(m, 0, lines, root.Automation.TreeWalkerFactory.GetControlViewWalker());
                        lines.Add("radios: " + root.FindAllDescendants(cf.ByControlType(ControlType.RadioButton)).Length);
                        DesktopDiscord.PostKey(h, 27); Thread.Sleep(200); DesktopDiscord.PostKey(h, 27);
                        return new { ghost, lines = lines.Take(60) };
                    }
                case "menu":
                    {
                        var menu = d.OpenMenu(); if (menu == null) return new { menu = (object)null };
                        var items = new List<string>(); Dump(menu, 0, items, d.Root.Automation.TreeWalkerFactory.GetControlViewWalker());
                        var r = menu.BoundingRectangle; return new { ghost, menuId = Aid(menu), rect = r.ToString(), items };
                    }
                case "clearcomposer": return new { ghost, result = d.ClearDraft(h, rest) };   // probe clearcomposer <the draft, exactly>
                case "clearbox": return new { ghost, result = d.ClearDraft(h, rest, prefix: true) };   // probe clearbox <how the draft starts>: a draft a probe left behind, whatever follows
                case "key":   // probe key top|legacy <vk>: posted WM_KEYDOWN/UP (27 = Escape), then whether a menu is still open
                    {
                        var p = rest.Split(' '); var target = p[0] == "legacy" ? DesktopDiscord.Children(h).FirstOrDefault(c => c.Item2 == "Chrome_RenderWidgetHostHWND")?.Item1 ?? IntPtr.Zero : h;
                        var had = d.OpenMenu() != null;
                        DesktopDiscord.PostKey(target, int.Parse(p[1])); Thread.Sleep(400);
                        return new { ghost, target = p[0], menuBefore = had, menuAfter = d.OpenMenu() != null };
                    }
                default: return RunTree(d, ghost, what, rest) ?? RunEmoji(d, h, ghost, what, rest) ?? RunStickers(d, h, ghost, what, rest) ?? new { error = "probe rmsg [id] | rcomposer | type top|legacy <text> | composer | menu | key top|legacy <vk>" };
            }
        }

        /// <summary>Right-click `el`, wait ≤ 1.5 s for Discord's menu, dump it, close it with a posted Escape.</summary>
        private static object Menu(DesktopDiscord d, IntPtr h, bool ghost, AutomationElement el, string on)
        {
            if (!d.Post(h, el, "probe right-click", true)) return new { error = "right-click refused" };
            AutomationElement menu = null; var sw = System.Diagnostics.Stopwatch.StartNew();
            while (sw.ElapsedMilliseconds < 1500 && (menu = d.OpenMenu()) == null) Thread.Sleep(50);
            if (menu == null) return new { ghost, on, menu = (object)null };
            var ms = sw.ElapsedMilliseconds;
            Thread.Sleep(250); menu = d.OpenMenu() ?? menu;                                 // the first element is replaced while the menu animates in
            var items = new List<string>(); Dump(menu, 0, items, d.Root.Automation.TreeWalkerFactory.GetControlViewWalker());
            DesktopDiscord.PostKey(h, 27);                                                   // Escape (a menu hides the rest of the page from UIA)
            Thread.Sleep(300);
            return new { ghost, on, menuMs = ms, menuId = Aid(menu), items, closed = d.OpenMenu() == null };
        }

        private static string Aid(AutomationElement e) { try { return e.AutomationId ?? ""; } catch { return ""; } }   // rows vanish while the list re-renders
        private static string Value(AutomationElement e) { try { return e != null && e.Patterns.Value.IsSupported ? e.Patterns.Value.Pattern.Value.Value : null; } catch { return null; } }
    }
}

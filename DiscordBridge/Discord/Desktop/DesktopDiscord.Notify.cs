using System;
using System.Collections.Generic;
using System.Linq;
using FlaUI.Core.AutomationElements;
using FlaUI.Core.Definitions;

namespace DiscordBridge
{
    /// <summary>
    /// A channel's / category's / server's / DM's notification items through its right-click menu (`NotifyIds`, same ids as the web): Mute's
    /// times or Unmute, Notification Settings' level radios and a server's check items, Hide Muted Channels. A change is applied on one menu,
    /// then a fresh menu is read back. Submenus open by ArrowDown × the parent's position (disabled items count; a posted hover holds only with
    /// the real cursor over Discord); UIA lists a submenu's items twice (under its parent and as a top-level Menu) → items by id only.
    /// </summary>
    public sealed partial class DesktopDiscord
    {
        public NotifyState Notify(string target, string mute, string level, string flag, bool on) => WithShown("desktop notify", (NotifyState)null, (h, ghost) =>
        {
            var root = NotifyIds.Root(target);
            // a server or Home just switched to renders its rows a moment later: wait for Discord's path to be there (servers sit in the column)
            var at = NotifyIds.Within(target); if (at != null) WaitFor(() => (CurrentPath() ?? "").StartsWith(at), 2000);
            AutomationElement row = null;   // TODO: a channel row scrolled far out of the sidebar is not rendered (virtualized) and not revealed here
            if (!WaitFor(() => (row = NotifyRowOf(target)) != null, 1000)) { Log?.Invoke("desktop notify: no row (" + NotifyIds.Shape(target) + ")"); return null; }
            if (mute == null && level == null && flag == null) return ReadNotify(h, row, root);
            // a posted key or click in a menu is lost at times (a full regress run: "never had the focus", a mute read back "Unmuted"; the same
            // steps passed in the next run) → once more on a fresh menu when the press failed or the read-back says it did not take
            NotifyState read = null;
            for (var attempt = 0; attempt < 2; attempt++)
            {
                if (attempt > 0) { CloseMenu(h); Log?.Invoke("desktop notify: again"); row = NotifyRowOf(target) ?? row; }
                if (!ApplyNotify(h, row, root, mute, level, flag, on)) continue;
                read = ReadNotify(h, NotifyRowOf(target) ?? row, root);
                if (read != null && Took(read, mute, level, flag, on)) return read;
            }
            return read;
        });

        /// <summary>The read-back shows the asked change (mute on/off, the level, the flag).</summary>
        private static bool Took(NotifyState r, string mute, string level, string flag, bool on) =>
            (mute == null || r.Muted == (mute != "off")) && (level == null || r.Level == level) && (flag == null || r.Flags.TryGetValue(flag, out var f) && f == on);

        // a submenu's items twice: the copy under its parent item lies outside that item's box (PostClick refuses it), the top-level Menu's copy
        // comes last in document order and is the one to press
        private AutomationElement MenuById(string id) { try { return _win.FindAllDescendants(_cf.ByAutomationId(id)).LastOrDefault(); } catch { return null; } }
        private AutomationElement MenuByPrefix(string prefix)
        {
            try { return _win.FindAllDescendants(_cf.ByControlType(ControlType.RadioButton)).LastOrDefault(e => Id(e).StartsWith(prefix)); } catch { return null; }
        }

        /// <summary>The row's menu, open, with its Mute or Unmute item rendered (the menu animates in): false = no such menu.</summary>
        private bool OpenNotifyMenu(IntPtr h, AutomationElement row, string root) =>
            OpenMenuOn(h, row, id => id == NotifyIds.Mute(root) || id == NotifyIds.Unmute(root)) != null;

        /// <summary>The open menu's submenu under the item `parent`: ArrowDown, one per focus change, until the parent holds the focus (a burst of
        /// keys was lost while the menu took the focus), then Discord opens it; ArrowRight if it did not.</summary>
        private bool OpenSubmenu(IntPtr h, string parent, Func<AutomationElement> child)
        {
            var items = OpenMenu()?.FindAllDescendants().Where(e => { var t = e.ControlType; return t == ControlType.MenuItem || t == ControlType.CheckBox || t == ControlType.RadioButton; }).Select(Id).ToList() ?? new List<string>();
            var at = items.IndexOf(parent); if (at < 0) { Log?.Invoke("desktop notify: " + parent + " not in the menu"); return false; }
            if (!SteerToFocus(h, items, at)) { Log?.Invoke("desktop notify: " + parent + " never had the focus"); return false; }
            if (WaitFor(() => child() != null, 800)) return true;
            PostKey(h, VK_RIGHT);
            if (WaitFor(() => child() != null, 1000)) return true;
            Log?.Invoke("desktop notify: no submenu under " + parent);
            return false;
        }

        /// <summary>The focus moved item by item to `items[at]`: Down while above it, Up once past it (Down-only gave up on a DM's long menu,
        /// "never had the focus"), one key per focus change, ≤ 2 × (at + 3) keys.</summary>
        private bool SteerToFocus(IntPtr h, List<string> items, int at)
        {
            string Where() { try { return Id(_win.FindFirstDescendant(new FlaUI.Core.Conditions.PropertyCondition(_uia.PropertyLibrary.Element.HasKeyboardFocus, true))); } catch { return ""; } }
            for (var i = 0; i < 2 * (at + 3); i++)
            {
                var was = Where(); var now = items.IndexOf(was);
                if (now == at) return true;
                PostKey(h, now > at ? VK_UP : VK_DOWN);
                WaitFor(() => Where() != was, 400);
            }
            return items.IndexOf(Where()) == at;
        }

        /// <summary>One press on a fresh menu; the read that follows says whether it took (UIA kept a radio's selection while its submenu stayed open).</summary>
        private bool ApplyNotify(IntPtr h, AutomationElement row, string root, string mute, string level, string flag, bool on)
        {
            if (!OpenNotifyMenu(h, row, root)) return false;
            try
            {
                Log?.Invoke("desktop notify menu: " + string.Join(" ", OpenMenu()?.FindAllDescendants().Select(Id).Where(i => i.StartsWith(root)) ?? new string[0]));   // ids only (language-free)
                if (mute != null)
                {
                    var un = MenuById(NotifyIds.Unmute(root));
                    if (mute == "off") return un == null || PostClick(h, un, "desktop unmute") && WaitFor(() => OpenMenu() == null, 1000);
                    if (un != null)
                    {   // a new time on a muted row: unmute first, as in Discord, then a fresh menu once the old one is gone
                        if (!PostClick(h, un, "desktop unmute") || !WaitFor(() => MenuCount() == 0, 1500)) return false;
                        CloseMenu(h);
                        return ApplyNotify(h, row, root, mute, level, flag, on);
                    }
                    var id = NotifyIds.MuteFor(root, mute);
                    if (!OpenSubmenu(h, NotifyIds.Mute(root), () => MenuById(id))) return false;
                    return PostClick(h, MenuById(id), "desktop mute " + mute) && WaitFor(() => OpenMenu() == null, 1000);
                }
                if (flag == "hide-muted")
                {
                    var check = MenuById(NotifyIds.Flag(root, flag)); if (check == null) return false;
                    return MuteState(check) == on || PostClick(h, check, "desktop hide muted");
                }
                var levels = NotifyIds.Levels(root); if (levels == null) return false;
                if (level != null)
                {
                    var prefix = NotifyIds.Level(root, level); if (prefix == null) return false;
                    if (!OpenSubmenu(h, levels, () => MenuByPrefix(prefix))) return false;
                    var radio = MenuByPrefix(prefix);
                    return Selected(radio) == true || PostClick(h, radio, "desktop notify level " + level);
                }
                if (flag != null)
                {
                    var id = NotifyIds.Flag(root, flag); if (id == null) return false;
                    if (!OpenSubmenu(h, levels, () => MenuById(id))) return false;
                    var check = MenuById(id);
                    return MuteState(check) == on || PostClick(h, check, "desktop notify " + flag);
                }
                return true;
            }
            finally { CloseMenu(h); }
        }

        private NotifyState ReadNotify(IntPtr h, AutomationElement row, string root)
        {
            if (!OpenNotifyMenu(h, row, root)) return null;
            try
            {
                var st = new NotifyState { Muted = MenuById(NotifyIds.Unmute(root)) != null };
                if (NotifyIds.Server(root) && MuteState(MenuById(NotifyIds.Flag(root, "hide-muted"))) is bool hide) st.Flags["hide-muted"] = hide;
                var levels = NotifyIds.Levels(root);
                if (levels == null || !OpenSubmenu(h, levels, () => MenuByPrefix(levels + "--"))) return st;
                foreach (var r in _win.FindAllDescendants(_cf.ByControlType(ControlType.RadioButton)))
                    if (NotifyIds.LevelOf(root, Id(r)) is string l && Selected(r) == true) st.Level = l;
                foreach (var f in NotifyIds.Flags.Where(NotifyIds.InSubmenu))
                    if (NotifyIds.Flag(root, f) is string id && MuteState(MenuById(id)) is bool v) st.Flags[f] = v;
                return st;
            }
            finally { CloseMenu(h); }
        }

        private static bool? Selected(AutomationElement e)
        {
            if (e == null) return null;
            try { if (e.Patterns.SelectionItem.IsSupported) return e.Patterns.SelectionItem.Pattern.IsSelected.Value; } catch { }
            return MuteState(e);
        }

        /// <summary>The sidebar row of a target: a channel / DM link by its path, a category header by its name, a server in the column by its name (id ↔ name learned).</summary>
        private AutomationElement NotifyRowOf(string target)
        {
            if (target.StartsWith("@me/")) return Links().FirstOrDefault(l => Href(l).EndsWith("/channels/" + target));
            var slash = target.IndexOf('/');
            if (slash < 0)
            {
                string name; lock (_guildNames) _guildNames.TryGetValue(target, out name);
                var rows = name == null ? new List<GuildRow>() : GuildRows().Where(r => NameOf(r) == name).ToList();
                return rows.Count == 1 ? rows[0].El : null;
            }
            var c = target.Substring(slash + 1);
            if (c.StartsWith("category:")) return CategoryButton(c.Substring(9));
            return Links().FirstOrDefault(l => Href(l).EndsWith("/" + target));
        }
    }
}

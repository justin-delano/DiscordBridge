using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;

namespace DiscordBridge
{
    /// <summary>A channel's / category's / server's / DM's notification items through its right-click menu (`NotifyIds`, same ids as Discord
    /// Desktop): applied on one menu, read back on a fresh one. A submenu opens on hover over its parent.</summary>
    public sealed partial class DiscordActions
    {
        private sealed class NotifyItem { public int menu { get; set; } public string id { get; set; } public string role { get; set; } public bool on { get; set; } public double x { get; set; } public double y { get; set; } }

        public Task<NotifyState> NotifyAsync(UserGesture g, string target, string mute, string level, string flag, bool on) => Guard.Act(g, async () =>
        {
            var root = NotifyIds.Root(target);
            // a server or Home just switched to renders its rows a moment later: wait for the page's path to be there (servers sit in the column)
            var at = NotifyIds.Within(target); if (at != null) await UntilJsAsync("location.pathname.startsWith(" + Newtonsoft.Json.JsonConvert.SerializeObject(at) + ")", 2000);
            if (target.StartsWith("@me/")) await RevealDmRowAsync(target.Substring(4), 40);
            else if (target.IndexOf('/') >= 0 && !await RevealChannelRowAsync(target.Split('/')[1]))
                await Wait.UntilAsync(() => RevealChannelRowAsync(target.Split('/')[1]), 1500);   // the sidebar of a server just opened renders a moment after its path
            if ((mute != null || level != null || flag != null) && !await ApplyNotifyAsync(target, root, mute, level, flag, on)) return (NotifyState)null;
            return await ReadNotifyAsync(target, root);
        });

        private async Task<List<NotifyItem>> NotifyItemsAsync() => await JsonAsync<List<NotifyItem>>(Scripts.MenuItems()) ?? new List<NotifyItem>();

        /// <summary>The row's menu, open, with its Mute or Unmute item rendered: its items.</summary>
        private async Task<List<NotifyItem>> OpenNotifyMenuAsync(string target, string root)
        {
            await CloseMenusAsync();
            var c = await CenterAsync(Scripts.NotifyRowCenter(target));
            if (!c.ok) { Log?.Invoke("notify: no row (" + NotifyIds.Shape(target) + ")"); return null; }
            await _host.RightClickAtAsync(c.x, c.y);
            List<NotifyItem> items = null;
            if (await Wait.UntilAsync(async () => (items = await NotifyItemsAsync()).Any(i => i.id == NotifyIds.Mute(root) || i.id == NotifyIds.Unmute(root)), 1500)) return items;
            Log?.Invoke("notify menu: " + string.Join(" ", items?.Select(i => i.id) ?? new string[0]));
            return null;
        }

        /// <summary>Hover on the item `parent` opens its submenu: the open menus' items once `want` renders (≤ 1.5 s), else null.</summary>
        private async Task<List<NotifyItem>> NotifySubmenuAsync(List<NotifyItem> items, string parent, System.Func<NotifyItem, bool> want)
        {
            var p = items.FirstOrDefault(i => i.id == parent); if (p == null) return null;
            await _host.HoverAtAsync(p.x, p.y);
            List<NotifyItem> now = null;
            return await Wait.UntilAsync(async () => (now = await NotifyItemsAsync()).Any(want), 1500, 60) ? now : null;
        }

        private Task<bool> MenuClosedAsync() => Wait.UntilAsync(async () => await _host.EvalAsync(Scripts.MenuOpen()) != "true", 1000);

        private async Task<bool> ApplyNotifyAsync(string target, string root, string mute, string level, string flag, bool on)
        {
            var items = await OpenNotifyMenuAsync(target, root); if (items == null) return false;
            try
            {
                Log?.Invoke("notify menu: " + string.Join(" ", items.Where(i => i.menu == 0).Select(i => i.id)));   // ids only (language-free)
                if (mute != null)
                {
                    var un = items.FirstOrDefault(i => i.id == NotifyIds.Unmute(root));
                    if (mute == "off") { if (un == null) return true; await _host.ClickAtAsync(un.x, un.y); return await MenuClosedAsync(); }
                    if (un != null)
                    {   // a new time on a muted row: unmute first, as in Discord
                        await _host.ClickAtAsync(un.x, un.y);
                        if (!await MenuClosedAsync() || (items = await OpenNotifyMenuAsync(target, root)) == null) return false;
                    }
                    var id = NotifyIds.MuteFor(root, mute);
                    var sub = await NotifySubmenuAsync(items, NotifyIds.Mute(root), i => i.id == id); if (sub == null) return false;
                    var t = sub.First(i => i.id == id); await _host.ClickAtAsync(t.x, t.y);
                    return await MenuClosedAsync();
                }
                if (flag == "hide-muted")
                {
                    var check = items.FirstOrDefault(i => i.id == NotifyIds.Flag(root, flag)); if (check == null) return false;
                    if (check.on == on) return true;
                    await _host.ClickAtAsync(check.x, check.y);
                    return await Wait.UntilAsync(async () => (await NotifyItemsAsync()).FirstOrDefault(i => i.id == check.id) is NotifyItem c ? c.on == on : true, 1000);
                }
                var levels = NotifyIds.Levels(root); if (levels == null) return false;
                var want = level != null ? NotifyIds.Level(root, level) : NotifyIds.Flag(root, flag); if (want == null) return false;
                System.Func<NotifyItem, bool> match = i => level != null ? i.id.StartsWith(want) : i.id == want;
                var s = await NotifySubmenuAsync(items, levels, match); if (s == null) return false;
                var item = s.First(match); var goal = level != null || on;
                if (item.on == goal) return true;
                await _host.ClickAtAsync(item.x, item.y);
                return await Wait.UntilAsync(async () => await _host.EvalAsync(Scripts.MenuOpen()) != "true" || ((await NotifyItemsAsync()).FirstOrDefault(match)?.on ?? false) == goal, 1000);
            }
            finally { await CloseMenusAsync(); }
        }

        private async Task<NotifyState> ReadNotifyAsync(string target, string root)
        {
            var items = await OpenNotifyMenuAsync(target, root); if (items == null) return null;
            try
            {
                var st = new NotifyState { Muted = items.Any(i => i.id == NotifyIds.Unmute(root)) };
                if (items.FirstOrDefault(i => i.id == NotifyIds.Flag(root, "hide-muted")) is NotifyItem hide) st.Flags["hide-muted"] = hide.on;
                var levels = NotifyIds.Levels(root); if (levels == null) return st;
                var sub = await NotifySubmenuAsync(items, levels, i => i.menu > 0 && i.id.StartsWith(levels + "--")); if (sub == null) return st;
                foreach (var i in sub.Where(x => x.menu > 0))
                {
                    if (NotifyIds.LevelOf(root, i.id) is string l) { if (i.on) st.Level = l; }
                    else foreach (var f in NotifyIds.Flags.Where(NotifyIds.InSubmenu)) if (i.id == NotifyIds.Flag(root, f)) st.Flags[f] = i.on;
                }
                return st;
            }
            finally { await CloseMenusAsync(); }
        }
    }
}

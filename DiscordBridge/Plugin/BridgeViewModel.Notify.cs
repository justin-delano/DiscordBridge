using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;

namespace DiscordBridge
{
    /// <summary>
    /// Discord's notification items on a channel, category, server or DM (its right-click menu): Mute for a time / Unmute and Notification
    /// Settings. Rows carry `Muted` from every list read; the level only from a menu read (Discord shows it nowhere else), kept per target.
    /// </summary>
    public sealed partial class BridgeViewModel
    {
        /// <summary>Levels read from Discord's menus this run, by target: stamped on the row a list read put in place.</summary>
        private readonly Dictionary<string, string> _notifyLevels = new Dictionary<string, string>();
        private readonly Dictionary<string, Dictionary<string, bool>> _notifyFlags = new Dictionary<string, Dictionary<string, bool>>();

        /// <summary>The shown row of a target (`g/c`, `g`, `@me/&lt;dm&gt;`), null when no list shows it.</summary>
        private object NotifyRow(string target)
        {
            if (target.StartsWith("@me/")) return Dms.FirstOrDefault(d => d.NotifyTarget == target);
            if (target.IndexOf('/') < 0) return KnownServer(target);
            return Channels.FirstOrDefault(c => c.NotifyTarget == target);
        }

        private void StampNotify(object row)
        {
            switch (row)
            {
                case ChannelInfo c when _notifyLevels.TryGetValue(c.NotifyTarget, out var l): c.NotifyLevel = l; break;
                case ServerInfo s:
                    if (_notifyLevels.TryGetValue(s.NotifyTarget, out var sl)) s.NotifyLevel = sl;
                    if (_notifyFlags.TryGetValue(s.NotifyTarget, out var fl)) foreach (var kv in fl) s.NotifyFlags[kv.Key] = kv.Value;
                    break;
            }
        }

        /// <summary>mute.set:&lt;target&gt;[|15m|1h|3h|8h|24h|forever|off] (bare = read) · notifications.level:&lt;target&gt;[|default|all|mentions|nothing] (bare = read)
        /// · notifications.flag:&lt;server&gt;|&lt;hide-muted|suppress-everyone|suppress-roles|suppress-highlights|mute-events|mobile-push&gt;[|on|off] (bare = flip).</summary>
        private async Task<bool> DispatchNotifyAsync(Cmd cmd)
        {
            var verb = cmd.Verb; var arg = cmd.Arg;
            if (verb != "mute.set" && verb != "notifications.level" && verb != "notifications.flag") return false;
            if (!await cmd.Can(Caps.Notify)) return true;   // the app, else the web session (same account)
            var b = cmd.B();
            var target = arg; var value = ""; string flag = null; var flagOn = false;
            if (verb == "notifications.flag")
            {
                var p = arg.Split('|'); target = p[0];
                flag = p.Length > 1 ? p[1].Trim() : "";
                if (!NotifyIds.Flags.Contains(flag) || target.IndexOf('/') >= 0) { Status = Failed(verb + " needs <server>|<" + string.Join("|", NotifyIds.Flags) + ">[|on|off]"); return true; }
                var known = (NotifyRow(target) as ServerInfo)?.NotifyFlags[flag] ?? false;
                flagOn = p.Length > 2 ? p[2].Trim() == "on" : !known;
            }
            else { var bar = arg.LastIndexOf('|'); if (bar >= 0) { target = arg.Substring(0, bar); value = arg.Substring(bar + 1).Trim(); } }
            if (target.Length == 0) { Status = Failed(verb + " needs <g/c | g | @me/dm>"); return true; }
            string mute = null, level = null;
            if (verb == "mute.set" && value.Length > 0)
            {
                if (value != "off" && !NotifyState.MuteTimes.Contains(value)) { Status = Failed(verb + " needs <target>|<" + string.Join("|", NotifyState.MuteTimes) + "|off>"); return true; }
                mute = value;
            }
            if (verb == "notifications.level" && value.Length > 0)
            {
                if (!NotifyState.Levels.Contains(value)) { Status = Failed(verb + " needs <target>|<" + string.Join("|", NotifyState.Levels) + ">"); return true; }
                level = value;
            }
            if (target.StartsWith("@me/")) await b.GoHomeAsync();   // DM rows render only on Home (both tiers)
            else if (target.IndexOf('/') is int sl && sl > 0 && CategoryFor(target.Substring(0, sl), target.Substring(sl + 1)) is ChannelInfo cat)
                target = target.Substring(0, sl) + "/" + cat.Id;   // a group by either tier's key (web id, desktop `category:<name>`): the shown list's own
            var r = await b.NotifyAsync(target, mute, level, flag, flagOn);
            if (r == null) { Status = Failed(F("LOCDiscordBridge_Msg_NotifyFailed", target)); return true; }
            if (r.Level != null) _notifyLevels[target] = r.Level;
            if (r.Flags.Count > 0) _notifyFlags[target] = r.Flags;
            switch (NotifyRow(target))
            {   // in place: an open menu's checks move
                case ChannelInfo c: c.Muted = r.Muted; if (r.Level != null) c.NotifyLevel = r.Level; break;
                case ServerInfo s: s.Muted = r.Muted; if (r.Level != null) s.NotifyLevel = r.Level; foreach (var kv in r.Flags) s.NotifyFlags[kv.Key] = kv.Value; break;
                case DmInfo d: d.Muted = r.Muted; break;
            }
            var ok = (mute == null || r.Muted == (mute != "off")) && (level == null || r.Level == level) && (flag == null || r.Flags.TryGetValue(flag, out var got) && got == flagOn)
                     && !(verb == "notifications.level" && r.Level == null);   // a level read that found no checked radio
            var said = flag != null ? F(flagOn ? "LOCDiscordBridge_Msg_NotifyFlagOn" : "LOCDiscordBridge_Msg_NotifyFlagOff", L(FlagKey(flag))) : verb == "notifications.level" && r.Level != null ? F("LOCDiscordBridge_Msg_NotifyLevel", L(LevelKey(r.Level))) : L(r.Muted ? "LOCDiscordBridge_Msg_Muted" : "LOCDiscordBridge_Msg_Unmuted");
            Status = ok ? said : Failed(said);
            return true;
        }

        /// <summary>Discord's two notification items for a row: Mute (a submenu of times) or Unmute, and Notification Settings (radios).
        /// `levels` false: a DM has no Notification Settings.</summary>
        private void AddNotifyActions(List<ItemAction> a, object row, string target, bool muted, bool levels, bool server)
        {
            StampNotify(row);
            var category = row is ChannelInfo c && c.IsCategory;
            if (muted) a.Add(new ItemAction { Key = "unmute", Command = "mute.set:" + target + "|off",
                Label = L(server ? "LOCDiscordBridge_UnmuteServer" : row is DmInfo ? "LOCDiscordBridge_UnmuteDm" : category ? "LOCDiscordBridge_UnmuteCategory" : "LOCDiscordBridge_UnmuteChannel") });
            else a.Add(new ItemAction
            {
                Key = "mute", Command = "mute.set:" + target,
                Label = L(server ? "LOCDiscordBridge_MuteServer" : row is DmInfo ? "LOCDiscordBridge_MuteDm" : category ? "LOCDiscordBridge_MuteCategory" : "LOCDiscordBridge_MuteChannel"),
                Options = NotifyState.MuteTimes.Select(t => new ItemAction { Key = "mute-" + t, Label = L(MuteForKey(t)), Command = "mute.set:" + target + "|" + t }).ToList(),
            });
            if (!levels) return;
            var options = NotifyState.Levels.Where(l => !server || l != "default").Select(l => new ItemAction
            {
                Key = "level-" + l, Label = L(LevelKey(l)), Command = "notifications.level:" + target + "|" + l,
                Value = l, Item = row, StatePath = "NotifyLevel", Checked = NotifyLevelOf(row) == l,
            }).ToList();
            var s = row as ServerInfo;
            ItemAction FlagAction(string f) => new ItemAction
            {   // Discord's check items: the click flips it
                Key = "flag-" + f, Label = L(FlagKey(f)), Command = "notifications.flag:" + target + "|" + f,
                Checked = s.NotifyFlags[f], Item = s.NotifyFlags, StatePath = "[" + f + "]",
            };
            if (s != null) options.AddRange(NotifyIds.Flags.Where(NotifyIds.InSubmenu).Select(FlagAction));
            a.Add(new ItemAction { Key = "notifications", Label = L("LOCDiscordBridge_NotificationSettings"), Command = "notifications.level:" + target, Options = options });
            if (s != null) a.Add(FlagAction("hide-muted"));
        }

        private static string FlagKey(string f) => f == "hide-muted" ? "LOCDiscordBridge_NotifyFlag_HideMuted" : f == "suppress-everyone" ? "LOCDiscordBridge_NotifyFlag_SuppressEveryone"
                                                 : f == "suppress-roles" ? "LOCDiscordBridge_NotifyFlag_SuppressRoles" : f == "suppress-highlights" ? "LOCDiscordBridge_NotifyFlag_SuppressHighlights"
                                                 : f == "mute-events" ? "LOCDiscordBridge_NotifyFlag_MuteEvents" : "LOCDiscordBridge_NotifyFlag_MobilePush";

        private static string MuteForKey(string t) => t == "15m" ? "LOCDiscordBridge_MuteFor_15m" : t == "1h" ? "LOCDiscordBridge_MuteFor_1h" : t == "3h" ? "LOCDiscordBridge_MuteFor_3h"
                                                     : t == "8h" ? "LOCDiscordBridge_MuteFor_8h" : t == "24h" ? "LOCDiscordBridge_MuteFor_24h" : "LOCDiscordBridge_MuteFor_forever";
        private static string LevelKey(string l) => l == "default" ? "LOCDiscordBridge_NotifyLevel_default" : l == "all" ? "LOCDiscordBridge_NotifyLevel_all"
                                                  : l == "mentions" ? "LOCDiscordBridge_NotifyLevel_mentions" : "LOCDiscordBridge_NotifyLevel_nothing";
        private static string NotifyLevelOf(object row) => row is ChannelInfo c ? c.NotifyLevel : row is ServerInfo s ? s.NotifyLevel : null;
    }
}

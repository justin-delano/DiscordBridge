using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;

namespace DiscordBridge
{
    /// <summary>
    /// Channel groups (categories) carry one state, Discord's: `category.toggle` presses the header in Discord and paints the result at once;
    /// a toggle made in Discord reaches the list through the poll (each header's `collapsed`), which then reads the rendered sidebar once.
    /// </summary>
    public sealed partial class BridgeViewModel
    {
        /// <summary>Each group's channels as last seen expanded: an expand paints them before Discord renders them (the read replaces them).</summary>
        private readonly Dictionary<string, List<ChannelInfo>> _tucked = new Dictionary<string, List<ChannelInfo>>();
        /// <summary>Groups toggled here: polls still reading the old state are ignored until the time given.</summary>
        private readonly Dictionary<string, Tuple<bool, DateTime>> _categoryHold = new Dictionary<string, Tuple<bool, DateTime>>();
        private static readonly TimeSpan CategoryHoldTime = TimeSpan.FromSeconds(3);

        private void ForgetCategories() { _tucked.Clear(); _categoryHold.Clear(); }

        private async Task ToggleCategoryAsync(IDiscordBackend b, string guild, string catId, string arg)
        {
            var cat = CategoryFor(guild, catId);
            if (cat == null) { Status = NotFound("Channel", arg); return; }
            catId = cat.Id;
            var collapse = !cat.Collapsed;
            ShowCollapsed(b, catId, collapse); _categoryHold[catId] = Tuple.Create(collapse, DateTime.UtcNow + CategoryHoldTime);
            if (!await b.ToggleCategoryAsync(guild, catId)) { _categoryHold.Remove(catId); ShowCollapsed(b, catId, !collapse); Status = NotFound("Channel", arg); return; }
            _steps?.Mark("toggle");
            // what Discord renders under the header now (an expand renders its channels with the header's new state)
            List<ChannelInfo> live = null;
            await Wait.UntilAsync(async () => (live = await b.RenderedChannelsAsync(OpenGuildId ?? guild)).Any(c => c.Id == catId && c.Collapsed == collapse), 2000);
            if (live != null && Splice(b, live, new[] { catId })) SaveChannels(b);
            _steps?.Mark("read");
        }

        /// <summary>
        /// The shown group for a key of either tier: the web keys a group by its id, Discord Desktop by `category:&lt;name&gt;` (UIA carries no id). The
        /// other tier's key maps by name — the stored name of that id (the web's lists store it), or the name in the key — to the one group so named.
        /// </summary>
        private ChannelInfo CategoryFor(string guild, string key)
        {
            var cats = _allChannels.Where(c => c.IsCategory).ToList();
            var cat = cats.FirstOrDefault(c => c.Id == key); if (cat != null) return cat;
            var row = IsSnowflake(key) ? _cache?.Channel(key) : null;
            var name = key.StartsWith("category:") ? key.Substring(9) : row != null && (row.Guild == null || row.Guild == guild) ? row.Name : null;
            var named = string.IsNullOrEmpty(name) ? new List<ChannelInfo>() : cats.Where(c => c.Name == name).ToList();
            return named.Count == 1 ? named[0] : null;
        }

        /// <summary>
        /// A room inside a group Discord shows collapsed has no row to press (empty rooms are not rendered there): the group opens for the join
        /// and closes again after it (owner). Discord keeps the joined room showing in the collapsed group.
        /// </summary>
        private async Task<string> JoinVoiceAsync(IDiscordBackend b, ChannelInfo room)
        {
            var cat = room.CategoryId == null || room.GuildId != OpenGuildId ? null
                    : _allChannels.FirstOrDefault(c => c.Id == room.CategoryId && c.IsCategory && c.Collapsed);
            if (cat == null) return await b.JoinVoiceAsync(room);
            if (!await b.ToggleCategoryAsync(room.GuildId, cat.Id)) return "not-found";
            _steps?.Mark("expand");
            var ok = await b.JoinVoiceAsync(room);
            _steps?.Mark("join");
            if (!await b.ToggleCategoryAsync(room.GuildId, cat.Id)) Logger.Info("[bridge] voice.join: group " + cat.Id + " left expanded");
            return ok;
        }
        /// <summary>A channel the list knows, shown or tucked in a collapsed group.</summary>
        private ChannelInfo KnownChannel(Func<ChannelInfo, bool> match) => Channels.FirstOrDefault(match) ?? _tucked.Values.SelectMany(t => t).FirstOrDefault(match);

        /// <summary>
        /// The poll read a group header in another state than the list shows: toggled in Discord (unless it is one of ours still settling). True when
        /// the list should take Discord's rows for it.
        /// </summary>
        private bool CategoryMoved(ChannelInfo known, UnreadRow polled)
        {
            if (!known.IsCategory || !(polled.Collapsed is bool now)) return false;
            if (_categoryHold.TryGetValue(known.Id, out var hold))
            {
                if (now == hold.Item1 || DateTime.UtcNow > hold.Item2) _categoryHold.Remove(known.Id);
                else return false;
            }
            return known.Collapsed != now;
        }
        /// <summary>Groups toggled in Discord: one read of the rendered sidebar (the poll's own read, no scrolling), spliced in by group.</summary>
        private async Task CategoriesMovedAsync(IDiscordBackend b, List<string> cats)
        {
            if (OpenGuildId == null) return;
            var live = await b.RenderedChannelsAsync(OpenGuildId);
            Logger.Info("[bridge] groups toggled in Discord: " + string.Join(", ", cats));
            if (Splice(b, live, cats)) SaveChannels(b);
        }

        /// <summary>Optimistic paint of a toggle: the header flips; a collapse keeps what Discord keeps showing, an expand brings back the tucked channels.</summary>
        private void ShowCollapsed(IDiscordBackend b, string catId, bool collapsed)
        {
            var i = _allChannels.FindIndex(c => c.Id == catId && c.IsCategory); if (i < 0) return;
            var end = SegmentEnd(_allChannels, i);
            var children = _allChannels.GetRange(i + 1, end - i - 1);
            var head = Clone(_allChannels[i]); head.Collapsed = collapsed;
            if (collapsed && !_allChannels[i].Collapsed) Tuck(catId, children);
            var shown = collapsed ? children.Where(StaysCollapsed).ToList() : Untuck(catId, children);
            var all = _allChannels.ToList(); all.RemoveRange(i, end - i); all.InsertRange(i, new[] { head }.Concat(shown));
            SetChannels(all, b); N(nameof(OpenChannel));
        }
        /// <summary>
        /// Discord keeps these channels showing inside a collapsed group (**spike**: unread and the open one seen; voice rooms with people assumed).
        /// Only the paint before Discord's read uses it.
        /// </summary>
        private bool StaysCollapsed(ChannelInfo c) => c.Unread || c.Mentions > 0 || c.Id == _openChannel || c.IsVoice && c.Users != null && c.Users.Count > 0;
        /// <summary>The group's tucked channels in their order (current rows where shown), then shown rows the tucked list lacks.</summary>
        private List<ChannelInfo> Untuck(string catId, List<ChannelInfo> children)
        {
            if (!_tucked.TryGetValue(catId, out var t)) return children;
            return t.Select(c => children.FirstOrDefault(n => SameRoom(n, c)) ?? c).Concat(children.Where(c => !t.Any(x => SameRoom(x, c)))).ToList();
        }
        /// <summary>
        /// The same channel row: by id, or a desktop voice room tucked as `label:&lt;name&gt;` that has learned its id since (joining it teaches
        /// `VoiceIds`; a user's joined room showed twice after an expand) — the one voice row of that name.
        /// </summary>
        private static bool SameRoom(ChannelInfo a, ChannelInfo b) => a.Id == b.Id
            || a.IsVoice && b.IsVoice && a.Name == b.Name && ((a.Id ?? "").StartsWith("label:") || (b.Id ?? "").StartsWith("label:"));

        /// <summary>
        /// `read` (rendered rows) replaces the listed groups' header and channels; a group read at the end of the rendered rows may be cut by the
        /// viewport, so tucked channels the read lacks stay after it while Discord shows it expanded. True when the list changed.
        /// </summary>
        private bool Splice(IDiscordBackend b, List<ChannelInfo> read, IEnumerable<string> cats)
        {
            var all = _allChannels.ToList(); var changed = false;
            foreach (var catId in cats)
            {
                var ri = read.FindIndex(c => c.Id == catId && c.IsCategory); var ai = all.FindIndex(c => c.Id == catId && c.IsCategory);
                if (ri < 0 || ai < 0) continue;
                var rEnd = SegmentEnd(read, ri); var aEnd = SegmentEnd(all, ai);
                var seg = read.GetRange(ri, rEnd - ri);
                if (!seg[0].Collapsed && rEnd == read.Count && _tucked.TryGetValue(catId, out var t)) seg.AddRange(t.Where(c => !seg.Any(x => SameRoom(x, c))));
                if (!seg[0].Collapsed) Tuck(catId, seg.Skip(1));
                else if (!all[ai].Collapsed) Tuck(catId, all.GetRange(ai + 1, aEnd - ai - 1));
                all.RemoveRange(ai, aEnd - ai); all.InsertRange(ai, seg); changed = true;
            }
            if (changed) { SetChannels(all, b); N(nameof(OpenChannel)); }
            return changed;
        }
        private void Tuck(string catId, IEnumerable<ChannelInfo> children) { var l = children.ToList(); if (l.Count > 0) _tucked[catId] = l; }
        private static string ServerOf(List<ChannelInfo> list) => list.Select(c => c.GuildId).FirstOrDefault(g => !string.IsNullOrEmpty(g));
        /// <summary>Index after the group header at `i` and its channels (rows that follow it under its id).</summary>
        private static int SegmentEnd(List<ChannelInfo> list, int i)
        {
            var catId = list[i].Id; var end = i + 1;
            while (end < list.Count && !list[end].IsCategory && list[end].CategoryId == catId) end++;
            return end;
        }
    }
}

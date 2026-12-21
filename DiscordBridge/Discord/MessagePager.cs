using System.Collections.Generic;
using System.Linq;

namespace DiscordBridge
{
    /// <summary>
    /// The shown conversation's rows, both tiers: merged by snowflake, bounded. A fresh read never blanks what the shown row has (`FillBlanks`):
    /// Discord Desktop's rows carry no avatar, author id or GIF slot, which the cache rules and the mirrored web session fill in.
    /// </summary>
    public sealed class MessagePager
    {
        private readonly int _max;
        public MessagePager(int maxKept = 600) { _max = maxKept; }
        public HashSet<string> Seen { get; } = new HashSet<string>();
        /// <summary>Chronological (snowflake ids are time-ordered).</summary>
        public List<MessageInfo> All { get; } = new List<MessageInfo>();
        public bool Exhausted { get; internal set; }
        internal int EmptyPasses;
        public string NewestId => All.Count == 0 ? null : All[All.Count - 1].Id;
        /// <summary>Rows you sent that Discord shows no row for yet (`MessageInfo.Pending`): outside `All` (never merged, paged, stored or a poll's
        /// baseline), drawn after it.</summary>
        public List<MessageInfo> Pending { get; } = new List<MessageInfo>();
        /// <summary>What the list shows: `All`, then the pending rows.</summary>
        public List<MessageInfo> Shown => Pending.Count == 0 ? All : All.Concat(Pending).ToList();
        internal const double PendingSeconds = 5;
        /// <summary>A failed row with the same words is this send's retry: it takes that row's place.</summary>
        internal void AddPending(MessageInfo m)
        {
            Pending.RemoveAll(p => p.SendFailed && Markdown.SameText(p.Text, m.Text));
            m.Pending = true; m.PendingAfter = NewestId; Pending.Add(m);
        }
        /// <summary>
        /// Pending rows end, oldest first, each on its own row: a row newer than what was shown at its send, by the same author (id when both
        /// carry one, else the name) or with the same words (`Markdown.SameText`); a row Discord took that none claimed ends `PendingSeconds` later (a reader that saw
        /// it under another author spelling). A failed row ends only on its own words (a refusal that was sent after all: unconfirmed), never
        /// claimed by another message of yours. True when any ended.
        /// </summary>
        internal bool SettlePending(System.DateTime now)
        {
            var claimed = new HashSet<string>(); var any = false;
            foreach (var p in Pending.ToList())
            {
                var after = Snowflake(p.PendingAfter);
                var row = All.FirstOrDefault(m => !m.IsSystem && Snowflake(m.Id) > after && !claimed.Contains(m.Id) && (!p.SendFailed && Mine(p, m) || Markdown.SentAs(p.Text, m)));
                if (row != null) { claimed.Add(row.Id); TakeMedia(p, row); }
                if (row == null && !(p.PendingSent is System.DateTime at && (now - at).TotalSeconds >= PendingSeconds)) continue;
                Pending.Remove(p); any = true;
            }
            return any;
        }
        /// <summary>The pending row's media for the blanks of the row that ends it, embed for embed: Discord Desktop shows a sent GIF link as a "GIF" whose
        /// address UIA/IA2 lack, and live messages never reach the HTTP cache: only the send knew which GIF it was.</summary>
        private static void TakeMedia(MessageInfo p, MessageInfo row)
        {
            if (p.Embeds == null || row.Embeds == null) return;
            for (var i = 0; i < p.Embeds.Count && i < row.Embeds.Count; i++) if (row.Embeds[i].AwaitsUrl) row.Embeds[i].FillFrom(p.Embeds[i]);
        }
        private static bool Mine(MessageInfo p, MessageInfo m) => !string.IsNullOrEmpty(p.AuthorId) && !string.IsNullOrEmpty(m.AuthorId) ? p.AuthorId == m.AuthorId : !string.IsNullOrEmpty(p.Author) && p.Author == m.Author;

        internal List<MessageInfo> Merge(IEnumerable<MessageInfo> rendered)
        {
            var fresh = new List<MessageInfo>();
            foreach (var m in rendered)
            {
                if (string.IsNullOrEmpty(m.Id)) continue;
                if (Seen.Add(m.Id)) { All.Add(m); fresh.Add(m); }
                else if (m.InDiscordEdit) continue;   // Discord's editor stands in for the content: the shown row stays as it was
                else { var i = All.FindIndex(x => x.Id == m.Id); if (i >= 0) m.FillBlanks(All[i], stale: true); if (i >= 0 && (m.Edited != All[i].Edited || m.IsOp != All[i].IsOp || Pills(m) != Pills(All[i]) || m.Text != All[i].Text || m.Author != All[i].Author || m.AvatarUrl != All[i].AvatarUrl || !string.IsNullOrEmpty(m.ReplyAvatarUrl) && m.ReplyAvatarUrl != All[i].ReplyAvatarUrl || Urls(m) != Urls(All[i]) || Extras(m) != Extras(All[i]) || Formats(m) != Formats(All[i]))) All[i] = m; }   // edits / reactions / a cached row read by an older build refresh in place
            }
            if (fresh.Count > 0) All.Sort((a, b) => Snowflake(a.Id).CompareTo(Snowflake(b.Id)));
            if (All.Count > _max) { var drop = All.Count - _max; for (var i = 0; i < drop; i++) Seen.Remove(All[i].Id); All.RemoveRange(0, drop); }
            return fresh;
        }
        /// <summary>
        /// Drop what the page no longer shows between its oldest and newest rendered row: a message sent a moment ago first renders under a
        /// temporary id (the nonce) and comes back under its real id after the ack, and deleted messages disappear. Rows outside that range
        /// (older pages, or newer ones while the chat is scrolled up) are kept. Returns the removed ids.
        /// </summary>
        // TODO: a deleted newest message lies above `hi` and stays: with Discord's chat at its bottom (a read signal: the web scroller's
        // position, desktop the chat scroller's Scroll pattern as `ScrollerAtTop` reads its top) the range could end at +∞
        internal List<string> RemoveVanished(ICollection<string> renderedIds)
        {
            var gone = new List<string>();
            if (renderedIds == null || renderedIds.Count == 0) return gone;
            var lo = renderedIds.Min(Snowflake); var hi = renderedIds.Max(Snowflake);
            if (lo == 0) return gone;   // a non-snowflake id: no trustworthy range
            foreach (var m in All.Where(m => { var v = Snowflake(m.Id); return v >= lo && v <= hi && !renderedIds.Contains(m.Id); }).ToList()) { All.Remove(m); Seen.Remove(m.Id); gone.Add(m.Id); }
            return gone;
        }
        private static ulong Snowflake(string id) { ulong v; return ulong.TryParse(id, out v) ? v : 0; }
        /// <summary>A row we deleted ourselves: exact, also when it was the newest (outside RemoveVanished's rendered range).</summary>
        internal bool Remove(string id) { var m = All.FirstOrDefault(x => x.Id == id); if (m == null) return false; All.Remove(m); Seen.Remove(id); return true; }
        /// <summary>Attachment and embed URLs: a row completed later (the cache, the web) has the same counts as its blank copy (
        /// stored rows without image URLs kept winning until the history was cleared).</summary>
        private static string Urls(MessageInfo m) => string.Join("|", m.Attachments.Select(a => a.Key)) + "#" + string.Join("|", m.Embeds.Select(e => e.ImageUrl + e.Url + e.VideoUrl + e.ThumbnailUrl + (e.Gifv ? "~gifv" : "") + (e.Inline ? "~inline" : "")))
            + "#" + string.Join("|", m.Stickers.Select(x => x.Url)) + "#" + string.Join("|", m.Reactions.Select(r => r.ImageUrl)) + "#" + string.Join("|", m.EmojiUrls?.Values ?? Enumerable.Empty<string>()) + "#" + string.Join("|", m.Links.Select(l => l.Url)) + "#" + string.Join("|", m.Buttons.Select(b => b.Url)) + "#" + m.Poll?.Key + "#" + m.SystemInfo?.Key;
        /// <summary>The row's extras (mention, "new" divider, role color, APP tag, role icon): a change swaps the row.</summary>
        /// <summary>The formatting a row draws (a desktop row's IA2 read arrives after its first read: the shown row takes it).</summary>
        private static string Formats(MessageInfo m) => m.Formats == null ? "" : string.Join(" ", m.Formats.Select(f => f.ToString()));
        private static string Extras(MessageInfo m) => $"{m.MentionsMe}|{m.IsFirstUnread}|{m.AuthorColor}|{m.IsBot}|{m.RoleIconUrl}|{string.Join(",", m.RoleMentions.Select(r => r.ToString()))}";
        /// <summary>Role mention colors the app cannot read (the web session's), chip for chip while both list the same chips.</summary>
        internal static bool FillRoleColors(List<RoleMentionInfo> shown, List<RoleMentionInfo> known)
        {
            if (shown == null || known == null || shown.Count != known.Count) return false; var any = false;
            for (var i = 0; i < shown.Count; i++)
                if (string.IsNullOrEmpty(shown[i].Color) && !string.IsNullOrEmpty(known[i].Color) && shown[i].Text == known[i].Text) { shown[i].Color = known[i].Color; any = true; }
            return any;
        }
        private static string Pills(MessageInfo m) => string.Join(" ", m.Reactions.Select(r => r.ToString()));   // emoji + count + mine: a toggle keeps the pill count
    }
}

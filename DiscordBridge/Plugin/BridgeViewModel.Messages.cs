using System;
using System.Collections.Generic;
using Newtonsoft.Json;
using System.Linq;
using System.Threading.Tasks;

namespace DiscordBridge
{
    /// <summary>The open conversation: rows shown, merged, grouped and persisted; search and history.</summary>
    public sealed partial class BridgeViewModel
    {
        /// <summary>The message the last msgs.jump / msgs.present went to: the Messages list scrolls to it (the newest row = back at the bottom) and selects it.</summary>
        public MessageInfo JumpTarget { get; private set; }
        private bool _viewingOlder;
        /// <summary>The Messages list is scrolled away from the newest message (set by the list), or Discord itself shows its "You're viewing
        /// older messages" bar (`_discordBar`: the rows here are then an older window, whoever scrolled Discord there).</summary>
        public bool ViewingOlder
        {
            get { return _viewingOlder || _discordBar; }
            set { if (_viewingOlder == value) return; _viewingOlder = value; N(); if (!value && _discordAway) _ = RunAsync("msgs.present"); }   // scrolled back down here: Discord too
        }
        /// <summary>The poll saw Discord's Jump To Present bar. Never pressed from here (the owner may be reading older messages in Discord):
        /// JumpToPresent shows, msgs.present goes back.</summary>
        private bool _discordBar;
        /// <summary>The conversation an open of ours still owes its way to Discord's newest rows: its first read had no rows.</summary>
        private string _presentOwed;
        /// <summary>The poll read the open conversation's rows: the open's owed step, once, while that open is recent.</summary>
        private async Task PresentOwedAsync(IDiscordBackend b, PollResult r)
        {
            if (_presentOwed == null || r.RenderedMessages == 0) return;
            var owed = _presentOwed; _presentOwed = null;
            if (owed == OpenConversation && DateTime.UtcNow - _openedAt < TimeSpan.FromSeconds(10)) await b.JumpToPresentAsync();
        }
        private void DiscordBar(bool shown) { if (_discordBar == shown) return; _discordBar = shown; N(nameof(ViewingOlder)); }
        /// <summary>Discord itself shows an older window (a link jump, older pages read): new messages render, and are read, only back at the present.</summary>
        private bool _discordAway;

        private void Jump(MessageInfo m) { if (m != Messages.LastOrDefault()) SelectedMessage = m; JumpTarget = m; N(nameof(JumpTarget)); }

        /// <summary>msgs.jump: the message once it is shown, paging older (the click is the gesture; each page is one msgs.older) ≤ JumpPagesMax.</summary>
        private async Task JumpAsync(IDiscordBackend b, string id)
        {
            var reread = false;
            for (var page = 0; ; page++)
            {
                var m = Messages.FirstOrDefault(x => x.Id == id);
                if (m != null) { Jump(m); return; }
                // newer than every row read: Discord shows it, the rows here predate it (a send whose read came before Discord swapped its sending row)
                if (!reread && Messages.LastOrDefault(x => !x.Pending) is MessageInfo newest && Snowflake.Compare(id, newest.Id) > 0)
                {
                    reread = true; List<MessageInfo> rows = null;
                    if (await Wait.UntilAsync(async () => (rows = await b.MessagesAsync())?.Any(x => x.Id == id) == true, 1000)) ShowMessages(rows, true, rendered: true);
                    continue;
                }
                // newer than the oldest row shown and not among them (deleted): no page holds it
                if (HistoryDone || page >= DiscordBridgePlugin.Consts.JumpPagesMax || Messages.Count > 0 && Snowflake.Compare(id, Messages[0].Id) > 0) break;
                var all = await b.OlderAsync(); _discordAway = true; if (all == null) { HistoryDone = true; break; }
                ShowMessages(all, true);
            }
            Status = Failed(L("LOCDiscordBridge_Msg_JumpNotFound"));
        }

        /// <summary>A conversation was opened: show cache instantly (unless `stored`: shown before the open), then the live view; members on demand.</summary>
        /// <param name="present">false: the caller jumps to a message next (a link's target), Discord stays on that window</param>
        private async Task Opened(IDiscordBackend b, string key, ChannelInfo ch = null, bool stored = false, bool present = true)
        {
            if (!stored || OpenConversation != key) { ShowStored(b, key); _steps?.Mark("stored"); }
            _openedRead = true;
            // read until the page shows the target: its path, and rows of its channel only (the old rows linger while the page switches)
            List<MessageInfo> live = null; string path = null, want = null;
            var again = _reopening; _reopening = false; var since = DateTime.UtcNow;
            await Wait.UntilAsync(async () =>
            {
                var rows = b is DesktopBackend d ? d.RowsAsync() : b.MessagesAsync(); var at = b.PathAsync();   // both asked at once: one wait, not two
                live = await rows; path = Norm(await at);
                // `?` (a DM just started) and `label:` (a desktop thread: no href; its path ends in the thread's id, so the label never matched and
                // every thread open waited 2.5 s for "still loading") take the conversation the page shows — the open already saw its rows
                if ((key.EndsWith("?") || key.Contains("/label:")) && (BesideOf(b, path).post ?? KeyOf(path)) is string k) { key = k; ResolveOpen(key); _openChannel = SnowflakeChannel(key); }   // beside its forum: the panel's post
                want = "/" + key.Substring(key.LastIndexOf('/') + 1);
                var c = SnowflakeChannel(key);
                if (again && live.Count == 0 && DateTime.UtcNow - since < ReopenEmptyWait) return false;
                return path == null || OnPath(path, want) && (c == null || live.All(m => m.ChannelId == null || m.ChannelId == c)) || Beside(live, c);
            }, 2500);
            var onPage = path == null || OnPath(path, want) || Beside(live, SnowflakeChannel(key));
            if (onPage && _openChannel == null) _openChannel = live.FirstOrDefault(m => m.ChannelId != null && m.ChannelId != _leftChannel)?.ChannelId;   // `label:`/`?` keys: the rows name the channel
            _steps?.Mark("rows");
            var composer = b.ComposerAsync();                 // read while the rows render
            ShowMessages(live, onPage, rendered: onPage);     // never file another conversation's messages under this key
            if (onPage) _steps?.At("live");
            if (onPage) TouchConversation(key, ch); else Status = F("LOCDiscordBridge_Msg_StillLoading", key);
            var cs = await composer;
            ShowComposer(b, cs); _steps?.Mark("composer");
            // Discord opens some conversations away from the bottom (at the first unread row, or an older window under its Jump To Present bar):
            // there it marks nothing read and, with the bar, renders no new message. After the paint; a reopen went there before its read
            // (live: 166 ms from Discord's remembered scroll position). No rows yet (Discord switched its path first): the poll that reads them
            _presentOwed = null;
            if (present && onPage && !again) { if (live.Count > 0) { await b.JumpToPresentAsync(); _steps?.Mark("present"); } else _presentOwed = key; }
            // members: the stored list shows; Discord's panel, when shown, comes with the poll that follows the open (PollSoon) — read here it cost
            // 0.2–1.4 s per desktop open (a window-wide search where no panel is), before the next click could start
        }
        /// <summary>The conversation `key` as last seen, without asking Discord: selection, stored rows, members, pins (`beside`: a post beside the open forum).</summary>
        private void ShowStored(IDiscordBackend b, string key, bool beside = false)
        {
            var guessed = OpenConversation == null && key == _guessKey; _guessKey = null;   // the store's rows of this conversation are on screen already (server switch): kept, no redraw
            if (!beside) OpenForum = null;
            OpenConversation = key; NewMessageCount = 0; HistoryDone = false; MessagesLive = false;
            if (!guessed) _shown = new MessagePager(MaxMessagesKept);
            Arrived(SnowflakeChannel(key));
            var painted = false;
            if (_cache != null && !key.EndsWith("?") && !guessed) { var cached = _cache.Recent(key, MaxMessagesKept); if (cached.Count > 0) { ShowMessages(cached, false); painted = true; _steps?.At("paint"); } }   // last seen at once, the live read follows
            // nothing stored: the previous conversation's rows would stay under this one's header until the live read (a user saw one DM's
            // messages in another)
            if (!guessed && !painted) SyncMessages(new List<MessageInfo>());
            ShowStoredMembers(b, key); ShowStoredPins(key);
        }
        /// <summary>
        /// The open conversation opened again (a click on it after another view, a theme reloaded): as fresh as a switch — the chat in front, the
        /// follow grace restarted, the list back at its end — keeping the rows shown (a redraw from the store would flash). Before, a same-key
        /// open changed nothing here and the rows stayed as last read until another conversation was opened and this one again (user report).
        /// </summary>
        private void Reopened(IDiscordBackend b, string key)
        {
            ShowPanel("friends", false); Home(key.StartsWith("@me/")); NewMessageCount = 0;
            _discordAway = false; _openSeen = false; _openedAt = DateTime.UtcNow; _followCandidate = null; _reopening = true;
            if (Messages.Count == 0 && _cache != null && !key.EndsWith("?")) { var cached = _cache.Recent(key, MaxMessagesKept); if (cached.Count > 0) { ShowMessages(cached, false); _steps?.At("paint"); } }
            N(nameof(OpenConversation));   // the Messages list scrolls to its end
        }
        /// <summary>The open in progress reopens the conversation shown: an empty first read is Discord still re-rendering, not an empty channel.</summary>
        private bool _reopening;
        /// <summary>A forum as last seen: its stored posts, nothing open in it.</summary>
        private void ShowStoredForum(IDiscordBackend b, string forum) { OpenForum = forum; OpenConversation = null; Arrived(SnowflakeChannel(forum)); ShowStoredPosts(b, forum); _steps?.At("paint"); }
        /// <summary>
        /// An open shows its target as last stored before Discord is asked (a desktop open takes 0.4–3 s, the web's ~0.3 s): selection, rows,
        /// members, pins, or a forum's posts. A failed open goes back to what was shown; a cut one ends the follow grace, so the next poll shows
        /// whatever Discord shows (the newer command shows its own target first). `beside` = the forum a post opens beside (its cards stay); a
        /// forum opened again closes a post beside it, as Discord's forum link does.
        /// </summary>
        private async Task<bool> OpenStoredFirstAsync(IDiscordBackend b, string key, bool forum, Func<Task<bool>> open, string beside = null)
        {
            var wasConversation = OpenConversation; var wasForum = OpenForum;
            if (!forum && OpenConversation == key && OpenForum != null && beside == null) ClearForum();   // the post beside its forum, now in full view: its rows stay
            // a post shown in full view and pressed beside its forum is no reopen: the forum comes back beside it (else PostBeside stayed false)
            var again = forum ? OpenForum == key && OpenConversation == null : OpenConversation == key && (beside == null || OpenForum == beside);
            if (again && forum) { ShowPanel("friends", false); Home(false); _openSeen = false; _openedAt = DateTime.UtcNow; _followCandidate = null; }   // its first page is read again by the caller
            else if (again) Reopened(b, key);
            else if (forum) ShowStoredForum(b, key);
            else { if (beside != null && OpenForum != beside) ShowStoredForum(b, beside); ShowStored(b, key, beside != null); }
            _steps?.Mark("stored");
            bool ok;
            try { ok = await open(); }
            catch (Exception ex) when (Abort.Is(ex)) { _openedAt = DateTime.MinValue; throw; }
            _steps?.Mark("open");
            if (ok && again && !forum) { await b.JumpToPresentAsync(); _steps?.Mark("present"); }   // Discord may show an older window (msgs.older, a jump): its newest rows
            if (ok) return true;
            // back to what was shown, from the store: Discord may have moved partway (a server switched), so no live read of the old view —
            // the next poll shows whatever Discord shows (no follow grace)
            if (wasForum != null) ShowStoredForum(b, wasForum);
            else if (wasConversation != null) ShowStored(b, wasConversation);
            else ShowGuess(null);
            _openedAt = DateTime.MinValue;
            return false;
        }
        /// <summary>
        /// Where a server switch or Home landed (Discord's last channel / DM there), opened like ch.open: rows and composer now, the rest with the
        /// poll after it — the tail poll's follow read every poll step first (0.3–1.6 s on the desktop tier). A forum or a page without a
        /// conversation (Friends) is left to the caller. Returns the path Discord landed on.
        /// </summary>
        private async Task<string> OpenLandedAsync(IDiscordBackend b, string prefix)
        {
            var path = await b.PathAsync();
            var key = KeyOf(path); if (key == null || !key.StartsWith(prefix)) return path;
            var ch = _allChannels.FirstOrDefault(c => c.Id == SnowflakeChannel(key));
            if (ch?.IsForum == true) return path;
            var again = key == OpenConversation;
            if (again) { Reopened(b, key); await b.JumpToPresentAsync(); _steps?.Mark("present"); }   // the server already shown, pressed again: as fresh as a reopened channel
            await Opened(b, key, ch, stored: again);
            return path;
        }
        /// <summary>Discord's Friends page: Home without a conversation (desktop's path is the whole URL, the web's the pathname).</summary>
        private static bool IsFriendsPath(string path) => path != null && System.Text.RegularExpressions.Regex.IsMatch(path, @"/channels/@me/?(?:[?#].*)?$");
        /// <summary>Members of `key` as last stored, at once (opens and follows alike).</summary>
        private void ShowStoredMembers(IDiscordBackend b, string key)
        {
            _memberPass.Reset();
            Members.Clear(); MembersDone = !b.Has(Caps.Members);
            if (b.Has(Caps.Members) && !key.EndsWith("?")) foreach (var m in Cached<MemberInfo>(b, "members/" + key)) Members.Add(m);
        }
        /// <summary>
        /// Pins of `key` as stored (Discord's HTTP cache, the last live read, our own pin/unpin): a move never asks Discord, whose pins popout
        /// opens only on request (owner: like Discord, pins.show / showing the Pinned list).
        /// </summary>
        private void ShowStoredPins(string key)
        {
            var ch = SnowflakeChannel(key);
            ShowPins(ch == null || _cache == null ? new List<MessageInfo>() : _cache.Pins(ch) ?? new List<MessageInfo>());
        }
        /// <summary>The first live page of members with the conversation, over the stored list (`MergeMembers`); MembersMore pages on.</summary>
        private async Task ReadMembersAsync(IDiscordBackend b, string key)
        {
            if (!b.Has(Caps.Members)) return;
            var people = await b.MembersAsync(false); _membersPaged = key;
            MergeMembers(people, key, b);
        }
        /// <summary>The conversation whose first member page the backend's pager holds (`members.more` reads the first page first elsewhere).</summary>
        private string _membersPaged;
        /// <summary>The panel's rows a poll carried, over the shown list (the poll's members step; opens and follows read no members of their own).</summary>
        private void MembersFromPoll(IDiscordBackend b, PollResult r)
        {
            if (r.Members == null || r.Members.Count == 0 || !b.Has(Caps.Members) || !MemberListAvailable || OpenConversation.EndsWith("?")) return;
            MergeMembers(new ListWindow<MemberInfo>(r.Members), OpenConversation, b);
        }
        /// <summary>A post open beside its forum (a card opens it there): every rendered row is the post's.</summary>
        private static bool Beside(List<MessageInfo> live, string channel) => channel != null && live.Count > 0 && live.All(m => m.ChannelId == channel);
        /// <summary>`want` = "/&lt;channel&gt;"; a message link leaves Discord at /channels/&lt;g&gt;/&lt;c&gt;/&lt;message&gt;.</summary>
        private static bool OnPath(string path, string want) => path.EndsWith(want) || ("/" + KeyOf(path)).EndsWith(want);
        private static string Norm(string path) => string.IsNullOrEmpty(path) ? null : path;
        /// <summary>The channel snowflake of a conversation key (`@me/&lt;dm&gt;`, `&lt;g&gt;/&lt;c&gt;`); null for `?` and `label:` keys.</summary>
        private static string SnowflakeChannel(string key)
        {
            var c = key?.Substring(key.LastIndexOf('/') + 1);
            return !string.IsNullOrEmpty(c) && c.All(char.IsDigit) ? c : null;
        }
        /// <summary>
        /// Discord's side panel on a forum (both tiers: a card press, `/channels/&lt;g&gt;/&lt;forum&gt;/threads/&lt;post&gt;`): the post's key and the
        /// forum's; nulls for any other path. A text channel's thread panel (same path shape) is left to KeyOf: its parent stays the conversation.
        /// </summary>
        private (string post, string forum) BesideOf(IDiscordBackend b, string path)
        {
            var m = System.Text.RegularExpressions.Regex.Match(path ?? "", @"/channels/(\d+)/(\d+)/threads/(\d+)");
            if (!m.Success) return (null, null);
            var g = m.Groups[1].Value; var forum = g + "/" + m.Groups[2].Value;
            return IsForumKey(b, forum) ? (g + "/" + m.Groups[3].Value, forum) : (null, null);
        }
        /// <summary>`g/c` names a forum: the listed channel's kind, the open forum, else the server's stored channel list.</summary>
        private bool IsForumKey(IDiscordBackend b, string key)
        {
            if (key == null || key.StartsWith("@me/")) return false;
            if (key == _openForum) return true;
            var g = key.Substring(0, key.IndexOf('/')); var c = key.Substring(key.IndexOf('/') + 1);
            var ch = _allChannels.FirstOrDefault(x => x.Id == c) ?? (b == null ? null : Cached<ChannelInfo>(b, "channels/" + GuildKey(g)).FirstOrDefault(x => x.Id == c));
            return ch?.IsForum == true;
        }
        private static string KeyOf(string path) => PagePath.KeyOf(path);
        /// <summary>`rendered` = `msgs` is exactly what the page shows now, so cached rows inside that range that it lacks are gone (nonce rows, deletions).</summary>
        private void ShowMessages(IEnumerable<MessageInfo> msgs, bool persist, bool rendered = false)
        {
            var list = Here(msgs);
            if (rendered) MessagesLive = true; else if (!persist) MessagesLive = false;   // the page's rows vs the store's
            if (rendered) LearnNameColors(list);   // before Merge: it carries a shown row's color into a blank read
            var fresh = _shown.Merge(list);
            if (rendered) DropVanished(list.Select(m => m.Id).ToList());
            SyncMessages(fresh);
            if (persist && _cache != null && OpenConversation != null && !OpenConversation.EndsWith("?")) Persist(OpenConversation, list);
        }
        private void DropVanished(ICollection<string> renderedIds)
        {
            var gone = _shown.RemoveVanished(renderedIds);
            if (gone.Count == 0) return;
            Logger.Debug($"[bridge] vanished {gone.Count}: {string.Join(",", gone)}");
            if (_cache == null || OpenConversation == null || OpenConversation.EndsWith("?")) return;
            Write(() => { foreach (var id in gone) _cache.Delete(id); });
        }
        /// <summary>
        /// Bring the bound list in line with the pager: append when only new rows arrived, else rebuild; swap rows the pager replaced (edits,
        /// reactions). A row's grouping flips in place (`ShowHeader` raises).
        /// </summary>
        private void SyncMessages(List<MessageInfo> fresh)
        {
            var settled = _shown.Pending.Count > 0 && _shown.SettlePending(DateTime.UtcNow);
            var rows = _shown.Shown;
            // every shown live row's pills know their message: rows painted without Prepare (a server switch's stored guess) or copied (an
            // optimistic reaction) stayed in place when the live read matched them, and their pills did nothing
            foreach (var m in rows) if (!m.Stored && !m.Pending) foreach (var r in m.Reactions) r.MessageId = m.Id;
            Group(rows);
            Colors.Fill(rows, GuildOfChannel);   // names colored at once from what earlier headers showed (NameColors)
            if (settled || _shown.Pending.Count > 0) Align(Messages, rows);   // pending rows sit after the read ones: rows move in place
            else if (Messages.Count + fresh.Count == rows.Count && fresh.Count > 0 && Messages.All(m => _shown.Seen.Contains(m.Id))) { foreach (var m in fresh) Messages.Add(m); }
            else if (Messages.Count != rows.Count) Replace(Messages, rows);
            for (var i = 0; i < rows.Count && i < Messages.Count; i++) if (!ReferenceEquals(Messages[i], rows[i])) Messages[i] = rows[i];
            MarkEditing();   // a row instance that comes back (an undone edit, a reused read) keeps no stale flag
            FromMessages();
        }
        /// <summary>`target` becomes `items` by instance: removals, inserts and moves only (rows that stay keep their containers).</summary>
        private static void Align<T>(System.Collections.ObjectModel.ObservableCollection<T> target, IList<T> items) where T : class
        {
            var want = new HashSet<T>(items);
            for (var i = target.Count - 1; i >= 0; i--) if (!want.Contains(target[i])) target.RemoveAt(i);
            for (var i = 0; i < items.Count; i++)
            {
                var j = -1; for (var x = i; x < target.Count; x++) if (ReferenceEquals(target[x], items[i])) { j = x; break; }
                if (j < 0) target.Insert(i, items[i]); else if (j != i) target.Move(j, i);
            }
        }
        /// <summary>Rows of another channel never merge in (the page switched under us); every reaction learns its message id (`ToggleCommand`).</summary>
        private List<MessageInfo> Here(IEnumerable<MessageInfo> msgs)
        {
            var list = msgs.Where(m => m.ChannelId == null || (_openChannel == null ? m.ChannelId != _leftChannel : m.ChannelId == _openChannel)).ToList();
            if (_openChannel != null && list.Any(m => m.ChannelId == _openChannel)) _openSeen = true;
            var shown = new Dictionary<string, MessageInfo>();   // 600 stored rows on an open: a scan per row was 360k compares on the UI thread
            foreach (var x in _shown.All) if (x.Id != null && !shown.ContainsKey(x.Id)) shown[x.Id] = x;
            foreach (var m in list)
            {
                // a row read without image URLs keeps what was known for this same message (history, web session): exact, never by name
                var old = m.Id != null && shown.TryGetValue(m.Id, out var o) ? o : null;
                if (string.IsNullOrEmpty(m.AvatarUrl) && !m.IsSystem && !string.IsNullOrEmpty(old?.AvatarUrl)) m.AvatarUrl = old.AvatarUrl;
                // ...but never more than the live row renders (an attachment or embed removed in Discord: its placeholder goes)
                if (old != null && m.Attachments.Count > 0 && !AttachmentInfo.FillFrom(m.Attachments, old.Attachments) && m.Attachments.All(a => string.IsNullOrEmpty(a.Url)) && old.Attachments.Any(a => !string.IsNullOrEmpty(a.Url)) && old.Attachments.Count >= m.Attachments.Count && m.FitsAttachments(old.Attachments.Count)) m.Attachments = old.Attachments;   // a shorter known list (read while an image loaded) never stands for more rendered slots: one of two pictures stayed for good
                if (old != null && m.Embeds.Count == 0 && old.Embeds.Count > 0 && m.FitsEmbeds(old.Embeds.Count)) m.Embeds = old.Embeds;
                if (m.AuthorId == null && old?.AuthorId != null) m.AuthorId = old.AuthorId;
                if (string.IsNullOrEmpty(m.ReplyAvatarUrl) && !string.IsNullOrEmpty(old?.ReplyAvatarUrl)) { m.ReplyAvatarUrl = old.ReplyAvatarUrl; m.ReplyId = m.ReplyId ?? old.ReplyId; }
                // your toggle a moment ago: a read not showing it yet keeps the shown pills. In Auto the web session presses and shows it at
                // once, the app learns of it over the gateway and was read before that (owner: the count went 2 → 1 → 2)
                if (old != null && m.Id == _reactedId && DateTime.UtcNow < _reactedUntil && MinePills(m) != MinePills(old)) m.Reactions = old.Reactions;
            }
            Prepare(list, OpenConversation);
            return list;
        }
        /// <summary>
        /// Rows about to show (read or stored): reactions of live rows learn their message id (`ToggleCommand`), emoji, the identity rules, Mine. Rows the
        /// plugin stored before or paged in (no header flags): the rules per row, never by run; the server = `key`'s (`&lt;server&gt;/&lt;channel&gt;`)
        /// — Khel's older thread rows stayed blank when only the live desktop path knew the server.
        /// </summary>
        private void Prepare(List<MessageInfo> list, string key)
        {
            foreach (var m in list) { foreach (var r in m.Reactions) r.MessageId = m.Stored ? null : m.Id; Emojify(m); }
            var server = ServerOf(key);
            ChromiumCache.Shared.CompleteRows(list, false, (ch, name) => Identify(ch, name, server));
            Colors.Fill(list, ch => server ?? GuildOfChannel(ch));   // after the identity rules: they give the author ids
            foreach (var m in list) { Own(m); if (m.ReplyId != null) ReplyEmoji(m, list); if (!m.Stored) Place(m); }   // the quoted row may come in the same read; Place after the cache filled embeds
        }
        private static string ServerOf(string key) { var s = (key ?? "").Split('/')[0]; return s.Length > 0 && s.All(char.IsDigit) ? s : null; }
        /// <summary>
        /// Mine = the row's author id (exact: the identity rules) is the account's: the data tier's username (user panel) → its id in the store.
        /// Both tiers; the web page's own flag compared display names, which other people can share. Unknown author → false.
        /// </summary>
        private void Own(MessageInfo m) { var me = MyId(); m.Mine = me != null && !m.IsSystem && m.AuthorId == me; }
        /// <summary>
        /// A system row's kind, people, target, call length and poll result from Discord's HTTP cache by message id (both tiers read only the sentence and
        /// a poll's winner live). A call you were not part of is a missed call (your id among the cached participants; unknown → stays a call).
        /// </summary>
        private void SystemFacts(MessageInfo m)
        {
            if (!m.IsSystem) return;
            var s = SystemInfo.Fill(m.SystemInfo?.Copy() ?? new SystemInfo(), ChromiumCache.Shared.SystemOf(m.Id));
            var me = MyId();
            if (s.Kind == SystemKind.Call && me != null && s.Participants.Count > 0 && !s.Participants.Contains(me)) s.Kind = SystemKind.MissedCall;
            if (s.Key != m.SystemInfo?.Key) m.SystemInfo = s;   // a new instance: a shown row redraws (MessageInfo.SystemInfo raises)
        }
        /// <summary>A row's thread box: the cached thread fills a system row's id (and the box's name when the row read none); the box knows its row.</summary>
        private static void ThreadFacts(MessageInfo m)
        {
            var t = m.Thread; if (t == null) return;
            t.MessageId = m.Id;
            if (!string.IsNullOrEmpty(t.Id) && !string.IsNullOrEmpty(t.Name)) return;
            var c = ChromiumCache.Shared?.ThreadOf(m.Id); if (c == null) return;
            if (string.IsNullOrEmpty(t.Id)) t.Id = c.Id;
            if (string.IsNullOrEmpty(t.Name)) t.Name = c.Name;
        }
        /// <summary>Someone else's for certain: both ids known and different. Edit and Delete are offered on everything else.</summary>
        internal bool NotMine(MessageInfo m) { var me = MyId(); return m.IsSystem || me != null && !string.IsNullOrEmpty(m.AuthorId) && m.AuthorId != me; }
        private string MyId()
        {
            var handle = Data == _web ? WebAccount : DesktopAccount;
            if (handle == null || _cache == null) return null;
            if (handle != _myHandle) { _myHandle = handle; _myId = null; }
            return _myId ?? (_myId = _cache.UserIdOf(handle));   // asked again while unknown: the user arrives with Discord's responses
        }
        private string _myHandle, _myId;
        /// <summary>
        /// Leave the open conversation for a server switch: its rows go, the store's rows of `guess` (the server's last-shown conversation) stand
        /// in — nothing is open (`OpenConversation` null) until the poll follows what Discord shows; a right guess keeps these rows (FollowAsync).
        /// </summary>
        private void ShowGuess(string guess)
        {
            _leftChannel = _openChannel ?? _leftChannel; OpenConversation = null; _guessKey = guess; MessagesLive = false;
            _shown = new MessagePager(MaxMessagesKept); Messages.Clear(); NewMessageCount = 0; HistoryDone = false; Members.Clear(); ShowStoredPins(guess);
            if (guess != null && _cache != null) { var rows = _cache.Recent(guess, MaxMessagesKept); foreach (var m in rows) Emojify(m); SyncMessages(_shown.Merge(rows)); if (rows.Count > 0) _steps?.At("paint"); }   // not through Here: no channel is open yet
            N(nameof(OpenChannel));
        }
        private string _guessKey, _beforeGuess;

        /// <summary>
        /// A conversation was just opened (by us or followed). Discord moves the selected link / URL first and swaps the message list after
        /// (the poll 1.3 s after a desktop ch.open still read the previous thread's rows and "followed" back to it), so until rows
        /// of the new channel show up, rows of the one just left are neither shown nor taken as a switch.
        /// </summary>
        private void Arrived(string channel)
        {
            _leftChannel = _openChannel ?? _leftChannel; _openChannel = channel; _discordAway = false; DiscordBar(false); _openSeen = false; _openedAt = DateTime.UtcNow; _followCandidate = null; N(nameof(OpenChannel));
        }
        private string _leftChannel, _followCandidate; private bool _openSeen; private DateTime _openedAt;
        private static readonly TimeSpan FollowGrace = TimeSpan.FromSeconds(8);
        private static readonly TimeSpan ReopenEmptyWait = TimeSpan.FromMilliseconds(1000);
        /// <summary>
        /// Shown rows still without an avatar or with image slots lacking a URL (or holding one that failed: an expired link) get the rules again each poll: what resolves them
        /// (a server's channel links, a member-list page, a cache rescan) can arrive after they were first shown. A resolved row redraws in place (MessageInfo raises what changed).
        /// </summary>
        private void Recomplete()
        {
            var blank = _shown.All.Where(m => !m.IsSystem && (string.IsNullOrEmpty(m.AvatarUrl) || m.ShortOfAttachments || m.Attachments.Any(a => string.IsNullOrEmpty(a.Url) || a.UrlFailed) || m.Embeds.Any(e => e.AwaitsUrl || e.ImageFailed))).ToList(); if (blank.Count == 0) return;
            var server = ServerOf(OpenConversation);
            ChromiumCache.Shared.CompleteRows(_shown.All, false, (ch, name) => Identify(ch, name, server));   // whole list: the timing rule bounds by the real previous row
            foreach (var m in blank) Own(m);
            foreach (var m in _shown.All) if (!m.Stored) Place(m);   // embeds the cache just gave a row
            FromMessages();
        }
        /// <summary>
        /// Discord's grouping: a header (avatar, author, time) unless the row before is by the same author, under 7 minutes earlier
        /// (**spike**), the same day, and neither is a system row nor this one a reply. Returns the rows whose flag changed.
        /// </summary>
        internal static HashSet<MessageInfo> Group(IList<MessageInfo> rows)
        {
            var changed = new HashSet<MessageInfo>(); var today = DateTime.Now.Date; MessageInfo prev = null; DateTime? pt = null;
            foreach (var m in rows)
            {
                var t = Snowflake.Time(m.Id);
                m.TimeText = t == null ? m.Time ?? "" : t.Value.ToString(t.Value.Date == today ? "t" : "g");
                var grouped = prev != null && !prev.IsSystem && m.ReplyTo == null && SameAuthor(prev, m)
                              && t != null && pt != null && t.Value.Date == pt.Value.Date && (t.Value - pt.Value).TotalMinutes < GroupMinutes;
                var header = !m.IsSystem && !grouped;
                if (header != m.ShowHeader) { m.ShowHeader = header; changed.Add(m); }
                FirstOfDay(m, t, prev == null, pt, changed);
                // a follow-up carries its run's avatar (owner) — only when both rows name the same user id: a display name two people share
                // never lends an avatar. The default template still draws it on the header only
                if (grouped && string.IsNullOrEmpty(m.AvatarUrl) && !string.IsNullOrEmpty(prev.AvatarUrl) && !string.IsNullOrEmpty(m.AuthorId) && m.AuthorId == prev.AuthorId)
                { m.AvatarUrl = prev.AvatarUrl; changed.Add(m); }
                prev = m; pt = t;
            }
            return changed;
        }
        internal const double GroupMinutes = 7;
        /// <summary>Discord's date divider: before the first shown row and wherever the local date changes from the row before.</summary>
        private static void FirstOfDay(MessageInfo m, DateTime? t, bool top, DateTime? pt, HashSet<MessageInfo> changed)
        {
            var first = t != null && (top || pt != null && t.Value.Date != pt.Value.Date);
            if (first != m.IsFirstOfDay) { m.IsFirstOfDay = first; changed.Add(m); }
            m.DayText = first ? F("LOCDiscordBridge_DayDividerFormat", t.Value) : null;
        }
        private static bool SameAuthor(MessageInfo a, MessageInfo b) =>
            !string.IsNullOrEmpty(a.AuthorId) && !string.IsNullOrEmpty(b.AuthorId) ? a.AuthorId == b.AuthorId : !string.IsNullOrEmpty(a.Author) && a.Author == b.Author;
        /// <summary>After an action on the open conversation (react, edit, delete, reply): read the rendered rows again so the result shows now, not at the next poll.</summary>
        private async Task RefreshOpenMessagesAsync(IDiscordBackend b)
        {
            if (OpenConversation == null) return;   // the actions return once Discord shows their result (text, reply bar, row gone), so no wait first
            try { ShowMessages(await b.MessagesAsync(), true, rendered: true); _openedRead = true; } catch (Exception ex) { Logger.Debug("[bridge] refresh after action: " + ex.Message); }   // read: the full poll follows the command instead of holding it
        }
        /// <summary>
        /// Your message at once, the way Discord shows its own while sending (`MessageInfo.Pending`, after the read rows); Discord's row replaces it
        /// (`MessagePager.SettlePending`), `Sent` marks a refusal. Null when nothing is open.
        /// </summary>
        private MessageInfo ShowSending(string text, string replyTo)
        {
            if (OpenConversation == null || OpenConversation.EndsWith("?") || string.IsNullOrWhiteSpace(text)) return null;
            var quoted = replyTo == null ? null : _shown.All.FirstOrDefault(m => m.Id == replyTo);
            var ms = (ulong)Math.Max(0, DateTimeOffset.UtcNow.ToUnixTimeMilliseconds() - 1420070400000);   // a snowflake of now: the row sorts and groups as Discord's will
            var reply = quoted == null ? null : MessageInfo.CleanAuthor(quoted.Author) + ": " + quoted.Text;
            var p = new MessageInfo { Id = (ms << 22 | (++_sendingSeq & 0xFFFu)).ToString(), ChannelId = _openChannel, Author = MyNameIn(ServerOf(OpenConversation)), AuthorId = MyId(), AvatarUrl = MyAvatar, Text = text, Formats = Markdown.Parse(text),
                                      ReplyTo = reply?.Substring(0, Math.Min(160, reply.Length)), ReplyId = quoted?.Id, ReplyAvatarUrl = quoted?.AvatarUrl };
            Emojify(p); Own(p);
            _shown.AddPending(p); SyncMessages(new List<MessageInfo>()); BumpOpenDm();
            return p;
        }
        private uint _sendingSeq;
        /// <summary>Discord took the pending row (it ends with Discord's row), refused it (marked, kept), or the command never reached Discord (gone).</summary>
        private void Sent(MessageInfo p, bool? ok)
        {
            if (p == null) return;
            if (ok == true) p.PendingSent = DateTime.UtcNow;
            else if (ok == false) p.SendFailed = true;
            else if (_shown.Pending.Remove(p)) SyncMessages(new List<MessageInfo>());
        }
        /// <summary>The send's reply; a throw (a held modifier, a cut) never reached Discord: the pending row goes, the text comes back, the throw goes on.</summary>
        private async Task<string> SendingAsync(Func<Task<string>> send, MessageInfo p, Action back)
        {
            try { return await send(); } catch { Sent(p, null); back(); throw; }
        }
        private static async Task<string> WithRollbackAsync(Func<Task<string>> action, Action undo)
        {
            try
            {
                var code = await action();
                if (!Succeeded(code)) undo();
                return code;
            }
            catch { undo(); throw; }
        }
        /// <summary>
        /// A shown row changed at once by your action (an edit, a reaction) before Discord shows it: a changed copy takes its place; the next read
        /// replaces it with Discord's. Returns the undo for a refusal (the row as it was, unless a read replaced the copy meanwhile).
        /// </summary>
        private Action Optimistic(string id, Action<MessageInfo> change)
        {
            var i = id == null ? -1 : _shown.All.FindIndex(x => x.Id == id); if (i < 0) return () => { };
            var was = _shown.All[i]; var copy = JsonConvert.DeserializeObject<MessageInfo>(JsonConvert.SerializeObject(was));
            change(copy);
            Prepare(new List<MessageInfo> { copy }, OpenConversation);
            _shown.All[i] = copy; SyncMessages(new List<MessageInfo>());
            return () => { var j = _shown.All.IndexOf(copy); if (j < 0) return; _shown.All[j] = was; SyncMessages(new List<MessageInfo>()); };
        }
        /// <summary>The message whose reaction you toggled and until when reads that are behind it are not shown (`Here`).</summary>
        private string _reactedId; internal DateTime _reactedUntil;
        private const int ReactedHoldMs = 3000;
        private static string MinePills(MessageInfo m) => string.Join(" ", m.Reactions.Where(r => r.Me).Select(r => r.Emoji));
        /// <summary>Your reaction flipped on a row: a pill of yours goes (or counts one less), another one counts you, a new one starts at 1.</summary>
        private static void Toggle(MessageInfo m, string emoji, Func<string, string> custom)
        {
            var r = m.Reactions.FirstOrDefault(x => x.Emoji == emoji);
            if (r == null) { var ch = EmojiCatalog.ByName(emoji)?.Char ?? emoji; m.Reactions.Add(new ReactionInfo { Emoji = ch, Count = 1, Me = true, ImageUrl = Emoji.ImageOf(ch, custom) }); }
            else if (r.Me) { r.Me = false; if (--r.Count <= 0) m.Reactions.Remove(r); }
            else { r.Me = true; r.Count++; }
        }
        private void Persist(string key, List<MessageInfo> msgs)
        {
            var copy = JsonConvert.DeserializeObject<List<MessageInfo>>(JsonConvert.SerializeObject(msgs.Where(m => !m.InDiscordEdit)));   // the UI completes shown rows in place meanwhile
            Write(() => { _cache.Upsert(key, copy); UpdateHistoryStats(); });
        }
        private void TouchConversation(string key, ChannelInfo ch)
        {
            if (_cache == null || key.EndsWith("?")) return;
            var dm = key.StartsWith("@me/") ? Dms.FirstOrDefault(d => "@me/" + d.Id == key) : null;
            var c = new CacheStore.Conversation { Id = key, Guild = key.StartsWith("@me/") ? null : key.Split('/')[0] };
            if (dm != null) { c.Name = dm.Name; c.Kind = dm.IsGroup ? "group" : "dm"; c.Icon = dm.AvatarUrl; }
            else if (ch != null) { c.Name = ch.Name; c.Kind = ch.Kind; }
            else { var post = Posts.FirstOrDefault(p => p.GuildId + "/" + p.Id == key); c.Name = post?.Title ?? key; c.Kind = post != null ? "thread" : "text"; }
            Write(() => _cache.Touch(c));
        }

        // ---------- history / search ----------
        private async Task SearchAsync(string text)
        {
            if (_cache == null) { Status = L("LOCDiscordBridge_Msg_HistoryDisabled"); return; }
            var hits = await Task.Run(() => _cache.Search(text, 100));
            if (_stopping) return;
            Replace(SearchResults, hits);
            Status = F("LOCDiscordBridge_Msg_Hits", hits.Count, text);
        }
        private async Task ListHistoryAsync()
        {
            if (_cache == null) return;
            var result = await Task.Run(() => Tuple.Create(_cache.Conversations(100), _cache.Stats()));
            if (_stopping) return;
            Replace(HistoryConversations, result.Item1);
            SetHistoryStats(result.Item2);
        }
        private void UpdateHistoryStats() { if (_cache != null) SetHistoryStats(_cache.Stats()); }
        private void SetHistoryStats(Tuple<long, long> stats) { HistoryStats = F("LOCDiscordBridge_Msg_HistoryStats", stats.Item1, stats.Item2) + (_cache.FullTextEnabled ? "" : L("LOCDiscordBridge_Msg_NoFts")); }
    }
}

using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Globalization;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Text;

namespace DiscordBridge
{
    /// <summary>
    /// One search box with suggestions (the Search element kind, or a theme's own TextBox + list): `Query` (two-way) filters local lists once
    /// typing pauses; `Suggestions` are the items themselves (DmInfo, ChannelInfo, EmojiInfo…: their default rows, `OpenCommand`), best first.
    /// Nothing is sent to Discord while typing; a pick runs the item's own verb.
    /// </summary>
    public sealed class SearchScope : INotifyPropertyChanged
    {
        private readonly Action<SearchScope> _typed;
        internal SearchScope(string name, Action<SearchScope> typed) { Name = name; _typed = typed; }
        public string Name { get; }
        private string _query = "";
        public string Query { get { return _query; } set { value = value ?? ""; if (value == _query) return; _query = value; N(); _typed(this); } }
        public BulkCollection<object> Suggestions { get; } = new BulkCollection<object>();
        public bool HasSuggestions => Suggestions.Count > 0;
        /// <summary>The candidates read when typing started (stored lists come from SQLite), reused while the query only changes.</summary>
        internal List<(object item, string[] names)> Pool;
        private int _selected = -1;
        /// <summary>The marked suggestion (Up / Down move it, Enter / Tab pick it); the first whenever suggestions change, -1 when there are none.</summary>
        public int Selected { get { return _selected; } set { if (_selected == value) return; _selected = value; N(); } }
        internal void Set(string query) { _query = query ?? ""; N(nameof(Query)); }
        internal void Show(IList<object> items) { Suggestions.Show(items); N(nameof(HasSuggestions)); Selected = items.Count > 0 ? 0 : -1; }
        /// <summary>Up / Down: the marked suggestion moves, within the list.</summary>
        public void Move(int by) { if (Suggestions.Count > 0) Selected = Math.Max(0, Math.Min(Suggestions.Count - 1, Selected + by)); }
        public object Marked => Selected >= 0 && Selected < Suggestions.Count ? Suggestions[Selected] : null;
        public event PropertyChangedEventHandler PropertyChanged;
        private void N([CallerMemberName] string p = null) => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(p));
    }

    public sealed partial class BridgeViewModel
    {
        // dm, friend, server, channel, member, post, history, share, emoji; all = every conversation kind; startdm = people for StartDm (comma form)
        public SearchScope FindDm => Scope("dm");
        public SearchScope FindFriend => Scope("friend");
        public SearchScope FindServer => Scope("server");
        public SearchScope FindChannel => Scope("channel");
        public SearchScope FindMember => Scope("member");
        public SearchScope FindPost => Scope("post");
        public SearchScope FindHistory => Scope("history");
        public SearchScope FindShare => Scope("share");
        public SearchScope FindEmoji => Scope("emoji");
        public SearchScope FindAnything => Scope("all");
        public SearchScope FindStartDm => Scope("startdm");
        /// <summary>Filled from ComposeText while the word at ComposeCaret starts with @ (people), # (the open server's channels) or : + 2 characters (emojis).</summary>
        public SearchScope FindCompose => Scope("compose");

        private readonly Dictionary<string, SearchScope> _scopes = new Dictionary<string, SearchScope>();
        private SearchScope Scope(string name)
        {
            if (!_scopes.TryGetValue(name, out var s)) _scopes[name] = s = new SearchScope(name, Typed);
            return s;
        }
        private void Typed(SearchScope s)
        {
            if (s.Name == "compose") return;   // follows ComposeText, not typed into
            if (s.Name == "startdm") N(nameof(StartDmName));
            var empty = Term(s).Length == 0;
            if (empty) s.Pool = null;
            AfterTyping("find." + s.Name, () => Suggest(s), now: empty);
        }

        /// <summary>The text a scope matches: StartDm matches the name after the last comma (a group DM is typed name by name).</summary>
        private static string Term(SearchScope s) => Fold((s.Name == "startdm" ? s.Query.Substring(s.Query.LastIndexOf(',') + 1) : s.Query).Trim().Trim(s.Name == "emoji" ? ':' : ' '));

        private void Suggest(SearchScope s)
        {
            if (s.Name == "compose" && _token.kind == '@' && KnownMembersChanged()) s.Pool = null;
            var q = Term(s);
            if (q.Length == 0 && !(s.Name == "compose" && _token.kind != ':')) { s.Show(new List<object>()); return; }   // "@" or "#" alone lists everyone
            var pool = s.Pool ?? (s.Pool = Candidates(s.Name).ToList());
            s.Show(pool.Select(c => (c.item, rank: Rank(q, c.names))).Where(x => x.rank >= 0).OrderBy(x => x.rank)   // stable: the source order within a rank
                       .Take(DiscordBridgePlugin.Consts.SuggestionsMax).Select(x => x.item).ToList());
        }

        /// <summary>0 = a name starts with the query, 1 = one of its words does, 2 = it holds it, -1 = no match. Names and query are folded.</summary>
        internal static int Rank(string q, IEnumerable<string> names)
        {
            var best = -1;
            foreach (var raw in names)
            {
                if (string.IsNullOrEmpty(raw)) continue;
                var n = Fold(raw); var at = n.IndexOf(q, StringComparison.Ordinal); if (at < 0) continue;
                var r = at == 0 ? 0 : n.Split(WordBreaks, StringSplitOptions.RemoveEmptyEntries).Any(w => w.StartsWith(q, StringComparison.Ordinal)) ? 1 : 2;
                if (best < 0 || r < best) best = r;
            }
            return best;
        }
        private static readonly char[] WordBreaks = { ' ', '_', '.', '-', '/', '#', '@' };

        /// <summary>Case- and diacritic-insensitive form: "Éva" and "eva" match.</summary>
        internal static string Fold(string s)
        {
            if (string.IsNullOrEmpty(s)) return "";
            var sb = new StringBuilder(s.Length);
            foreach (var c in s.Normalize(NormalizationForm.FormD)) if (CharUnicodeInfo.GetUnicodeCategory(c) != UnicodeCategory.NonSpacingMark) sb.Append(c);
            return sb.ToString().Normalize(NormalizationForm.FormC).ToLowerInvariant();
        }

        /// <summary>What a scope searches: the shown lists first, then this account's stored ones (and shared facts for channels), each item once.</summary>
        private IEnumerable<(object item, string[] names)> Candidates(string scope)
        {
            var seen = new HashSet<string>();
            IEnumerable<(object, string[])> Once<T>(IEnumerable<T> items, Func<T, string> key, Func<T, string[]> names) where T : class
            {
                foreach (var i in items) { if (i == null || !seen.Add(typeof(T).Name + ":" + (key(i) ?? ""))) continue; yield return (i, names(i)); }
            }
            IEnumerable<T> Stored<T>(string kind) where T : class => _cache == null || Data == null ? Enumerable.Empty<T>() : Cached<T>(Data, kind);
            IEnumerable<(object, string[])> Dm() => Once(Dms.Concat(Stored<DmInfo>("dms")), d => d.Id, d => new[] { d.Name, d.Username });
            IEnumerable<(object, string[])> Friend() => Once(Friends.Concat(Stored<FriendInfo>("friends")), f => f.Id, f => new[] { f.Name });
            IEnumerable<(object, string[])> Server() => Once(AllServers.Concat(Stored<ServerInfo>("servers")).Where(s => !s.IsFolder), s => s.Id, s => new[] { s.Name });
            IEnumerable<(object, string[])> Channel() => Once(Channels.Where(c => !c.IsCategory).Concat(StoredChannels()), c => c.Id, c => new[] { c.Name });
            IEnumerable<(object, string[])> Member() => Once(Members.Where(m => !m.IsCategory).Concat(OpenConversation == null ? Enumerable.Empty<MemberInfo>() : Stored<MemberInfo>("members/" + OpenConversation).Where(m => !m.IsCategory)),
                                                          m => m.Id ?? m.Name, m => new[] { m.Name, m.Username });
            IEnumerable<(object, string[])> Post() => Once(Posts, p => p.Id, p => new[] { p.Title });
            IEnumerable<(object, string[])> History() => Once(HistoryConversations.Count > 0 ? HistoryConversations : (IEnumerable<CacheStore.Conversation>)_cache?.Conversations(100) ?? Enumerable.Empty<CacheStore.Conversation>(), c => c.Id, c => new[] { c.Name });
            switch (scope)
            {
                case "dm": return Dm();
                case "friend": return Friend();
                case "server": return Server();
                case "channel": return Channel();
                case "member": return Member();
                case "post": return Post();
                case "history": return History();
                case "share": return Once(ShareSources, s => s.Id, s => new[] { s.Name });
                case "emoji": return Once(EmojiCatalog.Standard.Concat(_serverEmojis), e => e.Key, e => e.Names.ToArray());
                case "compose": return ComposeCandidates(Member);
                case "startdm": return Friend().Concat(Once(Dms.Where(d => !d.IsGroup), d => d.Id, d => new[] { d.Name, d.Username })).Concat(Member());
                case "all":   // a conversation the lists already hold is not repeated from history
                    var list = Dm().Concat(Server()).Concat(Channel()).Concat(Post()).Concat(Friend()).ToList();
                    var keys = new HashSet<string>(list.Select(x => x.Item1 is DmInfo d ? "@me/" + d.Id : x.Item1 is ChannelInfo c ? c.GuildId + "/" + c.Id : null).Where(k => k != null));
                    return list.Concat(History().Where(h => !keys.Contains(((CacheStore.Conversation)h.Item1).Id)));
                default: return Enumerable.Empty<(object, string[])>();
            }
        }

        /// <summary>Every stored channel and thread across servers (the open server's rendered ones come first, from Channels).</summary>
        private IEnumerable<ChannelInfo> StoredChannels() =>
            _cache == null ? Enumerable.Empty<ChannelInfo>()
            : _cache.Channels().Where(r => !string.IsNullOrEmpty(r.Guild) && !string.IsNullOrEmpty(r.Name) && r.Kind != "category")
                    .Select(r => new ChannelInfo { Id = r.Id, GuildId = r.Guild, Name = r.Name, Kind = r.Kind, ParentId = r.ParentId, IsVoice = r.Kind == "voice" || r.Kind == "stage" });

        /// <summary>
        /// A suggestion was chosen: StartDm puts the person's name in place of the name being typed; every other scope clears and runs the item's
        /// own verb (dm.open, guild.open, ch.open, post.open, friend.open, dm.start for a member, emoji.pick, history.open, voice.share).
        /// </summary>
        public void Pick(SearchScope s, object item)
        {
            var cmd = Picked(s, item);
            if (cmd != null) { var _ = RunAsync(cmd); }
        }
        private string Picked(SearchScope s, object item)
        {
            if (s == null || item == null) return null;
            if (s.Name == "compose") { InsertToken(item); return null; }
            if (s.Name == "startdm")
            {
                var name = item is MemberInfo m ? m.Username : item is FriendInfo f ? f.Name : (item as DmInfo)?.Name; if (string.IsNullOrEmpty(name)) return null;
                var cut = s.Query.LastIndexOf(','); s.Set((cut < 0 ? "" : s.Query.Substring(0, cut + 1) + " ") + name); N(nameof(StartDmName)); s.Pool = null; s.Show(new List<object>());
                return null;
            }
            s.Set(""); s.Pool = null; s.Show(new List<object>());
            switch (item)
            {
                case DmInfo d: return d.OpenCommand;
                case FriendInfo f: return f.OpenCommand;
                case ServerInfo sv: return sv.OpenCommand;
                case ChannelInfo c: return c.OpenCommand;
                case PostInfo p: return p.OpenCommand;
                case MemberInfo mb: return mb.OpenCommand;
                case EmojiInfo e: return e.PickCommand;
                case CacheStore.Conversation cv: return cv.OpenCommand;
                case ShareSource ss: return ss.OpenCommand;
                default: return null;
            }
        }

        /// <summary>
        /// DSL: find.&lt;scope&gt;:&lt;text&gt; types into a scope (no wait) and reports the count; find.&lt;scope&gt;.pick[:n] picks suggestion n (0 = the best)
        /// and returns the verb it runs (null: nothing more to do).
        /// </summary>
        private string FindVerb(string verb, string arg)
        {
            var parts = verb.Split('.'); var name = parts.Length > 1 ? parts[1] : "";
            var s = _scopes.ContainsKey(name) || new[] { "dm", "friend", "server", "channel", "member", "post", "history", "share", "emoji", "all", "startdm", "compose" }.Contains(name) ? Scope(name) : null;
            if (s == null) { Status = Refused("unknown search scope: " + name); return null; }
            if (parts.Length > 2 && parts[2] == "pick")
            {
                var n = int.TryParse(arg, out var k) ? k : 0;
                if (n < 0 || n >= s.Suggestions.Count) { Status = Refused(F("LOCDiscordBridge_Msg_Suggestions", s.Suggestions.Count)); return null; }
                return Picked(s, s.Suggestions[n]);
            }
            s.Query = arg; Typed();
            Status = F("LOCDiscordBridge_Msg_Suggestions", s.Suggestions.Count);
            return null;
        }
    }
}

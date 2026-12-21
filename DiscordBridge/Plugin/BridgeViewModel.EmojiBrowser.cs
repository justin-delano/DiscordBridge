using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using System.Threading.Tasks;

namespace DiscordBridge
{
    public partial class BridgeViewModel
    {
        /// <summary>The browser's sections: Favorites and Frequently Used (while Discord stored any), the standard categories, then one per server whose emojis are known (the picker names them).</summary>
        public ObservableCollection<EmojiCategory> EmojiCategories { get; } = new ObservableCollection<EmojiCategory>();
        /// <summary>The emojis shown: the chosen section, or every emoji whose shortcode holds `EmojiSearch` while it is set.</summary>
        public BulkCollection<EmojiInfo> EmojiBrowser { get; } = new BulkCollection<EmojiInfo>();
        private List<EmojiInfo> _serverEmojis = new List<EmojiInfo>();
        private bool _nitro;
        private DateTime _serverEmojisAt = DateTime.MinValue;   // the last live read

        private string _emojiSearch = "";
        public string EmojiSearch { get { return _emojiSearch; } set { _emojiSearch = value ?? ""; N(); AfterTyping(nameof(EmojiSearch), FilterEmojis, now: _emojiSearch.Length == 0); } }
        private string _emojiCategory;
        /// <summary>The section shown (a category key or "server:&lt;name&gt;"); the first standard category until one is chosen.</summary>
        public string EmojiCategory { get { return _emojiCategory; } set { _emojiCategory = value; N(); FilterEmojis(); } }
        /// <summary>The grid's heading: the shown section's name, empty while a search shows matches from every section.</summary>
        public string EmojiSection => _emojiSearch.Trim().Trim(':').Length > 0 ? "" : EmojiCategories.FirstOrDefault(c => c.Key == _emojiCategory)?.Name ?? "";

        /// <summary>
        /// emojis.list (whenever the browser is shown): the shipped catalog and the stored server emojis at once, then the web session's picker
        /// (when it is usable for this account) replaces the server part and the store — at most every `Consts.ServerEmojisMinutes` (0.6 s, but it
        /// opens Discord's picker in the hidden page).
        /// </summary>
        private async Task ListEmojisAsync(Func<Caps, Task<bool>> can, Func<IDiscordBackend> backend)
        {
            if (_serverEmojis.Count == 0 && _cache != null)
            {   // this account's last read (either tier), else what the emojis table knows with a server
                _serverEmojis = Cached<EmojiInfo>(Data, "emojis");
                if (_serverEmojis.Count == 0)
                    _serverEmojis = (await Task.Run(() => _cache.ServerEmojis())).Select(r => new EmojiInfo
                    { Id = r.Id, Name = r.Name, Names = new List<string> { r.Name }, Animated = r.Animated, Server = r.Server, Category = "server:" + r.Server }).ToList();
                await Task.Run(() => Identify(_serverEmojis));
            }
            ShowEmojis();
            if (DateTime.UtcNow - _serverEmojisAt < TimeSpan.FromMinutes(DiscordBridgePlugin.Consts.ServerEmojisMinutes) || !(Data.Has(Caps.ServerEmojis) || WebUsable && Mode != BackendMode.Desktop && !AccountsDiffer)) return;
            if (!await can(Caps.ServerEmojis)) return;
            // each pass shows what the read has so far over the stored list (instances kept by key: the grid keeps its cells); only the end is stored
            var stored = _serverEmojis; var shown = new Dictionary<string, EmojiInfo>(); var done = false; var passes = 0;
            var found = new UiProgress<List<EmojiInfo>>(part =>
            {
                if (done) return;   // a report posted to the UI thread can arrive after the read's own end
                passes++;
                foreach (var e in part)
                {   // by server and name: the app's read finds a cell's id after its name
                    if (shown.TryGetValue(Slot(e), out var had) && had.Id == e.Id) continue;
                    e.ImageUrl = e.Id == null ? null : Emoji.CustomUrl(e.Id, e.Animated); shown[Slot(e)] = e;
                }
                _serverEmojis = shown.Values.Concat(stored.Where(e => !shown.ContainsKey(Slot(e)))).ToList();
                _nitro = _nitro || part.Any(e => e.Usable);
                ShowEmojis();
            });
            var live = await backend().ServerEmojisAsync(found); done = true;
            Logger.Info($"[emoji] live read shown in {passes} passes before its end ({shown.Count} emojis)");
            if (live == null || live.Count == 0 && _serverEmojis.Count > 0) return;   // an empty read keeps what is stored
            _serverEmojisAt = DateTime.UtcNow;
            // only the status route sets Usable: a server emoji usable in a status = Nitro; without it a server's emojis work on that server only
            _nitro = _nitro || live.Any(e => e.Usable);
            live = live.Select(e => shown.TryGetValue(Slot(e), out var had) && had.Id == e.Id ? had : e).ToList();
            await Task.Run(() => Identify(live));
            // a read can be partial (the app's picker reads the screens it reached): servers it did not see keep their stored emojis
            var seen = new HashSet<string>(live.Select(e => e.Server));
            live = live.Concat(stored.Where(e => !seen.Contains(e.Server))).ToList();
            _serverEmojis = live;
            var b = backend();
            if (_cache != null)
            {
                Write(() => _cache.PutEmojis(live.Where(e => e.Id != null).Select(e => new CacheStore.EmojiRow { Id = e.Id, Name = e.Name, Animated = e.Animated, Server = e.Server })));
                Save(b, "emojis", live, e => e.Key);
                await _writes; EmojisKnown();   // stored: a :name: shown as text so far resolves now
            }
            ShowEmojis();
        }

        private static string Slot(EmojiInfo e) => e.Server + "/" + e.Name;

        private void ShowEmojis()
        {
            MarkFavoriteEmojis();
            var keep = EmojiCategory;
            // icons as Discord's rail: a standard section's first emoji, a server's icon (its name's initial when none is known)
            var want = PersonalEmojiCategories().Concat(EmojiCatalog.Categories
                .Select(c => new EmojiCategory { Key = c, Name = L("LOCDiscordBridge_EmojiCategory_" + c), IconUrl = EmojiCatalog.Standard.FirstOrDefault(e => e.Category == c)?.ImageUrl })
                .Concat(_serverEmojis.Select(e => e.Server).Distinct().OrderBy(n => n, StringComparer.CurrentCultureIgnoreCase)
                    .Select(s => new EmojiCategory { Key = "server:" + s, Name = s, IsServer = true, IconUrl = AllServers.FirstOrDefault(g => !g.IsFolder && g.Name == s)?.IconUrl })))
                .ToList();
            // in place: a section that stays keeps its row (the rail is not rebuilt per pass of a read)
            for (var i = EmojiCategories.Count - 1; i >= 0; i--) if (!want.Any(w => w.Key == EmojiCategories[i].Key)) EmojiCategories.RemoveAt(i);
            for (var i = 0; i < want.Count; i++)
            {
                var j = -1; for (var x = i; x < EmojiCategories.Count; x++) if (EmojiCategories[x].Key == want[i].Key) { j = x; break; }
                if (j < 0) { EmojiCategories.Insert(i, want[i]); continue; }
                if (j != i) EmojiCategories.Move(j, i);
                var had = EmojiCategories[i];
                if (had.Name != want[i].Name || had.IconUrl != want[i].IconUrl) EmojiCategories[i] = want[i];
            }
            _emojiCategory = EmojiCategories.Any(c => c.Key == keep) ? keep : EmojiCategories.FirstOrDefault()?.Key; N(nameof(EmojiCategory));
            FilterEmojis();
        }

        /// <summary>The shown emojis for the section or the search; a server's own are usable with Nitro or on that server (re-run when the open server changes).</summary>
        private void FilterEmojis()
        {
            EmojiUsability(); N(nameof(EmojiSection));
            foreach (var c in EmojiCategories) c.IsOpen = c.Key == _emojiCategory;
            var q = _emojiSearch.Trim().Trim(':');
            var all = EmojiCatalog.Standard.Concat(_serverEmojis);
            var shown = q.Length > 0
                ? all.Where(e => e.Names.Any(n => n.IndexOf(q, StringComparison.OrdinalIgnoreCase) >= 0))
                     .OrderBy(e => e.Names.Any(n => n.StartsWith(q, StringComparison.OrdinalIgnoreCase)) ? 0 : 1).Take(300)
                : PersonalEmojis(_emojiCategory) ?? all.Where(e => e.Category == _emojiCategory);
            var sw = System.Diagnostics.Stopwatch.StartNew();
            var list = shown.ToList(); var kept = EmojiBrowser.Show(list);
            if (q.Length > 0 && System.Windows.Application.Current?.Dispatcher is System.Windows.Threading.Dispatcher d)   // drawn = the dispatcher idle again
                d.BeginInvoke(new Action(() => Logger.Info($"[perf] emoji search '{q}': {list.Count} shown, {kept} kept, {sw.ElapsedMilliseconds} ms to drawn")), System.Windows.Threading.DispatcherPriority.ContextIdle);
        }

        /// <summary>
        /// Ids and images for a read without ids: the emojis table's one row of that name filed under that server by a picker (`EmojiByName`;
        /// a row seen only in a message names no server and is never taken); else no image (the template shows the :name:).
        /// </summary>
        private void Identify(List<EmojiInfo> list)
        {
            foreach (var e in list)
            {
                if (e.Id == null && _cache != null) { var row = _cache.EmojiByName(e.Name, e.Server); if (row != null) { e.Id = row.Id; e.Animated = row.Animated; } }
                e.ImageUrl = e.Id == null ? null : Emoji.CustomUrl(e.Id, e.Animated);
            }
        }

        /// <summary>Usability follows the open server (called whenever what is open changes; the shown rows update in place).</summary>
        private void EmojiUsability() { var here = OpenServer?.Name ?? (ServerHere() is string g ? ServerName(g) : null); foreach (var e in _serverEmojis) e.Usable = _nitro || e.Server == here; }

        /// <summary>emoji.pick: the picked emoji; null when unknown or a server emoji not usable here (Status says which).</summary>
        private EmojiInfo PickEmoji(string key)
        {
            var e = EmojiCatalog.Standard.FirstOrDefault(x => x.Char == key) ?? _serverEmojis.FirstOrDefault(x => x.Key == key);
            if (e == null) { Status = Failed(F("LOCDiscordBridge_Msg_EmojiUnknown", key)); return null; }
            if (!e.Usable) { Status = Refused(F("LOCDiscordBridge_Msg_EmojiNotUsable", e.Shortcode, e.Server)); return null; }
            return e;
        }

        /// <summary>The message's own pill for `emoji` (a shortcode, a character, with or without FE0F): a pick toggles an existing reaction.</summary>
        private string PillFor(string messageId, string emoji)
        {
            var m = _shown.All.FirstOrDefault(x => x.Id == messageId); if (m == null) return emoji;
            var ch = EmojiCatalog.ByName(emoji)?.Char;
            return m.Reactions.FirstOrDefault(r => Emoji.Same(r.Emoji, emoji) || ch != null && Emoji.Same(r.Emoji, ch))?.Emoji ?? emoji;
        }
    }

    /// <summary>Reports run on the creating thread's dispatcher: at once when reported there, else queued (the app's read runs on its worker).</summary>
    internal sealed class UiProgress<T> : IProgress<T>
    {
        private readonly System.Windows.Threading.Dispatcher _ui = System.Windows.Threading.Dispatcher.CurrentDispatcher;
        private readonly Action<T> _on;
        public UiProgress(Action<T> on) { _on = on; }
        public void Report(T value) { if (_ui.CheckAccess()) _on(value); else _ui.BeginInvoke(new Action(() => _on(value))); }
    }

    /// <summary>An ObservableCollection whose contents can be replaced with one Reset (a list that is not virtualized re-laid out per Add).</summary>
    public sealed class BulkCollection<T> : ObservableCollection<T> where T : class
    {
        /// <summary>
        /// Shows `items`: mostly the same instances (a search narrowed or widened by a letter) → only the changes, so the cells that stay keep their
        /// containers (the grid is not virtualized: a Reset rebuilt every cell per keystroke); mostly different → one Reset. Returns the cells kept.
        /// </summary>
        public int Show(IList<T> items)
        {
            var want = new HashSet<T>(items);
            var kept = Items.Count(want.Contains);
            if (kept * 2 < Math.Max(Count, items.Count)) { ReplaceAll(items); return 0; }
            for (var i = Count - 1; i >= 0; i--) if (!want.Contains(this[i])) RemoveAt(i);
            for (var i = 0; i < items.Count; i++)
            {
                if (i < Count && ReferenceEquals(this[i], items[i])) continue;
                var j = -1; for (var x = i + 1; x < Count; x++) if (ReferenceEquals(this[x], items[i])) { j = x; break; }
                if (j > i) Move(j, i); else Insert(i, items[i]);
            }
            return kept;
        }

        public void ReplaceAll(IEnumerable<T> items)
        {
            Items.Clear(); foreach (var i in items) Items.Add(i);
            OnPropertyChanged(new System.ComponentModel.PropertyChangedEventArgs("Count"));
            OnPropertyChanged(new System.ComponentModel.PropertyChangedEventArgs("Item[]"));
            OnCollectionChanged(new System.Collections.Specialized.NotifyCollectionChangedEventArgs(System.Collections.Specialized.NotifyCollectionChangedAction.Reset));
        }
    }
}

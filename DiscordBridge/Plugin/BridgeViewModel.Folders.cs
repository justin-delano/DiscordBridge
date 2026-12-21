using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;

namespace DiscordBridge
{
    /// <summary>
    /// Server folders carry one state, Discord's, like channel groups: `folder.toggle` presses the folder in Discord and paints the result at
    /// once; a toggle made in Discord reaches the list through the poll (folder rows' `collapsed`). `Servers` is the column as Discord shows it
    /// (a folder row, its servers while open); a closed folder's servers are tucked here — named from the rows last seen, the stored list or the
    /// cache's id ↔ name pairs — so lookups, search and the stored list still know them.
    /// </summary>
    public sealed partial class BridgeViewModel
    {
        /// <summary>Each closed folder's servers in Discord's order (folder id → rows).</summary>
        private readonly Dictionary<string, List<ServerInfo>> _tuckedServers = new Dictionary<string, List<ServerInfo>>();
        /// <summary>Folders toggled here: polls still reading the old state are ignored until the time given.</summary>
        private readonly Dictionary<string, Tuple<bool, DateTime>> _folderHold = new Dictionary<string, Tuple<bool, DateTime>>();
        private static readonly TimeSpan FolderHoldTime = TimeSpan.FromSeconds(3);

        /// <summary>Every known server: shown, then tucked in closed folders. Folder rows included (`IsFolder`).</summary>
        internal IEnumerable<ServerInfo> AllServers => Servers.Concat(_tuckedServers.Values.SelectMany(t => t));
        /// <summary>A server (or folder row) by id, shown or tucked.</summary>
        internal ServerInfo KnownServer(string id) => id == null ? null : AllServers.FirstOrDefault(s => s.Id == id);
        /// <summary>The column in full order (each closed folder's servers after it): what is stored.</summary>
        private List<ServerInfo> ColumnOrder() =>
            Servers.SelectMany(s => s.IsFolder && !s.Expanded && _tuckedServers.TryGetValue(s.FolderId, out var t) ? new[] { s }.Concat(t) : new[] { s }).ToList();

        /// <summary>
        /// A server read (live or stored) shown as Discord's column: a closed folder's servers tucked (rows the read has, else known by id), an
        /// open folder's servers marked; folder rows get Discord's default name (their servers' names) and the mini grid.
        /// </summary>
        private void SetServers(IList<ServerInfo> read, IDiscordBackend b)
        {
            var named = new Lazy<Dictionary<string, ServerInfo>>(() => Named(read, b));
            // Discord Desktop shows no server icon in UIA: a read row without one keeps the icon already known (stored list, web session, cache)
            foreach (var s in read.Where(s => !s.IsFolder && string.IsNullOrEmpty(s.IconUrl) && s.Id != null))
                if (named.Value.TryGetValue(s.Id, out var k) && !string.IsNullOrEmpty(k.IconUrl)) s.IconUrl = k.IconUrl;
            var shown = new List<ServerInfo>();
            var folders = read.Where(s => s.IsFolder && s.FolderId != null).GroupBy(s => s.FolderId).ToDictionary(g => g.Key, g => g.First());
            foreach (var s in read)
            {
                if (!s.IsFolder && s.FolderId != null && folders.TryGetValue(s.FolderId, out var f) && !f.Expanded) continue;   // a stored list: its closed folders' servers
                shown.Add(s);
                if (!s.IsFolder || s.FolderId == null) continue;
                // a read without the folder's servers (Local Storage unread or unaligned) keeps the ones known: emptied, they vanished from the
                // rail, the folder drew no icons and the open server among them lost its name
                if (s.GuildIds.Count == 0) s.GuildIds = KnownFolderGuilds(s.FolderId, b);
                var members = s.GuildIds.Select(id => read.FirstOrDefault(r => r.Id == id && !r.IsFolder) ?? (named.Value.TryGetValue(id, out var k) ? Member(k, s.FolderId) : null)).Where(m => m != null).ToList();
                if (string.IsNullOrEmpty(s.Name)) s.Name = string.Join(", ", members.Select(m => m.Name));   // Discord's own default
                s.Preview = members.Take(4).ToList();
                if (s.Expanded) _tuckedServers.Remove(s.FolderId); else _tuckedServers[s.FolderId] = members;
            }
            foreach (var gone in _tuckedServers.Keys.Where(k => !folders.ContainsKey(k)).ToList()) _tuckedServers.Remove(gone);
            Sync(Servers, shown, s => s.Id);
            MarkFolderEnds();
        }
        /// <summary>Servers by id with a name: the shown/tucked rows, the stored list, then the cache's confirmed pairs.</summary>
        private Dictionary<string, ServerInfo> Named(IList<ServerInfo> read, IDiscordBackend b)
        {
            var all = new Dictionary<string, ServerInfo>();
            void Add(ServerInfo s)
            {
                if (s == null || s.IsFolder || s.Id == null || string.IsNullOrEmpty(s.Name)) return;
                if (!all.TryGetValue(s.Id, out var had)) all[s.Id] = s;
                else if (string.IsNullOrEmpty(had.IconUrl) && !string.IsNullOrEmpty(s.IconUrl)) had.IconUrl = s.IconUrl;   // the first row wins, a later one lends its icon
            }
            foreach (var s in read) Add(s);
            foreach (var s in AllServers) Add(s);
            foreach (var s in Cached<ServerInfo>(b, "servers")) Add(s);
            try { foreach (var r in _cache?.Servers() ?? new List<CacheStore.ServerRow>()) Add(new ServerInfo { Id = r.Id, Name = r.Name, IconUrl = r.Icon ?? "" }); }
            catch (Exception ex) { Logger.Debug("[bridge] folders: stored servers: " + ex.Message); }
            return all;
        }
        /// <summary>The servers last known in `folder`: its shown row, its tucked servers, then the stored list's folder row.</summary>
        private List<string> KnownFolderGuilds(string folder, IDiscordBackend b)
        {
            var row = Servers.FirstOrDefault(s => s.IsFolder && s.FolderId == folder && s.GuildIds.Count > 0);
            if (row != null) return row.GuildIds.ToList();
            if (_tuckedServers.TryGetValue(folder, out var t) && t.Count > 0) return t.Select(s => s.Id).ToList();
            return Cached<ServerInfo>(b, "servers").FirstOrDefault(s => s.IsFolder && s.FolderId == folder)?.GuildIds?.ToList() ?? new List<string>();
        }
        /// <summary>A known server as a member of `folder` (the same instance when it already is one).</summary>
        private static ServerInfo Member(ServerInfo s, string folder) =>
            s.FolderId == folder ? s : new ServerInfo { Id = s.Id, Name = s.Name, Label = s.Label, IconUrl = s.IconUrl, Unread = s.Unread, Mentions = s.Mentions, Muted = s.Muted, FolderId = folder };
        /// <summary>The last shown server of each open folder (a theme's rounded backdrop end).</summary>
        private void MarkFolderEnds()
        {
            for (var i = 0; i < Servers.Count; i++)
            {
                var s = Servers[i];
                s.LastInFolder = s.InFolder && (i + 1 == Servers.Count || Servers[i + 1].FolderId != s.FolderId || Servers[i + 1].IsFolder);
            }
        }

        private void ForgetFolders() { _tuckedServers.Clear(); _folderHold.Clear(); }

        /// <summary>folder.toggle:&lt;folder id&gt; — Discord's folder pressed, the result painted at once (a refusal paints it back).</summary>
        private async Task ToggleFolderAsync(IDiscordBackend b, string folderId)
        {
            var f = Servers.FirstOrDefault(s => s.IsFolder && s.FolderId == folderId);
            if (f == null) { Status = NotFound("Folder", folderId); return; }
            var expand = !f.Expanded;
            ShowFolder(f, expand); _folderHold[folderId] = Tuple.Create(expand, DateTime.UtcNow + FolderHoldTime);
            if (!await b.ToggleFolderAsync(folderId)) { _folderHold.Remove(folderId); ShowFolder(f, !expand); Status = NotFound("Folder", folderId); return; }
            _steps?.Mark("toggle");
            Save(b, "servers", ColumnOrder(), s => s.Id);
        }

        /// <summary>Paints a folder open (its tucked servers after it) or closed (its shown servers tucked).</summary>
        private void ShowFolder(ServerInfo f, bool expand)
        {
            var i = Servers.IndexOf(f); f.Expanded = expand; if (i < 0) return;
            if (expand)
            {
                if (_tuckedServers.TryGetValue(f.FolderId, out var t))
                {   // a read that landed between the toggle and this paint may show them already
                    var k = 0; foreach (var s in t.Where(x => !Servers.Any(y => y.Id == x.Id))) Servers.Insert(i + 1 + k++, s);
                    _tuckedServers.Remove(f.FolderId);
                }
            }
            else
            {
                // tucked before they leave `Servers`: each removal re-reads OpenServer (Where), and the open server, in neither list for that moment,
                // read as none — the header lost its name and controls with the server still open in Discord
                var t = Servers.Skip(i + 1).TakeWhile(s => !s.IsFolder && s.FolderId == f.FolderId).ToList();
                if (t.Count > 0 || !_tuckedServers.ContainsKey(f.FolderId)) _tuckedServers[f.FolderId] = t;
                foreach (var s in t) Servers.Remove(s);
            }
            MarkFolderEnds();
        }

        /// <summary>The poll read a folder in another state than the list shows: toggled in Discord (unless one of ours still settles). Painted from what is known.</summary>
        private bool FolderMoved(ServerInfo known, UnreadRow polled)
        {
            if (!known.IsFolder || !(polled.Collapsed is bool collapsed)) return false;
            var now = !collapsed;
            if (_folderHold.TryGetValue(known.FolderId, out var hold))
            {
                if (now == hold.Item1 || DateTime.UtcNow > hold.Item2) _folderHold.Remove(known.FolderId);
                else return false;
            }
            if (known.Expanded == now) return false;
            Logger.Info("[bridge] folder toggled in Discord: " + known.FolderId);
            ShowFolder(known, now);
            return true;
        }

        // ---------- the column followed ----------
        internal const string ServersFollowCmd = "servers.follow";
        private string _columnSeen, _columnAsked, _columnRead;
        /// <summary>A live server read was applied for this account (a stored list alone is not: the poll reads the column until one is).</summary>
        private bool _serversLive;
        private Task _serversFollow;
        /// <summary>
        /// The poll walks Discord's whole server column for badges (both tiers); a column that no longer matches `Servers` (a server left, kicked
        /// from, joined or moved, a folder made or emptied, a desktop rename) asks one column read (`servers.follow`, background, any command cuts
        /// it). The same column twice in a row; read once per column that a read was applied for (a desktop column whose folder ids never align
        /// asks no read every poll), again after a cut, dropped or empty one (empty: throttled, Discord still booting).
        /// </summary>
        private void FollowColumn(IList<UnreadRow> polled)
        {
            if (polled.Count == 0 || Servers.Count == 0 || _folderHold.Count > 0) { _columnSeen = null; return; }
            var keys = polled.Select(p => !p.Id.StartsWith("name:") ? p.Id : Servers.FirstOrDefault(s => !s.IsFolder && s.Name == p.Id.Substring(5))?.Id ?? p.Id).ToList();
            if (keys.SequenceEqual(Servers.Select(s => s.Id))) { _columnSeen = _columnRead = null; return; }
            var sig = string.Join(",", keys);
            if (sig != _columnSeen) { _columnSeen = sig; return; }   // a column Discord is still rendering, or a toggle settling
            if (sig == _columnRead || _serversFollow?.IsCompleted == false || DateTime.UtcNow < _serversRetryAt) return;
            FollowServers(sig, $"server column changed in Discord ({Servers.Count} shown, {polled.Count} polled)");
        }
        private void FollowServers(string sig, string why)
        {
            _columnAsked = sig;
            Logger.Info($"[lists] {why}: read");
            ServersRetry = _serversFollow = RunAsync(ServersFollowCmd);
        }
        /// <summary>servers.follow: the column read alone (refresh without the DMs), stored.</summary>
        private async Task FollowServersAsync(IDiscordBackend b)
        {
            var asked = _columnAsked;
            if (!await ReadServersAsync(b)) { _serversRetryAt = DateTime.UtcNow.AddMilliseconds(DiscordBridgePlugin.Consts.EmptyServersRetryMs); return; }
            _columnRead = asked;
        }
        /// <summary>The column read live, shown and stored; false = nothing read (Discord not readable yet): what shows stays.</summary>
        private async Task<bool> ReadServersAsync(IDiscordBackend b)
        {
            var servers = await b.ServersAsync();
            if (servers.Count == 0) return false;
            SetServers(servers, b); Save(b, "servers", ColumnOrder(), s => s.Id); LearnServers(b);
            _serversLive = true;
            return true;
        }
        private void ForgetColumn() { _columnSeen = _columnAsked = _columnRead = null; _serversLive = false; }
    }
}

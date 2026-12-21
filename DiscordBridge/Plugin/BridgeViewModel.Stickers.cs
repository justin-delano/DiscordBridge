using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;

namespace DiscordBridge
{
    public sealed partial class BridgeViewModel
    {
        /// <summary>The stickers shown: Discord's Favorites and Frequently Used (copies, Pack = the section's name), then every known one in the picker's order (server packs, then Discord's), or those whose name or pack holds `StickerSearch`.</summary>
        public BulkCollection<StickerInfo> Stickers { get; } = new BulkCollection<StickerInfo>();
        private List<StickerInfo> _stickers = new List<StickerInfo>();
        private DateTime _stickersAt = DateTime.MinValue;   // the last live read
        private bool _stickerNitro;

        private string _stickerSearch = "";
        public string StickerSearch { get { return _stickerSearch; } set { _stickerSearch = value ?? ""; N(); AfterTyping(nameof(StickerSearch), FilterStickers, now: _stickerSearch.Length == 0); } }

        /// <summary>
        /// stickers.list (whenever the sticker list is shown): this account's last read, else Discord's packs from the HTTP caches, at once; then the
        /// tier's read (web: the message box's picker; desktop: the app's picker for server packs, Discord's packs from the caches) at most every
        /// `Consts.StickersMinutes`, merged by server (`MergeStickers`). An empty read keeps what is stored.
        /// </summary>
        private async Task ListStickersAsync(Func<Caps, Task<bool>> can, Func<IDiscordBackend> backend)
        {
            if (_stickers.Count == 0)
            {
                _stickers = Cached<StickerInfo>(Data, "stickers");
                if (_stickers.Count == 0) _stickers = await Task.Run(() => ChromiumCache.Shared.Stickers());
            }
            ShowStickers();
            if (DateTime.UtcNow - _stickersAt < TimeSpan.FromMinutes(DiscordBridgePlugin.Consts.StickersMinutes)) return;
            if (!await can(Caps.Stickers)) return;
            var b = backend(); var here = ServerHere();
            var live = await b.StickersAsync();
            if (live == null || live.Count == 0) return;
            _stickersAt = DateTime.UtcNow;
            // a server's sticker sendable outside that server = Nitro (the picker marks the rest `stickerUnsendable_`)
            _stickerNitro = _stickerNitro || live.Any(s => s.IsServer && s.Usable && s.ServerId != here);
            foreach (var s in live.Where(s => s.IsServer && string.IsNullOrEmpty(s.Pack))) s.Pack = ServerName(s.ServerId);
            _stickers = MergeStickers(_stickers, live);
            if (_cache != null) { var all = _stickers; Save(b, "stickers", all, s => s.Id); var c = _cache; Write(() => c.PutStickers(live)); }
            ShowStickers();
        }

        /// <summary>
        /// A read replaces the servers it lists (each pack whole) and Discord's packs when it holds any; the stored packs of servers it did not list
        /// stay (a picker lists what its context offers; the desktop tier reads none without a message box). Server packs first, then Discord's.
        /// </summary>
        internal static List<StickerInfo> MergeStickers(IEnumerable<StickerInfo> stored, IList<StickerInfo> live)
        {
            var servers = new HashSet<string>(live.Where(s => s.IsServer).Select(s => s.ServerId));
            var packs = live.Any(s => !s.IsServer);
            var ids = new HashSet<string>(live.Select(s => s.Id));
            var kept = stored.Where(s => (s.IsServer ? !servers.Contains(s.ServerId) : !packs) && ids.Add(s.Id)).ToList();
            return live.Where(s => s.IsServer).Concat(kept.Where(s => s.IsServer)).Concat(live.Where(s => !s.IsServer)).Concat(kept.Where(s => !s.IsServer)).ToList();
        }

        private string ServerName(string id) => KnownServer(id)?.Name ?? _cache?.Servers().FirstOrDefault(g => g.Id == id)?.Name;

        private void ShowStickers()
        {
            _stickerTop = PersonalStickers();
            var favs = new HashSet<string>(FavoriteStickerIds()); foreach (var s in _stickers.Concat(_stickerTop)) s.IsFavorite = favs.Contains(s.Id);
            StickerUsability(); FilterStickers();
        }

        private void FilterStickers()
        {
            var q = _stickerSearch.Trim();
            var shown = q.Length == 0 ? _stickerTop.Concat(_stickers).ToList()
                : _stickers.Where(s => (s.Name ?? "").IndexOf(q, StringComparison.CurrentCultureIgnoreCase) >= 0 || (s.Pack ?? "").IndexOf(q, StringComparison.CurrentCultureIgnoreCase) >= 0)
                           .OrderBy(s => (s.Name ?? "").StartsWith(q, StringComparison.CurrentCultureIgnoreCase) ? 0 : 1).ToList();
            Stickers.Show(shown);
        }

        /// <summary>Usability follows the open server (called whenever what is open changes; the shown cells update in place).</summary>
        private void StickerUsability() { var here = ServerHere(); foreach (var s in _stickers.Concat(_stickerTop)) s.Usable = !s.IsServer || _stickerNitro || s.ServerId == here; }

        /// <summary>The server a sticker or emoji is sent in: the open server, else the open conversation's (`&lt;g&gt;/&lt;c&gt;`; right after a mode flip to another
        /// account's session the server is not selected yet while the conversation is: a usable sticker was refused).</summary>
        private string ServerHere()
        {
            var g = OpenServer?.Id ?? OpenGuildId; if (!string.IsNullOrEmpty(g)) return g;
            var c = OpenConversation; var cut = c?.IndexOf('/') ?? -1;
            return cut > 0 && !c.StartsWith("@me/") ? c.Substring(0, cut) : null;
        }

        /// <summary>sticker.pick: the known sticker with exactly this id (the list, else the store's facts); null when unknown or not usable here (Status says which).</summary>
        private StickerInfo PickSticker(string id)
        {
            StickerUsability();   // against what is open now: a flag set before the open server's id was known (`name:` → snowflake) refused a usable sticker
            var s = _stickers.FirstOrDefault(x => x.Id == id);
            if (s == null && _cache != null) { s = _cache.Sticker(id); if (s != null) s.Usable = !s.IsServer || _stickerNitro || s.ServerId == ServerHere(); }
            if (s == null) { Status = NotFound("Sticker", id); return null; }
            if (!s.Usable) { Status = Refused(F("LOCDiscordBridge_Msg_StickerNotUsable", s.Name, s.Pack ?? ServerName(s.ServerId) ?? s.ServerId)); return null; }
            return s;
        }

        private async Task SendStickerAsync(Cmd cmd, Func<Caps, Task<bool>> can)
        {
            var s = PickSticker(cmd.Arg); if (s == null) return;
            if (!await can(Caps.Stickers)) return;
            var b = cmd.B();
            Status = Reply(await b.SendStickerAsync(s));
            if (Succeeded(Status)) ShowPanel("stickers", false);   // Discord's picker closes on a send
            await RefreshOpenMessagesAsync(b);
        }
    }
}

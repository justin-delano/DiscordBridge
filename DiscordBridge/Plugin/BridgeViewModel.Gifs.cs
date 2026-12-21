using System;
using System.Linq;
using System.Threading.Tasks;

namespace DiscordBridge
{
    public sealed partial class BridgeViewModel
    {
        /// <summary>The plugin's own GIF search (`GifSite`: Klipy's website off-screen, Tenor's as the fallback; tests a fake). Null: gifs.list answers `no-gif-site`.</summary>
        public IGifSite GifSite { get; set; }

        /// <summary>The GIFs of `GifSearch` (empty = the site's featured ones), in the site's order; scrolled to its end the list pages (gifs.more).</summary>
        public BulkCollection<GifInfo> Gifs { get; } = new BulkCollection<GifInfo>();
        private bool _gifsDone = true;
        public bool GifsDone { get => _gifsDone; private set { if (_gifsDone == value) return; _gifsDone = value; N(); } }
        private string _gifsFor, _gifsLoading, _gifsError;   // the query Gifs shows / the search being read / the last search's failure
        private bool _gifsStored, _gifsPaging;               // Gifs = the featured GIFs stored from an earlier run, not read yet in this one / a page is being read

        /// <summary>A GIF search is being read (the popout dims the GIFs shown; GifsNote while Gifs is empty). Pages do not count.</summary>
        public bool GifsLoading => _gifsLoading != null;
        /// <summary>What an empty GIF list says: loading, nothing found, or why the search failed; null while GIFs show.</summary>
        public string GifsNote => Gifs.Count > 0 ? null : _gifFavorites ? L("LOCDiscordBridge_Msg_GifsNoFavorites") : GifsLoading ? L("LOCDiscordBridge_Msg_GifsLoading")
            : _gifsError != null ? F("LOCDiscordBridge_Msg_GifsFailed", _gifsError) : _gifsFor != null ? L("LOCDiscordBridge_Msg_GifsNone") : null;
        private void SetGifsLoading(string q) { if (_gifsLoading == q) return; _gifsLoading = q; N(nameof(GifsLoading)); N(nameof(GifsNote)); }
        private void ShowGifs(System.Collections.Generic.IEnumerable<GifInfo> gifs) { Gifs.ReplaceAll(gifs); if (!_gifFavorites) MarkFavoriteGifs(); N(nameof(GifsNote)); }

        private string _gifSearch = "";
        public string GifSearch { get { return _gifSearch; } set { _gifSearch = value ?? ""; N(); AfterTyping(nameof(GifSearch), () => { var _ = RunAsync("gifs.list"); }, now: _gifSearch.Length == 0, ms: DiscordBridgePlugin.Consts.GifTypingSettleMs); } }

        /// <summary>The featured GIFs of the last live read, kept in the list store under this name (the GIF site's, no Discord account).</summary>
        private const string GifsAccount = "gifsite", GifsFeatured = "gifs/featured";

        /// <summary>
        /// gifs.list[:&lt;query&gt;] (the query becomes GifSearch; bare = GifSearch) | gifs.more. The site only, no Discord: never queued; a newer search
        /// makes an older one still reading drop its answer. The same query already shown is not read again. Featured with nothing shown: the
        /// stored ones at once, then the live read replaces them.
        /// </summary>
        private async Task<string> GifsAsync(string verb, string arg)
        {
            var site = GifSite;
            if (site == null) { Status = Unsupported(L("LOCDiscordBridge_Msg_NoGifSite")); return "no-gif-site"; }
            // a search shows the search; the query Favorites was chosen over is none (the list shown again runs its load, a typing pause ends after the tab press)
            if (_gifFavorites) { if (verb == "gifs.more" || (arg.Length > 0 ? arg : _gifSearch).Trim() == _gifsLeft) return "ok"; SetGifTab(false); _gifsFor = null; }
            if (verb == "gifs.more")
            {
                var shown = _gifsFor;
                if (GifsDone || shown == null || _gifsStored || _gifsLoading != null || _gifsPaging) return "ok";
                _gifsPaging = true;
                try
                {
                    var page = await site.MoreAsync();
                    if (page == null || _gifsFor != shown || _gifFavorites) return "superseded";
                    foreach (var g in page.Gifs) Gifs.Add(g);
                    MarkFavoriteGifs();
                    GifsDone = page.Done;
                }
                finally { _gifsPaging = false; }
                return "ok";
            }
            if (arg.Length > 0 && arg != _gifSearch) { _gifSearch = arg; N(nameof(GifSearch)); }
            var q = _gifSearch.Trim();
            if (q == _gifsFor && Gifs.Count > 0 && !_gifsStored || q == _gifsLoading) return "ok";
            if (q.Length == 0 && (_gifsFor != "" || Gifs.Count == 0)) PaintStoredGifs();
            SetGifsLoading(q); _gifsError = null;
            try
            {
                var page = await site.SearchAsync(q);
                if (page == null || _gifFavorites) return "superseded";   // the Favorites tab was chosen while it read
                _gifsStored = false;
                if (page.Error != null) { _gifsFor = null; _gifsError = page.Error; GifsDone = true; ShowGifs(Enumerable.Empty<GifInfo>()); Status = Failed(F("LOCDiscordBridge_Msg_GifsFailed", page.Error)); return page.Error; }
                _gifsFor = q; GifsDone = page.Done; ShowGifs(page.Gifs);
                if (q.Length == 0 && page.Gifs.Count > 0 && _cache != null) { var c = _cache; var keep = page.Gifs.ToList(); Write(() => c.PutList(GifsAccount, GifsFeatured, keep, g => g.Id)); }
                Status = F("LOCDiscordBridge_Msg_GifsCount", Gifs.Count);
                return "ok";
            }
            finally { if (_gifsLoading == q) SetGifsLoading(null); }
        }

        private void PaintStoredGifs()
        {
            System.Collections.Generic.List<GifInfo> stored;
            try { stored = _cache?.List<GifInfo>(GifsAccount, GifsFeatured); } catch (Exception ex) { Logger.Debug("[bridge] cached gifs: " + ex.Message); return; }
            if (stored == null || stored.Count == 0) return;
            _gifsFor = ""; _gifsStored = true; GifsDone = true; ShowGifs(stored);
        }

        /// <summary>
        /// gif.pick:&lt;id&gt; (a GIF of Gifs): its page link goes out alone, as Discord's own picker sends it (Discord shows the GIF); a reply in
        /// progress takes it as the reply. The draft stays. Sent → the GIF popout closes, as Discord's.
        /// </summary>
        private async Task SendGifAsync(Cmd cmd, Func<Caps, Task<bool>> can)
        {
            var g = Gifs.FirstOrDefault(x => x.Id == cmd.Arg);
            if (g == null) { Status = NotFound("Gif", cmd.Arg); return; }
            bool ok;
            if (Replying)
            {
                var quoted = _composeTarget; var ping = ReplyPing;
                var p = Showing(ShowSending(g.Page, quoted.Id), g); EndCompose();
                void Back() { if (!Composing) { SetCompose(ComposeKind.Reply, quoted); ReplyPing = ping; } }
                if (!await can(Caps.Reply)) { Sent(p, null); Back(); return; }
                Status = Reply(await SendingAsync(() => cmd.B().ReplyAsync(quoted.Id, g.Page, ping), p, Back)); ok = Succeeded(Status); Sent(p, Landed(ok));
                if (!ok) Back();
            }
            else
            {
                var p = Showing(ShowSending(g.Page, null), g);
                if (!await can(Caps.Send)) { Sent(p, null); return; }
                Status = Reply(await SendingAsync(() => cmd.B().SendAsync(g.Page), p, () => { })); ok = Succeeded(Status); Sent(p, Landed(ok));
            }
            if (!ok) return;
            ShowPanel("gifs", false);
            await RefreshOpenMessagesAsync(cmd.B());
        }

        /// <summary>The sending row draws the GIF (Discord shows it, not the link) and hands it to Discord's row when that one ends it (`MessagePager.SettlePending`).</summary>
        private static MessageInfo Showing(MessageInfo p, GifInfo g)
        {
            if (p != null) p.Embeds = new System.Collections.Generic.List<EmbedInfo> { new EmbedInfo { Url = g.Page, ImageUrl = g.Url, Gifv = true, Inline = true } };
            return p;
        }
    }
}

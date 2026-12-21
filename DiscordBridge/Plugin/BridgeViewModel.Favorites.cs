using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;

namespace DiscordBridge
{
    /// <summary>
    /// Discord's favorites and frequently used emojis, stickers and GIFs, as the data tier's account stored them (`Frecency`, via PresenceStore:
    /// Discord Desktop's Local Storage in Desktop/Auto, the web session's in Web mode; no UI touched). The emoji browser gets Favorites and
    /// Frequently Used sections first, the sticker list both packs on top, the GIF popout a Favorites tab. `*.favorite` / `*.unfavorite` press
    /// Discord's own control (FavoriteTarget); Discord stores the change 10–45 s later, so a toggle that succeeded is held over the store until
    /// it agrees (`FavoriteHoldSeconds` at most).
    /// </summary>
    public sealed partial class BridgeViewModel
    {
        private Frecency _frecency;
        private const string FavoritesKey = "favorites", FrequentKey = "recent";
        private const int FrequentShown = 40;   // Discord's Frequently Used shows a few rows, not the whole stored map (100)

        /// <summary>What Discord stored changed (UI thread): every list that shows it follows.</summary>
        internal void ApplyFrecency(Frecency f)
        {
            _frecency = f;
            foreach (var k in _favHold.Where(h => h.Value.until < DateTime.UtcNow || StoreHas(h.Key) == h.Value.on).Select(h => h.Key).ToList()) _favHold.Remove(k);   // the store agrees (or the hold ran out)
            ShowFavorites();
        }
        private void ShowFavorites() { ShowEmojis(); ShowStickers(); if (GifTabFavorites) ShowFavoriteGifs(); else MarkFavoriteGifs(); }

        // ---------- toggles held until Discord's store has them ----------
        private const int FavoriteHoldSeconds = 120;
        private readonly Dictionary<string, (bool on, DateTime until, Frecency.Gif gif)> _favHold = new Dictionary<string, (bool, DateTime, Frecency.Gif)>();
        private bool StoreHas(string holdKey)
        {
            var f = _frecency; if (f == null) return false;
            var kind = holdKey.Substring(0, holdKey.IndexOf(':')); var key = holdKey.Substring(kind.Length + 1);
            return kind == "emoji" ? f.FavoriteEmojis.Contains(key) : kind == "sticker" ? f.FavoriteStickers.Contains(key) : f.FavoriteGifs.Any(g => g.Url == key);
        }
        /// <summary>The stored keys of one kind with the held toggles laid over them (a new favorite at the end, as Discord adds it).</summary>
        private List<string> Held(string kind, IEnumerable<string> stored)
        {
            var list = stored.ToList(); var p = kind + ":";
            foreach (var h in _favHold.Where(h => h.Key.StartsWith(p)))
            { var key = h.Key.Substring(p.Length); if (h.Value.on) { if (!list.Contains(key)) list.Add(key); } else list.Remove(key); }
            return list;
        }
        private List<string> FavoriteEmojiKeys() => Held("emoji", _frecency?.FavoriteEmojis ?? new List<string>());
        private List<string> FavoriteStickerIds() => Held("sticker", _frecency?.FavoriteStickers ?? new List<string>());
        private List<Frecency.Gif> FavoriteGifEntries()
        {
            var stored = _frecency?.FavoriteGifs ?? new List<Frecency.Gif>();
            var keep = Held("gif", stored.Select(g => g.Url));
            return keep.Select(u => stored.FirstOrDefault(g => g.Url == u) ?? (_favHold.TryGetValue("gif:" + u, out var h) ? h.gif : null)).Where(g => g != null).ToList();
        }
        private static string EmojiStoreKey(EmojiInfo e) => e.Id ?? e.Name;   // Discord stores a standard emoji's first shortcode, a server emoji's id

        // ---------- emojis ----------
        /// <summary>A stored emoji key: a standard emoji's shortcode, or a server emoji's id among the known server emojis (one the plugin cannot send is left out).</summary>
        private EmojiInfo EmojiOfKey(string key)
        {
            if (string.IsNullOrEmpty(key)) return null;
            if (key.All(char.IsDigit)) return _serverEmojis.FirstOrDefault(e => e.Id == key);
            return EmojiCatalog.ByName(key);
        }
        private List<EmojiInfo> FavoriteEmojis() => FavoriteEmojiKeys().Select(EmojiOfKey).Where(e => e != null).Distinct().ToList();
        /// <summary>Every emoji instance the browser shows takes its star (standard and server ones; the sections share instances).</summary>
        private void MarkFavoriteEmojis()
        {
            var keys = new HashSet<string>(FavoriteEmojiKeys());
            foreach (var e in EmojiCatalog.Standard.Concat(_serverEmojis)) e.IsFavorite = keys.Contains(EmojiStoreKey(e));
        }
        private List<EmojiInfo> FrequentEmojis() => (_frecency?.FrequentEmojis ?? new List<string>()).Select(EmojiOfKey).Where(e => e != null).Distinct().Take(FrequentShown).ToList();

        /// <summary>The two sections before the standard ones, each only while it holds an emoji (Discord shows Favorites only once one is set).</summary>
        private IEnumerable<EmojiCategory> PersonalEmojiCategories()
        {
            if (FavoriteEmojis().Count > 0) yield return new EmojiCategory { Key = FavoritesKey, Name = L("LOCDiscordBridge_EmojiCategory_favorites"), IconUrl = Emoji.ImageOf("⭐", null) };
            if (FrequentEmojis().Count > 0) yield return new EmojiCategory { Key = FrequentKey, Name = L("LOCDiscordBridge_EmojiCategory_recent"), IconUrl = Emoji.ImageOf("\U0001F552", null) };
        }

        /// <summary>The emojis of a personal section, null for any other key.</summary>
        private List<EmojiInfo> PersonalEmojis(string key) => key == FavoritesKey ? FavoriteEmojis() : key == FrequentKey ? FrequentEmojis() : null;

        // ---------- stickers ----------
        private List<StickerInfo> _stickerTop = new List<StickerInfo>();   // the copies shown above the packs (their Pack = the section's name)

        /// <summary>Favorites, then Frequently Used (without the favorites), as copies whose Pack names the section; stickers the plugin does not know are left out.</summary>
        private List<StickerInfo> PersonalStickers()
        {
            var f = _frecency ?? new Frecency();
            var known = _stickers.GroupBy(s => s.Id).ToDictionary(g => g.Key, g => g.First());
            StickerInfo Of(string id, string pack)
            {
                if (!known.TryGetValue(id, out var s) && _cache != null) known[id] = s = _cache.Sticker(id);
                if (s == null) return null;
                var c = Newtonsoft.Json.JsonConvert.DeserializeObject<StickerInfo>(Newtonsoft.Json.JsonConvert.SerializeObject(s));
                c.Pack = pack; return c;
            }
            var favs = FavoriteStickerIds().Distinct().Select(id => Of(id, L("LOCDiscordBridge_StickerSection_favorites"))).Where(s => s != null).ToList();
            var taken = new HashSet<string>(favs.Select(s => s.Id));
            var freq = f.FrequentStickers.Where(id => !taken.Contains(id)).Select(id => Of(id, L("LOCDiscordBridge_StickerSection_recent"))).Where(s => s != null).Take(FrequentShown);
            return favs.Concat(freq).ToList();
        }

        // ---------- GIFs ----------
        private bool _gifFavorites; private string _gifsLeft;   // the search box's query when Favorites was chosen
        /// <summary>The GIF popout shows your favorite GIFs (Discord's Favorites) rather than the search.</summary>
        public bool GifTabFavorites => _gifFavorites;
        public bool GifTabSearch => !_gifFavorites;

        /// <summary>gifs.tab:&lt;search|favorites&gt; — our state: which of the two the GIF list shows. Back to the search reads it again (the site answers a repeat at once).</summary>
        private void GifTab(string tab)
        {
            var fav = tab == "favorites"; if (fav == _gifFavorites) return;
            SetGifTab(fav);
            if (fav) { _gifsLeft = _gifSearch.Trim(); ShowFavoriteGifs(); }
            else { _gifsFor = null; var _ = RunAsync("gifs.list"); }
        }
        private void SetGifTab(bool favorites) { _gifFavorites = favorites; N(nameof(GifTabFavorites)); N(nameof(GifTabSearch)); N(nameof(GifsNote)); }

        private void ShowFavoriteGifs() { GifsDone = true; var list = FavoriteGifs(); ShowGifs(list); var _ = FillFavoritePicturesAsync(list); }

        /// <summary>Pictures found for favorites stored without one (Tenor's old video links), by page, for this run.</summary>
        private readonly Dictionary<string, string> _favoritePictures = new Dictionary<string, string>();
        /// <summary>A favorite without a picture whose page is Tenor's: the page's own GIF (GifSite), as Discord shows that favorite (it plays the stored video).</summary>
        private async Task FillFavoritePicturesAsync(List<GifInfo> shown)
        {
            var site = GifSite; if (site == null) return;
            foreach (var g in shown.Where(x => string.IsNullOrEmpty(x.Url) && x.Page != null && x.Page.StartsWith("https://tenor.com/view/")))
            {
                if (!_favoritePictures.TryGetValue(g.Page, out var pic)) _favoritePictures[g.Page] = pic = await site.PictureAsync(g.Page);
                if (pic != null) g.Url = pic;
            }
        }

        /// <summary>Discord's favorites in its order; a pick sends the stored link, as Discord's picker does. Without a picture (an old Tenor video link) the cell shows the placeholder.</summary>
        internal List<GifInfo> FavoriteGifs() => FavoriteGifEntries().OrderByDescending(g => g.Order).Select(g => new GifInfo   // newest first, as Discord's Favorites view
        {
            Id = GifId(g.Url), Page = g.Url, Url = FavoritePicture(g), Width = g.Width, Height = g.Height, IsFavorite = true,
        }).GroupBy(g => g.Id).Select(x => x.First()).ToList();
        /// <summary>
        /// A favorite's picture: found before for its page, else `Frecency.Picture`; an attachment link (an old one has no signature: Discord's proxy
        /// answers 404) gives way to the same file Discord fetched since with a valid one (`ChromiumCache.CachedUrl`).
        /// </summary>
        private string FavoritePicture(Frecency.Gif g)
        {
            if (g.Url != null && _favoritePictures.TryGetValue(g.Url, out var found) && found != null) return found;
            return ChromiumCache.Shared.CachedUrl(g.Url) ?? Frecency.Picture(g);
        }
        private void MarkFavoriteGifs() { var urls = new HashSet<string>(FavoriteGifEntries().Select(g => g.Url)); foreach (var g in Gifs) g.IsFavorite = urls.Contains(g.Page); }

        /// <summary>A Tenor page's own id (`…-gif-&lt;id&gt;`) or a Klipy page's slug (as the search's GIFs), else a stable hash of the link.</summary>
        internal static string GifId(string url)
        {
            var m = System.Text.RegularExpressions.Regex.Match(url ?? "", @"^https://tenor\.com/view/.*-(\d+)$");
            if (m.Success) return m.Groups[1].Value;
            var k = System.Text.RegularExpressions.Regex.Match(url ?? "", @"^https://klipy\.com/gifs/([A-Za-z0-9_-]+)$");
            if (k.Success) return k.Groups[1].Value;   // Klipy's slug, as the search's GIFs
            uint h = 2166136261; foreach (var ch in url ?? "") { h ^= ch; h *= 16777619; }
            return "fav" + h.ToString("x8");
        }
    
        // ---------- toggles ----------
        /// <summary>
        /// emoji.favorite|unfavorite:&lt;character or server emoji id&gt; · sticker.favorite|unfavorite:&lt;id&gt; · gif.favorite|unfavorite:&lt;message id&gt;[|&lt;n&gt;]
        /// (the n-th GIF of a shown message, 0 = the first) · gif.unfavorite:&lt;id of a Favorites GIF&gt;. Discord's own control on the backend that can;
        /// a success shows at once and is held until Discord's store has it.
        /// </summary>
        private async Task FavoriteAsync(string verb, string a1, string a2, Func<Caps, Task<bool>> can, Func<IDiscordBackend> backend)
        {
            var on = verb.EndsWith(".favorite"); var kind = verb.Substring(0, verb.IndexOf('.'));
            var t = new FavoriteTarget(); string holdKey; Frecency.Gif gif = null;
            if (kind == "emoji")
            {
                var e = EmojiCatalog.Standard.FirstOrDefault(x => x.Char == a1) ?? _serverEmojis.FirstOrDefault(x => x.Key == a1) ?? EmojiCatalog.ByName(a1);
                if (e == null) { Status = Failed(F("LOCDiscordBridge_Msg_EmojiUnknown", a1)); return; }
                t.Emoji = e; holdKey = "emoji:" + EmojiStoreKey(e);
            }
            else if (kind == "sticker")
            {
                var st = _stickers.FirstOrDefault(x => x.Id == a1) ?? _cache?.Sticker(a1);
                if (st == null) { Status = NotFound("Sticker", a1); return; }
                t.Sticker = st; holdKey = "sticker:" + st.Id;
            }
            else
            {
                var fav = FavoriteGifEntries().FirstOrDefault(g => GifId(g.Url) == a1);
                var row = fav == null ? _shown.All.FirstOrDefault(m => m.Id == a1) : null;
                if (fav != null && !on && fav.MessageId != null) { t.MessageId = fav.MessageId; t.Index = fav.Index; holdKey = "gif:" + fav.Url; }   // starred here, not stored yet: its message's star
                else if (fav != null && !on)
                {
                    var stored = (_frecency?.FavoriteGifs ?? new List<Frecency.Gif>()).OrderByDescending(g => g.Order).ToList();
                    t.Src = fav.Src; t.Count = stored.Count; t.Index = stored.IndexOf(fav); holdKey = "gif:" + fav.Url;
                }
                else if (row != null)
                {
                    int.TryParse(a2, out var n); t.MessageId = row.Id; t.Index = n;
                    var em = row.Embeds.Where(x => x.Gifv).ElementAtOrDefault(n) ?? row.Embeds.ElementAtOrDefault(n);   // Discord Desktop reads a fresh row's embed without its kind or link
                    if (em == null) { Status = NotFound("Gif", a1); return; }
                    // Discord stores the GIF's link: the embed's, or the message itself when it is that lone link (Discord hides the text then);
                    // unknown (Discord Desktop before the cache or the web mirror has it) = no early paint, the store shows it once written
                    var page = !string.IsNullOrEmpty(em.Url) ? em.Url : LoneLink(row.Text);
                    holdKey = page == null ? null : "gif:" + page;
                    gif = page == null ? null : new Frecency.Gif { Url = page, Src = em.VideoUrl ?? em.ImageUrl, Format = em.VideoUrl != null ? 2 : 1, Order = int.MaxValue, MessageId = row.Id, Index = n };
                }
                else { Status = NotFound("Gif", a1); return; }
            }
            if (!await can(Caps.Favorites)) return;
            Status = Reply(await backend().FavoriteAsync(t, on));
            if (!Succeeded(Status)) return;
            if (holdKey != null) _favHold[holdKey] = (on, DateTime.UtcNow.AddSeconds(FavoriteHoldSeconds), gif);
            ShowFavorites();
        }

        /// <summary>The one GIF a message shows (a single GIF embed, nothing else): its index for a row action, else -1.</summary>
        private static int SoleGif(MessageInfo m) => m.Attachments.Count == 0 && m.Embeds.Count == 1 && m.Embeds[0].Gifv && (!string.IsNullOrEmpty(m.Embeds[0].Url) || LoneLink(m.Text) != null) ? 0 : -1;
        private bool GifIsFavorite(MessageInfo m) { var page = !string.IsNullOrEmpty(m.Embeds[0].Url) ? m.Embeds[0].Url : LoneLink(m.Text); return page != null && FavoriteGifEntries().Any(g => g.Url == page); }
        private static string LoneLink(string text) { var t = (text ?? "").Trim(); return (t.StartsWith("https://") || t.StartsWith("http://")) && !t.Any(char.IsWhiteSpace) ? t : null; }
    }
}

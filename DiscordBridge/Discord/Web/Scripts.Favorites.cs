namespace DiscordBridge
{
    /// <summary>
    /// Discord's favorite controls (same on Discord Desktop): an emoji/sticker picker cell's right-click menu `#expression-picker` holds
    /// `expression-picker-favorite` or `expression-picker-unfavorite`; a GIF's star is `gifFavoriteButton_` (`selected_` = a favorite) inside the
    /// media's `imageWrapper_` in a message (rendered once hovered) and on every GIF picker cell (`#gif-picker-tab-panel` > `result_`). The GIF
    /// picker's first cell with `categoryFadeBlurple_` is its Favorites tile; the Favorites view shows `favoritesHeader_`, cells whose `img`/`video`
    /// src is the stored favorite's src, and drops a cell at once when its star is pressed.
    /// </summary>
    public static partial class Scripts
    {
        public const string FavoriteItem = "#expression-picker-favorite", UnfavoriteItem = "#expression-picker-unfavorite";
        public const string GifTab = "#gif-picker-tab", GifPanel = "#gif-picker-tab-panel";
        public const string GifFavoritesTile = GifPanel + " [class*=\"result_\"]:has([class*=\"categoryFadeBlurple_\"])";
        public const string GifFavoritesView = GifPanel + " [class*=\"favoritesHeader_\"]";
        internal static string EmojiCellById(string id) => "#emoji-picker-grid [id^=\"emoji-picker-grid-\"] button[data-id=\"" + id + "\"]";   // a selector

        /// <summary>Which favorite item the open menu offers: "favorite", "unfavorite" or "".</summary>
        public static string FavoriteMenuState() => F("return q1(" + J(UnfavoriteItem) + ")?'unfavorite':q1(" + J(FavoriteItem) + ")?'favorite':'';");

        private const string RowGifsC = "const row=q1('li[id$=\"-'+mid+'\"]'); const acc=row&&q1('[id^=\"message-accessories-\"]',row);"
            + " const wraps=acc?q('[class*=\"imageWrapper_\"]',acc).filter(w=>q1('video, img',w)):[];";
        /// <summary>The `index`-th GIF media of the message's row (its `imageWrapper_` holding a video or image): its center to hover (scrolled into view).</summary>
        public static string CenterOfRowGif(string messageId, int index) => F("const mid=" + J(messageId) + ";" + RowGifsC + " return center(wraps[" + index + "]||null);");
        /// <summary>That media's star once hovered: {ok, x, y, on} (on = already a favorite) or {ok:false, why}.</summary>
        public static string RowGifStar(string messageId, int index) => F("const mid=" + J(messageId) + ";" + RowGifsC
            + " const w=wraps[" + index + "]; if(!w) return {ok:false,why:'no-gif'}; const b=q1('[class*=\"gifFavoriteButton_\"]',w); if(!b) return {ok:false,why:'no-star'};"
            + " const c=center(b,true); c.on=/(^| )selected_/.test(String(b.className)); return c;");

        private const string FavCellC = "const p=q1(" + "'" + GifPanel + "'" + "); const sc=p&&q1('[class*=\"scrollerBase_\"]',p);"
            + " const same=s=>{ s=String(s||''); const i=s.indexOf('//'); if(i>=0) s=s.slice(i+2); const k=s.indexOf('?'); return k<0?s:s.slice(0,k); };"
            + " const cell=()=>q('[class*=\"result_\"]',p).find(r=>{ const m=q1('img, video',r); return m&&same(m.getAttribute('src'))===want; });";
        /// <summary>
        /// The Favorites view's cell whose media is `src`: {found, x, y} = its center (to hover, then press its star); not rendered → one viewport
        /// down ({found:false, done} at the end). Rows are virtualized.
        /// </summary>
        public static string FindFavoriteGif(string src) => F("const want=" + J(FavoriteTarget.SameSrc(src)) + ";" + FavCellC
            + " if(!sc) return null; const c=cell(); if(c){ const r=center(c); return {found:true, x:r.x, y:r.y}; }"
            + " const before=sc.scrollTop; sc.scrollTop=before+sc.clientHeight; return {found:false, done:sc.scrollTop===before};");
        public static string FavoriteGifStar(string src) => F("const want=" + J(FavoriteTarget.SameSrc(src)) + ";" + FavCellC
            + " const c=p&&cell(); const b=c&&q1('[class*=\"gifFavoriteButton_\"]',c); if(!b) return {ok:false,why:c?'no-star':'no-cell'}; return center(b,true);");
        public static string FavoriteGifShown(string src) => F("const want=" + J(FavoriteTarget.SameSrc(src)) + ";" + FavCellC + " return !!(p&&cell());");
    }
}

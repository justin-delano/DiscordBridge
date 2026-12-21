namespace DiscordBridge
{
    /// <summary>
    /// What a favorite toggle aims at, as Discord's own UI offers it (both tiers, same ids): an emoji or a sticker = its picker cell's menu
    /// (`#expression-picker` > `expression-picker-favorite` / `-unfavorite`); a GIF = the star (`gifFavoriteButton_`, `selected_` = a favorite)
    /// on a GIF in a message (`MessageId`, `Index` among that row's GIFs), or on a cell of the GIF picker's Favorites view whose media is `Src`
    /// (Discord stores that exact src with the favorite).
    /// </summary>
    public sealed class FavoriteTarget
    {
        public EmojiInfo Emoji { get; set; }
        public StickerInfo Sticker { get; set; }
        public string MessageId { get; set; }
        public int Index { get; set; }
        public string Src { get; set; }
        /// <summary>With `Src`: how many favorite GIFs Discord stored, and this one's place in its Favorites view (the view lists the stored `order`
        /// newest first, live). Discord Desktop's video cells carry no address: the place, when the view shows exactly `Count` cells.</summary>
        public int Count { get; set; }
        public string What => Emoji != null ? "emoji " + (Emoji.Id ?? Emoji.Name) : Sticker != null ? "sticker " + Sticker.Id : MessageId != null ? "gif in " + MessageId + "|" + Index : "favorite gif";

        /// <summary>A GIF's media address compared across views: no scheme (the picker writes `//host/…`), no query.</summary>
        public static string SameSrc(string src)
        {
            if (string.IsNullOrEmpty(src)) return "";
            var s = src; var i = s.IndexOf("//"); if (i >= 0) s = s.Substring(i + 2);
            var q = s.IndexOf('?'); return q < 0 ? s : s.Substring(0, q);
        }
    }
}

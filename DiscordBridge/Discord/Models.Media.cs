using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using Newtonsoft.Json;

namespace DiscordBridge
{
    /// <summary>What a media placeholder stands for (`MediaMissing`): only kinds a reader marks by structure, never from Discord's words.</summary>
    public enum MediaKind { None, Image, Gif, Video, Sticker, Media, Audio }

    /// <summary>An item drawn from an image URL: the view reports a URL it could not load (a failed download or decode, e.g. an expired signed link).</summary>
    public interface IMediaItem { void LoadFailed(string url); }

    /// <summary>Raises the fields a fill completes on a shown row (`FillFrom`, the cache's timing rule): Type, Url, Size, Preview.</summary>
    public sealed class AttachmentInfo : Notifying, IMediaItem
    {
        /// <summary>image | video | audio | file; `media` = Discord Desktop's slot over something other than an Image (no URL in UIA, kind unknown).</summary>
        [JsonProperty("type")] public string Type { get => _type; set { if (Set(ref _type, value)) { Raise(nameof(IsFile)); Raise(nameof(IsAudio)); Raise(nameof(MediaKind)); Raise(nameof(Poster)); Raise(nameof(PlayCommand)); Raise(nameof(MediaMissing)); } } }
        [JsonProperty("url")] public string Url { get => _url; set { if (Set(ref _url, MediaUrls.Real(value))) { Raise(nameof(OpenCommand)); Raise(nameof(Poster)); Raise(nameof(PlayCommand)); Raise(nameof(MediaMissing)); } } }
        [JsonProperty("name")] public string Name { get; set; }
        /// <summary>A video's first frame (`MediaUrls.VideoPoster`: the media proxy's frame of the same signed link); null for anything else.</summary>
        [JsonIgnore] public string Poster => MediaKind == MediaKind.Video ? MediaUrls.VideoPoster(Url) : null;
        /// <summary>Plays a video or audio inline (the plugin's player, `media.play`); null for anything else, a row without a message id or a URL.</summary>
        [JsonIgnore] public string PlayCommand => (MediaKind == MediaKind.Video || MediaKind == MediaKind.Audio) && !string.IsNullOrEmpty(Url) && !string.IsNullOrEmpty(MessageId) ? "media.play:" + MessageId + "|a" + Index : null;
        private MediaPlayback _playback;
        /// <summary>Set while this video plays (the player's picture and state); null otherwise.</summary>
        [JsonIgnore] public MediaPlayback Playback { get => _playback; set { if (Set(ref _playback, value)) Raise(nameof(IsPlaying)); } }
        [JsonIgnore] public bool IsPlaying => _playback != null;
        /// <summary>A file's size as Discord shows it ("6.90 MB"), never parsed; from Discord's HTTP cache (`size`, bytes) when no row showed it.</summary>
        [JsonProperty("size")] public string Size { get => _size; set => Set(ref _size, value); }
        private string _type, _url, _size, _preview;
        /// <summary>
        /// A text file's inline preview as Discord rendered it (`textContainer_` > `code`): the first ~1,000 characters collapsed, ~100 lines expanded,
        /// "… (2 MB left)" being Discord's own tail. Null: no preview (any other file).
        /// </summary>
        [JsonProperty("preview")] public string Preview { get => _preview; set { if (Set(ref _preview, value)) Raise(nameof(HasPreview)); } }
        [JsonIgnore] public bool IsFile => Type == "file";
        [JsonIgnore] public MediaKind MediaKind => Type == "image" ? MediaKind.Image : Type == "video" ? MediaKind.Video : Type == "audio" ? MediaKind.Audio : Type == "media" ? MediaKind.Media : MediaKind.None;
        /// <summary>An audio file or a voice message: drawn as Discord's audio player, never as an image.</summary>
        [JsonIgnore] public bool IsAudio => Type == "audio";
        /// <summary>An image slot without a URL yet (Discord Desktop's UIA has none; the cache rules or the web fill it in place), one that failed to load, or a video without a poster (none, or it failed). Audio draws its player either way.</summary>
        [JsonIgnore] public bool MediaMissing => MediaKind == MediaKind.Video ? string.IsNullOrEmpty(Poster) || Poster == _failed : MediaKind != MediaKind.None && MediaKind != MediaKind.Audio && (string.IsNullOrEmpty(Url) || Url == _failed);
        public void LoadFailed(string url) { if (url == _failed) return; _failed = url; Raise(nameof(MediaMissing)); }
        private string _failed;
        /// <summary>Its URL failed to load (this item's report, or the image path's for any item with this URL): a same-file link may replace it.</summary>
        [JsonIgnore] internal bool UrlFailed => !string.IsNullOrEmpty(Url) && (Url == _failed || MediaUrls.Failed(Url));
        [JsonIgnore] public bool HasPreview => !string.IsNullOrEmpty(Preview);
        /// <summary>
        /// A voice message (message flag 8192; Discord's waveform player: web `waveform_` canvas + `audioElement_`, desktop `playbackRateContainer_`
        /// + `duration_` in the mosaic item); false for an audio file (`wrapperAudio_`).
        /// </summary>
        [JsonProperty("voice", DefaultValueHandling = DefaultValueHandling.Ignore)] public bool Voice { get => _voice; set => Set(ref _voice, value); }
        /// <summary>Seconds (cache `duration_secs`; a live read: the player's shown "m:ss"); null = unknown.</summary>
        [JsonProperty("durationSecs", NullValueHandling = NullValueHandling.Ignore)] public double? DurationSecs { get => _durationSecs; set { if (Set(ref _durationSecs, value)) Raise(nameof(DurationText)); } }
        /// <summary>Discord's waveform (cache `waveform`: base64, one byte 0–255 per sample) or the player's peaks of the file; null = unknown.</summary>
        [JsonProperty("waveform", NullValueHandling = NullValueHandling.Ignore)] public string Waveform { get => _waveform; set { if (Set(ref _waveform, value)) Raise(nameof(Bars)); } }
        private bool _voice; private double? _durationSecs; private string _waveform;
        /// <summary>"0:03"; empty while unknown.</summary>
        [JsonIgnore] public string DurationText => _durationSecs is double d ? MediaPlayback.Clock(d) : "";
        /// <summary>The waveform as `WaveBars` heights 0–1; low flat bars while it is unknown.</summary>
        [JsonIgnore] public IList<double> Bars => Waveforms.Bars(_waveform, WaveBars);
        internal const int WaveBars = 40;
        /// <summary>The file name's extension, lower case, without the dot ("log", "pext"): the card's icon group.</summary>
        [JsonIgnore] public string Extension { get { var n = Name ?? ""; var d = n.LastIndexOf('.'); return d < 0 || d == n.Length - 1 ? "" : n.Substring(d + 1).ToLowerInvariant(); } }
        /// <summary>Discord's download (the card's name and its Download button): the signed cdn URL in the default browser.</summary>
        public string OpenCommand => string.IsNullOrEmpty(Url) ? null : "link.open:" + Url;
        /// <summary>Set by the view-model on every shown row (readers leave them empty): the message and this attachment's 0-based place in `Attachments`.</summary>
        [JsonIgnore] public string MessageId { get => _messageId; set { if (Set(ref _messageId, value)) { Raise(nameof(PlayCommand)); Raise(nameof(RemoveCommand)); } } }
        [JsonIgnore] public int Index { get => _index; set { if (Set(ref _index, value)) { Raise(nameof(PlayCommand)); Raise(nameof(RemoveCommand)); } } }
        private string _messageId; private int _index;
        /// <summary>Discord's "Remove Message Attachment" (own message that keeps other content; a lone attachment = delete the message). Removes at once: ask first.</summary>
        public string RemoveCommand => string.IsNullOrEmpty(MessageId) ? null : "attachment.delete:" + MessageId + "|" + Index;
        /// <summary>What can be done with this item (`ItemAction`), already filtered for it: open (download), remove (yours, confirmed).</summary>
        [JsonIgnore] public List<ItemAction> Actions => ItemAction.Of(this);
        [JsonIgnore] public ItemVerbs Do => new ItemVerbs(this);
        /// <summary>What a pager compares: a later read with a size or another preview (expanded, collapsed) swaps the row.</summary>
        [JsonIgnore] public string Key => Url + "|" + Size + "|" + (Preview?.Length ?? -1) + "|" + Type + (Voice ? "~voice" : "") + "|" + DurationSecs + "|" + (Waveform?.Length ?? -1);
        public override string ToString() => $"[{Type}] {Name}" + (string.IsNullOrEmpty(Size) ? "" : " " + Size) + (HasPreview ? $" ({Preview.Length} chars)" : "");

        /// <summary>Discord's size format: 1024-based, "KB"/"MB"/"GB", two decimals unless whole ("5 KB", "6.90 MB").</summary>
        public static string FormatSize(long bytes)
        {
            string[] u = { "bytes", "KB", "MB", "GB" }; double v = bytes; var i = 0;
            while (v >= 1024 && i < u.Length - 1) { v /= 1024; i++; }
            return i == 0 ? bytes + " " + u[0] : (Math.Abs(v - Math.Round(v)) < 0.005 ? Math.Round(v).ToString("0", CultureInfo.InvariantCulture) : v.ToString("0.00", CultureInfo.InvariantCulture)) + " " + u[i];
        }

        /// <summary>
        /// Fills `shown`'s blank URLs (and blank sizes) from `known` (Discord's HTTP cache, the store, the web): a file by its name first, the rest in
        /// order among the unmatched — Discord Desktop's image slots carry no file name. Lists of different lengths (one removed since `known` was read)
        /// pair only by a name each lists once. True when something changed.
        /// `replaceFailed`: a URL that failed to load (an expired signature) takes `known`'s link to the same file (`MediaUrls.Replaces`); off for
        /// the plugin's store, whose links are as old.
        /// </summary>
        public static bool FillFrom(List<AttachmentInfo> shown, List<AttachmentInfo> known, bool replaceFailed = true)
        {
            if (shown == null || known == null || shown.Count == 0 || known.Count == 0) return false;
            if (shown.Count != known.Count)
            {
                var some = false;
                foreach (var s in shown.Where(x => !string.IsNullOrEmpty(x.Name) && shown.Count(y => y.Name == x.Name) == 1))
                    if (known.Where(x => x.Name == s.Name).ToList() is var k && k.Count == 1) some |= Fill(s, k[0], replaceFailed);
                return some;
            }
            var free = known.ToList(); var pairs = new AttachmentInfo[shown.Count]; var any = false;
            for (var i = 0; i < shown.Count; i++)
            {
                var k = free.FirstOrDefault(x => !string.IsNullOrEmpty(shown[i].Name) && x.Name == shown[i].Name);
                if (k != null) { pairs[i] = k; free.Remove(k); }
            }
            for (var i = 0; i < shown.Count; i++) if (pairs[i] == null) { pairs[i] = free[0]; free.RemoveAt(0); }
            for (var i = 0; i < shown.Count; i++) any |= Fill(shown[i], pairs[i], replaceFailed);
            return any;
        }
        private static bool Fill(AttachmentInfo s, AttachmentInfo k, bool replaceFailed)
        {
            var any = false;
            if (string.IsNullOrEmpty(s.Url) && !string.IsNullOrEmpty(k.Url)) { s.Url = k.Url; any = true; if (s.Type == "media" && !string.IsNullOrEmpty(k.Type)) s.Type = k.Type; }
            if (k.Type == "audio" && (s.Type == "file" || s.Type == "media")) { s.Type = "audio"; any = true; }   // a stored file card from before audio was a kind
            if (k.Type == "video" && (s.Type == "file" || s.Type == "media") && s.Preview == null) { s.Type = "video"; any = true; }   // a video read as its download link (no player node seen)
            if (k.Voice && !s.Voice) { s.Voice = true; any = true; }
            if (s.DurationSecs == null && k.DurationSecs != null) { s.DurationSecs = k.DurationSecs; any = true; }
            if (string.IsNullOrEmpty(s.Waveform) && !string.IsNullOrEmpty(k.Waveform)) { s.Waveform = k.Waveform; any = true; }
            else if (replaceFailed && s.UrlFailed && MediaUrls.Replaces(s.Url, k.Url)) { s.Url = k.Url; any = true; }
            if (string.IsNullOrEmpty(s.Size) && !string.IsNullOrEmpty(k.Size)) { s.Size = k.Size; any = true; }
            if (string.IsNullOrEmpty(s.Preview) && !string.IsNullOrEmpty(k.Preview)) { s.Preview = k.Preview; any = true; }
            return any;
        }
    }

    /// <summary>Raises ImageUrl and VideoUrl, which the web fill completes on a shown row.</summary>
    public sealed class EmbedInfo : Notifying, IMediaItem
    {
        [JsonProperty("title")] public string Title { get; set; }
        /// <summary>The card's text: Discord's shown words (a live read, `DescriptionFormats` = its formatting) or the raw Markdown (the HTTP cache,
        /// `DescriptionFormats` = `Markdown.Parse`, markers hidden when drawn).</summary>
        [JsonProperty("description")] public string Description { get => _description; set { if (Set(ref _description, value)) { Raise(nameof(DescriptionParts)); Raise(nameof(Card)); Raise(nameof(Drawn)); } } }
        [JsonProperty("formats", NullValueHandling = NullValueHandling.Ignore)] public List<FormatSpan> DescriptionFormats { get => _descriptionFormats; set { if (Set(ref _descriptionFormats, value)) Raise(nameof(DescriptionParts)); } }
        private string _description; private List<FormatSpan> _descriptionFormats;
        /// <summary>The description as runs + emoji images with Discord's formatting (RichText's Tag).</summary>
        [JsonIgnore] public List<TextPart> DescriptionParts => string.IsNullOrEmpty(Description) ? null : Markdown.Stylize(Emoji.Split(Description, null), DescriptionFormats);
        /// <summary>The accent bar's color ("#rrggbb": web the card's inline `border-left-color`, cache `color`); null = Discord's default.</summary>
        [JsonProperty("color", NullValueHandling = NullValueHandling.Ignore)] public string Color { get => _color; set => Set(ref _color, value); }
        /// <summary>The author line above the title (`embedAuthor_` > `embedAuthorName_`, its icon `embedAuthorIcon_`, its link `embedAuthorNameLink_`; cache `author`).</summary>
        [JsonProperty("author", NullValueHandling = NullValueHandling.Ignore)] public string AuthorName { get => _authorName; set { if (Set(ref _authorName, value)) { Raise(nameof(Card)); Raise(nameof(Drawn)); } } }
        [JsonProperty("authorUrl", NullValueHandling = NullValueHandling.Ignore)] public string AuthorUrl { get => _authorUrl; set => Set(ref _authorUrl, value); }
        [JsonProperty("authorIcon", NullValueHandling = NullValueHandling.Ignore)] public string AuthorIconUrl { get => _authorIconUrl; set => Set(ref _authorIconUrl, MediaUrls.Real(value)); }
        /// <summary>The small image at the card's right (`embedThumbnail_`; cache `thumbnail` of a rich/article/link embed). A video's or image
        /// embed's thumbnail is its picture: `ImageUrl`.</summary>
        [JsonProperty("thumbnail", NullValueHandling = NullValueHandling.Ignore)] public string ThumbnailUrl { get => _thumbnailUrl; set => Set(ref _thumbnailUrl, MediaUrls.Real(value)); }
        private string _color, _authorName, _authorUrl, _authorIconUrl, _thumbnailUrl;
        [JsonProperty("url")] public string Url { get => _url; set { if (Set(ref _url, value)) { Raise(nameof(YouTubeId)); Marks(); } } }
        private string _url;
        /// <summary>A YouTube video (by its link, else its thumbnail: `MediaUrls.YouTubeId` / `YouTubeThumbId`), played inline by the plugin's player; null for every other embed.</summary>
        [JsonIgnore] public string YouTubeId => Gifv ? null : MediaUrls.YouTubeId(Url) ?? MediaUrls.YouTubeThumbId(ImageUrl);
        /// <summary>Set by the view-model on every shown row: the message and this embed's 0-based place in `Embeds`.</summary>
        [JsonIgnore] public string MessageId { get => _messageId; set { if (Set(ref _messageId, value)) Raise(nameof(PlayCommand)); } }
        [JsonIgnore] public int Index { get => _index; set { if (Set(ref _index, value)) Raise(nameof(PlayCommand)); } }
        private string _messageId; private int _index;
        /// <summary>Plays a YouTube embed inline (`media.play`); null for every other embed.</summary>
        [JsonIgnore] public string PlayCommand => YouTubeId != null && !string.IsNullOrEmpty(MessageId) ? "media.play:" + MessageId + "|e" + Index : null;
        private MediaPlayback _playback;
        /// <summary>Set while this embed's video plays; null otherwise.</summary>
        [JsonIgnore] public MediaPlayback Playback { get => _playback; set { if (Set(ref _playback, value)) Raise(nameof(IsPlaying)); } }
        [JsonIgnore] public bool IsPlaying => _playback != null;
        [JsonIgnore] public ItemVerbs Do => new ItemVerbs(this);
        [JsonProperty("image")] public string ImageUrl { get => _imageUrl; set { if (Set(ref _imageUrl, MediaUrls.Real(value))) Marks(); } }
        [JsonProperty("provider")] public string Provider { get; set; }
        /// <summary>Discord's "GIF" (a Tenor/Giphy `gifv` embed): the MP4 Discord plays muted and looping; null for every other embed.</summary>
        [JsonProperty("video")] public string VideoUrl { get => _videoUrl; set { if (Set(ref _videoUrl, MediaUrls.Real(value))) Raise(nameof(Card)); } }
        private string _imageUrl, _videoUrl;
        /// <summary>
        /// A "GIF" (gifv) by structure, also before its media is known: desktop IA2 `inlineMediaEmbed_` holding an `embedVideo_` node, web the same
        /// classes, cache `type` gifv. Its own flag, not inferred from VideoUrl: Discord Desktop's IA2 gives the video no src, so a live gifv has none.
        /// </summary>
        [JsonProperty("gifv", DefaultValueHandling = DefaultValueHandling.Ignore)] public bool Gifv { get => _gifv; set { if (Set(ref _gifv, value)) Marks(); } }
        /// <summary>Bare media (`inlineMediaEmbed_`, both tiers: an image link or a "GIF"), also before its image is known.</summary>
        [JsonProperty("inline", DefaultValueHandling = DefaultValueHandling.Ignore)] public bool Inline { get => _inline; set { if (Set(ref _inline, value)) Marks(); } }
        private bool _gifv, _inline;
        private string _failed;
        private void Marks() { Raise(nameof(Drawn)); Raise(nameof(MediaKind)); Raise(nameof(MediaMissing)); Raise(nameof(YouTubeId)); Raise(nameof(PlayCommand)); }
        [JsonIgnore] public MediaKind MediaKind => Gifv ? MediaKind.Gif : YouTubeId != null ? MediaKind.Video : Inline || !string.IsNullOrEmpty(ImageUrl) ? MediaKind.Image : MediaKind.None;
        /// <summary>Bare media without an image yet (the web mirror or a cached messages page fills it in place), or an image that failed to load: the card shows a placeholder.</summary>
        [JsonIgnore] public bool MediaMissing => AwaitsUrl || !string.IsNullOrEmpty(ImageUrl) && ImageUrl == _failed;
        /// <summary>Known to be media, its image not known: what the cache rules and the web fill look for.</summary>
        [JsonIgnore] internal bool AwaitsUrl => (Gifv || Inline) && string.IsNullOrEmpty(ImageUrl);
        /// <summary>Its image failed to load (this item's report, or the image path's for this URL): a same-file link may replace it.</summary>
        [JsonIgnore] internal bool ImageFailed => !string.IsNullOrEmpty(ImageUrl) && (ImageUrl == _failed || MediaUrls.Failed(ImageUrl));
        public void LoadFailed(string url) { if (url == _failed) return; _failed = url; Raise(nameof(MediaMissing)); }
        /// <summary>
        /// Blanks of a shown embed from another read of the same message (the cache, the web, the pager's earlier row), in place: a placeholder turns
        /// into its image on the same row. Marks only add; an image that failed to load takes `k`'s link to the same file. True when something changed.
        /// </summary>
        internal bool FillFrom(EmbedInfo k)
        {
            var any = false;
            if (k == null) return false;
            if (string.IsNullOrEmpty(ImageUrl) && !string.IsNullOrEmpty(k.ImageUrl)) { ImageUrl = k.ImageUrl; any = true; }
            else if (ImageFailed && MediaUrls.Replaces(ImageUrl, k.ImageUrl)) { ImageUrl = k.ImageUrl; any = true; }
            if (string.IsNullOrEmpty(VideoUrl) && !string.IsNullOrEmpty(k.VideoUrl)) { VideoUrl = k.VideoUrl; any = true; }   // a "GIF": IA2 has no video src
            if (string.IsNullOrEmpty(Url) && !string.IsNullOrEmpty(k.Url)) { Url = k.Url; any = true; }
            if (k.Gifv && !Gifv) { Gifv = true; any = true; }
            if (k.Inline && !Inline) { Inline = true; any = true; }
            if (Fill(ref _color, k.Color, nameof(Color))) any = true;   // the app's IA2 has no color: the cache's or the web's
            if (Fill(ref _authorName, k.AuthorName, nameof(AuthorName))) any = true;
            if (Fill(ref _authorUrl, k.AuthorUrl, nameof(AuthorUrl))) any = true;
            if (Fill(ref _authorIconUrl, k.AuthorIconUrl, nameof(AuthorIconUrl))) any = true;
            if (Fill(ref _thumbnailUrl, k.ThumbnailUrl, nameof(ThumbnailUrl))) any = true;
            // the formatting: a read that has none (plain words) takes the other's text with it; one that has its own keeps it
            if (DescriptionFormats == null && k.DescriptionFormats != null && !string.IsNullOrEmpty(k.Description)) { Description = k.Description; DescriptionFormats = k.DescriptionFormats; any = true; }
            else if (string.IsNullOrEmpty(Description) && !string.IsNullOrEmpty(k.Description)) { Description = k.Description; any = true; }
            return any;
        }
        private bool Fill(ref string field, string from, string name) { if (!string.IsNullOrEmpty(field) || string.IsNullOrEmpty(from)) return false; field = from; Raise(name); Raise(nameof(Card)); Raise(nameof(Drawn)); return true; }
        /// <summary>Drawn as a card (accent bar, author, provider, title, text): a link preview or a bot's embed. Bare media (an image link, a "GIF") is drawn alone, as Discord does.</summary>
        [JsonIgnore] public bool Card => string.IsNullOrEmpty(VideoUrl) && (!string.IsNullOrEmpty(Title) || !string.IsNullOrEmpty(Description) || !string.IsNullOrEmpty(AuthorName));
        /// <summary>Something to draw (an image, a title, text, a provider, bare media's placeholder): an unmarked embed without any draws nothing, not an empty gap.</summary>
        [JsonIgnore] public bool Drawn => Gifv || Inline || !string.IsNullOrEmpty(ImageUrl) || !string.IsNullOrEmpty(Title) || !string.IsNullOrEmpty(Description) || !string.IsNullOrEmpty(Provider) || !string.IsNullOrEmpty(AuthorName);
        [JsonIgnore] internal bool Blank => string.IsNullOrEmpty(ImageUrl) && string.IsNullOrEmpty(VideoUrl) && string.IsNullOrEmpty(Url) && string.IsNullOrEmpty(Title);
    }

    /// <summary>
    /// The one video the plugin's player plays (`media.play`): its picture (`Live`; a theme binds `DiscordBridge_LiveImageStyle` with Tag = Live) and
    /// state, updated by the player. `SeekPosition` and `Volume` are two-way for a theme's sliders: a write seeks / sets the level.
    /// </summary>
    public sealed class MediaPlayback : Notifying, ILive
    {
        internal Action<double> Seeker;
        internal Action<int> Leveler;
        private LiveTarget _live; private bool _paused, _muted, _loading = true, _ended; private double _position, _duration; private int _volume = 100;
        public LiveTarget Live { get => _live; internal set => Set(ref _live, value); }
        /// <summary>No picture yet (the player starts, the media loads).</summary>
        public bool Loading { get => _loading; internal set => Set(ref _loading, value); }
        public bool Paused { get => _paused; internal set => Set(ref _paused, value); }
        /// <summary>Played to its end (paused there; a resume starts over).</summary>
        public bool Ended { get => _ended; internal set => Set(ref _ended, value); }
        public bool Muted { get => _muted; internal set => Set(ref _muted, value); }
        /// <summary>Seconds played and in all (0 until known).</summary>
        public double Position { get => _position; internal set { if (Set(ref _position, value)) { if (!_seeking) Raise(nameof(SeekPosition)); Raise(nameof(PositionText)); Raise(nameof(PositionClock)); Raise(nameof(Progress)); } } }
        /// <summary>"0:05": the position alone (a voice message's time while it plays).</summary>
        public string PositionClock => Clock(_position);
        public double Duration { get => _duration; internal set { if (Set(ref _duration, value)) { Raise(nameof(PositionText)); Raise(nameof(Progress)); } } }
        /// <summary>Played fraction 0–1 (a voice card's lit bars).</summary>
        public double Progress => _duration > 0 ? Math.Max(0, Math.Min(1, _position / _duration)) : 0;
        /// <summary>For a seek bar: the position, held still while the user drags it (`BridgeElements.SeekBar`: one seek on release); a write seeks.</summary>
        public double SeekPosition { get => _position; set { if (!_seeking && Math.Abs(value - _position) >= 0.5) Seeker?.Invoke(value); } }
        private bool _seeking;
        internal void BeginSeek() => _seeking = true;
        internal bool Seeking => _seeking;
        internal void EndSeek(double to) { _seeking = false; if (Math.Abs(to - _position) >= 0.5) { Seeker?.Invoke(to); Position = to; } else Raise(nameof(SeekPosition)); }   // shown at once: the player's next report may still be the old time
        private bool _fullscreen;
        /// <summary>Shown fullscreen (`media.fullscreen`): Playnite's monitor, Esc / double-click leaves.</summary>
        public bool Fullscreen { get => _fullscreen; internal set => Set(ref _fullscreen, value); }
        /// <summary>0–100.</summary>
        public int Volume { get => _volume; set { var v = Math.Max(0, Math.Min(100, value)); if (Set(ref _volume, v)) Leveler?.Invoke(v); } }
        /// <summary>"1:05 / 3:20" (h:mm:ss past an hour).</summary>
        public string PositionText => Clock(_position) + " / " + Clock(_duration);
        internal static string Clock(double s)
        {
            var t = TimeSpan.FromSeconds(double.IsNaN(s) || double.IsInfinity(s) || s < 0 ? 0 : s);
            return t.TotalHours >= 1 ? t.ToString(@"h\:mm\:ss", CultureInfo.InvariantCulture) : (int)t.TotalMinutes + t.ToString(@"\:ss", CultureInfo.InvariantCulture);
        }
        public string ToggleCommand => "media.toggle";
        public string MuteCommand => "media.mute";
        public string StopCommand => "media.stop";
        public string FullscreenCommand => "media.fullscreen";
        public string RateCommand => "media.rate";
        private double _rate = 1;
        /// <summary>Playback speed; `media.rate` steps through Discord's voice-message speeds (0.75, 1, 1.5, 2).</summary>
        public double Rate { get => _rate; internal set { if (Set(ref _rate, value)) Raise(nameof(RateText)); } }
        /// <summary>"1X", "1.5X" (Discord's speed pill).</summary>
        public string RateText => _rate.ToString("0.##", CultureInfo.InvariantCulture) + "X";
        internal static readonly double[] Rates = { 0.75, 1, 1.5, 2 };
        internal static double NextRate(double r) { var i = Array.IndexOf(Rates, r); return Rates[(i + 1) % Rates.Length]; }
    }

    /// <summary>
    /// A sticker on a message (Url, Name) or in Discord's sticker picker (also Id, Format, Pack, ServerId, Description, Usable). Formats: 1 PNG,
    /// 2 APNG, 3 Lottie (`discord.com/stickers/&lt;id&gt;.json`, drawn by the plugin), 4 GIF; a server's own stickers are never Lottie.
    /// </summary>
    public sealed class StickerInfo : Notifying, IMediaItem
    {
        [JsonProperty("url")] public string Url { get => _url; set { if (Set(ref _url, MediaUrls.Real(value))) Raise(nameof(MediaMissing)); } }
        [JsonProperty("name")] public string Name { get; set; }
        private string _url, _failed;
        [JsonProperty("id", NullValueHandling = NullValueHandling.Ignore)] public string Id { get; set; }
        [JsonProperty("format", DefaultValueHandling = DefaultValueHandling.Ignore)] public int Format { get; set; }
        /// <summary>The pack's name: a server's name for its own stickers, else Discord's pack (Wumpus Beyond, …).</summary>
        [JsonProperty("pack", NullValueHandling = NullValueHandling.Ignore)] public string Pack { get; set; }
        /// <summary>The server whose sticker it is; null for Discord's own packs.</summary>
        [JsonProperty("server", NullValueHandling = NullValueHandling.Ignore)] public string ServerId { get; set; }
        [JsonProperty("description", NullValueHandling = NullValueHandling.Ignore)] public string Description { get; set; }
        private bool _usable = true;
        /// <summary>Sendable in the open conversation: Discord's packs always; a server's own on that server, elsewhere with Nitro.</summary>
        [JsonProperty("usable", DefaultValueHandling = DefaultValueHandling.Include)] public bool Usable { get => _usable; set => Set(ref _usable, value); }
        [JsonIgnore] public bool IsServer => ServerId != null;
        [JsonIgnore] public bool IsLottie => Format == 3;
        [JsonIgnore] public string PickCommand => "sticker.pick:" + Id;
        private bool _favorite;
        /// <summary>One of your Discord favorites (as stored, or just toggled here); `FavoriteCommand` toggles it.</summary>
        [JsonIgnore] public bool IsFavorite { get => _favorite; set { if (Set(ref _favorite, value)) Raise(nameof(FavoriteCommand)); } }
        [JsonIgnore] public string FavoriteCommand => (IsFavorite ? "sticker.unfavorite:" : "sticker.favorite:") + Id;
        [JsonIgnore] public ItemVerbs Do => new ItemVerbs(this);
        /// <summary>Discord's file of a sticker by id: PNG/APNG `.png`, GIF `.gif`, Lottie the `.json` Discord's clients load.</summary>
        public static string ImageOf(string id, int format) => string.IsNullOrEmpty(id) ? null
            : format == 3 ? "https://discord.com/stickers/" + id + ".json"
            : "https://media.discordapp.net/stickers/" + id + (format == 4 ? ".gif" : ".png") + "?size=160";
        /// <summary>A row read without a URL (the web's Lottie canvas, a stored Lottie sticker) takes its file by id and format.</summary>
        [System.Runtime.Serialization.OnDeserialized]
        private void Filled(System.Runtime.Serialization.StreamingContext c)
        {
            if (string.IsNullOrEmpty(_url) && Format >= 1 && Format <= 4 && !string.IsNullOrEmpty(Id) && Id.All(char.IsDigit)) _url = ImageOf(Id, Format);
        }
        public override string ToString() => Name;
        [JsonIgnore] public MediaKind MediaKind => MediaKind.Sticker;
        /// <summary>No URL, or one that failed to load.</summary>
        [JsonIgnore] public bool MediaMissing => string.IsNullOrEmpty(Url) || Url == _failed;
        public void LoadFailed(string url) { if (url == _failed) return; _failed = url; Raise(nameof(MediaMissing)); }
    }

    /// <summary>
    /// A cell of Discord's soundboard picker (both tiers: `#sound-&lt;id&gt;`). Discord's sections repeat sounds (Favorites, Frequently Used):
    /// a row per cell, `Key` = section + id. Discord plays it in the call it is pressed in; the plugin never plays its file.
    /// </summary>
    public sealed class SoundInfo
    {
        /// <summary>Discord's sound id (its default sounds are small numbers: 1 quack, 2 airhorn, …).</summary>
        [JsonProperty("id")] public string Id { get; set; }
        [JsonProperty("name")] public string Name { get; set; }
        /// <summary>The sound's emoji as message text: a character, or `&lt;:name:id&gt;` for a server's emoji; null when none.</summary>
        [JsonProperty("emoji", NullValueHandling = NullValueHandling.Ignore)] public string Emoji { get; set; }
        /// <summary>The picker section's title as Discord shows it (a server's name, Discord's own sections in the user's language).</summary>
        [JsonProperty("section", NullValueHandling = NullValueHandling.Ignore)] public string Section { get; set; }
        /// <summary>The server whose sound it is, when known (the HTTP cache's responses); null for Discord's own and for picker reads.</summary>
        [JsonProperty("server", NullValueHandling = NullValueHandling.Ignore)] public string ServerId { get; set; }
        /// <summary>Discord locks it behind Nitro here (`soundRowNitroLocked_` / `sectionContainerNitroLocked_`): another server's sound without Nitro.</summary>
        [JsonProperty("locked", DefaultValueHandling = DefaultValueHandling.Ignore)] public bool Locked { get; set; }
        [JsonIgnore] public string Key => (Section ?? "") + "|" + Id;
        [JsonIgnore] public string PlayCommand => "voice.sound:" + Id;
        [JsonIgnore] public ItemVerbs Do => new ItemVerbs(this);
        /// <summary>The emoji then the name, as the cell shows them.</summary>
        [JsonIgnore] public string Text => string.IsNullOrEmpty(Emoji) ? Name : Emoji + " " + Name;
        public override string ToString() => Text + (Locked ? " (locked)" : "");

        /// <summary>
        /// One page of a picker read joined to the list read so far (both tiers re-read every rendered row per page). A row rendered above the
        /// page's first header (`Section` null) belongs to the last header of the page before (`carry`) when its id is new, else it was read already.
        /// `carry` then takes the page's last header.
        /// </summary>
        internal static int AddPage(List<SoundInfo> list, HashSet<string> seen, IEnumerable<SoundInfo> page, ref string carry, ref bool carryLocked, string lastSection, bool lastLocked)
        {
            var added = 0;
            foreach (var s in page)
            {
                if (s.Section == null)
                {
                    if (list.Any(x => x.Id == s.Id)) continue;
                    s.Section = carry ?? ""; s.Locked |= carryLocked;
                }
                if (seen.Add(s.Key)) { list.Add(s); added++; }
            }
            if (lastSection != null) { carry = lastSection; carryLocked = lastLocked; }
            return added;
        }
    }

    /// <summary>
    /// A GIF of the plugin's own GIF search (`GifSite`: Klipy's public search page, Tenor's as the fallback, read off-screen; not Discord). A pick sends `Page`, the link
    /// Discord's own picker sends, which Discord shows as the moving GIF.
    /// </summary>
    public sealed class GifInfo : Notifying, IMediaItem
    {
        [JsonProperty("id")] public string Id { get; set; }
        /// <summary>`https://klipy.com/gifs/&lt;slug&gt;` or `https://tenor.com/view/&lt;slug&gt;-gif-&lt;id&gt;`.</summary>
        [JsonProperty("page")] public string Page { get; set; }
        /// <summary>The moving preview (Klipy's medium animated WebP, Tenor's medium GIF).</summary>
        [JsonProperty("url")] public string Url { get => _url; set { if (Set(ref _url, MediaUrls.Real(value))) Raise(nameof(MediaMissing)); } }
        private string _url, _failed;
        [JsonProperty("w")] public int Width { get; set; }
        [JsonProperty("h")] public int Height { get; set; }
        [JsonIgnore] public string PickCommand => "gif.pick:" + Id;
        private bool _favorite;
        /// <summary>One of your Discord favorites (the Favorites tab's GIFs); `FavoriteCommand` removes it there (a search result has none: Discord's picker searches Klipy).</summary>
        [JsonIgnore] public bool IsFavorite { get => _favorite; set { if (Set(ref _favorite, value)) Raise(nameof(FavoriteCommand)); } }
        [JsonIgnore] public string FavoriteCommand => IsFavorite ? "gif.unfavorite:" + Id : null;
        [JsonIgnore] public ItemVerbs Do => new ItemVerbs(this);
        [JsonIgnore] public MediaKind MediaKind => MediaKind.Gif;
        [JsonIgnore] public bool MediaMissing => string.IsNullOrEmpty(Url) || Url == _failed;
        public void LoadFailed(string url) { if (url == _failed) return; _failed = url; Raise(nameof(MediaMissing)); }
        public override string ToString() => Page;
    }

    /// <summary>
    /// A file staged for the next send (ComposeAttachments, Discord's upload tray): a local path the plugin hands to Discord. Its place in the
    /// list (`Index`) is what `attach.remove:&lt;n&gt;` names.
    /// </summary>
    public sealed class UploadInfo : Notifying
    {
        public string Path { get; set; }
        public string Name { get; set; }
        public long Bytes { get; set; }
        /// <summary>Discord's size format ("6.90 MB").</summary>
        [JsonIgnore] public string Size => AttachmentInfo.FormatSize(Bytes);
        /// <summary>An image Discord previews (by extension): its thumbnail = the local file.</summary>
        [JsonIgnore] public bool IsImage => Images.Contains(Extension);
        [JsonIgnore] public string ImageUrl => IsImage ? new Uri(Path).AbsoluteUri : null;
        [JsonIgnore] public string Extension { get { var d = (Name ?? "").LastIndexOf('.'); return d < 0 ? "" : Name.Substring(d + 1).ToLowerInvariant(); } }
        private static readonly string[] Images = { "png", "jpg", "jpeg", "gif", "bmp", "webp" };
        private int _index;
        [JsonIgnore] public int Index { get => _index; set { if (Set(ref _index, value)) Raise(nameof(RemoveCommand)); } }
        public string RemoveCommand => "attach.remove:" + Index;
        [JsonIgnore] public List<ItemAction> Actions => ItemAction.Of(this);
        [JsonIgnore] public ItemVerbs Do => new ItemVerbs(this);
        public override string ToString() => Name + " " + Size;
    }
}

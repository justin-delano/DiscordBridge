using System;
using System.Collections.Generic;
using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Shapes;

namespace DiscordBridge
{
    public static partial class BridgeElements
    {
        /// <summary>
        /// Animated images: `db:BridgeElements.AnimatedSource="{Binding Url}"` on an Image (instead of `Source`), `db:BridgeElements.AnimatedFill`
        /// on a Shape or a Border (avatars, icons: an ImageBrush, UniformToFill). The still image (`DiscordBridge_ImageConverter`) shows at once; an animated emoji,
        /// `a_` avatar or GIF/WebP attachment then moves. Decoded at twice the element's size up to 64 px, its own size above (`Width`, else
        /// `MaxWidth`; a Shape without either 64 px). Frames move only while the element is visible and `AnimationsPaused` is false (gaming, Playnite minimized).
        /// </summary>
        public static readonly DependencyProperty AnimatedSourceProperty = DependencyProperty.RegisterAttached("AnimatedSource", typeof(string), typeof(BridgeElements), new PropertyMetadata(null, OnAnimated));
        public static string GetAnimatedSource(DependencyObject d) => (string)d.GetValue(AnimatedSourceProperty);
        public static void SetAnimatedSource(DependencyObject d, string v) => d.SetValue(AnimatedSourceProperty, v);
        public static readonly DependencyProperty AnimatedFillProperty = DependencyProperty.RegisterAttached("AnimatedFill", typeof(string), typeof(BridgeElements), new PropertyMetadata(null, OnAnimated));
        public static string GetAnimatedFill(DependencyObject d) => (string)d.GetValue(AnimatedFillProperty);
        public static void SetAnimatedFill(DependencyObject d, string v) => d.SetValue(AnimatedFillProperty, v);
        /// <summary>Moves only while the mouse is over it or its row (Discord's emoji picker: hundreds of cells, one moves); decoded on the first hover.</summary>
        public static readonly DependencyProperty AnimateOnHoverProperty = DependencyProperty.RegisterAttached("AnimateOnHover", typeof(bool), typeof(BridgeElements), new PropertyMetadata(false, (d, e) =>
        {
            if (d is FrameworkElement el) { HookHover(el); Apply(el); }
        }));
        public static bool GetAnimateOnHover(DependencyObject d) => (bool)d.GetValue(AnimateOnHoverProperty);
        public static void SetAnimateOnHover(DependencyObject d, bool v) => d.SetValue(AnimateOnHoverProperty, v);

        private static bool _paused;
        private static readonly List<WeakReference> Animating = new List<WeakReference>();
        /// <summary>Set by the plugin: no frame moves anywhere while true (a game runs, Playnite is minimized); the still frame shows.</summary>
        public static bool AnimationsPaused
        {
            get => _paused;
            set
            {
                if (_paused == value) return; _paused = value;
                Animating.RemoveAll(w => !w.IsAlive);
                // an element belongs to its own thread's dispatcher (one UI thread in Playnite; one per window thread in tests)
                foreach (var w in Animating.ToArray()) if (w.Target is FrameworkElement el) { if (el.CheckAccess()) Apply(el); else el.Dispatcher.BeginInvoke((Action)(() => Apply(el))); }
                ApplyLives();
            }
        }

        private sealed class AnimState { public string Url; public int Width; public AnimatedImage.Clip Clip; public bool Loading, Running, Hooked; public ImageBrush Brush; public WeakReference Ref; public UIElement Host;
            /// <summary>The followed embed and its handler (held here: the weak event manager keeps no handler alive).</summary>
            public EmbedInfo Embed; public EventHandler<System.ComponentModel.PropertyChangedEventArgs> OnVideo; }
        private static readonly DependencyProperty AnimStateProperty = DependencyProperty.RegisterAttached("AnimState", typeof(AnimState), typeof(BridgeElements));

        /// <summary>A URL into an inline emoji Image (`MessageBody`): the still image is already set; only the animation is added.</summary>
        internal static void Animate(Image img, string url, int width) => Start(img, url, width);

        private static void OnAnimated(DependencyObject d, DependencyPropertyChangedEventArgs e)
        {
            if (!(d is FrameworkElement el)) return;
            var url = Still(e.NewValue as string);
            var width = DecodeWidth(el);
            var still = string.IsNullOrEmpty(url) ? null : UrlToImage.Convert(url, typeof(ImageSource), width, CultureInfo.InvariantCulture) as ImageSource;
            if (el is Image img) { img.Source = still; Failures(el, url, still); }
            else if (FillOf(el) is DependencyProperty fill)
            {
                var st = State(el);
                if (still == null) el.ClearValue(fill);   // a style's placeholder fill shows again
                else { if (st.Brush == null) st.Brush = new ImageBrush { Stretch = Stretch.UniformToFill }; st.Brush.ImageSource = still; el.SetValue(fill, st.Brush); }
            }
            FollowEmbed(el);
            Start(el, Moving(el, url), width);
        }

        /// <summary>
        /// A URL the image path could not load (no image, a failed download or decode: an expired signed link, a Lottie file that fails) is reported to the
        /// item drawn (`IMediaItem.LoadFailed`): its `MediaMissing` turns true and its placeholder shows. A video URL is no failure (`Still`).
        /// </summary>
        private static void Failures(FrameworkElement el, string url, ImageSource still)
        {
            if (string.IsNullOrEmpty(url) || !(el.DataContext is IMediaItem item)) return;
            if (still == null) { item.LoadFailed(url); return; }
            if (AnimatedImage.OnStillFailed(still, () => item.LoadFailed(url))) return;
            if (!(still is System.Windows.Media.Imaging.BitmapImage bi) || bi.IsFrozen || !bi.IsDownloading) return;
            void Failed(object s, ExceptionEventArgs a) { bi.DownloadFailed -= Failed; bi.DecodeFailed -= Failed; item.LoadFailed(url); }
            bi.DownloadFailed += Failed; bi.DecodeFailed += Failed;
        }

        /// <summary>The address the element animates from (null = it stays still).</summary>
        internal static string AnimatingUrl(FrameworkElement el) => ((AnimState)el.GetValue(AnimStateProperty))?.Url;
        /// <summary>A video attachment has no image to decode.</summary>
        private static string Still(string url) => MediaUrls.IsVideo(url) ? null : url;
        /// <summary>A "GIF" embed (gifv): its poster moves as the proxy's animated WebP; the MP4 is not played (MediaElement's open threw in Playnite).</summary>
        private static string Moving(FrameworkElement el, string url) => el is Image && el.DataContext is EmbedInfo em && !string.IsNullOrEmpty(em.VideoUrl) ? AnimatedImage.Gifv(url) : url;

        /// <summary>
        /// An embed filled in place on a shown row raises ImageUrl before VideoUrl (the pager's Keep, the web fill): the poster started still and
        /// nothing re-ran it. The Image follows its EmbedInfo's VideoUrl and a new DataContext with the same poster.
        /// </summary>
        private static void FollowEmbed(FrameworkElement el)
        {
            if (!(el is Image)) return;
            var st = State(el); if (st.OnVideo != null) return;
            st.OnVideo = (s, a) => { if (a.PropertyName == nameof(EmbedInfo.VideoUrl)) Restart(el); };
            Watch(st, el.DataContext as EmbedInfo);
            el.DataContextChanged += (s, a) => { Watch(st, a.NewValue as EmbedInfo); Restart(el); };
        }
        private static void Watch(AnimState st, EmbedInfo em)
        {
            if (ReferenceEquals(st.Embed, em)) return;
            if (st.Embed != null) System.ComponentModel.PropertyChangedEventManager.RemoveHandler(st.Embed, st.OnVideo, nameof(EmbedInfo.VideoUrl));
            st.Embed = em;
            if (em != null) System.ComponentModel.PropertyChangedEventManager.AddHandler(em, st.OnVideo, nameof(EmbedInfo.VideoUrl));
        }
        /// <summary>The same poster, now known to move (or no longer): started again; unchanged → nothing.</summary>
        private static void Restart(FrameworkElement el)
        {
            var url = Moving(el, Still(GetAnimatedSource(el)));
            var st = State(el); if ((AnimatedImage.Candidate(url) ? url : null) == st.Url) return;
            Start(el, url, DecodeWidth(el));
        }

        private static int DecodeWidth(FrameworkElement el)
        {
            var size = !double.IsNaN(el.Width) && el.Width > 0 ? el.Width : !double.IsInfinity(el.MaxWidth) ? el.MaxWidth : 0;
            if (size <= 0) return FillOf(el) != null ? 64 : 0;   // an avatar sized by its slot: the converter's default
            return (int)Math.Ceiling(size <= 64 ? size * Math.Max(1, 2 / ImageConverter.Scale) : size);   // the converter applies the display scale; small images at least 2x overall
        }

        /// <summary>Where AnimatedFill paints: a Shape's Fill, a Border's Background (its corner radius rounds the image: server icons, thumbnails).</summary>
        private static DependencyProperty FillOf(FrameworkElement el) => el is Shape ? Shape.FillProperty : el is Border ? Border.BackgroundProperty : null;

        private static AnimState State(FrameworkElement el)
        {
            var st = (AnimState)el.GetValue(AnimStateProperty);
            if (st == null) { st = new AnimState(); el.SetValue(AnimStateProperty, st); }
            return st;
        }

        private static void Start(FrameworkElement el, string url, int width)
        {
            var st = State(el);
            Stop(el, st); st.Url = AnimatedImage.Candidate(url) ? url : null; st.Width = width; st.Clip = null; st.Loading = false;
            if (st.Url == null) return;
            if (!st.Hooked)
            {
                st.Hooked = true; el.IsVisibleChanged += (s, a) => Apply(el);
                el.Loaded += (s, a) => { Watch(el); HookHover(el); Apply(el); };
                st.Ref = new WeakReference(el); Animating.RemoveAll(w => !w.IsAlive); Animating.Add(st.Ref);
            }
            Watch(el); HookHover(el); Apply(el);
        }

        /// <summary>The hover that moves an `AnimateOnHover` element: its list row (or button) when it sits in one, else itself.</summary>
        private static void HookHover(FrameworkElement el)
        {
            var st = (AnimState)el.GetValue(AnimStateProperty);
            if (st == null || st.Host != null || !GetAnimateOnHover(el) || !el.IsLoaded) return;
            DependencyObject d = el; while (d != null && !(d is ListBoxItem) && !(d is System.Windows.Controls.Primitives.ButtonBase)) d = VisualTreeHelper.GetParent(d);
            st.Host = d as UIElement ?? el;
            st.Host.MouseEnter += (s, a) => Apply(el); st.Host.MouseLeave += (s, a) => Apply(el);
        }

        /// <summary>
        /// Moves while shown: visible, inside its scroll viewer's viewport (a picker grid holds hundreds of realized cells), not paused. Decoded the
        /// first time it is shown, never for a cell scrolled past.
        /// </summary>
        private static void Apply(FrameworkElement el)
        {
            var st = (AnimState)el.GetValue(AnimStateProperty); if (st == null || st.Url == null) return;
            var shown = el.IsVisible && !_paused && InView(el) && (!GetAnimateOnHover(el) || st.Host?.IsMouseOver == true);
            if (shown && st.Clip == null)
            {
                if (st.Loading) return;
                // the size is read now, shown and laid out: at Start a template's own Width was not applied yet (every GIF cell decoded at 0 = full size)
                var width = DecodeWidth(el); if (width <= 0 && el.ActualWidth > 0) width = (int)Math.Ceiling(el.ActualWidth);
                st.Width = width; st.Loading = true; var url = st.Url;
                AnimatedImage.Load(url, st.Width, clip =>
                {
                    if (st.Url != url) return;   // the row was recycled meanwhile
                    st.Loading = false; st.Clip = clip; if (clip != null) Apply(el);
                });
                return;
            }
            var run = shown && st.Clip != null;
            if (!shown) st.Clip = null;   // the clip cache alone holds frames of what is not shown: cells of a replaced list or scrolled past kept them all (743 MB)
            if (run == st.Running) return;
            if (run) { Target(el, st)?.BeginAnimation(TargetProperty(el), st.Clip.Animation); st.Running = true; }
            else Stop(el, st);
        }

        private static ScrollViewer ViewerOf(DependencyObject d)
        {
            for (d = d == null ? null : VisualTreeHelper.GetParent(d); d != null; d = VisualTreeHelper.GetParent(d)) if (d is ScrollViewer sv) return sv;
            return null;
        }
        private static bool InView(FrameworkElement el)
        {
            var sv = ViewerOf(el); if (sv == null || !el.IsVisible) return true;
            try
            {
                var r = el.TransformToAncestor(sv).TransformBounds(new Rect(el.RenderSize));
                return r.Right > 0 && r.Bottom > 0 && r.Left < sv.ActualWidth && r.Top < sv.ActualHeight;
            }
            catch (InvalidOperationException) { return true; }
        }
        private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<ScrollViewer, object> Watched = new System.Runtime.CompilerServices.ConditionalWeakTable<ScrollViewer, object>();
        /// <summary>A scroll re-checks every animated element: one pass over the live list, ≤ a few hundred.</summary>
        private static void Watch(FrameworkElement el)
        {
            var sv = ViewerOf(el); if (sv == null || Watched.TryGetValue(sv, out _)) return;
            Watched.Add(sv, null);
            sv.ScrollChanged += (s, a) =>
            {
                Animating.RemoveAll(w => !w.IsAlive);
                foreach (var w in Animating.ToArray()) if (w.Target is FrameworkElement f && f.IsVisible && IsAncestor(sv, f)) Apply(f);
                foreach (var w in Lives.ToArray()) if (w.Target is Image i && i.IsVisible && IsAncestor(sv, i)) ApplyLive(i);
            };
        }
        private static bool IsAncestor(Visual a, DependencyObject d) { try { return a.IsAncestorOf(d); } catch { return false; } }
        private static void Stop(FrameworkElement el, AnimState st)
        {
            if (!st.Running) return;
            Target(el, st)?.BeginAnimation(TargetProperty(el), null);   // back to the still image (the base value)
            st.Running = false;
        }

        private static IAnimatable Target(FrameworkElement el, AnimState st) => el is Image img ? img : (IAnimatable)st.Brush;
        private static DependencyProperty TargetProperty(FrameworkElement el) => el is Image ? Image.SourceProperty : ImageBrush.ImageSourceProperty;
    }
}

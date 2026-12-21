using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;

namespace DiscordBridge
{
    /// <summary>
    /// The playing video fullscreen (`media.fullscreen`): a borderless black window over the monitor Playnite is on, owned by Playnite's window,
    /// never topmost (a game started meanwhile stays above). The picture is `DiscordBridge_LiveImageStyle`, the bar `DiscordBridge_MediaControlsStyle`
    /// (both from the theme), shown while the mouse moves or the video is paused. Esc or a double-click leaves; Space pauses / plays. The hidden
    /// player takes this window's pixel size meanwhile, so the picture is captured sharp.
    /// </summary>
    public sealed class MediaWindow : Window
    {
        private static MediaWindow _open;
        private readonly BridgeViewModel _vm;
        private readonly ContentControl _bar;
        private readonly DispatcherTimer _hide = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(2500) };

        /// <summary>Shows or closes the one fullscreen window (the VM's `MediaFullscreenChanged`).</summary>
        public static void Set(BridgeViewModel vm, bool on)
        {
            if (!on) { var w = _open; _open = null; w?.Close(); return; }
            if (_open != null || vm.PlayingMedia == null) return;
            _open = new MediaWindow(vm); _open.Show(); _open.Activate();   // the user's own click in Playnite: this window takes the keyboard (Esc, Space)
        }

        private MediaWindow(BridgeViewModel vm)
        {
            _vm = vm;
            Title = "DiscordBridge video"; WindowStyle = WindowStyle.None; ResizeMode = ResizeMode.NoResize; ShowInTaskbar = false; Background = Brushes.Black;
            var owner = Application.Current?.MainWindow;
            if (owner != null && owner.IsVisible) { Owner = owner; WindowStartupLocation = WindowStartupLocation.CenterOwner; }
            Width = 640; Height = 360;   // placed on the owner's monitor first, then maximized there
            var root = new Grid { DataContext = vm, Background = Brushes.Black };
            var picture = new Image { DataContext = vm.PlayingMedia };
            picture.SetResourceReference(StyleProperty, "DiscordBridge_LiveImageStyle");
            picture.SetBinding(TagProperty, new Binding(nameof(MediaPlayback.Live)));
            _bar = new ContentControl { DataContext = vm.PlayingMedia, VerticalAlignment = VerticalAlignment.Bottom };
            _bar.SetResourceReference(StyleProperty, "DiscordBridge_MediaControlsStyle");
            root.Children.Add(picture); root.Children.Add(_bar);
            Content = root;
            _hide.Tick += (s, e) => { _hide.Stop(); if (vm.PlayingMedia?.Paused != true && !_bar.IsMouseOver) { _bar.Visibility = Visibility.Collapsed; Cursor = Cursors.None; } };
            SourceInitialized += (s, e) => WindowState = WindowState.Maximized;
            Loaded += (s, e) => { Sized(); Shown(); };
            SizeChanged += (s, e) => Sized();
            MouseMove += (s, e) => Shown();
            MouseLeftButtonDown += (s, e) => { if (e.ClickCount == 2) Leave(); };
            KeyDown += (s, e) =>
            {
                if (e.Key == Key.Escape) Leave();
                else if (e.Key == Key.Space) { var _ = _vm.RunAsync("media.toggle"); e.Handled = true; }
            };
            Closed += (s, e) => { _hide.Stop(); if (ReferenceEquals(_open, this)) _open = null; _vm.FullscreenClosed(); };
        }

        private void Shown() { _bar.Visibility = Visibility.Visible; Cursor = null; _hide.Stop(); _hide.Start(); }
        private void Leave() { var _ = _vm.RunAsync("media.fullscreen:off"); }
        private void Sized()
        {
            var m = PresentationSource.FromVisual(this)?.CompositionTarget?.TransformToDevice.M11 ?? 1;
            if (ActualWidth > 0) _vm.MediaViewSize((int)Math.Round(ActualWidth * m), (int)Math.Round(ActualHeight * m));
        }
    }
}

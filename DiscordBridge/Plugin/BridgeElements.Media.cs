using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;

namespace DiscordBridge
{
    public static partial class BridgeElements
    {
        /// <summary>
        /// A video's seek bar: `db:BridgeElements.SeekBar="True"` on a Slider whose DataContext is a <see cref="MediaPlayback"/> and whose Value is
        /// bound one-way to `SeekPosition`. While the mouse holds it (a drag, or a press on the track) the position stops following the player; the
        /// release seeks once, to where it was let go.
        /// Slider's own class handler marks a press on the track handled (IsMoveToPointEnabled) before any instance handler: the press is taken with
        /// handledEventsToo, else a player report between press and release moved the bar back and the release sought nowhere. A press on the
        /// track takes no capture of its own: the bar captures, so a release outside it still ends the seek.
        /// </summary>
        public static readonly DependencyProperty SeekBarProperty = DependencyProperty.RegisterAttached("SeekBar", typeof(bool), typeof(BridgeElements), new PropertyMetadata(false, (d, e) =>
        {
            if (!(d is Slider s) || !(bool)e.NewValue) return;
            s.AddHandler(UIElement.PreviewMouseLeftButtonDownEvent, new MouseButtonEventHandler((o, a) =>
            {
                if (!(s.DataContext is MediaPlayback pb)) return;
                pb.BeginSeek();
                if (Mouse.Captured == null) s.CaptureMouse();   // the knob captures for itself right after (its drag): the bar lets go then
            }), true);
            s.AddHandler(UIElement.PreviewMouseLeftButtonUpEvent, new MouseButtonEventHandler((o, a) => { End(s); if (s.IsMouseCaptured) s.ReleaseMouseCapture(); }), true);
            s.LostMouseCapture += (o, a) => { if (Mouse.LeftButton != MouseButtonState.Pressed) End(s); };
        }));
        public static bool GetSeekBar(DependencyObject d) => (bool)d.GetValue(SeekBarProperty);
        public static void SetSeekBar(DependencyObject d, bool v) => d.SetValue(SeekBarProperty, v);
        private static void End(Slider s) { if (s.DataContext is MediaPlayback pb && pb.Seeking) pb.EndSeek(s.Value); }
    }
}

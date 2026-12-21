using System;
using System.Collections.Generic;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;

namespace DiscordBridge
{
    /// <summary>
    /// A voice message's waveform as Discord draws it: rounded bars (`Bars`, heights 0–1), the played share (`Progress`) in `PlayedBrush`, the rest
    /// in `Foreground`. A click seeks `Playback` to that point (only while it plays). Used inside `DiscordBridge_VoiceMessageStyle`.
    /// </summary>
    public sealed class WaveformBars : FrameworkElement
    {
        public static readonly DependencyProperty BarsProperty = DependencyProperty.Register(nameof(Bars), typeof(IList<double>), typeof(WaveformBars), new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.AffectsRender));
        public static readonly DependencyProperty ProgressProperty = DependencyProperty.Register(nameof(Progress), typeof(double), typeof(WaveformBars), new FrameworkPropertyMetadata(0.0, FrameworkPropertyMetadataOptions.AffectsRender));
        public static readonly DependencyProperty ForegroundProperty = DependencyProperty.Register(nameof(Foreground), typeof(Brush), typeof(WaveformBars), new FrameworkPropertyMetadata(Brushes.Gray, FrameworkPropertyMetadataOptions.AffectsRender));
        public static readonly DependencyProperty PlayedBrushProperty = DependencyProperty.Register(nameof(PlayedBrush), typeof(Brush), typeof(WaveformBars), new FrameworkPropertyMetadata(Brushes.White, FrameworkPropertyMetadataOptions.AffectsRender));
        public static readonly DependencyProperty PlaybackProperty = DependencyProperty.Register(nameof(Playback), typeof(MediaPlayback), typeof(WaveformBars), new PropertyMetadata(null, (d, e) => ((WaveformBars)d).Cursor = e.NewValue == null ? null : Cursors.Hand));
        public IList<double> Bars { get => (IList<double>)GetValue(BarsProperty); set => SetValue(BarsProperty, value); }
        public double Progress { get => (double)GetValue(ProgressProperty); set => SetValue(ProgressProperty, value); }
        public Brush Foreground { get => (Brush)GetValue(ForegroundProperty); set => SetValue(ForegroundProperty, value); }
        public Brush PlayedBrush { get => (Brush)GetValue(PlayedBrushProperty); set => SetValue(PlayedBrushProperty, value); }
        public MediaPlayback Playback { get => (MediaPlayback)GetValue(PlaybackProperty); set => SetValue(PlaybackProperty, value); }

        private const double Gap = 2;

        protected override Size MeasureOverride(Size available) => new Size(double.IsInfinity(available.Width) ? 160 : Math.Min(available.Width, 160), double.IsInfinity(available.Height) ? 28 : Math.Min(available.Height, 28));

        protected override void OnRender(DrawingContext dc)
        {
            var bars = Bars; if (bars == null || bars.Count == 0 || ActualWidth <= 0 || ActualHeight <= 0) return;
            dc.DrawRectangle(Brushes.Transparent, null, new Rect(0, 0, ActualWidth, ActualHeight));   // the whole box takes clicks, not only the bars
            var w = Math.Max(1, (ActualWidth - Gap * (bars.Count - 1)) / bars.Count); var lit = Progress * bars.Count;
            for (var i = 0; i < bars.Count; i++)
            {
                var h = Math.Max(w, Math.Max(0, Math.Min(1, bars[i])) * ActualHeight);
                var r = new Rect(i * (w + Gap), (ActualHeight - h) / 2, w, h);
                dc.DrawRoundedRectangle(i < lit ? PlayedBrush : Foreground, null, r, w / 2, w / 2);
            }
        }

        protected override void OnMouseLeftButtonUp(MouseButtonEventArgs e)
        {
            base.OnMouseLeftButtonUp(e);
            var pb = Playback; if (pb == null || pb.Duration <= 0 || ActualWidth <= 0) return;
            var at = Math.Max(0, Math.Min(1, e.GetPosition(this).X / ActualWidth)) * pb.Duration;
            pb.BeginSeek(); pb.EndSeek(at); e.Handled = true;
        }
    }
}

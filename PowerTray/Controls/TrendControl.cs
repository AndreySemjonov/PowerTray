using System.Windows;
using System.Windows.Media;
using MediaBrush = System.Windows.Media.Brush;
using MediaBrushes = System.Windows.Media.Brushes;
using MediaPen = System.Windows.Media.Pen;
using WindowsPoint = System.Windows.Point;

namespace PowerTray.Controls;

// A tiny line of the last readings in a row of a list, the newest on the right. Every reading moves it by about a pixel, so it needs no clock of its own.
public sealed class TrendControl : FrameworkElement
{
    public const int Readings = 60;

    public static readonly DependencyProperty ValuesProperty = DependencyProperty.Register(nameof(Values), typeof(IReadOnlyList<float>), typeof(TrendControl), new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.AffectsRender));
    public static readonly DependencyProperty StrokeProperty = DependencyProperty.Register(nameof(Stroke), typeof(MediaBrush), typeof(TrendControl), new FrameworkPropertyMetadata(MediaBrushes.DodgerBlue, FrameworkPropertyMetadataOptions.AffectsRender));
    // The scale is the highest reading, but not less than this: next to nothing must not look like work.
    public static readonly DependencyProperty LeastProperty = DependencyProperty.Register(nameof(Least), typeof(double), typeof(TrendControl), new FrameworkPropertyMetadata(1d, FrameworkPropertyMetadataOptions.AffectsRender));

    public IReadOnlyList<float>? Values { get => (IReadOnlyList<float>?)GetValue(ValuesProperty); set => SetValue(ValuesProperty, value); }
    public MediaBrush Stroke { get => (MediaBrush)GetValue(StrokeProperty); set => SetValue(StrokeProperty, value); }
    public double Least { get => (double)GetValue(LeastProperty); set => SetValue(LeastProperty, value); }

    protected override void OnRender(DrawingContext context)
    {
        if (Values is not { Count: > 1 } values || ActualWidth <= 0 || ActualHeight <= 2)
        {
            return;
        }

        double scale = Math.Max(Least, values.Max()), step = ActualWidth / (Readings - 1), bottom = ActualHeight - 1;
        WindowsPoint[] points = values.Select((value, i) => new WindowsPoint(ActualWidth - (values.Count - 1 - i) * step, bottom - value / scale * (bottom - 1))).ToArray();
        context.DrawGeometry(GraphCurve.Area(Stroke), null, GraphCurve.Build(points, ActualHeight));
        context.DrawGeometry(null, new MediaPen(Stroke, 1), GraphCurve.Build(points));
    }
}

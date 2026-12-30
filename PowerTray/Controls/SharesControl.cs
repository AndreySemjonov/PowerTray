using System.Windows;
using System.Windows.Media;
using PowerTray.Models;
using MediaBrush = System.Windows.Media.Brush;
using MediaBrushes = System.Windows.Media.Brushes;
using WindowsSize = System.Windows.Size;

namespace PowerTray.Controls;

// One bar of all facts that are a part of the same whole. Takes no room without any.
public sealed class SharesControl : FrameworkElement
{
    private const double BarHeight = 14;

    public static readonly DependencyProperty FactsProperty = DependencyProperty.Register(nameof(Facts), typeof(IReadOnlyList<LiveFact>), typeof(SharesControl), new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.AffectsRender | FrameworkPropertyMetadataOptions.AffectsMeasure));
    public static readonly DependencyProperty FillProperty = DependencyProperty.Register(nameof(Fill), typeof(MediaBrush), typeof(SharesControl), new FrameworkPropertyMetadata(MediaBrushes.MediumPurple, FrameworkPropertyMetadataOptions.AffectsRender));

    public IReadOnlyList<LiveFact>? Facts { get => (IReadOnlyList<LiveFact>?)GetValue(FactsProperty); set => SetValue(FactsProperty, value); }
    public MediaBrush Fill { get => (MediaBrush)GetValue(FillProperty); set => SetValue(FillProperty, value); }

    private LiveFact[] Shares => (Facts ?? []).Where(fact => fact.Share > 0).ToArray();

    protected override WindowsSize MeasureOverride(WindowsSize available) => new(0, Shares.Length > 0 ? BarHeight : 0);

    protected override void OnRender(DrawingContext context)
    {
        LiveFact[] shares = Shares;
        double left = 0, whole = shares.Sum(fact => fact.Share);
        foreach (LiveFact fact in shares)
        {
            double width = fact.Share / whole * ActualWidth;
            context.DrawRectangle(GraphCurve.Fade(Fill, fact.Shade), null, new Rect(left, 0, Math.Max(0, width - 1), ActualHeight));
            left += width;
        }
    }
}

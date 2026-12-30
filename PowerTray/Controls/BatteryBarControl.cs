using System.Windows;
using System.Windows.Media;
using MediaBrush = System.Windows.Media.Brush;
using MediaBrushes = System.Windows.Media.Brushes;

namespace PowerTray.Controls;

// The battery level as a wide bar, with marks such as the charge limits.
public sealed class BatteryBarControl : FrameworkElement
{
    private const double BarHeight = 10;
    private const double MarkOverhang = 3;

    public static readonly DependencyProperty PercentageProperty =
        DependencyProperty.Register(nameof(Percentage), typeof(double), typeof(BatteryBarControl),
            new FrameworkPropertyMetadata(0d, FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty MarksProperty =
        DependencyProperty.Register(nameof(Marks), typeof(IReadOnlyList<int>), typeof(BatteryBarControl),
            new FrameworkPropertyMetadata(Array.Empty<int>(), FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty FillProperty =
        DependencyProperty.Register(nameof(Fill), typeof(MediaBrush), typeof(BatteryBarControl),
            new FrameworkPropertyMetadata(MediaBrushes.DodgerBlue, FrameworkPropertyMetadataOptions.AffectsRender));

    public double Percentage
    {
        get => (double)GetValue(PercentageProperty);
        set => SetValue(PercentageProperty, value);
    }

    public IReadOnlyList<int> Marks
    {
        get => (IReadOnlyList<int>)GetValue(MarksProperty);
        set => SetValue(MarksProperty, value);
    }

    public MediaBrush Fill
    {
        get => (MediaBrush)GetValue(FillProperty);
        set => SetValue(FillProperty, value);
    }

    protected override void OnRender(DrawingContext context)
    {
        double width = ActualWidth;
        MediaBrush track = TryFindResource("MiniBarBg") as MediaBrush ?? MediaBrushes.DimGray;
        MediaBrush text = TryFindResource("TextBrush") as MediaBrush ?? MediaBrushes.White;
        double radius = BarHeight / 2;
        context.DrawRoundedRectangle(track, null, new Rect(0, MarkOverhang, width, BarHeight), radius, radius);
        double filled = width * Math.Clamp(Percentage, 0, 100) / 100;
        if (filled > 0)
        {
            context.PushClip(new RectangleGeometry(new Rect(0, MarkOverhang, width, BarHeight), radius, radius));
            context.DrawRoundedRectangle(Fill, null, new Rect(0, MarkOverhang, Math.Max(filled, BarHeight), BarHeight), radius, radius);
            context.Pop();
        }

        foreach (int mark in Marks ?? [])
        {
            double x = width * Math.Clamp(mark, 0, 100) / 100;
            context.DrawRectangle(text, null, new Rect(Math.Clamp(x - 1, 0, Math.Max(0, width - 2)), 0, 2, BarHeight + 2 * MarkOverhang));
        }
    }
}

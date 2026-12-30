using System.Globalization;
using System.Windows;
using System.Windows.Media;
using MediaBrush = System.Windows.Media.Brush;
using MediaBrushes = System.Windows.Media.Brushes;
using WindowsPoint = System.Windows.Point;

namespace PowerTray.Controls;

public sealed record BatteryMark(double Percent, string Label);

// The battery level as a wide bar, with marks such as the charge limits below it.
public sealed class BatteryBarControl : FrameworkElement
{
    private const double BarHeight = 10;
    private const double MarkOverhang = 3;

    public static readonly DependencyProperty PercentageProperty =
        DependencyProperty.Register(nameof(Percentage), typeof(double), typeof(BatteryBarControl),
            new FrameworkPropertyMetadata(0d, FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty MarksProperty =
        DependencyProperty.Register(nameof(Marks), typeof(IReadOnlyList<BatteryMark>), typeof(BatteryBarControl),
            new FrameworkPropertyMetadata(Array.Empty<BatteryMark>(), FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty FillProperty =
        DependencyProperty.Register(nameof(Fill), typeof(MediaBrush), typeof(BatteryBarControl),
            new FrameworkPropertyMetadata(MediaBrushes.DodgerBlue, FrameworkPropertyMetadataOptions.AffectsRender));

    public double Percentage
    {
        get => (double)GetValue(PercentageProperty);
        set => SetValue(PercentageProperty, value);
    }

    public IReadOnlyList<BatteryMark> Marks
    {
        get => (IReadOnlyList<BatteryMark>)GetValue(MarksProperty);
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
        MediaBrush muted = TryFindResource("MutedTextBrush") as MediaBrush ?? MediaBrushes.Gray;
        double radius = BarHeight / 2;
        context.DrawRoundedRectangle(track, null, new Rect(0, MarkOverhang, width, BarHeight), radius, radius);
        double filled = width * Math.Clamp(Percentage, 0, 100) / 100;
        if (filled > 0)
        {
            context.PushClip(new RectangleGeometry(new Rect(0, MarkOverhang, width, BarHeight), radius, radius));
            context.DrawRoundedRectangle(Fill, null, new Rect(0, MarkOverhang, Math.Max(filled, BarHeight), BarHeight), radius, radius);
            context.Pop();
        }

        foreach (BatteryMark mark in Marks ?? [])
        {
            double x = width * Math.Clamp(mark.Percent, 0, 100) / 100;
            context.DrawRectangle(text, null, new Rect(Math.Clamp(x - 1, 0, Math.Max(0, width - 2)), 0, 2, BarHeight + 2 * MarkOverhang));
            var label = new FormattedText(mark.Label, CultureInfo.CurrentCulture, System.Windows.FlowDirection.LeftToRight, new Typeface("Segoe UI"), 10, muted, 1.0);
            context.DrawText(label, new WindowsPoint(Math.Clamp(x - label.Width / 2, 0, Math.Max(0, width - label.Width)), BarHeight + 2 * MarkOverhang + 1));
        }
    }
}

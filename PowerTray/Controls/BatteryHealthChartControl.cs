using System.Globalization;
using System.Windows;
using System.Windows.Media;
using PowerTray.Services;
using MediaBrush = System.Windows.Media.Brush;
using MediaBrushes = System.Windows.Media.Brushes;
using MediaColor = System.Windows.Media.Color;
using MediaPen = System.Windows.Media.Pen;
using WindowsPoint = System.Windows.Point;

namespace PowerTray.Controls;

// Battery health (full-charge vs design capacity) over real calendar time: one point per saved daily reading.
public sealed class BatteryHealthChartControl : FrameworkElement
{
    private const double LeftAxisWidth = 38;
    private const double RightPadding = 10;
    private const double TopPadding = 8;
    private const double BottomLabelHeight = 20;

    public static readonly DependencyProperty PointsProperty =
        DependencyProperty.Register(nameof(Points), typeof(IReadOnlyList<BatteryHealthPoint>), typeof(BatteryHealthChartControl),
            new FrameworkPropertyMetadata(Array.Empty<BatteryHealthPoint>(), FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty StrokeProperty =
        DependencyProperty.Register(nameof(Stroke), typeof(MediaBrush), typeof(BatteryHealthChartControl),
            new FrameworkPropertyMetadata(MediaBrushes.MediumSeaGreen, FrameworkPropertyMetadataOptions.AffectsRender));

    public IReadOnlyList<BatteryHealthPoint> Points
    {
        get => (IReadOnlyList<BatteryHealthPoint>)GetValue(PointsProperty);
        set => SetValue(PointsProperty, value);
    }

    public MediaBrush Stroke
    {
        get => (MediaBrush)GetValue(StrokeProperty);
        set => SetValue(StrokeProperty, value);
    }

    protected override void OnRender(DrawingContext context)
    {
        base.OnRender(context);
        MediaBrush gridBrush = ResourceBrush("PanelBorder", MediaColor.FromArgb(80, 88, 92, 98));
        MediaBrush mutedBrush = ResourceBrush("MutedTextBrush", MediaColor.FromRgb(175, 178, 184));
        var plot = new Rect(LeftAxisWidth, TopPadding,
            Math.Max(1, ActualWidth - LeftAxisWidth - RightPadding),
            Math.Max(1, ActualHeight - TopPadding - BottomLabelHeight));

        IReadOnlyList<BatteryHealthPoint> points = Points ?? [];
        if (points.Count == 0)
        {
            DrawText(context, "No readings yet", mutedBrush, plot.Left + plot.Width / 2, plot.Top + plot.Height / 2, center: true);
            return;
        }

        // Round the scale out to whole 5% steps so small wear stays visible without exaggerating it.
        double minHealth = points.Min(point => point.HealthPercent);
        double maxHealth = points.Max(point => point.HealthPercent);
        double low = Math.Floor((minHealth - 1) / 5) * 5;
        double high = Math.Min(Math.Ceiling((maxHealth + 1) / 5) * 5, Math.Max(100, maxHealth));

        var gridPen = new MediaPen(gridBrush, 1);
        foreach (double value in new[] { low, (low + high) / 2, high })
        {
            double y = ToY(value, low, high, plot);
            context.DrawLine(gridPen, new WindowsPoint(plot.Left, y), new WindowsPoint(plot.Right, y));
            DrawText(context, $"{value:0.#}%", mutedBrush, plot.Left - 5, y, rightAlign: true);
        }

        DateTime start = points[0].Date;
        double spanDays = Math.Max(1, (points[^1].Date - start).TotalDays);
        string dateFormat = spanDays >= 60 ? "MMM yyyy" : "d MMM";
        double labelY = plot.Bottom + 4 + 6;
        string startLabel = start.ToString(dateFormat, CultureInfo.CurrentCulture);
        if (points.Count == 1)
        {
            DrawText(context, startLabel, mutedBrush, plot.Left + plot.Width / 2, labelY, center: true);
        }
        else
        {
            DrawText(context, startLabel, mutedBrush, plot.Left, labelY);
            DrawText(context, points[^1].Date.ToString(dateFormat, CultureInfo.CurrentCulture), mutedBrush, plot.Right, labelY, rightAlign: true);
        }

        WindowsPoint[] chartPoints = points
            .Select(point => new WindowsPoint(
                points.Count == 1 ? plot.Left + plot.Width / 2 : plot.Left + (point.Date - start).TotalDays / spanDays * plot.Width,
                ToY(point.HealthPercent, low, high, plot)))
            .ToArray();

        var linePen = new MediaPen(Stroke, 2) { LineJoin = PenLineJoin.Round };
        for (int i = 1; i < chartPoints.Length; i++)
        {
            context.DrawLine(linePen, chartPoints[i - 1], chartPoints[i]);
        }

        // Dots only while they stay readable; a long history reads better as a plain line.
        if (chartPoints.Length <= 60)
        {
            foreach (WindowsPoint point in chartPoints)
            {
                context.DrawEllipse(Stroke, null, point, 2.5, 2.5);
            }
        }
    }

    private static double ToY(double value, double low, double high, Rect plot) =>
        plot.Bottom - (value - low) / Math.Max(0.001, high - low) * plot.Height;

    private static void DrawText(DrawingContext context, string text, MediaBrush brush, double x, double centerY, bool rightAlign = false, bool center = false)
    {
        var formatted = new FormattedText(text, CultureInfo.CurrentCulture, System.Windows.FlowDirection.LeftToRight, new Typeface("Segoe UI"), 10, brush, 1.0);
        double left = rightAlign ? x - formatted.Width : center ? x - formatted.Width / 2 : x;
        context.DrawText(formatted, new WindowsPoint(left, centerY - formatted.Height / 2));
    }

    private MediaBrush ResourceBrush(string key, MediaColor fallback) =>
        TryFindResource(key) as SolidColorBrush ?? new SolidColorBrush(fallback);
}

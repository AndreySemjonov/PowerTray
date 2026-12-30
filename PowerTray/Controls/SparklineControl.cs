using System.Windows;
using System.Windows.Media;
using MediaBrush = System.Windows.Media.Brush;
using MediaBrushes = System.Windows.Media.Brushes;
using MediaColor = System.Windows.Media.Color;
using MediaPen = System.Windows.Media.Pen;
using WindowsPoint = System.Windows.Point;

namespace PowerTray.Controls;

// One lane of the Now tab. The lanes share one time axis, so this draws only the line, and its peaks when there is room.
public sealed class SparklineControl : FrameworkElement
{
    private const double SmoothingTension = 0.42;
    private const double TopPadding = 4;
    private const double PeakLabelsFromHeight = 100;

    public static readonly DependencyProperty ValuesProperty =
        DependencyProperty.Register(nameof(Values), typeof(IEnumerable<double?>), typeof(SparklineControl),
            new FrameworkPropertyMetadata(Array.Empty<double?>(), FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty StrokeProperty =
        DependencyProperty.Register(nameof(Stroke), typeof(MediaBrush), typeof(SparklineControl),
            new FrameworkPropertyMetadata(MediaBrushes.DeepSkyBlue, FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty PositionsProperty =
        DependencyProperty.Register(nameof(Positions), typeof(IReadOnlyList<double>), typeof(SparklineControl),
            new FrameworkPropertyMetadata(Array.Empty<double>(), FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty FillProperty =
        DependencyProperty.Register(nameof(Fill), typeof(MediaBrush), typeof(SparklineControl),
            new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty MinimumProperty =
        DependencyProperty.Register(nameof(Minimum), typeof(double), typeof(SparklineControl),
            new FrameworkPropertyMetadata(0d, FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty MaximumProperty =
        DependencyProperty.Register(nameof(Maximum), typeof(double), typeof(SparklineControl),
            new FrameworkPropertyMetadata(100d, FrameworkPropertyMetadataOptions.AffectsRender));

    // A dashed line: values above it are too high.
    public static readonly DependencyProperty LimitProperty =
        DependencyProperty.Register(nameof(Limit), typeof(double?), typeof(SparklineControl),
            new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty StrokeThicknessProperty =
        DependencyProperty.Register(nameof(StrokeThickness), typeof(double), typeof(SparklineControl),
            new FrameworkPropertyMetadata(2d, FrameworkPropertyMetadataOptions.AffectsRender));

    public IEnumerable<double?> Values
    {
        get => (IEnumerable<double?>)GetValue(ValuesProperty);
        set => SetValue(ValuesProperty, value);
    }

    public MediaBrush Stroke
    {
        get => (MediaBrush)GetValue(StrokeProperty);
        set => SetValue(StrokeProperty, value);
    }

    // From 0 (left, 10 minutes ago) to 1 (now), one for every value.
    public IReadOnlyList<double> Positions
    {
        get => (IReadOnlyList<double>)GetValue(PositionsProperty);
        set => SetValue(PositionsProperty, value);
    }

    public MediaBrush? Fill
    {
        get => (MediaBrush?)GetValue(FillProperty);
        set => SetValue(FillProperty, value);
    }

    public double Minimum
    {
        get => (double)GetValue(MinimumProperty);
        set => SetValue(MinimumProperty, value);
    }

    public double Maximum
    {
        get => (double)GetValue(MaximumProperty);
        set => SetValue(MaximumProperty, value);
    }

    public double? Limit
    {
        get => (double?)GetValue(LimitProperty);
        set => SetValue(LimitProperty, value);
    }

    public double StrokeThickness
    {
        get => (double)GetValue(StrokeThicknessProperty);
        set => SetValue(StrokeThicknessProperty, value);
    }

    protected override void OnRender(DrawingContext drawingContext)
    {
        base.OnRender(drawingContext);
        double bottom = Math.Max(TopPadding + 1, ActualHeight - 2);
        double width = Math.Max(1, ActualWidth);
        MediaBrush gridBrush = ResourceBrush("PanelBorder", MediaColor.FromArgb(80, 88, 92, 98), 0.75);
        drawingContext.DrawLine(new MediaPen(gridBrush, 1), new WindowsPoint(0, bottom), new WindowsPoint(width, bottom));

        if (Limit is { } limit && limit > Minimum && limit <= Maximum)
        {
            double y = bottom - (limit - Minimum) / (Maximum - Minimum) * (bottom - TopPadding);
            drawingContext.DrawLine(new MediaPen(ResourceBrush("TitleCloseHover", MediaColor.FromRgb(196, 43, 28)), 1) { DashStyle = DashStyles.Dash }, new WindowsPoint(0, y), new WindowsPoint(width, y));
        }

        (double[] values, double[] positions) = Visible(Values);
        if (values.Length < 2 || Maximum <= Minimum)
        {
            return;
        }

        List<(WindowsPoint Point, double Value)> points = BuildPoints(SmoothValues(values), positions, Minimum, Maximum, width, bottom);
        WindowsPoint[] line = points.Select(point => point.Point).ToArray();
        StreamGeometry geometry = BuildCurveGeometry(line, closeToBottom: false, bottom);
        StreamGeometry areaGeometry = BuildCurveGeometry(line, closeToBottom: true, bottom);
        geometry.Freeze();
        areaGeometry.Freeze();
        if (Fill is not null)
        {
            drawingContext.DrawGeometry(CreateAreaBrush(Fill, line, bottom), null, areaGeometry);
        }

        drawingContext.DrawGeometry(null, CreateCurvePen(Stroke, StrokeThickness), geometry);

        (WindowsPoint Point, double Value) highest = points.MaxBy(point => point.Value);
        (WindowsPoint Point, double Value) lowest = points.MinBy(point => point.Value);
        if (ActualHeight < PeakLabelsFromHeight || highest.Value - lowest.Value < 0.05)
        {
            return;
        }

        MediaBrush textBrush = ResourceBrush("TextBrush", MediaColor.FromRgb(235, 238, 242));
        MediaBrush tooltipBrush = ResourceBrush("TooltipBg", MediaColor.FromArgb(220, 24, 27, 31));
        var plot = new Rect(0, 0, width, bottom);
        var usedLabels = new List<Rect>();
        DrawPeakLabel(drawingContext, highest.Point, highest.Value, Stroke, plot, usedLabels, true, textBrush, tooltipBrush);
        DrawPeakLabel(drawingContext, lowest.Point, lowest.Value, Stroke, plot, usedLabels, false, textBrush, tooltipBrush);
    }

    private (double[] Values, double[] Positions) Visible(IEnumerable<double?>? values)
    {
        var visible = (values ?? []).Zip(Positions ?? [], (value, position) => (Value: value, Position: position)).Where(item => item.Value.HasValue && item.Position is >= 0 and <= 1).ToArray();
        return (visible.Select(item => item.Value!.Value).ToArray(), visible.Select(item => item.Position).ToArray());
    }

    private static List<(WindowsPoint Point, double Value)> BuildPoints(double[] values, double[] positions, double min, double max, double width, double bottom)
    {
        var points = new List<(WindowsPoint Point, double Value)>(values.Length);
        for (int i = 0; i < values.Length; i++)
        {
            double normalized = Math.Clamp((values[i] - min) / (max - min), 0, 1);
            points.Add((new WindowsPoint(positions[i] * (width - 1), bottom - normalized * (bottom - TopPadding)), values[i]));
        }

        return points;
    }

    private static double[] SmoothValues(double[] values)
    {
        if (values.Length < 4)
        {
            return values;
        }

        var smoothed = new double[values.Length];
        smoothed[0] = values[0];
        smoothed[^1] = values[^1];
        for (int i = 1; i < values.Length - 1; i++)
        {
            smoothed[i] = values[i - 1] * 0.24 + values[i] * 0.52 + values[i + 1] * 0.24;
        }

        return smoothed;
    }

    private static StreamGeometry BuildCurveGeometry(IReadOnlyList<WindowsPoint> points, bool closeToBottom, double bottom)
    {
        var geometry = new StreamGeometry();
        using StreamGeometryContext context = geometry.Open();
        if (points.Count == 0)
        {
            return geometry;
        }

        if (closeToBottom)
        {
            context.BeginFigure(new WindowsPoint(points[0].X, bottom), true, true);
            context.LineTo(points[0], true, false);
        }
        else
        {
            context.BeginFigure(points[0], false, false);
        }

        if (points.Count == 1)
        {
            if (closeToBottom)
            {
                context.LineTo(new WindowsPoint(points[0].X, bottom), true, false);
            }

            return geometry;
        }

        for (int i = 0; i < points.Count - 1; i++)
        {
            WindowsPoint previous = i == 0 ? points[i] : points[i - 1];
            WindowsPoint current = points[i];
            WindowsPoint next = points[i + 1];
            WindowsPoint following = i + 2 < points.Count ? points[i + 2] : next;

            var control1 = new WindowsPoint(
                current.X + (next.X - previous.X) * SmoothingTension / 6d,
                current.Y + (next.Y - previous.Y) * SmoothingTension / 6d);
            var control2 = new WindowsPoint(
                next.X - (following.X - current.X) * SmoothingTension / 6d,
                next.Y - (following.Y - current.Y) * SmoothingTension / 6d);
            context.BezierTo(control1, control2, next, true, false);
        }

        if (closeToBottom)
        {
            context.LineTo(new WindowsPoint(points[^1].X, bottom), true, false);
        }

        return geometry;
    }

    private static MediaPen CreateCurvePen(MediaBrush stroke, double thickness) =>
        new(stroke, thickness)
        {
            StartLineCap = PenLineCap.Round,
            EndLineCap = PenLineCap.Round,
            LineJoin = PenLineJoin.Round
        };

    private static MediaBrush CreateAreaBrush(MediaBrush fill, IReadOnlyList<WindowsPoint> points, double baselineY)
    {
        MediaColor color = ResolveBrushColor(fill, MediaColor.FromArgb(70, 74, 168, 255));
        byte strongAlpha = color.A > 0 ? color.A : (byte)70;
        strongAlpha = (byte)Math.Clamp(Math.Max((int)strongAlpha, 86) * 1.3, 0, 180);
        byte midAlpha = (byte)Math.Clamp(strongAlpha * 0.45, 0, 255);
        byte weakAlpha = (byte)Math.Max(0, strongAlpha * 0.01);
        double top = points.Count == 0 ? 0 : Math.Min(baselineY, points.Min(point => point.Y));
        double bottom = Math.Max(baselineY, points.Count == 0 ? baselineY + 1 : points.Max(point => point.Y));
        if (Math.Abs(bottom - top) < 1)
        {
            bottom = top + 1;
        }

        var brush = new LinearGradientBrush
        {
            StartPoint = new WindowsPoint(0, top),
            EndPoint = new WindowsPoint(0, bottom),
            MappingMode = BrushMappingMode.Absolute
        };

        brush.GradientStops.Add(new GradientStop(MediaColor.FromArgb(strongAlpha, color.R, color.G, color.B), 0));
        brush.GradientStops.Add(new GradientStop(MediaColor.FromArgb(midAlpha, color.R, color.G, color.B), 0.45));
        brush.GradientStops.Add(new GradientStop(MediaColor.FromArgb(weakAlpha, color.R, color.G, color.B), 1));
        brush.Freeze();
        return brush;
    }

    private static MediaColor ResolveBrushColor(MediaBrush brush, MediaColor fallback)
    {
        if (brush is SolidColorBrush solid)
        {
            return solid.Color;
        }

        if (brush is LinearGradientBrush gradient && gradient.GradientStops.Count > 0)
        {
            return gradient.GradientStops
                .OrderByDescending(stop => stop.Color.A)
                .First()
                .Color;
        }

        return fallback;
    }

    private static void DrawPeakLabel(DrawingContext context, WindowsPoint point, double value, MediaBrush accent, Rect plot, List<Rect> usedLabels, bool preferAbove, MediaBrush textBrush, MediaBrush backgroundBrush)
    {
        string text = Math.Abs(value) >= 10 ? value.ToString("N0") : value.ToString("N1");
        var formatted = new FormattedText(
            text,
            System.Globalization.CultureInfo.CurrentCulture,
            System.Windows.FlowDirection.LeftToRight,
            new Typeface("Segoe UI Semibold"),
            9,
            textBrush,
            1.0);

        if (ChartLabels.Place(new System.Windows.Size(formatted.Width + 8, formatted.Height + 3), point, plot, usedLabels, 4, preferAbove) is not { } label)
        {
            return;
        }

        usedLabels.Add(label);
        context.DrawRoundedRectangle(backgroundBrush, new MediaPen(accent, 1), label, 3, 3);
        context.DrawText(formatted, new WindowsPoint(label.X + 4, label.Y));
    }

    private MediaBrush ResourceBrush(string key, MediaColor fallback, double opacity = 1)
    {
        if (TryFindResource(key) is SolidColorBrush brush)
        {
            return opacity >= 0.999 ? brush : new SolidColorBrush(WithOpacity(brush.Color, opacity));
        }

        return new SolidColorBrush(WithOpacity(fallback, opacity));
    }

    private static MediaColor WithOpacity(MediaColor color, double opacity) =>
        MediaColor.FromArgb((byte)Math.Clamp(opacity * 255, 0, 255), color.R, color.G, color.B);
}

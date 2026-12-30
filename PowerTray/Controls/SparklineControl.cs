using System.Windows;
using System.Windows.Media;
using MediaBrush = System.Windows.Media.Brush;
using MediaBrushes = System.Windows.Media.Brushes;
using MediaColor = System.Windows.Media.Color;
using MediaPen = System.Windows.Media.Pen;
using WindowsPoint = System.Windows.Point;

namespace PowerTray.Controls;

public sealed class SparklineControl : FrameworkElement
{
    private const double SmoothingTension = 0.42;

    private static class Layout
    {
        public const double LeftPadding = 10;
        public const double RightAxisWidth = 34;
        public const double TopPadding = 4;
        public const double BottomLabelHeight = 34;
        public const double RightAxisLabelGap = 5;
    }

    public static readonly DependencyProperty ValuesProperty =
        DependencyProperty.Register(nameof(Values), typeof(IEnumerable<double?>), typeof(SparklineControl),
            new FrameworkPropertyMetadata(Array.Empty<double?>(), FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty StrokeProperty =
        DependencyProperty.Register(nameof(Stroke), typeof(MediaBrush), typeof(SparklineControl),
            new FrameworkPropertyMetadata(MediaBrushes.DeepSkyBlue, FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty SecondaryValuesProperty =
        DependencyProperty.Register(nameof(SecondaryValues), typeof(IEnumerable<double?>), typeof(SparklineControl),
            new FrameworkPropertyMetadata(Array.Empty<double?>(), FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty SecondaryStrokeProperty =
        DependencyProperty.Register(nameof(SecondaryStroke), typeof(MediaBrush), typeof(SparklineControl),
            new FrameworkPropertyMetadata(MediaBrushes.MediumAquamarine, FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty PositionsProperty =
        DependencyProperty.Register(nameof(Positions), typeof(IReadOnlyList<double>), typeof(SparklineControl),
            new FrameworkPropertyMetadata(Array.Empty<double>(), FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty FillProperty =
        DependencyProperty.Register(nameof(Fill), typeof(MediaBrush), typeof(SparklineControl),
            new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty MinimumProperty =
        DependencyProperty.Register(nameof(Minimum), typeof(double?), typeof(SparklineControl),
            new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty MaximumProperty =
        DependencyProperty.Register(nameof(Maximum), typeof(double?), typeof(SparklineControl),
            new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.AffectsRender));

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

    public IEnumerable<double?> SecondaryValues
    {
        get => (IEnumerable<double?>)GetValue(SecondaryValuesProperty);
        set => SetValue(SecondaryValuesProperty, value);
    }

    public MediaBrush SecondaryStroke
    {
        get => (MediaBrush)GetValue(SecondaryStrokeProperty);
        set => SetValue(SecondaryStrokeProperty, value);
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

    public double? Minimum
    {
        get => (double?)GetValue(MinimumProperty);
        set => SetValue(MinimumProperty, value);
    }

    public double? Maximum
    {
        get => (double?)GetValue(MaximumProperty);
        set => SetValue(MaximumProperty, value);
    }

    protected override void OnRender(DrawingContext drawingContext)
    {
        base.OnRender(drawingContext);
        double plotHeight = Math.Max(1, ActualHeight - Layout.TopPadding - Layout.BottomLabelHeight);
        double plotWidth = Math.Max(1, ActualWidth - Layout.LeftPadding - Layout.RightAxisWidth);
        MediaBrush gridBrush = ResourceBrush("PanelBorder", MediaColor.FromArgb(80, 88, 92, 98), 0.75);
        MediaBrush mutedBrush = ResourceBrush("MutedTextBrush", MediaColor.FromRgb(175, 178, 184));
        MediaBrush textBrush = ResourceBrush("TextBrush", MediaColor.FromRgb(235, 238, 242));
        MediaBrush tooltipBrush = ResourceBrush("TooltipBg", MediaColor.FromArgb(220, 24, 27, 31));
        var gridPen = new MediaPen(gridBrush, 1);
        for (int i = 1; i <= 3; i++)
        {
            double y = Layout.TopPadding + i * plotHeight / 4d;
            drawingContext.DrawLine(gridPen, new WindowsPoint(Layout.LeftPadding, y), new WindowsPoint(Layout.LeftPadding + plotWidth, y));
        }

        (double[] values, double[] positions) = Visible(Values);
        (double[] secondaryValues, double[] secondaryPositions) = Visible(SecondaryValues);
        double[] scaleValues = values.Concat(secondaryValues).ToArray();
        DrawTimeLabels(drawingContext, Layout.LeftPadding, plotWidth, Layout.TopPadding + plotHeight + 7, mutedBrush);
        if (scaleValues.Length < 2 || ActualWidth <= 1 || ActualHeight <= 1)
        {
            var pen = new MediaPen(gridBrush, 1);
            drawingContext.DrawLine(pen, new WindowsPoint(Layout.LeftPadding, Layout.TopPadding + plotHeight / 2), new WindowsPoint(Layout.LeftPadding + plotWidth, Layout.TopPadding + plotHeight / 2));
            return;
        }

        double[] displayValues = SmoothValues(values);
        double[] displaySecondaryValues = SmoothValues(secondaryValues);
        double[] displayScaleValues = displayValues.Concat(displaySecondaryValues).ToArray();
        double min = Minimum ?? displayScaleValues.Min();
        double max = Maximum ?? displayScaleValues.Max();
        bool isFlat = Math.Abs(max - min) < 0.001;
        if (isFlat)
        {
            max = min + 1;
        }

        List<(WindowsPoint Point, double Value)> points = BuildPoints(displayValues, positions, min, max, Layout.LeftPadding, plotWidth, Layout.TopPadding, plotHeight);
        List<(WindowsPoint Point, double Value)> secondaryPoints = BuildPoints(displaySecondaryValues, secondaryPositions, min, max, Layout.LeftPadding, plotWidth, Layout.TopPadding, plotHeight);

        bool flatZero = values.All(v => Math.Abs(v) < 0.05);
        if (points.Count >= 2)
        {
            StreamGeometry geometry = BuildCurveGeometry(points.Select(p => p.Point).ToArray(), closeToBottom: false, Layout.TopPadding + plotHeight);
            StreamGeometry areaGeometry = BuildCurveGeometry(points.Select(p => p.Point).ToArray(), closeToBottom: true, Layout.TopPadding + plotHeight);
            geometry.Freeze();
            areaGeometry.Freeze();
            if (Fill is not null && !flatZero)
            {
                drawingContext.DrawGeometry(CreateAreaBrush(Fill, points.Select(point => point.Point).ToArray(), Layout.TopPadding + plotHeight), null, areaGeometry);
            }

            drawingContext.DrawGeometry(null, CreateCurvePen(Stroke), geometry);
        }

        if (secondaryPoints.Count >= 2)
        {
            StreamGeometry secondaryGeometry = BuildCurveGeometry(secondaryPoints.Select(p => p.Point).ToArray(), closeToBottom: false, Layout.TopPadding + plotHeight);
            secondaryGeometry.Freeze();
            drawingContext.DrawGeometry(null, CreateCurvePen(SecondaryStroke), secondaryGeometry);
        }

        var axisPen = new MediaPen(gridBrush, 1);
        drawingContext.DrawLine(axisPen, new WindowsPoint(Layout.LeftPadding, Layout.TopPadding + plotHeight), new WindowsPoint(Layout.LeftPadding + plotWidth, Layout.TopPadding + plotHeight));
        drawingContext.DrawLine(axisPen, new WindowsPoint(Layout.LeftPadding + plotWidth, Layout.TopPadding), new WindowsPoint(Layout.LeftPadding + plotWidth, Layout.TopPadding + plotHeight));

        DrawLabel(drawingContext, max, mutedBrush, Layout.LeftPadding + plotWidth + Layout.RightAxisLabelGap, Layout.TopPadding - 1);
        DrawLabel(drawingContext, (max + min) / 2d, mutedBrush, Layout.LeftPadding + plotWidth + Layout.RightAxisLabelGap, Layout.TopPadding + plotHeight / 2d - 7);
        DrawLabel(drawingContext, min, mutedBrush, Layout.LeftPadding + plotWidth + Layout.RightAxisLabelGap, Layout.TopPadding + plotHeight - 14);

        var plot = new Rect(Layout.LeftPadding, 0, plotWidth, Layout.TopPadding + plotHeight);
        var usedLabels = new List<Rect>();
        if (secondaryPoints.Count > 2 && !isFlat)
        {
            DrawSeriesMaxLabel(drawingContext, points, Stroke, plot, usedLabels, true, textBrush, tooltipBrush);
            DrawSeriesMaxLabel(drawingContext, secondaryPoints, SecondaryStroke, plot, usedLabels, false, textBrush, tooltipBrush);
        }
        else if (points.Count > 2 && !isFlat)
        {
            int maxIndex = 0;
            int minIndex = 0;
            for (int i = 1; i < points.Count; i++)
            {
                if (points[i].Value > points[maxIndex].Value)
                {
                    maxIndex = i;
                }

                if (points[i].Value < points[minIndex].Value)
                {
                    minIndex = i;
                }
            }

            DrawPeakLabel(drawingContext, points[maxIndex].Point, points[maxIndex].Value, Stroke, plot, usedLabels, true, textBrush, tooltipBrush);
            DrawPeakLabel(drawingContext, points[minIndex].Point, points[minIndex].Value, Stroke, plot, usedLabels, false, textBrush, tooltipBrush);
        }
    }

    private static void DrawSeriesMaxLabel(DrawingContext context, IReadOnlyList<(WindowsPoint Point, double Value)> points, MediaBrush accent, Rect plot, List<Rect> usedLabels, bool preferAbove, MediaBrush textBrush, MediaBrush backgroundBrush)
    {
        if (points.Count == 0)
        {
            return;
        }

        int maxIndex = 0;
        for (int i = 1; i < points.Count; i++)
        {
            if (points[i].Value > points[maxIndex].Value)
            {
                maxIndex = i;
            }
        }

        DrawPeakLabel(context, points[maxIndex].Point, points[maxIndex].Value, accent, plot, usedLabels, preferAbove, textBrush, backgroundBrush);
    }

    private (double[] Values, double[] Positions) Visible(IEnumerable<double?>? values)
    {
        var visible = (values ?? []).Zip(Positions ?? [], (value, position) => (Value: value, Position: position)).Where(item => item.Value.HasValue && item.Position is >= 0 and <= 1).ToArray();
        return (visible.Select(item => item.Value!.Value).ToArray(), visible.Select(item => item.Position).ToArray());
    }

    private static List<(WindowsPoint Point, double Value)> BuildPoints(double[] values, double[] positions, double min, double max, double leftPadding, double plotWidth, double topPadding, double plotHeight)
    {
        var points = new List<(WindowsPoint Point, double Value)>(values.Length);
        for (int i = 0; i < values.Length; i++)
        {
            double x = leftPadding + positions[i] * (plotWidth - 1);
            double normalized = Math.Clamp((values[i] - min) / (max - min), 0, 1);
            double y = topPadding + plotHeight - normalized * (plotHeight - 4);
            points.Add((new WindowsPoint(x, y), values[i]));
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

    private static MediaPen CreateCurvePen(MediaBrush stroke) =>
        new(stroke, 2)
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

    private static void DrawLabel(DrawingContext context, double value, MediaBrush brush, double x, double y)
    {
        string text = Math.Abs(value) >= 10 ? value.ToString("N0") : value.ToString("N1");
        var formatted = new FormattedText(
            text,
            System.Globalization.CultureInfo.CurrentCulture,
            System.Windows.FlowDirection.LeftToRight,
            new Typeface("Segoe UI"),
            10,
            brush,
            1.0);
        context.DrawText(formatted, new WindowsPoint(x, y));
    }

    private static void DrawPeakLabel(DrawingContext context, WindowsPoint point, double value, MediaBrush accent, Rect plot, List<Rect> usedLabels, bool preferAbove, MediaBrush textBrush, MediaBrush backgroundBrush)
    {
        string text = Math.Abs(value) >= 10 ? value.ToString("N0") : value.ToString("N1");
        var formatted = new FormattedText(
            text,
            System.Globalization.CultureInfo.CurrentCulture,
            System.Windows.FlowDirection.LeftToRight,
            new Typeface("Segoe UI Semibold"),
            8,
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

    private static void DrawTimeLabels(DrawingContext context, double left, double width, double y, MediaBrush brush)
    {
        string[] labels = ["10m", "8m", "6m", "4m", "2m", "Now"];
        for (int i = 0; i < labels.Length; i++)
        {
            double x = left + i * width / (labels.Length - 1);
            var formatted = new FormattedText(
                labels[i],
                System.Globalization.CultureInfo.CurrentCulture,
                System.Windows.FlowDirection.LeftToRight,
                new Typeface("Segoe UI"),
                10,
                brush,
                1.0);
            if (i == labels.Length - 1)
            {
                x -= formatted.Width;
            }
            else if (i > 0)
            {
                x -= formatted.Width / 2;
            }

            context.DrawText(formatted, new WindowsPoint(x, y));
        }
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

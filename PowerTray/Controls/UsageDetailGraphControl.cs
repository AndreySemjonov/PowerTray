using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using PowerTray.Models;
using MediaBrush = System.Windows.Media.Brush;
using MediaBrushes = System.Windows.Media.Brushes;
using MediaColor = System.Windows.Media.Color;
using MediaPen = System.Windows.Media.Pen;
using WindowsPoint = System.Windows.Point;

namespace PowerTray.Controls;

public sealed class UsageDetailGraphControl : FrameworkElement
{
    private static class Layout
    {
        public const double PeakLabelHeadroomMultiplier = 1.08;
        public const double LeftPadding = 4;
        public const double TopPadding = 8;
        public const double RightAxisWidth = 45;
        public const double BottomLabelHeight = 28;
        public const double RightAxisLabelGap = 7;
        public const double TimeLabelTopGap = 8;
        public const double PeakMarkerRadius = 3.7;
        public const double PeakLabelHorizontalPadding = 10;
        public const double PeakLabelVerticalPadding = 5;
        public const double PeakLabelGap = 8;
        public const double PeakLabelMinWidth = 70;
        public const double PeakLabelMaxWidth = 150;
    }

    private static class Typography
    {
        public const double PeakLabelSize = 9;
        public const double AxisLabelSize = 10;
        public const double TimeLabelSize = 10;
    }

    public static readonly DependencyProperty ValuesProperty =
        DependencyProperty.Register(nameof(Values), typeof(IEnumerable<double?>), typeof(UsageDetailGraphControl),
            new FrameworkPropertyMetadata(Array.Empty<double?>(), FrameworkPropertyMetadataOptions.AffectsRender));

    // One per value: a red line below those that are true.
    public static readonly DependencyProperty MarksProperty =
        DependencyProperty.Register(nameof(Marks), typeof(IReadOnlyList<bool>), typeof(UsageDetailGraphControl),
            new FrameworkPropertyMetadata(Array.Empty<bool>(), FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty PeaksProperty =
        DependencyProperty.Register(nameof(Peaks), typeof(IEnumerable<UsagePeakInfo>), typeof(UsageDetailGraphControl),
            new FrameworkPropertyMetadata(Array.Empty<UsagePeakInfo>(), FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty StrokeProperty =
        DependencyProperty.Register(nameof(Stroke), typeof(MediaBrush), typeof(UsageDetailGraphControl),
            new FrameworkPropertyMetadata(MediaBrushes.DeepSkyBlue, FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty FillProperty =
        DependencyProperty.Register(nameof(Fill), typeof(MediaBrush), typeof(UsageDetailGraphControl),
            new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty MaxPointsProperty =
        DependencyProperty.Register(nameof(MaxPoints), typeof(int), typeof(UsageDetailGraphControl),
            new FrameworkPropertyMetadata(300, FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty AxisUnitProperty =
        DependencyProperty.Register(nameof(AxisUnit), typeof(string), typeof(UsageDetailGraphControl),
            new FrameworkPropertyMetadata("%", FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty AxisFormatProperty =
        DependencyProperty.Register(nameof(AxisFormat), typeof(string), typeof(UsageDetailGraphControl),
            new FrameworkPropertyMetadata("N0", FrameworkPropertyMetadataOptions.AffectsRender));

    // The end of the scale. Without one it follows the values, up to 100.
    public static readonly DependencyProperty MaximumProperty =
        DependencyProperty.Register(nameof(Maximum), typeof(double), typeof(UsageDetailGraphControl),
            new FrameworkPropertyMetadata(double.NaN, FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty IsSignedProperty =
        DependencyProperty.Register(nameof(IsSigned), typeof(bool), typeof(UsageDetailGraphControl),
            new FrameworkPropertyMetadata(false, FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty SmoothLineProperty =
        DependencyProperty.Register(nameof(SmoothLine), typeof(bool), typeof(UsageDetailGraphControl),
            new FrameworkPropertyMetadata(false, FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty TimeLabelsProperty =
        DependencyProperty.Register(nameof(TimeLabels), typeof(IReadOnlyList<string>), typeof(UsageDetailGraphControl),
            new FrameworkPropertyMetadata(new[] { "10m", "8m", "6m", "4m", "2m", "Now" }, FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty BreakAtGapsProperty =
        DependencyProperty.Register(nameof(BreakAtGaps), typeof(bool), typeof(UsageDetailGraphControl),
            new FrameworkPropertyMetadata(false, FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty OverlayValuesProperty =
        DependencyProperty.Register(nameof(OverlayValues), typeof(IEnumerable<double?>), typeof(UsageDetailGraphControl),
            new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty OverlayStrokeProperty =
        DependencyProperty.Register(nameof(OverlayStroke), typeof(MediaBrush), typeof(UsageDetailGraphControl),
            new FrameworkPropertyMetadata(MediaBrushes.Orange, FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty SelectionProperty =
        DependencyProperty.Register(nameof(Selection), typeof(GraphSelection), typeof(UsageDetailGraphControl),
            new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty SelectCommandProperty =
        DependencyProperty.Register(nameof(SelectCommand), typeof(ICommand), typeof(UsageDetailGraphControl),
            new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty SelectsOnClickProperty =
        DependencyProperty.Register(nameof(SelectsOnClick), typeof(bool), typeof(UsageDetailGraphControl));

    private double? _dragStartX;
    private double _dragX;

    // One label per equal step from the left edge to the right edge.
    public IReadOnlyList<string> TimeLabels
    {
        get => (IReadOnlyList<string>)GetValue(TimeLabelsProperty);
        set => SetValue(TimeLabelsProperty, value);
    }

    // Leaves missing values empty instead of drawing a straight line over them.
    public bool BreakAtGaps
    {
        get => (bool)GetValue(BreakAtGapsProperty);
        set => SetValue(BreakAtGapsProperty, value);
    }

    // A second line on the same scale, for example one app out of the total.
    public IEnumerable<double?>? OverlayValues
    {
        get => (IEnumerable<double?>?)GetValue(OverlayValuesProperty);
        set => SetValue(OverlayValuesProperty, value);
    }

    public MediaBrush OverlayStroke
    {
        get => (MediaBrush)GetValue(OverlayStrokeProperty);
        set => SetValue(OverlayStrokeProperty, value);
    }

    public GraphSelection? Selection
    {
        get => (GraphSelection?)GetValue(SelectionProperty);
        set => SetValue(SelectionProperty, value);
    }

    // A plain click selects its own point.
    public bool SelectsOnClick
    {
        get => (bool)GetValue(SelectsOnClickProperty);
        set => SetValue(SelectsOnClickProperty, value);
    }

    // Gets a GraphSelection after a drag, and null after a plain click unless SelectsOnClick is on.
    public ICommand? SelectCommand
    {
        get => (ICommand?)GetValue(SelectCommandProperty);
        set => SetValue(SelectCommandProperty, value);
    }

    public IEnumerable<double?> Values
    {
        get => (IEnumerable<double?>)GetValue(ValuesProperty);
        set => SetValue(ValuesProperty, value);
    }

    public IReadOnlyList<bool> Marks
    {
        get => (IReadOnlyList<bool>)GetValue(MarksProperty);
        set => SetValue(MarksProperty, value);
    }

    public IEnumerable<UsagePeakInfo> Peaks
    {
        get => (IEnumerable<UsagePeakInfo>)GetValue(PeaksProperty);
        set => SetValue(PeaksProperty, value);
    }

    public MediaBrush Stroke
    {
        get => (MediaBrush)GetValue(StrokeProperty);
        set => SetValue(StrokeProperty, value);
    }

    public MediaBrush? Fill
    {
        get => (MediaBrush?)GetValue(FillProperty);
        set => SetValue(FillProperty, value);
    }

    public int MaxPoints
    {
        get => (int)GetValue(MaxPointsProperty);
        set => SetValue(MaxPointsProperty, value);
    }

    public string AxisUnit
    {
        get => (string)GetValue(AxisUnitProperty);
        set => SetValue(AxisUnitProperty, value);
    }

    public string AxisFormat
    {
        get => (string)GetValue(AxisFormatProperty);
        set => SetValue(AxisFormatProperty, value);
    }

    public double Maximum
    {
        get => (double)GetValue(MaximumProperty);
        set => SetValue(MaximumProperty, value);
    }

    public bool IsSigned
    {
        get => (bool)GetValue(IsSignedProperty);
        set => SetValue(IsSignedProperty, value);
    }

    public bool SmoothLine
    {
        get => (bool)GetValue(SmoothLineProperty);
        set => SetValue(SmoothLineProperty, value);
    }

    protected override void OnMouseLeftButtonDown(MouseButtonEventArgs e)
    {
        base.OnMouseLeftButtonDown(e);
        if (SelectCommand is not null && CaptureMouse())
        {
            _dragStartX = _dragX = e.GetPosition(this).X;
            e.Handled = true;
        }
    }

    protected override void OnMouseMove(System.Windows.Input.MouseEventArgs e)
    {
        base.OnMouseMove(e);
        if (_dragStartX is not null)
        {
            _dragX = e.GetPosition(this).X;
            InvalidateVisual();
        }
    }

    protected override void OnMouseLeftButtonUp(MouseButtonEventArgs e)
    {
        base.OnMouseLeftButtonUp(e);
        if (_dragStartX is null)
        {
            return;
        }

        GraphSelection? selection = DragSelection() ?? (SelectsOnClick ? SelectionBetween(_dragX, _dragX, ActualWidth, MaxPoints) : null);
        ReleaseMouseCapture();
        SelectCommand?.Execute(selection);
        e.Handled = true;
    }

    protected override void OnLostMouseCapture(System.Windows.Input.MouseEventArgs e)
    {
        base.OnLostMouseCapture(e);
        _dragStartX = null;
        InvalidateVisual();
    }

    private GraphSelection? DragSelection() =>
        _dragStartX is { } startX && Math.Abs(_dragX - startX) >= SystemParameters.MinimumHorizontalDragDistance
            ? SelectionBetween(startX, _dragX, ActualWidth, MaxPoints)
            : null;

    public static GraphSelection SelectionBetween(double x1, double x2, double controlWidth, int maxPoints)
    {
        double plotWidth = Math.Max(2, controlWidth - Layout.LeftPadding - Layout.RightAxisWidth);
        int last = Math.Max(2, maxPoints) - 1;
        int Slot(double x) => (int)Math.Round(Math.Clamp((x - Layout.LeftPadding) / (plotWidth - 1), 0, 1) * last);
        return new GraphSelection(Slot(Math.Min(x1, x2)), Slot(Math.Max(x1, x2)));
    }

    private void DrawSelection(DrawingContext context, double plotWidth, double plotHeight)
    {
        if ((_dragStartX is null ? Selection : DragSelection()) is not { } selection)
        {
            return;
        }

        int last = Math.Max(2, MaxPoints) - 1;
        double left = Layout.LeftPadding + selection.First * (plotWidth - 1) / last;
        double right = Layout.LeftPadding + selection.Last * (plotWidth - 1) / last;
        MediaBrush fill = ResourceBrush("SelectionBrush", MediaColor.FromArgb(70, 74, 168, 255), 0.22);
        context.DrawRectangle(fill, new MediaPen(Stroke, 1), new Rect(left, Layout.TopPadding, Math.Max(2, right - left), plotHeight));
    }

    protected override void OnRender(DrawingContext drawingContext)
    {
        base.OnRender(drawingContext);
        var bounds = new Rect(0, 0, ActualWidth, ActualHeight);
        if (bounds.Width <= 1 || bounds.Height <= 1)
        {
            return;
        }

        if (SelectCommand is not null)
        {
            // Empty areas take the mouse only when something is drawn there.
            drawingContext.DrawRectangle(MediaBrushes.Transparent, null, bounds);
        }

        double plotWidth = Math.Max(1, bounds.Width - Layout.LeftPadding - Layout.RightAxisWidth);
        double plotHeight = Math.Max(1, bounds.Height - Layout.TopPadding - Layout.BottomLabelHeight);
        double plotBottom = Layout.TopPadding + plotHeight;

        int maxPoints = Math.Max(2, MaxPoints);
        double?[] raw = Values?.TakeLast(maxPoints).ToArray() ?? [];
        int originalCount = Values?.Count() ?? raw.Length;
        int firstVisibleIndex = Math.Max(0, originalCount - raw.Length);
        GraphScale scale = Maximum > 0 ? new GraphScale(0, Maximum) : CalculateScale(raw, IsSigned);
        double zeroY = MapValueToY(0, scale, Layout.TopPadding, plotHeight);
        double?[] displayRaw = SmoothLine ? SmoothValues(raw) : raw;

        MediaBrush gridBrush = ResourceBrush("PanelBorder", MediaColor.FromArgb(62, 94, 101, 111), 0.7);
        MediaBrush mutedBrush = ResourceBrush("MutedTextBrush", MediaColor.FromRgb(183, 188, 196));
        MediaBrush textBrush = ResourceBrush("TextBrush", MediaColor.FromRgb(240, 244, 248));
        MediaBrush tooltipBrush = ResourceBrush("TooltipBg", MediaColor.FromArgb(230, 25, 30, 36));

        DrawGrid(drawingContext, Layout.LeftPadding, Layout.TopPadding, plotWidth, plotHeight, gridBrush);
        DrawAxisLabels(drawingContext, Layout.LeftPadding + plotWidth + Layout.RightAxisLabelGap, Layout.TopPadding, plotHeight, scale, AxisUnit, AxisFormat, mutedBrush);
        DrawTimeLabels(drawingContext, Layout.LeftPadding, plotWidth, plotBottom + Layout.TimeLabelTopGap, TimeLabels, mutedBrush);
        DrawSelection(drawingContext, plotWidth, plotHeight);

        var points = BuildPoints(displayRaw, firstVisibleIndex, maxPoints, scale, Layout.LeftPadding, Layout.TopPadding, plotWidth, plotHeight);

        if (points.Count < 2)
        {
            var emptyPen = new MediaPen(gridBrush, 1);
            drawingContext.DrawLine(emptyPen, new WindowsPoint(Layout.LeftPadding, zeroY), new WindowsPoint(Layout.LeftPadding + plotWidth, zeroY));
            return;
        }

        MediaBrush? areaBrush = CreateAreaBrush(Fill, points, zeroY);
        foreach (IReadOnlyList<(int Index, WindowsPoint Point, double Value)> run in SplitAtGaps(points))
        {
            DrawArea(drawingContext, run, zeroY, areaBrush);
            DrawLine(drawingContext, run, Stroke);
        }

        if (OverlayValues?.TakeLast(maxPoints).ToArray() is { Length: > 0 } overlay)
        {
            var overlayPoints = BuildPoints(SmoothLine ? SmoothValues(overlay) : overlay, 0, maxPoints, scale, Layout.LeftPadding, Layout.TopPadding, plotWidth, plotHeight);
            foreach (IReadOnlyList<(int Index, WindowsPoint Point, double Value)> run in SplitAtGaps(overlayPoints))
            {
                DrawLine(drawingContext, run, OverlayStroke);
            }
        }

        double slotWidth = plotWidth / maxPoints;
        for (int i = 0; i < Marks.Count; i++)
        {
            if (Marks[i])
            {
                drawingContext.DrawRectangle(ResourceBrush("TitleCloseHover", MediaColor.FromRgb(196, 43, 28)), null, new Rect(Layout.LeftPadding + i * slotWidth, plotBottom, Math.Max(2, slotWidth), 4));
            }
        }

        DrawPeaks(drawingContext, points, new Rect(Layout.LeftPadding, Layout.TopPadding, plotWidth, plotHeight), textBrush, tooltipBrush);
    }

    private IEnumerable<IReadOnlyList<(int Index, WindowsPoint Point, double Value)>> SplitAtGaps(List<(int Index, WindowsPoint Point, double Value)> points)
    {
        int start = 0;
        for (int i = 1; i <= points.Count; i++)
        {
            if (i == points.Count || (BreakAtGaps && points[i].Index != points[i - 1].Index + 1))
            {
                yield return points.GetRange(start, i - start);
                start = i;
            }
        }
    }

    private void DrawArea(DrawingContext context, IReadOnlyList<(int Index, WindowsPoint Point, double Value)> points, double baselineY, MediaBrush? fill)
    {
        if (fill is null)
        {
            return;
        }

        var geometry = new StreamGeometry();
        using StreamGeometryContext stream = geometry.Open();
        stream.BeginFigure(new WindowsPoint(points[0].Point.X, baselineY), true, true);
        stream.LineTo(points[0].Point, true, false);
        AppendLineSegments(stream, points);

        stream.LineTo(new WindowsPoint(points[^1].Point.X, baselineY), true, false);
        geometry.Freeze();
        context.DrawGeometry(fill, null, geometry);
    }

    private MediaBrush? CreateAreaBrush(MediaBrush? fill, IReadOnlyList<(int Index, WindowsPoint Point, double Value)> points, double baselineY)
    {
        if (fill is null)
        {
            return null;
        }

        MediaColor color = ResolveBrushColor(fill, MediaColor.FromArgb(84, 245, 170, 45));
        byte strongAlpha = color.A > 0 ? color.A : (byte)84;
        if (!IsSigned)
        {
            strongAlpha = 119;
        }

        byte midAlpha = (byte)Math.Clamp(strongAlpha * 0.45, 0, 255);
        byte weakAlpha = (byte)Math.Max(0, strongAlpha * 0.01);
        double top = Math.Min(baselineY, points.Min(point => point.Point.Y));
        double bottom = Math.Max(baselineY, points.Max(point => point.Point.Y));
        if (Math.Abs(bottom - top) < 1)
        {
            bottom = top + 1;
        }

        double baselineOffset = Math.Clamp((baselineY - top) / (bottom - top), 0, 1);

        var brush = new LinearGradientBrush
        {
            StartPoint = new WindowsPoint(0, top),
            EndPoint = new WindowsPoint(0, bottom),
            MappingMode = BrushMappingMode.Absolute
        };

        if (IsSigned)
        {
            brush.GradientStops.Add(new GradientStop(MediaColor.FromArgb(strongAlpha, color.R, color.G, color.B), 0));
            brush.GradientStops.Add(new GradientStop(MediaColor.FromArgb(weakAlpha, color.R, color.G, color.B), baselineOffset));
            brush.GradientStops.Add(new GradientStop(MediaColor.FromArgb(strongAlpha, color.R, color.G, color.B), 1));
        }
        else
        {
            brush.GradientStops.Add(new GradientStop(MediaColor.FromArgb(strongAlpha, color.R, color.G, color.B), 0));
            brush.GradientStops.Add(new GradientStop(MediaColor.FromArgb(midAlpha, color.R, color.G, color.B), 0.45));
            brush.GradientStops.Add(new GradientStop(MediaColor.FromArgb(weakAlpha, color.R, color.G, color.B), 1));
        }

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

    private void DrawLine(DrawingContext context, IReadOnlyList<(int Index, WindowsPoint Point, double Value)> points, MediaBrush stroke)
    {
        var geometry = new StreamGeometry();
        using StreamGeometryContext stream = geometry.Open();
        stream.BeginFigure(points[0].Point, false, false);
        AppendLineSegments(stream, points);

        geometry.Freeze();
        context.DrawGeometry(null, CreateCurvePen(stroke), geometry);
    }

    private void AppendLineSegments(StreamGeometryContext stream, IReadOnlyList<(int Index, WindowsPoint Point, double Value)> points)
    {
        if (!SmoothLine || points.Count < 4)
        {
            for (int i = 1; i < points.Count; i++)
            {
                stream.LineTo(points[i].Point, true, false);
            }

            return;
        }

        for (int i = 0; i < points.Count - 1; i++)
        {
            WindowsPoint p0 = i == 0 ? points[i].Point : points[i - 1].Point;
            WindowsPoint p1 = points[i].Point;
            WindowsPoint p2 = points[i + 1].Point;
            WindowsPoint p3 = i + 2 < points.Count ? points[i + 2].Point : p2;

            WindowsPoint control1 = new(p1.X + (p2.X - p0.X) / 6d, p1.Y + (p2.Y - p0.Y) / 6d);
            WindowsPoint control2 = new(p2.X - (p3.X - p1.X) / 6d, p2.Y - (p3.Y - p1.Y) / 6d);
            stream.BezierTo(control1, control2, p2, true, false);
        }
    }

    private static double?[] SmoothValues(IReadOnlyList<double?> values)
    {
        if (values.Count < 4)
        {
            return values.ToArray();
        }

        int[] weights = [1, 2, 4, 2, 1];
        var smoothed = new double?[values.Count];
        for (int i = 0; i < values.Count; i++)
        {
            if (!values[i].HasValue)
            {
                continue;
            }

            double sum = 0;
            int weightSum = 0;
            for (int offset = -2; offset <= 2; offset++)
            {
                int index = i + offset;
                if (index < 0 || index >= values.Count || values[index] is not { } value)
                {
                    continue;
                }

                int weight = weights[offset + 2];
                sum += value * weight;
                weightSum += weight;
            }

            smoothed[i] = weightSum > 0 ? sum / weightSum : values[i];
        }

        return smoothed;
    }

    private void DrawPeaks(DrawingContext context, IReadOnlyList<(int Index, WindowsPoint Point, double Value)> points, Rect plot, MediaBrush textBrush, MediaBrush backgroundBrush)
    {
        Dictionary<int, WindowsPoint> pointsByIndex = points.ToDictionary(point => point.Index, point => point.Point);
        var usedLabelRects = new List<Rect>();
        foreach (UsagePeakInfo peak in (Peaks ?? []).OrderBy(p => p.Rank))
        {
            if (!pointsByIndex.TryGetValue(peak.Index, out WindowsPoint point))
            {
                continue;
            }

            context.DrawEllipse(backgroundBrush, new MediaPen(Stroke, 1.4), point, Layout.PeakMarkerRadius, Layout.PeakMarkerRadius);
            DrawPeakLabel(context, peak.LabelText, point, plot, usedLabelRects, textBrush, backgroundBrush);
        }
    }

    private void DrawPeakLabel(DrawingContext context, string text, WindowsPoint point, Rect plot, List<Rect> usedLabelRects, MediaBrush textBrush, MediaBrush backgroundBrush)
    {
        var formatted = new FormattedText(
            text,
            System.Globalization.CultureInfo.CurrentCulture,
            System.Windows.FlowDirection.LeftToRight,
            new Typeface("Segoe UI Semibold"),
            Typography.PeakLabelSize,
            textBrush,
            1.0)
        {
            MaxTextWidth = Math.Min(Layout.PeakLabelMaxWidth, Math.Max(Layout.PeakLabelMinWidth, plot.Width - Layout.PeakLabelMinWidth)),
            Trimming = TextTrimming.CharacterEllipsis
        };

        var size = new System.Windows.Size(formatted.Width + Layout.PeakLabelHorizontalPadding, formatted.Height + Layout.PeakLabelVerticalPadding);
        if (ChartLabels.Place(size, point, plot, usedLabelRects, Layout.PeakLabelGap) is not { } labelRect)
        {
            return;
        }

        usedLabelRects.Add(labelRect);
        context.DrawRoundedRectangle(backgroundBrush, new MediaPen(Stroke, 1), labelRect, 4, 4);
        context.DrawText(formatted, new WindowsPoint(labelRect.X + 5, labelRect.Y + 2));
    }

    private static List<(int Index, WindowsPoint Point, double Value)> BuildPoints(
        IReadOnlyList<double?> values,
        int firstVisibleIndex,
        int maxPoints,
        GraphScale scale,
        double left,
        double top,
        double width,
        double height)
    {
        var points = new List<(int Index, WindowsPoint Point, double Value)>();
        int slotCount = Math.Max(2, maxPoints);
        int firstSlot = Math.Max(0, slotCount - values.Count);
        for (int i = 0; i < values.Count; i++)
        {
            if (values[i] is not { } value)
            {
                continue;
            }

            value = Math.Clamp(value, scale.Minimum, scale.Maximum);
            int slot = firstSlot + i;
            double x = left + slot * (width - 1) / (slotCount - 1);
            double y = MapValueToY(value, scale, top, height);
            points.Add((firstVisibleIndex + i, new WindowsPoint(x, y), value));
        }

        return points;
    }

    private static GraphScale CalculateScale(IEnumerable<double?> values, bool signed)
    {
        double[] visible = values.Where(v => v.HasValue).Select(v => v!.Value).ToArray();
        if (signed)
        {
            double positiveMaximum = visible.Where(value => value > 0).DefaultIfEmpty(0).Max();
            double negativeMinimum = visible.Where(value => value < 0).DefaultIfEmpty(0).Min();
            double signedMaximum = positiveMaximum > 0.05
                ? RoundScaleMaximum(Math.Clamp(positiveMaximum * Layout.PeakLabelHeadroomMultiplier, 5, 100))
                : 0;
            double signedMinimum = negativeMinimum < -0.05
                ? -RoundScaleMaximum(Math.Clamp(Math.Abs(negativeMinimum) * Layout.PeakLabelHeadroomMultiplier, 5, 100))
                : 0;

            if (Math.Abs(signedMaximum - signedMinimum) < 1)
            {
                signedMaximum = 10;
            }

            return new GraphScale(signedMinimum, signedMaximum);
        }

        double maximum = visible.Select(v => Math.Clamp(v, 0, 100)).DefaultIfEmpty(0).Max();
        if (maximum <= 0.05)
        {
            return new GraphScale(0, 2);
        }

        return new GraphScale(0, RoundScaleMaximum(Math.Clamp(maximum * Layout.PeakLabelHeadroomMultiplier, 2, 100)));
    }

    private static double RoundScaleMaximum(double target)
    {
        double step = target switch
        {
            <= 12 => 1,
            <= 20 => 2.5,
            <= 60 => 2.5,
            _ => 5
        };

        return Math.Clamp(Math.Ceiling(target / step) * step, 1, 100);
    }

    private static double MapValueToY(double value, GraphScale scale, double top, double height)
    {
        double range = scale.Maximum - scale.Minimum;
        return top + height - Math.Clamp((value - scale.Minimum) / range, 0, 1) * (height - 4);
    }

    private static void DrawGrid(DrawingContext context, double left, double top, double width, double height, MediaBrush gridBrush)
    {
        var gridPen = new MediaPen(gridBrush, 1)
        {
            DashStyle = new DashStyle([4, 4], 0)
        };
        for (int i = 0; i <= 4; i++)
        {
            double y = top + i * height / 4d;
            context.DrawLine(gridPen, new WindowsPoint(left, y), new WindowsPoint(left + width, y));
        }

        var axisPen = new MediaPen(gridBrush, 1);
        context.DrawLine(axisPen, new WindowsPoint(left, top + height), new WindowsPoint(left + width, top + height));
        context.DrawLine(axisPen, new WindowsPoint(left + width, top), new WindowsPoint(left + width, top + height));
    }

    private static void DrawAxisLabels(DrawingContext context, double x, double top, double height, GraphScale scale, string unit, string format, MediaBrush brush)
    {
        string[] labels =
        [
            FormatAxisValue(scale.Maximum, unit, format),
            FormatAxisValue(scale.Minimum + (scale.Maximum - scale.Minimum) * 0.75, unit, format),
            FormatAxisValue(scale.Minimum + (scale.Maximum - scale.Minimum) * 0.5, unit, format),
            FormatAxisValue(scale.Minimum + (scale.Maximum - scale.Minimum) * 0.25, unit, format),
            FormatAxisValue(scale.Minimum, unit, format)
        ];
        for (int i = 0; i < labels.Length; i++)
        {
            double y = top + i * height / 4d - 7;
            if (i == labels.Length - 1)
            {
                y -= 1;
            }

            DrawText(context, labels[i], brush, x, y, "Segoe UI", Typography.AxisLabelSize);
        }
    }

    private static string FormatAxisValue(double value, string unit, string format)
    {
        string effectiveFormat = value >= 10 && format == "N1" ? "N0" : format;
        return $"{value.ToString(effectiveFormat)}{unit}";
    }

    private static void DrawTimeLabels(DrawingContext context, double left, double width, double y, IReadOnlyList<string> labels, MediaBrush brush)
    {
        for (int i = 0; i < labels.Count; i++)
        {
            var formatted = CreateText(labels[i], brush, "Segoe UI", Typography.TimeLabelSize);
            double x = left + i * width / (labels.Count - 1);
            if (i == labels.Count - 1)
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

    private static void DrawText(DrawingContext context, string text, MediaBrush brush, double x, double y, string fontFamily, double size) =>
        context.DrawText(CreateText(text, brush, fontFamily, size), new WindowsPoint(x, y));

    private static FormattedText CreateText(string text, MediaBrush brush, string fontFamily, double size) =>
        new(
            text,
            System.Globalization.CultureInfo.CurrentCulture,
            System.Windows.FlowDirection.LeftToRight,
            new Typeface(fontFamily),
            size,
            brush,
            1.0);

    private static MediaPen CreateCurvePen(MediaBrush stroke) =>
        new(stroke, 2)
        {
            StartLineCap = PenLineCap.Round,
            EndLineCap = PenLineCap.Round,
            LineJoin = PenLineJoin.Round
        };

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

    private readonly record struct GraphScale(double Minimum, double Maximum);
}

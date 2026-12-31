using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using PowerTray.Models;
using MediaBrush = System.Windows.Media.Brush;
using MediaBrushes = System.Windows.Media.Brushes;
using MediaPen = System.Windows.Media.Pen;
using WindowsPoint = System.Windows.Point;

namespace PowerTray.Controls;

// A graph of a time that is over: it stands still, tells the value under the mouse, and lets a part of the time be chosen.
public sealed class UsageDetailGraphControl : FrameworkElement
{
    private const double HeadroomMultiplier = 1.08;
    private const double LeftPadding = 4, TopPadding = 8, RightAxisWidth = 45, BottomLabelHeight = 28;
    private const double StripHeight = 4;
    private const double EventWidth = 10;
    private const int ShownEvents = 5;

    public static readonly DependencyProperty ValuesProperty = Register<IReadOnlyList<double?>>(nameof(Values), []);
    // One per value: a red line below those that are true.
    public static readonly DependencyProperty MarksProperty = Register<IReadOnlyList<bool>>(nameof(Marks), []);
    public static readonly DependencyProperty PeaksProperty = Register<IReadOnlyList<UsagePeakInfo>>(nameof(Peaks), []);
    // Times with something special behind the line: sleep, or the charger.
    public static readonly DependencyProperty BandsProperty = Register<IReadOnlyList<GraphBand>>(nameof(Bands), []);
    // Moments worth a small mark: an alert, another power plan.
    public static readonly DependencyProperty EventsProperty = Register<IReadOnlyList<GraphEvent>>(nameof(Events), []);
    public static readonly DependencyProperty StrokeProperty = Register<MediaBrush>(nameof(Stroke), MediaBrushes.DeepSkyBlue);
    public static readonly DependencyProperty MaxPointsProperty = Register(nameof(MaxPoints), 300);
    // The time of the left edge, and how long one value stands for.
    public static readonly DependencyProperty StartProperty = Register(nameof(Start), default(DateTimeOffset));
    public static readonly DependencyProperty SlotProperty = Register(nameof(Slot), TimeSpan.Zero);
    public static readonly DependencyProperty AxisUnitProperty = Register(nameof(AxisUnit), "%");
    public static readonly DependencyProperty AxisFormatProperty = Register(nameof(AxisFormat), "N0");
    // The ends of the scale. Without a maximum it follows the values, up to 100.
    public static readonly DependencyProperty MinimumProperty = Register(nameof(Minimum), 0d);
    public static readonly DependencyProperty MaximumProperty = Register(nameof(Maximum), double.NaN);
    public static readonly DependencyProperty IsSignedProperty = Register(nameof(IsSigned), false);
    // One label per equal step from the left edge to the right edge.
    public static readonly DependencyProperty TimeLabelsProperty = Register<IReadOnlyList<string>>(nameof(TimeLabels), ["10m", "8m", "6m", "4m", "2m", "Now"]);
    // Leaves missing values empty instead of drawing a line over them.
    public static readonly DependencyProperty BreakAtGapsProperty = Register(nameof(BreakAtGaps), false);
    // A second line on the same scale, for example one app out of the total.
    public static readonly DependencyProperty OverlayValuesProperty = Register<IReadOnlyList<double?>?>(nameof(OverlayValues), null);
    public static readonly DependencyProperty OverlayStrokeProperty = Register<MediaBrush>(nameof(OverlayStroke), MediaBrushes.Orange);
    // A dashed line for the time to come.
    public static readonly DependencyProperty ForecastProperty = Register<IReadOnlyList<double?>>(nameof(Forecast), []);
    public static readonly DependencyProperty SelectionProperty = Register<GraphSelection?>(nameof(Selection), null);
    // Gets a GraphSelection after a drag, and null after a plain click unless SelectsOnClick is on.
    public static readonly DependencyProperty SelectCommandProperty = Register<ICommand?>(nameof(SelectCommand), null);
    // A plain click selects its own point.
    public static readonly DependencyProperty SelectsOnClickProperty = Register(nameof(SelectsOnClick), false);

    // The chosen time and the point under the mouse. They change often, the graph behind them does not.
    private readonly DrawingVisual _front = new();
    private IReadOnlyList<IReadOnlyList<WindowsPoint>> _runs = [];
    private IReadOnlyList<(double X, GraphEvent[] Events)> _eventMarks = [];
    private (double Minimum, double Maximum) _scale;
    private double? _dragStartX;
    private double _dragX;

    public UsageDetailGraphControl() => AddVisualChild(_front);

    public IReadOnlyList<double?> Values { get => (IReadOnlyList<double?>)GetValue(ValuesProperty); set => SetValue(ValuesProperty, value); }
    public IReadOnlyList<bool> Marks { get => (IReadOnlyList<bool>)GetValue(MarksProperty); set => SetValue(MarksProperty, value); }
    public IReadOnlyList<UsagePeakInfo> Peaks { get => (IReadOnlyList<UsagePeakInfo>)GetValue(PeaksProperty); set => SetValue(PeaksProperty, value); }
    public IReadOnlyList<GraphBand> Bands { get => (IReadOnlyList<GraphBand>)GetValue(BandsProperty); set => SetValue(BandsProperty, value); }
    public IReadOnlyList<GraphEvent> Events { get => (IReadOnlyList<GraphEvent>)GetValue(EventsProperty); set => SetValue(EventsProperty, value); }
    public MediaBrush Stroke { get => (MediaBrush)GetValue(StrokeProperty); set => SetValue(StrokeProperty, value); }
    public int MaxPoints { get => (int)GetValue(MaxPointsProperty); set => SetValue(MaxPointsProperty, value); }
    public DateTimeOffset Start { get => (DateTimeOffset)GetValue(StartProperty); set => SetValue(StartProperty, value); }
    public TimeSpan Slot { get => (TimeSpan)GetValue(SlotProperty); set => SetValue(SlotProperty, value); }
    public string AxisUnit { get => (string)GetValue(AxisUnitProperty); set => SetValue(AxisUnitProperty, value); }
    public string AxisFormat { get => (string)GetValue(AxisFormatProperty); set => SetValue(AxisFormatProperty, value); }
    public double Minimum { get => (double)GetValue(MinimumProperty); set => SetValue(MinimumProperty, value); }
    public double Maximum { get => (double)GetValue(MaximumProperty); set => SetValue(MaximumProperty, value); }
    public bool IsSigned { get => (bool)GetValue(IsSignedProperty); set => SetValue(IsSignedProperty, value); }
    public IReadOnlyList<string> TimeLabels { get => (IReadOnlyList<string>)GetValue(TimeLabelsProperty); set => SetValue(TimeLabelsProperty, value); }
    public bool BreakAtGaps { get => (bool)GetValue(BreakAtGapsProperty); set => SetValue(BreakAtGapsProperty, value); }
    public IReadOnlyList<double?>? OverlayValues { get => (IReadOnlyList<double?>?)GetValue(OverlayValuesProperty); set => SetValue(OverlayValuesProperty, value); }
    public IReadOnlyList<double?> Forecast { get => (IReadOnlyList<double?>)GetValue(ForecastProperty); set => SetValue(ForecastProperty, value); }
    public MediaBrush OverlayStroke { get => (MediaBrush)GetValue(OverlayStrokeProperty); set => SetValue(OverlayStrokeProperty, value); }
    public GraphSelection? Selection { get => (GraphSelection?)GetValue(SelectionProperty); set => SetValue(SelectionProperty, value); }
    public ICommand? SelectCommand { get => (ICommand?)GetValue(SelectCommandProperty); set => SetValue(SelectCommandProperty, value); }
    public bool SelectsOnClick { get => (bool)GetValue(SelectsOnClickProperty); set => SetValue(SelectsOnClickProperty, value); }

    protected override int VisualChildrenCount => 1;

    protected override Visual GetVisualChild(int index) => _front;

    private int Count => Math.Max(2, MaxPoints);

    private Rect Plot => new(LeftPadding, TopPadding, Math.Max(2, ActualWidth - LeftPadding - RightAxisWidth), Math.Max(5, ActualHeight - TopPadding - BottomLabelHeight));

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
        _dragX = e.GetPosition(this).X;
        DrawFront();
    }

    protected override void OnMouseLeave(System.Windows.Input.MouseEventArgs e)
    {
        base.OnMouseLeave(e);
        DrawFront();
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
        DrawFront();
    }

    private GraphSelection? DragSelection() =>
        _dragStartX is { } startX && Math.Abs(_dragX - startX) >= SystemParameters.MinimumHorizontalDragDistance
            ? SelectionBetween(startX, _dragX, ActualWidth, MaxPoints)
            : null;

    public static GraphSelection SelectionBetween(double x1, double x2, double controlWidth, int maxPoints)
    {
        double plotWidth = Math.Max(2, controlWidth - LeftPadding - RightAxisWidth);
        int last = Math.Max(2, maxPoints) - 1;
        int SlotAt(double x) => (int)Math.Round(Math.Clamp((x - LeftPadding) / (plotWidth - 1), 0, 1) * last);
        return new GraphSelection(SlotAt(Math.Min(x1, x2)), SlotAt(Math.Max(x1, x2)));
    }

    protected override void OnRender(DrawingContext context)
    {
        base.OnRender(context);
        (_runs, _eventMarks) = ([], []);
        if (ActualWidth > 1 && ActualHeight > 1)
        {
            // Empty areas take the mouse only when something is drawn there.
            context.DrawRectangle(MediaBrushes.Transparent, null, new Rect(RenderSize));
            _scale = Maximum > Minimum ? (Minimum, Maximum) : CalculateScale(Values, IsSigned);
            DrawBack(context);
            DrawBands(context);
            DrawEvents(context);
            DrawLines(context);
        }

        DrawFront();
    }

    private double X(double index) => Plot.Left + index * (Plot.Width - 1) / (Count - 1);

    // A little room at the top, for lines at the end of the scale.
    private double Y(double value) => Plot.Bottom - Math.Clamp((value - _scale.Minimum) / (_scale.Maximum - _scale.Minimum), 0, 1) * (Plot.Height - 4);

    private MediaBrush Resource(string key) => GraphCurve.Find(this, key);

    private void DrawBack(DrawingContext context)
    {
        Rect plot = Plot;
        MediaBrush grid = Resource("PanelBorder"), muted = Resource("MutedTextBrush");
        var faint = new MediaPen(GraphCurve.Fade(grid, 0.55), 1);
        const int rows = 4;
        for (int i = 0; i <= rows; i++)
        {
            double y = Math.Round(plot.Top + i * plot.Height / rows) + 0.5;
            if (i is > 0 and < rows)
            {
                context.DrawLine(faint, new WindowsPoint(plot.Left, y), new WindowsPoint(plot.Right, y));
            }

            double value = _scale.Maximum - (_scale.Maximum - _scale.Minimum) * i / rows;
            context.DrawText(GraphCurve.Text(this, value.ToString(value >= 10 && AxisFormat == "N1" ? "N0" : AxisFormat) + AxisUnit, muted, 10), new WindowsPoint(plot.Right + 7, y - 7));
        }

        for (int i = 0; i < TimeLabels.Count; i++)
        {
            double x = plot.Left + i * plot.Width / (TimeLabels.Count - 1);
            if (i > 0 && i < TimeLabels.Count - 1)
            {
                context.DrawLine(faint, new WindowsPoint(Math.Round(x) + 0.5, plot.Top), new WindowsPoint(Math.Round(x) + 0.5, plot.Bottom));
            }

            FormattedText label = GraphCurve.Text(this, TimeLabels[i], muted, 10);
            context.DrawText(label, new WindowsPoint(i == 0 ? x : i == TimeLabels.Count - 1 ? x - label.Width : x - label.Width / 2, plot.Bottom + 8));
        }

        context.DrawRoundedRectangle(null, new MediaPen(grid, 1), new Rect(plot.Left + 0.5, plot.Top + 0.5, plot.Width, plot.Height), 3, 3);
    }

    private void DrawBands(DrawingContext context)
    {
        Rect plot = Plot;
        foreach (GraphBand band in Slot > TimeSpan.Zero ? Bands.Where(band => band.Kind != GraphBandKind.Plan) : [])
        {
            double left = Math.Clamp(X((band.From - Start) / Slot - 0.5), plot.Left, plot.Right), right = Math.Clamp(X((band.To - Start) / Slot - 0.5), plot.Left, plot.Right);
            if (right <= left)
            {
                continue;
            }

            if (band.Kind != GraphBandKind.Sleep)
            {
                string color = band.Kind switch { GraphBandKind.Charging => "GoodAccentBrush", GraphBandKind.Held => "GpuAccentBrush", _ => "BatteryAccentBrush" };
                context.DrawRectangle(Resource(color), null, new Rect(left, plot.Bottom - StripHeight, right - left, StripHeight));
                continue;
            }

            context.DrawRectangle(GraphCurve.Fade(Resource("MutedTextBrush"), 0.13), null, new Rect(left, plot.Top + 1, right - left, plot.Height - 1));
            FormattedText text = GraphCurve.Text(this, "Sleep", Resource("MutedTextBrush"), 10);
            if (text.Width + 8 < right - left)
            {
                context.DrawText(text, new WindowsPoint((left + right - text.Width) / 2, plot.Top + 5));
            }
        }
    }

    private void DrawEvents(DrawingContext context)
    {
        if (Events.Count == 0 || Slot <= TimeSpan.Zero)
        {
            return;
        }

        Rect plot = Plot;
        _eventMarks = GroupEvents(Events.Select(item => (X((item.At - Start) / Slot - 0.5), item)).Where(item => item.Item1 >= plot.Left && item.Item1 <= plot.Right));
        MediaBrush brush = Resource("MutedTextBrush");
        var line = new MediaPen(GraphCurve.Fade(brush, 0.45), 1) { DashStyle = DashStyles.Dot };
        foreach ((double x, _) in _eventMarks)
        {
            context.DrawLine(line, new WindowsPoint(x, plot.Top), new WindowsPoint(x, plot.Bottom));
            var flag = new StreamGeometry();
            using (StreamGeometryContext shape = flag.Open())
            {
                shape.BeginFigure(new WindowsPoint(x - EventWidth / 2, plot.Top - 7), true, true);
                shape.PolyLineTo([new WindowsPoint(x + EventWidth / 2, plot.Top - 7), new WindowsPoint(x, plot.Top)], false, false);
            }

            context.DrawGeometry(brush, null, flag);
        }
    }

    // Marks that would cover each other are one, at the first of them.
    public static IReadOnlyList<(double X, GraphEvent[] Events)> GroupEvents(IEnumerable<(double X, GraphEvent Event)> events)
    {
        var groups = new List<(double X, List<GraphEvent> Events)>();
        foreach ((double x, GraphEvent item) in events.OrderBy(item => item.X))
        {
            if (groups.Count == 0 || x - groups[^1].X >= EventWidth)
            {
                groups.Add((x, []));
            }

            groups[^1].Events.Add(item);
        }

        return groups.Select(group => (group.X, group.Events.ToArray())).ToArray();
    }

    private void DrawEventText(DrawingContext context, Rect plot, bool isBelow)
    {
        (double x, GraphEvent[] events) = _eventMarks.Where(mark => Math.Abs(mark.X - _dragX) <= EventWidth * 0.75).OrderBy(mark => Math.Abs(mark.X - _dragX)).FirstOrDefault();
        if (events is null)
        {
            return;
        }

        string time = Slot * Count > TimeSpan.FromDays(1) ? "ddd HH:mm" : "HH:mm";
        string more = events.Length > ShownEvents ? $"\nand {events.Length - ShownEvents} more" : "";
        FormattedText text = GraphCurve.Text(this, string.Join("\n", events.Take(ShownEvents).Select(item => $"{item.At.ToLocalTime().ToString(time)}  {item.Text}")) + more, Resource("TextBrush"));
        text.MaxTextWidth = Math.Max(40, plot.Width - 12);
        double left = Math.Clamp(x - text.Width / 2 - 6, plot.Left, Math.Max(plot.Left, plot.Right - text.Width - 12)), top = isBelow ? Math.Max(plot.Top, plot.Bottom - text.Height - 12) : plot.Top + 4;
        context.DrawRoundedRectangle(Resource("TooltipBg"), new MediaPen(Resource("MutedTextBrush"), 1), new Rect(left, top, text.Width + 12, text.Height + 6), 4, 4);
        context.DrawText(text, new WindowsPoint(left + 6, top + 3));
    }

    private void DrawLines(DrawingContext context)
    {
        double zero = Y(Math.Max(0, _scale.Minimum));
        _runs = Runs(Values).ToArray();
        MediaBrush area = GraphCurve.Area(Stroke);
        foreach (IReadOnlyList<WindowsPoint> run in _runs)
        {
            context.DrawGeometry(area, null, GraphCurve.Build(run, zero));
            context.DrawGeometry(null, new MediaPen(Stroke, 1.8) { LineJoin = PenLineJoin.Round }, GraphCurve.Build(run));
        }

        foreach (IReadOnlyList<WindowsPoint> run in Runs(OverlayValues ?? []))
        {
            context.DrawGeometry(null, new MediaPen(OverlayStroke, 1.8) { LineJoin = PenLineJoin.Round }, GraphCurve.Build(run));
        }

        foreach (IReadOnlyList<WindowsPoint> run in Runs(Forecast).ToArray())
        {
            context.DrawGeometry(null, new MediaPen(Stroke, 1.6) { DashStyle = DashStyles.Dash }, GraphCurve.Build(run));
            _runs = [.. _runs, run]; // For the value under the mouse.
        }

        double width = Plot.Width / Count;
        for (int i = 0; i < Marks.Count; i++)
        {
            if (Marks[i])
            {
                context.DrawRectangle(Resource("TitleCloseHover"), null, new Rect(Plot.Left + i * width, Plot.Bottom, Math.Max(2, width), StripHeight));
            }
        }

        DrawPeaks(context);
    }

    // Unbroken parts. A single value between two gaps gets the width of its time, or nobody would see it.
    private IEnumerable<IReadOnlyList<WindowsPoint>> Runs(IReadOnlyList<double?> values)
    {
        var run = new List<WindowsPoint>();
        for (int i = 0; i <= Math.Min(values.Count, Count); i++)
        {
            if (i < values.Count && i < Count && values[i] is { } value)
            {
                run.Add(new WindowsPoint(X(i), Y(value)));
            }
            else if (run.Count > 0 && (BreakAtGaps || i == Math.Min(values.Count, Count)))
            {
                yield return run.Count > 1 ? run : [new(Math.Max(Plot.Left, run[0].X - 1.5), run[0].Y), new(run[0].X + 1.5, run[0].Y)];
                run = [];
            }
        }
    }

    private void DrawPeaks(DrawingContext context)
    {
        var used = new List<Rect>();
        foreach (UsagePeakInfo peak in Peaks.OrderBy(peak => peak.Rank))
        {
            if (peak.Index >= Values.Count || Values[peak.Index] is not { } value)
            {
                continue;
            }

            var point = new WindowsPoint(X(peak.Index), Y(value));
            context.DrawEllipse(Resource("TooltipBg"), new MediaPen(Stroke, 1.4), point, 3.7, 3.7);
            FormattedText text = GraphCurve.Text(this, peak.LabelText, Resource("TextBrush"), 9);
            if (ChartLabels.Place(new System.Windows.Size(text.Width + 10, text.Height + 5), point, Plot, used, 8) is { } place)
            {
                used.Add(place);
                context.DrawRoundedRectangle(Resource("TooltipBg"), new MediaPen(Stroke, 1), place, 4, 4);
                context.DrawText(text, new WindowsPoint(place.X + 5, place.Y + 2));
            }
        }
    }

    private void DrawFront()
    {
        using DrawingContext context = _front.RenderOpen();
        Rect plot = Plot;
        if ((_dragStartX is null ? Selection : DragSelection()) is { } selection)
        {
            context.DrawRectangle(GraphCurve.Fade(Resource("SelectionBrush"), 0.45), new MediaPen(Stroke, 1), new Rect(X(selection.First), plot.Top, Math.Max(2, X(selection.Last) - X(selection.First)), plot.Height));
        }

        if (!IsMouseOver || _dragStartX is not null)
        {
            return;
        }

        double? line = _runs.Select(run => GraphCurve.HeightAt(run, _dragX)).FirstOrDefault(height => height is not null);
        // Away from the value, which is beside the line.
        DrawEventText(context, plot, isBelow: line < (plot.Top + plot.Bottom) / 2);
        if (line is not { } height)
        {
            return;
        }

        double value = _scale.Minimum + (plot.Bottom - height) / Math.Max(1, plot.Height - 4) * (_scale.Maximum - _scale.Minimum);
        string label = value.ToString(AxisFormat) + AxisUnit;
        if (Slot > TimeSpan.Zero)
        {
            DateTimeOffset at = (Start + Slot * ((_dragX - plot.Left) / (plot.Width - 1) * (Count - 1) + 0.5)).ToLocalTime();
            string bands = string.Concat(Bands.Where(band => band.From <= at && band.To > at).Select(band => $"   {band.Text}"));
            string expected = Forecast.Count > 0 && at > DateTimeOffset.Now ? "   expected" : "";
            label += $"{expected}   {at.ToString(Slot < TimeSpan.FromMinutes(1) ? "HH:mm:ss" : Slot * Count > TimeSpan.FromDays(1) ? "ddd HH:mm" : "HH:mm")}{bands}";
        }

        GraphCurve.DrawPoint(context, this, new WindowsPoint(_dragX, height), Stroke, label, plot);
    }

    private static (double Minimum, double Maximum) CalculateScale(IReadOnlyList<double?> values, bool isSigned)
    {
        double highest = Math.Max(0, values.Max() ?? 0), lowest = isSigned ? Math.Min(0, values.Min() ?? 0) : 0;
        double maximum = highest > 0.05 ? Round(Math.Clamp(highest * HeadroomMultiplier, isSigned ? 5 : 2, 100)) : 0;
        double minimum = lowest < -0.05 ? -Round(Math.Clamp(-lowest * HeadroomMultiplier, 5, 100)) : 0;
        return maximum - minimum < 1 ? (minimum, isSigned ? 10 : 2) : (minimum, maximum);

        static double Round(double target)
        {
            double step = target <= 12 ? 1 : target <= 60 ? 2.5 : 5;
            return Math.Clamp(Math.Ceiling(target / step) * step, 1, 100);
        }
    }

    private static DependencyProperty Register<T>(string name, T standard) =>
        DependencyProperty.Register(name, typeof(T), typeof(UsageDetailGraphControl), new FrameworkPropertyMetadata(standard, FrameworkPropertyMetadataOptions.AffectsRender));
}

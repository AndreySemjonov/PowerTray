using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Threading;
using MediaBrush = System.Windows.Media.Brush;
using MediaBrushes = System.Windows.Media.Brushes;
using MediaPen = System.Windows.Media.Pen;
using WindowsPoint = System.Windows.Point;

namespace PowerTray.Controls;

public readonly record struct GraphPoint(DateTimeOffset Time, double? Value);

// A graph that glides to the left. It is drawn once per reading; in between only the finished drawing moves, which costs next to nothing.
public sealed class LiveGraphControl : FrameworkElement
{
    private const int GridColumns = 12, SmallGridColumns = 6;
    private const double PixelsPerPoint = 3;
    // Long enough to glide on when a reading comes late.
    private static readonly TimeSpan GlideTime = TimeSpan.FromSeconds(10);
    // The newest reading waits outside on the right, so the line grows in instead of jumping.
    private static readonly TimeSpan ShortestDelay = TimeSpan.FromSeconds(1.2);
    private static readonly TimeSpan LongestDelay = TimeSpan.FromSeconds(6);

    public static readonly DependencyProperty PointsProperty = Register<IReadOnlyList<GraphPoint>>(nameof(Points), []);
    public static readonly DependencyProperty PeriodProperty = Register(nameof(Period), TimeSpan.FromMinutes(1));
    public static readonly DependencyProperty MinimumProperty = Register(nameof(Minimum), 0d);
    public static readonly DependencyProperty MaximumProperty = Register(nameof(Maximum), 100d);
    public static readonly DependencyProperty StrokeProperty = Register<MediaBrush>(nameof(Stroke), MediaBrushes.DeepSkyBlue);
    // A dashed line: values above it are too high.
    public static readonly DependencyProperty LimitProperty = Register<double?>(nameof(Limit), null);
    // Grid lines across, the scale, and the value under the mouse.
    public static readonly DependencyProperty IsLargeProperty = Register(nameof(IsLarge), false);
    public static readonly DependencyProperty UnitProperty = Register(nameof(Unit), "%");
    public static readonly DependencyProperty FormatProperty = Register(nameof(Format), "N0");
    public static readonly DependencyProperty SavesPowerProperty = Register(nameof(SavesPower), false);
    // The time of the right edge, for a graph that stands still. Without one it is now, and the graph glides on.
    public static readonly DependencyProperty EndProperty = Register<DateTimeOffset?>(nameof(End), null);

    // Gets the chosen (DateTimeOffset From, DateTimeOffset To) after a drag.
    public static readonly DependencyProperty SelectCommandProperty = Register<ICommand?>(nameof(SelectCommand), null);

    private readonly DrawingVisual _back = new();
    private readonly DrawingVisual _moving = new();
    private readonly DrawingVisual _front = new();
    private readonly DrawingVisual _hover = new();
    // The graph glides on below a mouse that rests, so the point has to follow the line.
    private readonly DispatcherTimer _hoverTimer = new(DispatcherPriority.Render);
    // The line as it was drawn last, before it moved.
    private IReadOnlyList<IReadOnlyList<WindowsPoint>> _runs = [];
    private readonly TranslateTransform _glide = new();
    private DateTimeOffset _drawnAt;
    private TimeSpan _delay = ShortestDelay;
    // A time, because the graph glides on during the drag.
    private DateTimeOffset? _dragStart;

    public LiveGraphControl()
    {
        ClipToBounds = true;
        _moving.Transform = _glide;
        AddVisualChild(_back);
        AddVisualChild(_moving);
        AddVisualChild(_front);
        AddVisualChild(_hover);
        _hoverTimer.Tick += (_, _) => DrawHover();
        IsVisibleChanged += (_, _) => Redraw();
    }

    public IReadOnlyList<GraphPoint> Points { get => (IReadOnlyList<GraphPoint>)GetValue(PointsProperty); set => SetValue(PointsProperty, value); }
    public TimeSpan Period { get => (TimeSpan)GetValue(PeriodProperty); set => SetValue(PeriodProperty, value); }
    public double Minimum { get => (double)GetValue(MinimumProperty); set => SetValue(MinimumProperty, value); }
    public double Maximum { get => (double)GetValue(MaximumProperty); set => SetValue(MaximumProperty, value); }
    public MediaBrush Stroke { get => (MediaBrush)GetValue(StrokeProperty); set => SetValue(StrokeProperty, value); }
    public double? Limit { get => (double?)GetValue(LimitProperty); set => SetValue(LimitProperty, value); }
    public bool IsLarge { get => (bool)GetValue(IsLargeProperty); set => SetValue(IsLargeProperty, value); }
    public string Unit { get => (string)GetValue(UnitProperty); set => SetValue(UnitProperty, value); }
    public string Format { get => (string)GetValue(FormatProperty); set => SetValue(FormatProperty, value); }
    public bool SavesPower { get => (bool)GetValue(SavesPowerProperty); set => SetValue(SavesPowerProperty, value); }

    public DateTimeOffset? End { get => (DateTimeOffset?)GetValue(EndProperty); set => SetValue(EndProperty, value); }
    public ICommand? SelectCommand { get => (ICommand?)GetValue(SelectCommandProperty); set => SetValue(SelectCommandProperty, value); }

    protected override int VisualChildrenCount => 4;

    protected override Visual GetVisualChild(int index) => index switch { 0 => _back, 1 => _moving, 2 => _front, _ => _hover };

    // Transparent, so the mouse finds the empty parts too.
    protected override void OnRender(DrawingContext drawingContext) =>
        drawingContext.DrawRectangle(MediaBrushes.Transparent, null, new Rect(RenderSize));

    protected override void OnRenderSizeChanged(SizeChangedInfo sizeInfo)
    {
        base.OnRenderSizeChanged(sizeInfo);
        Redraw();
    }

    protected override void OnMouseMove(System.Windows.Input.MouseEventArgs e)
    {
        base.OnMouseMove(e);
        DrawHover();
    }

    protected override void OnMouseLeave(System.Windows.Input.MouseEventArgs e)
    {
        base.OnMouseLeave(e);
        DrawHover();
    }

    protected override void OnMouseLeftButtonDown(MouseButtonEventArgs e)
    {
        base.OnMouseLeftButtonDown(e);
        if (SelectCommand is not null && CaptureMouse())
        {
            _dragStart = TimeAt(e.GetPosition(this).X);
            e.Handled = true;
        }
    }

    protected override void OnMouseLeftButtonUp(MouseButtonEventArgs e)
    {
        base.OnMouseLeftButtonUp(e);
        if (_dragStart is null)
        {
            return;
        }

        (DateTimeOffset, DateTimeOffset)? chosen = DragRange(e.GetPosition(this).X);
        ReleaseMouseCapture();
        if (chosen is not null)
        {
            SelectCommand?.Execute(chosen.Value);
        }

        e.Handled = true;
    }

    protected override void OnLostMouseCapture(System.Windows.Input.MouseEventArgs e)
    {
        base.OnLostMouseCapture(e);
        _dragStart = null;
        DrawHover();
    }

    // How far the drawing glided since it was made. By the clock: right after a new reading, the transform still tells the place of the old one.
    private double Moved => End is null && SystemParameters.ClientAreaAnimation ? Math.Min((DateTimeOffset.Now - _drawnAt).TotalSeconds, GlideTime.TotalSeconds) * PixelsPerSecond : 0;

    private DateTimeOffset TimeAt(double x) => _drawnAt - _delay + TimeSpan.FromSeconds((Math.Clamp(x, 0, ActualWidth) + Moved - ActualWidth) / PixelsPerSecond);

    // Null for a click, or a hand that shook a little.
    private (DateTimeOffset From, DateTimeOffset To)? DragRange(double x) =>
        _dragStart is { } start && TimeAt(x) is var end && Math.Abs((end - start).TotalSeconds) * PixelsPerSecond >= SystemParameters.MinimumHorizontalDragDistance
            ? start < end ? (start, end) : (end, start)
            : null;

    // More than the time between readings, because they do not come exactly on time.
    public static TimeSpan DelayFor(IReadOnlyList<GraphPoint> points)
    {
        const int looked = 5;
        if (points.Count < 2)
        {
            return ShortestDelay;
        }

        int first = Math.Max(0, points.Count - looked - 1);
        TimeSpan step = (points[^1].Time - points[first].Time) / (points.Count - 1 - first);
        TimeSpan delay = step * 1.5;
        return delay < ShortestDelay ? ShortestDelay : delay > LongestDelay ? LongestDelay : delay;
    }

    // One picture per screen pixel; more would cost power and look the same.
    public static int FramesPerSecond(double screenPixelsPerSecond, bool savesPower) =>
        (int)Math.Clamp(Math.Ceiling(screenPixelsPerSecond), 4, savesPower ? 15 : 30);

    private double PixelsPerSecond => ActualWidth / Period.TotalSeconds;

    private double Y(double value) => 2 + (Maximum - Math.Clamp(value, Minimum, Maximum)) / (Maximum - Minimum) * Math.Max(1, ActualHeight - 4);

    private void Redraw()
    {
        if (!IsVisible || ActualWidth < 2 || ActualHeight < 6 || Maximum <= Minimum)
        {
            _glide.BeginAnimation(TranslateTransform.XProperty, null);
            _hoverTimer.Stop();
            return;
        }

        if (End is { } end)
        {
            _glide.BeginAnimation(TranslateTransform.XProperty, null);
            _moving.CacheMode = null;
            (_drawnAt, _delay) = (end, TimeSpan.Zero);
            DrawBack();
            DrawMoving(PixelsPerSecond);
            return;
        }

        // Slides as a finished picture: without this WPF works out all lines again for every step, which doubles the CPU use.
        double scale = VisualTreeHelper.GetDpi(this).DpiScaleX;
        if ((_moving.CacheMode as BitmapCache)?.RenderAtScale != scale)
        {
            _moving.CacheMode = new BitmapCache(scale);
        }

        _drawnAt = DateTimeOffset.Now;
        TimeSpan delay = DelayFor(Points);
        // A new delay moves the whole graph a little, so it only follows real changes.
        if (Math.Abs((delay - _delay).TotalSeconds) > _delay.TotalSeconds * 0.4)
        {
            _delay = delay;
        }

        double speed = PixelsPerSecond;
        DrawBack();
        DrawMoving(speed);
        DrawFront();
        // Windows' "Animation effects" are off: the graph then moves once per reading.
        if (!SystemParameters.ClientAreaAnimation)
        {
            DrawHover();
            return;
        }

        var glide = new DoubleAnimation(0, -speed * GlideTime.TotalSeconds, GlideTime);
        Timeline.SetDesiredFrameRate(glide, FramesPerSecond(speed * scale, SavesPower));
        _glide.BeginAnimation(TranslateTransform.XProperty, glide);
        _hoverTimer.Interval = TimeSpan.FromSeconds(1d / FramesPerSecond(speed * scale, SavesPower));
        DrawHover();
    }

    private double X(DateTimeOffset time) => ActualWidth + (time - _drawnAt + _delay).TotalSeconds * PixelsPerSecond;

    private void DrawBack()
    {
        using DrawingContext context = _back.RenderOpen();
        MediaBrush grid = Resource("PanelBorder");
        double right = ActualWidth, bottom = ActualHeight;
        context.DrawRoundedRectangle(null, new MediaPen(grid, 1), new Rect(0.5, 0.5, Math.Max(0, right - 1), Math.Max(0, bottom - 1)), 3, 3);
        if (!IsLarge)
        {
            return;
        }

        var faint = new MediaPen(GraphCurve.Fade(grid, 0.55), 1);
        for (int i = 1; i < 4; i++)
        {
            double y = Math.Round(bottom * i / 4) + 0.5;
            context.DrawLine(faint, new WindowsPoint(1, y), new WindowsPoint(right - 1, y));
        }

        if (Limit is { } limit && limit > Minimum && limit < Maximum)
        {
            context.DrawLine(new MediaPen(Resource("TitleCloseHover"), 1) { DashStyle = DashStyles.Dash }, new WindowsPoint(1, Y(limit)), new WindowsPoint(right - 1, Y(limit)));
        }
    }

    private void DrawMoving(double speed)
    {
        using DrawingContext context = _moving.RenderOpen();
        // Lines at whole steps of the clock, so they travel with the values.
        double step = Period.TotalSeconds / (IsLarge ? GridColumns : SmallGridColumns);
        var faint = new MediaPen(GraphCurve.Fade(Resource("PanelBorder"), 0.55), 1);
        double newest = (_drawnAt.UtcTicks / (double)TimeSpan.TicksPerSecond) + GlideTime.TotalSeconds;
        double age = End is null ? newest % step - GlideTime.TotalSeconds - _delay.TotalSeconds : step;
        for (double x = ActualWidth - age * speed; x > 0; x -= step * speed)
        {
            context.DrawLine(faint, new WindowsPoint(x, 1), new WindowsPoint(x, ActualHeight - 1));
        }

        MediaBrush area = GraphCurve.Area(Stroke);
        var pen = new MediaPen(Stroke, IsLarge ? 1.8 : 1.4) { LineJoin = PenLineJoin.Round };
        _runs = Runs().ToArray();
        foreach (List<WindowsPoint> run in _runs)
        {
            context.DrawGeometry(area, null, GraphCurve.Build(run, ActualHeight - 1));
            context.DrawGeometry(null, pen, GraphCurve.Build(run));
        }
    }

    // Only the highest reading in every step of time: more points than pixels cost much and show nothing. The steps lie on the clock, so the shape stays while it moves.
    public static IReadOnlyList<GraphPoint> Thin(IReadOnlyList<GraphPoint> points, TimeSpan step)
    {
        if (points.Count < 2 || (points[^1].Time - points[0].Time) / (points.Count - 1) >= step)
        {
            return points;
        }

        var thin = new List<GraphPoint>();
        long lastStep = -1;
        foreach (GraphPoint point in points)
        {
            long at = point.Time.UtcTicks / step.Ticks;
            if (at != lastStep || point.Value is null != thin[^1].Value is null)
            {
                thin.Add(point);
            }
            else if (point.Value > thin[^1].Value)
            {
                thin[^1] = point;
            }

            lastStep = at;
        }

        return thin;
    }

    // Unbroken parts: nothing is drawn where readings are missing.
    private IEnumerable<List<WindowsPoint>> Runs()
    {
        var run = new List<WindowsPoint>();
        GraphPoint? previous = null;
        TimeSpan step = Period / Math.Max(1, ActualWidth / PixelsPerPoint);
        // Thinned readings lie up to two steps apart.
        TimeSpan longestGap = End is null ? _delay * 4 + step * 2 : TimeSpan.MaxValue;
        foreach (GraphPoint point in Thin(Points, step))
        {
            if (point.Value is null || (previous is { } last && point.Time - last.Time > longestGap))
            {
                if (run.Count > 1)
                {
                    yield return run;
                }

                run = [];
            }

            if (point.Value is { } shown)
            {
                double x = X(point.Time);
                if (x < 0 && run.Count > 0)
                {
                    run.Clear(); // Only the last one left of the edge counts.
                }

                run.Add(new WindowsPoint(x, Y(shown)));
            }

            previous = point;
        }

        if (run.Count > 1)
        {
            yield return run;
        }
    }

    private void DrawFront()
    {
        using DrawingContext context = _front.RenderOpen();
        if (!IsLarge)
        {
            return;
        }

        FormattedText top = GraphCurve.Text(this, Maximum.ToString("#,0.#") + Unit, Resource("MutedTextBrush"));
        context.DrawText(top, new WindowsPoint(ActualWidth - top.Width - 6, 4));
        string length = Period.TotalMinutes >= 1 ? $"{Period.TotalMinutes:N0} min" : $"{Period.TotalSeconds:N0} s";
        context.DrawText(GraphCurve.Text(this, length, Resource("MutedTextBrush")), new WindowsPoint(6, ActualHeight - 18));
    }

    // The value and time of the line right where the mouse is.
    private void DrawHover()
    {
        using DrawingContext context = _hover.RenderOpen();
        _hoverTimer.IsEnabled = (_dragStart is not null || (IsLarge && IsMouseOver)) && IsVisible && SystemParameters.ClientAreaAnimation;
        double x = Mouse.GetPosition(this).X;
        if (_dragStart is not null)
        {
            if (DragRange(x) is { } chosen)
            {
                double left = Math.Max(0, X(chosen.From) - Moved), right = Math.Min(ActualWidth, X(chosen.To) - Moved);
                context.DrawRectangle(GraphCurve.Fade(Resource("SelectionBrush"), 0.45), new MediaPen(Stroke, 1), new Rect(left, 1, Math.Max(2, right - left), Math.Max(1, ActualHeight - 2)));
            }

            return;
        }

        if (!IsLarge || !IsMouseOver)
        {
            return;
        }

        double drawnX = x + Moved;
        if (_runs.Select(run => GraphCurve.HeightAt(run, drawnX)).FirstOrDefault(height => height is not null) is not { } height)
        {
            return;
        }

        double value = Maximum - (height - 2) / Math.Max(1, ActualHeight - 4) * (Maximum - Minimum);
        GraphCurve.DrawPoint(context, this, new WindowsPoint(x, height), Stroke, $"{value.ToString(Format)}{Unit}   {TimeAt(x):HH:mm:ss}", new Rect(RenderSize));
    }

    private MediaBrush Resource(string key) => GraphCurve.Find(this, key);

    private static DependencyProperty Register<T>(string name, T standard) =>
        DependencyProperty.Register(name, typeof(T), typeof(LiveGraphControl), new PropertyMetadata(standard, (graph, _) => ((LiveGraphControl)graph).QueueRedraw()));

    // Several properties change together with each reading: drawn once.
    private bool _isQueued;

    private void QueueRedraw()
    {
        if (_isQueued)
        {
            return;
        }

        _isQueued = true;
        Dispatcher.BeginInvoke(DispatcherPriority.Render, () =>
        {
            _isQueued = false;
            Redraw();
        });
    }
}

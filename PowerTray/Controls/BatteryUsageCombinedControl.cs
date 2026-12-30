using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using PowerTray.Models;
using MediaBrush = System.Windows.Media.Brush;
using MediaColor = System.Windows.Media.Color;
using MediaPen = System.Windows.Media.Pen;
using WindowsPoint = System.Windows.Point;
using WindowsSize = System.Windows.Size;

namespace PowerTray.Controls;

public sealed class BatteryUsageCombinedControl : FrameworkElement
{
    private static class Layout
    {
        public const double MinimumRenderableWidth = 80;
        public const double MinimumRenderableHeight = 80;
        public const double LeftPadding = 8;
        public const double RightAxisWidth = 46;
        public const double TopPadding = 26;
        public const double BottomBandsHeight = 58;
        public const double PowerPlanLaneOffset = 8;
        public const double AverageWattsLaneOffset = 16;
        public const double TimeLabelsOffset = 37;
        public const double RightAxisLabelGap = 10;
        public const double PowerPlanHitSlop = 7;
        public const double PowerPlanHighlightHeight = 10;
        public const double HoverHighlightBottomPadding = 18;
        public const double FirstLaneSeparatorOffset = 7;
        public const double SecondLaneSeparatorOffset = 18;
        public const double BarGapRatio = 0.32;
        public const double MinBarGap = 1.2;
        public const double MaxBarGap = 4;
        public const double MinBarWidth = 2.5;
        public const double MinRangeWidth = 2;
    }

    private static class Typography
    {
        public const double AxisLabelSize = 12;
        public const double ThresholdLabelSize = 10;
        public const double LaneLabelSize = 10;
        public const double TimeLabelSize = 11;
        public const double EmptyTextSize = 12;
    }

    public static readonly DependencyProperty BucketsProperty =
        DependencyProperty.Register(nameof(Buckets), typeof(IEnumerable<BatteryUsageBucket>), typeof(BatteryUsageCombinedControl),
            new FrameworkPropertyMetadata(Array.Empty<BatteryUsageBucket>(), FrameworkPropertyMetadataOptions.AffectsRender));

    public IEnumerable<BatteryUsageBucket> Buckets
    {
        get => (IEnumerable<BatteryUsageBucket>)GetValue(BucketsProperty);
        set => SetValue(BucketsProperty, value);
    }

    public static readonly DependencyProperty SelectedStartProperty =
        DependencyProperty.Register(nameof(SelectedStart), typeof(DateTimeOffset?), typeof(BatteryUsageCombinedControl),
            new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.AffectsRender));

    public DateTimeOffset? SelectedStart
    {
        get => (DateTimeOffset?)GetValue(SelectedStartProperty);
        set => SetValue(SelectedStartProperty, value);
    }

    public static readonly DependencyProperty SelectedEndProperty =
        DependencyProperty.Register(nameof(SelectedEnd), typeof(DateTimeOffset?), typeof(BatteryUsageCombinedControl),
            new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.AffectsRender));

    public DateTimeOffset? SelectedEnd
    {
        get => (DateTimeOffset?)GetValue(SelectedEndProperty);
        set => SetValue(SelectedEndProperty, value);
    }

    public static readonly DependencyProperty SelectionCommandProperty =
        DependencyProperty.Register(nameof(SelectionCommand), typeof(ICommand), typeof(BatteryUsageCombinedControl),
            new PropertyMetadata(null));

    public ICommand? SelectionCommand
    {
        get => (ICommand?)GetValue(SelectionCommandProperty);
        set => SetValue(SelectionCommandProperty, value);
    }

    private HoverSelection? _hoverSelection;
    private readonly Popup _hoverPopup;
    private readonly TextBlock _hoverText;
    private readonly DispatcherTimer _hoverCloseTimer;

    public BatteryUsageCombinedControl()
    {
        _hoverText = new TextBlock
        {
            FontFamily = new System.Windows.Media.FontFamily("Segoe UI"),
            FontSize = 12,
            LineHeight = 19,
            TextWrapping = TextWrapping.Wrap,
            MaxWidth = 280
        };
        _hoverText.SetResourceReference(TextBlock.ForegroundProperty, "TextBrush");
        var hoverBorder = new Border
        {
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(7),
            IsHitTestVisible = false,
            Padding = new Thickness(9, 6, 9, 6),
            Child = _hoverText
        };
        hoverBorder.SetResourceReference(Border.BackgroundProperty, "TooltipBg");
        hoverBorder.SetResourceReference(Border.BorderBrushProperty, "PanelBorder");
        _hoverPopup = new Popup
        {
            AllowsTransparency = true,
            Focusable = false,
            IsHitTestVisible = false,
            Placement = PlacementMode.Relative,
            PlacementTarget = this,
            StaysOpen = true,
            Child = hoverBorder
        };
        _hoverCloseTimer = new DispatcherTimer(DispatcherPriority.Input)
        {
            Interval = TimeSpan.FromMilliseconds(80)
        };
        _hoverCloseTimer.Tick += OnHoverCloseTimerTick;
        MouseMove += OnMouseMove;
        MouseLeave += OnMouseLeave;
        MouseLeftButtonDown += OnMouseLeftButtonDown;
        Unloaded += (_, _) => ClearHover();
        IsVisibleChanged += (_, _) =>
        {
            if (!IsVisible)
            {
                ClearHover();
            }
        };
    }

    protected override void OnRender(DrawingContext context)
    {
        base.OnRender(context);
        IReadOnlyList<BatteryUsageBucket> buckets = GetBuckets();
        var bounds = new Rect(0, 0, ActualWidth, ActualHeight);
        if (bounds.Width < Layout.MinimumRenderableWidth || bounds.Height < Layout.MinimumRenderableHeight || buckets.Count == 0)
        {
            DrawCollecting(context, bounds);
            return;
        }

        ChartLayout layout = CreateLayout(ActualWidth, ActualHeight);
        MediaBrush mutedBrush = ResourceBrush("MutedTextBrush", MediaColor.FromRgb(142, 149, 158));

        DrawNoDataBands(context, buckets, layout.Left, layout.PlotWidth, layout.Top, layout.PlotHeight);
        DrawExternalPowerBands(context, buckets, layout.Left, layout.PlotWidth, layout.Top, layout.PlotHeight);
        DrawSelectedRange(context, buckets, layout);
        DrawHoverHighlight(context, buckets, layout);
        DrawGrid(context, layout.Left, layout.PlotWidth, layout.Top, layout.PlotHeight);
        DrawBars(context, buckets, layout.Left, layout.PlotWidth, layout.Top, layout.PlotHeight);
        DrawPowerModeLane(context, buckets, layout.Left, layout.PlotWidth, layout.PowerModeLaneY);
        DrawLaneSeparators(context, layout.Left, layout.PlotWidth, layout.PowerModeLaneY, layout.AverageWattsLaneY);
        DrawAverageWattsLane(context, buckets, layout.Left, layout.PlotWidth, layout.AverageWattsLaneY);
        DrawCurrentMarker(context, buckets, layout.Left, layout.PlotWidth, layout.Top, layout.PlotHeight);
        DrawAxisLabels(context, layout.RightLabelX, layout.Top, layout.PlotHeight);
        DrawText(context, "Avg W", Typography.LaneLabelSize, mutedBrush, layout.RightLabelX, layout.AverageWattsLaneY);
        DrawText(context, "Time", Typography.LaneLabelSize, mutedBrush, layout.RightLabelX, layout.TimeLabelsY);
        DrawTimeLabels(context, layout.Left, layout.PlotWidth, layout.TimeLabelsY);
    }

    private static ChartLayout CreateLayout(double width, double height)
    {
        double plotWidth = Math.Max(1, width - Layout.LeftPadding - Layout.RightAxisWidth);
        double plotHeight = Math.Max(1, height - Layout.TopPadding - Layout.BottomBandsHeight);
        double bottom = Layout.TopPadding + plotHeight;
        return new ChartLayout(
            Layout.LeftPadding,
            Layout.TopPadding,
            plotWidth,
            plotHeight,
            Layout.LeftPadding + plotWidth + Layout.RightAxisLabelGap,
            bottom + Layout.PowerPlanLaneOffset,
            bottom + Layout.AverageWattsLaneOffset,
            bottom + Layout.TimeLabelsOffset);
    }

    private void DrawNoDataBands(DrawingContext context, IReadOnlyList<BatteryUsageBucket> buckets, double left, double width, double top, double height)
    {
        double slot = width / buckets.Count;
        MediaBrush bandBrush = ResourceBrush("ProgressTrack", MediaColor.FromArgb(42, 36, 40, 45), 0.75);
        foreach ((double start, double end) in Ranges(buckets, b => b.Kind == BatteryUsageBucketKind.NoData))
        {
            double x = left + start * slot;
            double w = Math.Max(Layout.MinRangeWidth, (end - start) * slot);
            context.DrawRectangle(bandBrush, null, new Rect(x, top, w, height));
        }
    }

    private static void DrawExternalPowerBands(DrawingContext context, IReadOnlyList<BatteryUsageBucket> buckets, double left, double width, double top, double height)
    {
        double slot = width / buckets.Count;
        DrawPowerBand(context, buckets, left, top, height, slot, b => b.IsCharging, MediaColor.FromArgb(70, 58, 122, 51), "\u26A1", MediaColor.FromRgb(163, 232, 105));
        DrawPowerBand(context, buckets, left, top, height, slot, b => b.Kind == BatteryUsageBucketKind.ChargeHold, MediaColor.FromArgb(74, 35, 107, 108), "\u2161", MediaColor.FromRgb(84, 214, 198));
        DrawPowerBand(context, buckets, left, top, height, slot, IsPowerSaverRange, MediaColor.FromArgb(56, 110, 83, 24), "\uE895", MediaColor.FromRgb(237, 184, 72), DrawEnergySaverMarker);
    }

    private static void DrawPowerBand(
        DrawingContext context,
        IReadOnlyList<BatteryUsageBucket> buckets,
        double left,
        double top,
        double height,
        double slot,
        Func<BatteryUsageBucket, bool> predicate,
        MediaColor bandColor,
        string markerText,
        MediaColor markerColor,
        Action<DrawingContext, double, double>? drawMarker = null)
    {
        var bandBrush = new SolidColorBrush(bandColor);
        var markerBrush = new SolidColorBrush(markerColor);
        foreach ((double start, double end) in Ranges(buckets, predicate))
        {
            double x = left + start * slot;
            double w = Math.Max(Layout.MinRangeWidth, (end - start) * slot);
            context.DrawRoundedRectangle(bandBrush, null, new Rect(x, top, w, height), 4, 4);

            double markerCenterX = x + w / 2d;
            double markerTop = Math.Max(0, top - 24);
            if (drawMarker is not null)
            {
                drawMarker(context, markerCenterX, markerTop);
            }
            else
            {
                var marker = FormatText(markerText, 20, markerBrush, "Segoe UI Symbol");
                context.DrawText(marker, new WindowsPoint(markerCenterX - marker.Width / 2d, markerTop));
            }
        }
    }

    private static void DrawEnergySaverMarker(DrawingContext context, double centerX, double top)
    {
        var arrowPen = new MediaPen(new SolidColorBrush(MediaColor.FromRgb(163, 207, 154)), 2)
        {
            StartLineCap = PenLineCap.Round,
            EndLineCap = PenLineCap.Round,
            LineJoin = PenLineJoin.Round
        };
        var boltBrush = new SolidColorBrush(MediaColor.FromRgb(237, 184, 72));

        double x = centerX - 10;
        double y = top + 2;
        DrawArc(context, arrowPen, new WindowsPoint(x + 3.5, y + 10.5), new WindowsPoint(x + 10.5, y + 2.5), new WindowsSize(8.5, 8.5), SweepDirection.Clockwise);
        DrawArc(context, arrowPen, new WindowsPoint(x + 16.5, y + 8.5), new WindowsPoint(x + 9.5, y + 16.5), new WindowsSize(8.5, 8.5), SweepDirection.Clockwise);

        context.DrawGeometry(new SolidColorBrush(MediaColor.FromRgb(163, 207, 154)), null, Geometry.Parse($"M{x + 1.4},{y + 10.4} L{x + 4.5},{y + 6.8} L{x + 5.2},{y + 11.8} Z"));
        context.DrawGeometry(new SolidColorBrush(MediaColor.FromRgb(163, 207, 154)), null, Geometry.Parse($"M{x + 18.6},{y + 8.6} L{x + 15.5},{y + 12.2} L{x + 14.8},{y + 7.2} Z"));
        context.DrawGeometry(boltBrush, null, Geometry.Parse($"M{x + 10.4},{y + 4.2} L{x + 6.7},{y + 10.5} H{x + 10.1} L{x + 8.7},{y + 16.6} L{x + 14.0},{y + 8.8} H{x + 10.7} Z"));
    }

    private static void DrawArc(DrawingContext context, MediaPen pen, WindowsPoint start, WindowsPoint end, WindowsSize radius, SweepDirection sweepDirection)
    {
        var geometry = new StreamGeometry();
        using (StreamGeometryContext stream = geometry.Open())
        {
            stream.BeginFigure(start, isFilled: false, isClosed: false);
            stream.ArcTo(end, radius, rotationAngle: 0, isLargeArc: false, sweepDirection, isStroked: true, isSmoothJoin: true);
        }

        geometry.Freeze();
        context.DrawGeometry(null, pen, geometry);
    }

    private static IEnumerable<(double Start, double End)> Ranges(IReadOnlyList<BatteryUsageBucket> buckets, Func<BatteryUsageBucket, bool> predicate)
    {
        bool inRange = false;
        int start = 0;
        for (int i = 0; i <= buckets.Count; i++)
        {
            bool active = i < buckets.Count && predicate(buckets[i]);
            if (active && !inRange)
            {
                start = i;
                inRange = true;
            }
            else if (!active && inRange)
            {
                inRange = false;
                yield return (start, i);
            }
        }
    }

    private void DrawGrid(DrawingContext context, double left, double width, double top, double height)
    {
        var gridPen = new MediaPen(ResourceBrush("PanelBorder", MediaColor.FromArgb(74, 85, 91, 99), 0.82), 1);
        foreach (double percent in new[] { 100d, 50d, 0d })
        {
            double y = PercentToY(percent, top, height);
            context.DrawLine(gridPen, new WindowsPoint(left, y), new WindowsPoint(left + width, y));
        }

        var thresholdPen = new MediaPen(ResourceBrush("PanelBorder", MediaColor.FromArgb(52, 85, 91, 99), 0.55), 1)
        {
            DashStyle = new DashStyle([4, 4], 0)
        };
        foreach (double percent in new[] { 75d, 25d })
        {
            double y = PercentToY(percent, top, height);
            context.DrawLine(thresholdPen, new WindowsPoint(left, y), new WindowsPoint(left + width, y));
        }
    }

    private void DrawBars(DrawingContext context, IReadOnlyList<BatteryUsageBucket> buckets, double left, double width, double top, double height)
    {
        double slot = width / buckets.Count;
        double gap = Math.Clamp(slot * Layout.BarGapRatio, Layout.MinBarGap, Layout.MaxBarGap);
        double barWidth = Math.Max(Layout.MinBarWidth, slot - gap);
        for (int i = 0; i < buckets.Count; i++)
        {
            BatteryUsageBucket bucket = buckets[i];
            if (!ShouldDrawBar(bucket))
            {
                continue;
            }

            double normalized = Math.Clamp(bucket.BatteryPercent / 100d, 0, 1);
            double barHeight = Math.Max(3, normalized * height);
            double x = left + i * slot + (slot - barWidth) / 2d;
            double y = top + height - barHeight;
            var rect = new Rect(x, y, barWidth, barHeight);
            if (bucket.Kind == BatteryUsageBucketKind.Missing)
            {
                MediaBrush fill = ResourceBrush("MutedTextBrush", MediaColor.FromRgb(196, 204, 214), 0.28);
                var pen = new MediaPen(ResourceBrush("MutedTextBrush", MediaColor.FromRgb(196, 204, 214), 0.65), 1)
                {
                    DashStyle = new DashStyle([2, 2], 0)
                };
                context.DrawRoundedRectangle(fill, pen, rect, 2, 2);
            }
            else
            {
                context.DrawRoundedRectangle(GetBarBrush(bucket), null, rect, 2, 2);
            }
        }
    }

    private static bool ShouldDrawBar(BatteryUsageBucket bucket) =>
        bucket.HasData
        || bucket.Kind is BatteryUsageBucketKind.Sleep
            or BatteryUsageBucketKind.Missing
            or BatteryUsageBucketKind.InferredCharge
            or BatteryUsageBucketKind.ChargeHold;

    private static void DrawPowerModeLane(DrawingContext context, IReadOnlyList<BatteryUsageBucket> buckets, double left, double width, double y)
    {
        double slot = width / buckets.Count;
        foreach (WindowsPowerMode mode in Enum.GetValues<WindowsPowerMode>())
        {
            var pen = new MediaPen(GetPowerModeBrush(mode), 3)
            {
                StartLineCap = PenLineCap.Round,
                EndLineCap = PenLineCap.Round
            };

            foreach ((double start, double end) in Ranges(buckets, b => b.PowerMode == mode))
            {
                double startX = left + start * slot + 1;
                double endX = left + end * slot - 1;
                if (endX <= startX)
                {
                    continue;
                }

                context.DrawLine(pen, new WindowsPoint(startX, y), new WindowsPoint(endX, y));
            }
        }
    }

    private void DrawHoverHighlight(DrawingContext context, IReadOnlyList<BatteryUsageBucket> buckets, ChartLayout layout)
    {
        if (_hoverSelection is not { } selection || selection.Start < 0 || selection.End <= selection.Start || selection.End > buckets.Count)
        {
            return;
        }

        double slot = layout.PlotWidth / buckets.Count;
        double x = layout.Left + selection.Start * slot;
        double width = Math.Max(2, (selection.End - selection.Start) * slot);
        MediaBrush fill = ResourceBrush("HighlightBg", MediaColor.FromArgb(34, 255, 255, 255), 0.72);
        var pen = new MediaPen(ResourceBrush("HighlightBorder", MediaColor.FromArgb(115, 180, 190, 202), 0.85), 1);
        if (selection.Kind == HoverKind.PowerMode)
        {
            context.DrawRoundedRectangle(fill, pen, new Rect(x, layout.PowerModeLaneY - Layout.PowerPlanHighlightHeight / 2d, width, Layout.PowerPlanHighlightHeight), 4, 4);
            return;
        }

        context.DrawRoundedRectangle(fill, pen, new Rect(x, layout.Top, width, layout.TimeLabelsY + Layout.HoverHighlightBottomPadding - layout.Top), 4, 4);
    }

    private void DrawSelectedRange(DrawingContext context, IReadOnlyList<BatteryUsageBucket> buckets, ChartLayout layout)
    {
        if (SelectedStart is not { } selectedStart || SelectedEnd is not { } selectedEnd || selectedEnd <= selectedStart)
        {
            return;
        }

        int start = -1;
        int end = -1;
        for (int i = 0; i < buckets.Count; i++)
        {
            if (buckets[i].End <= selectedStart || buckets[i].Start >= selectedEnd)
            {
                continue;
            }

            if (start < 0)
            {
                start = i;
            }

            end = i + 1;
        }

        if (start < 0 || end <= start)
        {
            return;
        }

        double slot = layout.PlotWidth / buckets.Count;
        double x = layout.Left + start * slot;
        double width = Math.Max(2, (end - start) * slot);
        MediaBrush fill = ResourceBrush("SelectionBrush", MediaColor.FromArgb(38, 74, 168, 255), 0.75);
        var pen = new MediaPen(ResourceBrush("AccentBrush", MediaColor.FromArgb(170, 116, 182, 255), 0.7), 1);
        context.DrawRoundedRectangle(fill, pen, new Rect(x, layout.Top, width, layout.TimeLabelsY + Layout.HoverHighlightBottomPadding - layout.Top), 4, 4);
    }

    private void DrawLaneSeparators(DrawingContext context, double left, double width, double powerModeLaneY, double averageWattsLaneY)
    {
        var pen = new MediaPen(ResourceBrush("PanelBorder", MediaColor.FromArgb(88, 75, 82, 90), 0.8), 1);
        context.DrawLine(pen, new WindowsPoint(left, powerModeLaneY + Layout.FirstLaneSeparatorOffset), new WindowsPoint(left + width, powerModeLaneY + Layout.FirstLaneSeparatorOffset));
        context.DrawLine(pen, new WindowsPoint(left, averageWattsLaneY + Layout.SecondLaneSeparatorOffset), new WindowsPoint(left + width, averageWattsLaneY + Layout.SecondLaneSeparatorOffset));
    }

    private static void DrawAverageWattsLane(DrawingContext context, IReadOnlyList<BatteryUsageBucket> buckets, double left, double width, double y)
    {
        double slot = width / buckets.Count;
        var labelRects = new List<Rect>();
        foreach ((int start, int end) in UsageRanges(buckets))
        {
            double x = left + start * slot;
            double w = Math.Max(2, (end - start) * slot);

            BatteryUsageBucket[] range = buckets.Skip(start).Take(end - start).ToArray();
            double[] watts = range
                .Where(bucket => bucket.HasData || bucket.Kind is BatteryUsageBucketKind.Sleep
                    or BatteryUsageBucketKind.Missing
                    or BatteryUsageBucketKind.InferredCharge
                    or BatteryUsageBucketKind.ChargeHold)
                .Select(bucket => bucket.AverageWatts)
                .ToArray();
            if (watts.Length == 0)
            {
                continue;
            }

            double averageWatts = watts.Average();
            string label = $"{averageWatts:N1}";
            MediaBrush brush = GetUsageRangeBrush(range[^1]);
            var text = FormatText(label, Typography.LaneLabelSize, brush, "Segoe UI Semibold");
            double textX = Math.Clamp(x + w / 2d - text.Width / 2d, left, left + width - text.Width);
            double? textY = FindAvailableLabelY(new Rect(textX, y, text.Width, text.Height), labelRects, y);
            if (!textY.HasValue)
            {
                continue;
            }

            var labelRect = new Rect(textX, textY.Value, text.Width, text.Height);
            labelRects.Add(labelRect);
            context.DrawText(text, new WindowsPoint(textX, textY.Value));
        }
    }

    private static double? FindAvailableLabelY(Rect preferredRect, IReadOnlyList<Rect> placedLabels, double baseY)
    {
        var candidate = new Rect(preferredRect.X, baseY, preferredRect.Width, preferredRect.Height);
        if (!placedLabels.Any(rect => rect.IntersectsWith(candidate)))
        {
            return candidate.Y;
        }

        return null;
    }

    private static IEnumerable<(int Start, int End)> UsageRanges(IReadOnlyList<BatteryUsageBucket> buckets)
    {
        string? current = null;
        int start = 0;
        for (int i = 0; i <= buckets.Count; i++)
        {
            string? category = i < buckets.Count ? GetUsageRangeCategory(buckets[i]) : null;
            if (category is not null && current is null)
            {
                current = category;
                start = i;
            }
            else if (category != current)
            {
                if (current is not null)
                {
                    yield return (start, i);
                }

                current = category;
                start = i;
            }
        }
    }

    private static string? GetUsageRangeCategory(BatteryUsageBucket bucket)
    {
        if (bucket.Kind == BatteryUsageBucketKind.NoData)
        {
            return null;
        }

        if (bucket.Kind == BatteryUsageBucketKind.Sleep)
        {
            return "sleep";
        }

        if (bucket.Kind == BatteryUsageBucketKind.Missing)
        {
            return "missing";
        }

        if (bucket.IsCharging || bucket.Kind == BatteryUsageBucketKind.InferredCharge)
        {
            return "charge";
        }

        if (bucket.Kind == BatteryUsageBucketKind.ChargeHold)
        {
            return "hold";
        }

        if (IsPowerSaverRange(bucket))
        {
            return "powerSave";
        }

        if (bucket.HasData && !bucket.IsPluggedIn)
        {
            return "discharge";
        }

        return null;
    }

    private static MediaBrush GetUsageRangeBrush(BatteryUsageBucket bucket)
    {
        string? category = GetUsageRangeCategory(bucket);
        MediaColor color = category switch
        {
            "charge" => MediaColor.FromRgb(154, 215, 108),
            "hold" => MediaColor.FromRgb(84, 214, 198),
            "powerSave" => MediaColor.FromRgb(237, 184, 72),
            "sleep" => MediaColor.FromRgb(88, 166, 255),
            "missing" => MediaColor.FromRgb(196, 204, 214),
            _ => MediaColor.FromRgb(174, 180, 188)
        };

        return new SolidColorBrush(color);
    }

    private void OnMouseMove(object sender, System.Windows.Input.MouseEventArgs e)
    {
        IReadOnlyList<BatteryUsageBucket> buckets = GetBuckets();
        if (buckets.Count == 0)
        {
            ClearHover();
            return;
        }

        HoverSelection? selection = HitTestHover(e.GetPosition(this), buckets, CreateLayout(ActualWidth, ActualHeight));
        if (selection is null)
        {
            ClearHover();
            return;
        }

        bool selectionChanged = !_hoverSelection.Equals(selection.Value);
        WindowsPoint position = e.GetPosition(this);
        if (!selectionChanged && _hoverPopup.IsOpen)
        {
            UpdateHoverPopupPosition(position);
            return;
        }

        SetHover(selection.Value, BuildHoverText(buckets, selection.Value), selectionChanged, position);
    }

    private IReadOnlyList<BatteryUsageBucket> GetBuckets() =>
        Buckets as IReadOnlyList<BatteryUsageBucket> ?? Buckets?.ToArray() ?? [];

    private void OnMouseLeave(object sender, System.Windows.Input.MouseEventArgs e)
    {
        WindowsPoint position = Mouse.GetPosition(this);
        if (new Rect(0, 0, ActualWidth, ActualHeight).Contains(position))
        {
            return;
        }

        ClearHover();
    }

    private void OnMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        IReadOnlyList<BatteryUsageBucket> buckets = GetBuckets();
        if (buckets.Count == 0)
        {
            return;
        }

        HoverSelection? selection = HitTestHover(e.GetPosition(this), buckets, CreateLayout(ActualWidth, ActualHeight));
        if (selection is not { Kind: HoverKind.Usage })
        {
            return;
        }

        BatteryUsageSelection batterySelection = BuildBatterySelection(buckets, selection.Value);
        if (SelectionCommand?.CanExecute(batterySelection) == true)
        {
            SelectionCommand.Execute(batterySelection);
            e.Handled = true;
        }
    }

    private void SetHover(HoverSelection selection, string text, bool selectionChanged, WindowsPoint position)
    {
        _hoverSelection = selection;
        if (!Equals(_hoverText.Text, text))
        {
            _hoverText.Text = text;
        }

        UpdateHoverPopupPosition(position);
        _hoverPopup.IsOpen = true;
        if (!_hoverCloseTimer.IsEnabled)
        {
            _hoverCloseTimer.Start();
        }

        if (selectionChanged)
        {
            InvalidateVisual();
        }
    }

    private void ClearHover()
    {
        _hoverCloseTimer.Stop();
        _hoverPopup.IsOpen = false;

        if (_hoverSelection is null)
        {
            return;
        }

        _hoverSelection = null;
        InvalidateVisual();
    }

    private void OnHoverCloseTimerTick(object? sender, EventArgs e)
    {
        if (!_hoverPopup.IsOpen || !IsLoaded || !IsVisible)
        {
            ClearHover();
            return;
        }

        WindowsPoint position = Mouse.GetPosition(this);
        if (!new Rect(0, 0, ActualWidth, ActualHeight).Contains(position))
        {
            ClearHover();
            return;
        }

        IReadOnlyList<BatteryUsageBucket> buckets = GetBuckets();
        if (buckets.Count == 0 || HitTestHover(position, buckets, CreateLayout(ActualWidth, ActualHeight)) is null)
        {
            ClearHover();
        }
    }

    private void UpdateHoverPopupPosition(WindowsPoint position)
    {
        const double edgePadding = 4;
        double popupWidth = _hoverPopup.Child is FrameworkElement child && child.ActualWidth > 0 ? child.ActualWidth : 240;
        ChartLayout layout = CreateLayout(ActualWidth, ActualHeight);
        double maxX = Math.Max(edgePadding, ActualWidth - popupWidth - edgePadding);
        double x = Math.Clamp(position.X - popupWidth / 2d, edgePadding, maxX);
        double y = Math.Max(edgePadding, layout.Top - 22);

        _hoverPopup.HorizontalOffset = x;
        _hoverPopup.VerticalOffset = y;
    }

    private static HoverSelection? HitTestHover(WindowsPoint point, IReadOnlyList<BatteryUsageBucket> buckets, ChartLayout layout)
    {
        if (point.X < layout.Left || point.X > layout.Left + layout.PlotWidth)
        {
            return null;
        }

        int index = Math.Clamp((int)((point.X - layout.Left) / (layout.PlotWidth / buckets.Count)), 0, buckets.Count - 1);
        if (point.Y >= layout.PowerModeLaneY - Layout.PowerPlanHitSlop && point.Y <= layout.PowerModeLaneY + Layout.PowerPlanHitSlop && buckets[index].PowerMode.HasValue)
        {
            return BuildRangeSelection(buckets, index, HoverKind.PowerMode, bucket => bucket.PowerMode == buckets[index].PowerMode);
        }

        if (point.Y >= layout.Top && point.Y <= layout.AverageWattsLaneY + 34)
        {
            string? category = GetUsageRangeCategory(buckets[index]);
            if (category is not null)
            {
                return BuildRangeSelection(buckets, index, HoverKind.Usage, bucket => GetUsageRangeCategory(bucket) == category);
            }
        }

        return null;
    }

    private static HoverSelection BuildRangeSelection(IReadOnlyList<BatteryUsageBucket> buckets, int index, HoverKind kind, Func<BatteryUsageBucket, bool> predicate)
    {
        int start = index;
        while (start > 0 && predicate(buckets[start - 1]))
        {
            start--;
        }

        int end = index + 1;
        while (end < buckets.Count && predicate(buckets[end]))
        {
            end++;
        }

        return new HoverSelection(start, end, kind);
    }

    private static string BuildHoverText(IReadOnlyList<BatteryUsageBucket> buckets, HoverSelection selection)
    {
        BatteryUsageBucket[] range = buckets.Skip(selection.Start).Take(selection.End - selection.Start).ToArray();
        BatteryUsageBucket first = range[0];
        BatteryUsageBucket last = range[^1];
        string title = selection.Kind == HoverKind.PowerMode
            ? "Power Plan"
            : FormatUsageCategory(first);
        string time = $"{first.Start:HH:mm} - {last.End:HH:mm}";
        string duration = FormatDuration(last.End - first.Start);
        string battery = $"{first.BatteryPercent:N0}% -> {last.BatteryPercent:N0}%";
        double averageWatts = range.Select(bucket => bucket.AverageWatts).DefaultIfEmpty(0).Average();
        string powerMode = MostCommonPowerMode(range) is { } mode ? FormatPowerMode(mode) : "Unavailable";

        return selection.Kind == HoverKind.PowerMode
            ? $"{title}\n{FormatPowerMode(first.PowerMode)}\n{time} ({duration})\nAvg W: {averageWatts:N1}"
            : $"{title}\n{time} ({duration})\nBattery: {battery}\nAvg W: {averageWatts:N1}\nPower plan: {powerMode}";
    }

    private static BatteryUsageSelection BuildBatterySelection(IReadOnlyList<BatteryUsageBucket> buckets, HoverSelection selection)
    {
        BatteryUsageBucket[] range = buckets.Skip(selection.Start).Take(selection.End - selection.Start).ToArray();
        BatteryUsageBucket first = range[0];
        BatteryUsageBucket last = range[^1];
        string title = FormatUsageCategory(first);
        string duration = FormatDuration(last.End - first.Start);
        string battery = $"{first.BatteryPercent:N0}% -> {last.BatteryPercent:N0}%";
        double averageWatts = range.Select(bucket => bucket.AverageWatts).DefaultIfEmpty(0).Average();
        string powerMode = MostCommonPowerMode(range) is { } mode ? FormatPowerMode(mode) : "Unavailable";
        return new BatteryUsageSelection
        {
            Start = first.Start,
            End = last.End,
            Title = title,
            Summary = $"{first.Start:HH:mm} - {last.End:HH:mm} ({duration}) | Battery {battery} | Avg W {averageWatts:N1} | {powerMode}"
        };
    }

    private static string FormatUsageCategory(BatteryUsageBucket bucket)
    {
        if (bucket.IsCritical)
        {
            return "Critical";
        }

        if (IsPowerSaverRange(bucket))
        {
            return "Power Save";
        }

        return GetUsageRangeCategory(bucket) switch
        {
            "charge" => "Charge",
            "hold" => "Charge Hold",
            "powerSave" => "Power Save",
            "sleep" => "Sleep",
            "missing" => "Missing Data",
            "discharge" => "Battery Discharge",
            _ => "Battery Usage"
        };
    }

    private static WindowsPowerMode? MostCommonPowerMode(IEnumerable<BatteryUsageBucket> buckets) =>
        buckets
            .Where(bucket => bucket.PowerMode.HasValue)
            .GroupBy(bucket => bucket.PowerMode!.Value)
            .OrderByDescending(group => group.Count())
            .Select(group => (WindowsPowerMode?)group.Key)
            .FirstOrDefault();

    private static string FormatPowerMode(WindowsPowerMode? mode) => mode switch
    {
        WindowsPowerMode.BestPowerEfficiency => "Power efficiency",
        WindowsPowerMode.Balanced => "Balanced",
        WindowsPowerMode.BestPerformance => "Performance",
        _ => "Unavailable"
    };

    private static string FormatDuration(TimeSpan duration)
    {
        if (duration.TotalHours >= 1)
        {
            return $"{(int)duration.TotalHours}h {duration.Minutes}m";
        }

        return $"{Math.Max(1, (int)Math.Round(duration.TotalMinutes))}m";
    }

    private void DrawCurrentMarker(DrawingContext context, IReadOnlyList<BatteryUsageBucket> buckets, double left, double width, double top, double height)
    {
        int index = -1;
        for (int i = 0; i < buckets.Count; i++)
        {
            if (buckets[i].IsCurrent)
            {
                index = i;
                break;
            }
        }

        if (index < 0)
        {
            return;
        }

        double slot = width / buckets.Count;
        double x = left + index * slot + slot / 2d;
        var markerPen = new MediaPen(ResourceBrush("AccentBrush", MediaColor.FromArgb(105, 116, 182, 255), 0.65), 1);
        context.DrawLine(markerPen, new WindowsPoint(x, top), new WindowsPoint(x, top + height));
    }

    private static MediaBrush GetBarBrush(BatteryUsageBucket bucket)
    {
        if (bucket.Kind == BatteryUsageBucketKind.Sleep)
        {
            return new SolidColorBrush(MediaColor.FromRgb(88, 166, 255));
        }

        if (bucket.Kind == BatteryUsageBucketKind.InferredCharge)
        {
            return new SolidColorBrush(MediaColor.FromRgb(154, 215, 108));
        }

        if (bucket.Kind == BatteryUsageBucketKind.ChargeHold)
        {
            return new SolidColorBrush(MediaColor.FromRgb(84, 214, 198));
        }

        if (bucket.IsCharging)
        {
            return new SolidColorBrush(MediaColor.FromRgb(154, 215, 108));
        }

        if (bucket.IsCritical)
        {
            return new SolidColorBrush(MediaColor.FromRgb(214, 92, 83));
        }

        if (IsPowerSaverRange(bucket))
        {
            return new SolidColorBrush(MediaColor.FromRgb(237, 184, 72));
        }

        return new SolidColorBrush(MediaColor.FromRgb(142, 148, 154));
    }

    private static MediaBrush GetPowerModeBrush(WindowsPowerMode mode) => mode switch
    {
        WindowsPowerMode.BestPowerEfficiency => new SolidColorBrush(MediaColor.FromRgb(88, 166, 255)),
        WindowsPowerMode.Balanced => new SolidColorBrush(MediaColor.FromRgb(154, 161, 170)),
        WindowsPowerMode.BestPerformance => new SolidColorBrush(MediaColor.FromRgb(225, 76, 70)),
        _ => new SolidColorBrush(MediaColor.FromRgb(142, 148, 154))
    };

    private static bool IsPowerSaverRange(BatteryUsageBucket bucket) =>
        !bucket.IsPluggedIn
        && bucket.Kind is not BatteryUsageBucketKind.Sleep
            and not BatteryUsageBucketKind.Missing
            and not BatteryUsageBucketKind.NoData
        && bucket.IsPowerSave;

    private void DrawAxisLabels(DrawingContext context, double x, double top, double height)
    {
        MediaBrush majorBrush = ResourceBrush("TextBrush", MediaColor.FromRgb(188, 193, 200), 0.86);
        foreach (double percent in new[] { 100d, 50d, 0d })
        {
            DrawText(context, $"{percent:N0}%", Typography.AxisLabelSize, majorBrush, x, PercentToY(percent, top, height) - 9);
        }

        MediaBrush thresholdBrush = ResourceBrush("MutedTextBrush", MediaColor.FromRgb(142, 149, 158));
        foreach (double percent in height >= 70 ? new[] { 75d, 25d } : []) // No room for them on a low screen.
        {
            DrawText(context, $"{percent:N0}%", Typography.ThresholdLabelSize, thresholdBrush, x, PercentToY(percent, top, height) - 7);
        }
    }

    private static double PercentToY(double percent, double top, double height) =>
        top + (1d - Math.Clamp(percent, 0, 100) / 100d) * height;

    private void DrawTimeLabels(DrawingContext context, double left, double width, double y)
    {
        MediaBrush brush = ResourceBrush("MutedTextBrush", MediaColor.FromRgb(174, 180, 188));
        for (int hour = 0; hour <= 24; hour += 2)
        {
            string label = hour.ToString("00");
            double x = left + width * hour / 24d;
            var formatted = FormatText(label, Typography.TimeLabelSize, brush);
            if (hour == 24)
            {
                x -= formatted.Width;
            }
            else if (hour > 0)
            {
                x -= formatted.Width / 2d;
            }

            context.DrawText(formatted, new WindowsPoint(x, y));
        }
    }

    private void DrawCollecting(DrawingContext context, Rect bounds)
    {
        var pen = new MediaPen(ResourceBrush("PanelBorder", MediaColor.FromArgb(80, 92, 98, 106), 0.75), 1);
        context.DrawLine(pen, new WindowsPoint(12, bounds.Height / 2d), new WindowsPoint(Math.Max(12, bounds.Width - 12), bounds.Height / 2d));
        MediaBrush brush = ResourceBrush("MutedTextBrush", MediaColor.FromRgb(175, 181, 190));
        var text = FormatText("Collecting battery usage data...", Typography.EmptyTextSize, brush);
        context.DrawText(text, new WindowsPoint(Math.Max(8, bounds.Width / 2d - text.Width / 2d), bounds.Height / 2d - text.Height - 8));
    }

    private MediaBrush ResourceBrush(string key, MediaColor fallback, double opacity = 1)
    {
        MediaColor color = TryFindResource(key) is SolidColorBrush brush
            ? brush.Color
            : fallback;

        return new SolidColorBrush(WithOpacity(color, opacity));
    }

    private static MediaColor WithOpacity(MediaColor color, double opacity) =>
        MediaColor.FromArgb((byte)Math.Clamp(opacity * 255, 0, 255), color.R, color.G, color.B);

    private static void DrawText(DrawingContext context, string text, double size, MediaBrush brush, double x, double y, string typeface = "Segoe UI")
    {
        context.DrawText(FormatText(text, size, brush, typeface), new WindowsPoint(x, y));
    }

    private static FormattedText FormatText(string text, double size, MediaBrush brush, string typeface = "Segoe UI") =>
        new(
            text,
            System.Globalization.CultureInfo.CurrentCulture,
            System.Windows.FlowDirection.LeftToRight,
            new Typeface(typeface),
            size,
            brush,
            1.0);

    private readonly record struct ChartLayout(
        double Left,
        double Top,
        double PlotWidth,
        double PlotHeight,
        double RightLabelX,
        double PowerModeLaneY,
        double AverageWattsLaneY,
        double TimeLabelsY);

    private readonly record struct HoverSelection(int Start, int End, HoverKind Kind);

    private enum HoverKind
    {
        Usage,
        PowerMode
    }
}

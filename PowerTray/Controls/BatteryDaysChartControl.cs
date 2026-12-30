using System.Globalization;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using PowerTray.Models;
using PowerTray.Services;
using MediaBrush = System.Windows.Media.Brush;
using MediaBrushes = System.Windows.Media.Brushes;
using MediaPen = System.Windows.Media.Pen;
using WindowsPoint = System.Windows.Point;

namespace PowerTray.Controls;

// One bar per calendar day with the battery energy used, up to the last three months.
public sealed class BatteryDaysChartControl : FrameworkElement
{
    private const int MostDays = 90;
    private const int FewestDays = 14; // So the first days do not start as a few huge bars.
    private const double AxisWidth = 44;
    private const double TopPadding = 26;
    private const double BottomPadding = 22;

    public static readonly DependencyProperty DaysProperty =
        DependencyProperty.Register(nameof(Days), typeof(IReadOnlyList<BatteryDay>), typeof(BatteryDaysChartControl),
            new FrameworkPropertyMetadata(Array.Empty<BatteryDay>(), FrameworkPropertyMetadataOptions.AffectsRender));

    public IReadOnlyList<BatteryDay> Days
    {
        get => (IReadOnlyList<BatteryDay>)GetValue(DaysProperty);
        set => SetValue(DaysProperty, value);
    }

    public static readonly DependencyProperty OpenDayCommandProperty =
        DependencyProperty.Register(nameof(OpenDayCommand), typeof(ICommand), typeof(BatteryDaysChartControl));

    // Gets the DateOnly of the clicked bar.
    public ICommand? OpenDayCommand
    {
        get => (ICommand?)GetValue(OpenDayCommandProperty);
        set => SetValue(OpenDayCommandProperty, value);
    }

    protected override void OnRender(DrawingContext context)
    {
        // Without a background the mouse would only see the bars.
        context.DrawRectangle(MediaBrushes.Transparent, null, new Rect(RenderSize));
        MediaBrush muted = Brush("MutedTextBrush"), grid = Brush("PanelBorder"), bar = Brush("BatteryAccentBrush");
        (DateOnly first, int count, double slot) = Layout();
        BatteryDay[] shown = Days.Where(day => day.Date >= first).ToArray();
        if (!shown.Any(day => day.WattHours > 0))
        {
            DrawText(context, "No battery use recorded yet", muted, ActualWidth / 2, ActualHeight / 2, center: true);
            return;
        }

        double plotHeight = Math.Max(1, ActualHeight - TopPadding - BottomPadding);
        double bottom = TopPadding + plotHeight;
        double top = NiceMaximum(shown.Max(day => day.WattHours));
        BatteryDay[] used = shown.Where(day => day.WattHours > 0).ToArray();
        DrawText(context, $"On days with battery use: {used.Average(day => day.WattHours):N0} Wh and {AppUsageRow.FormatMinutes(TimeSpan.FromMinutes(used.Average(day => day.Minutes)))} on average", muted, 0, 8);
        foreach (double part in new[] { 0, 0.5, 1 })
        {
            double y = bottom - plotHeight * part;
            context.DrawLine(new MediaPen(grid, 1), new WindowsPoint(0, y), new WindowsPoint(ActualWidth - AxisWidth, y));
            DrawText(context, $"{top * part:0.#} Wh", muted, ActualWidth, y, rightAlign: true);
        }

        foreach (BatteryDay day in used)
        {
            double height = Math.Max(1, day.WattHours / top * plotHeight);
            context.DrawRectangle(bar, null, new Rect((day.Date.DayNumber - first.DayNumber) * slot + slot * 0.15, bottom - height, slot * 0.7, height));
        }

        for (int i = 0; i < count; i += Math.Max(1, count / 6))
        {
            DrawText(context, first.AddDays(i).ToString("d MMM", CultureInfo.CurrentCulture), muted, i * slot, bottom + 12);
        }
    }

    protected override void OnMouseLeftButtonUp(MouseButtonEventArgs e)
    {
        base.OnMouseLeftButtonUp(e);
        if (DayAt(e.GetPosition(this).X) is { } day)
        {
            OpenDayCommand?.Execute(day.Date);
        }
    }

    // Null where nothing was recorded.
    private BatteryDay? DayAt(double x)
    {
        (DateOnly first, _, double slot) = Layout();
        DateOnly date = first.AddDays((int)(x / slot));
        return Days.FirstOrDefault(day => day.Date == date);
    }

    protected override void OnMouseMove(System.Windows.Input.MouseEventArgs e)
    {
        base.OnMouseMove(e);
        string? text = DayAt(e.GetPosition(this).X) is { } day
            ? $"{day.Date.ToString("ddd d MMM", CultureInfo.CurrentCulture)}: {day.WattHours:N1} Wh ({day.Percent:N0}%), {AppUsageRow.FormatMinutes(TimeSpan.FromMinutes(day.Minutes))} on battery"
            : null;
        Cursor = text is null ? null : System.Windows.Input.Cursors.Hand;
        if (!Equals(ToolTip, text))
        {
            ToolTip = text;
        }
    }

    public static double NiceMaximum(double value)
    {
        double step = Math.Pow(10, Math.Floor(Math.Log10(Math.Max(value, 0.1))));
        return new[] { 1, 2, 4, 6, 8, 10 }.Select(factor => factor * step).First(limit => limit >= value * 0.999);
    }

    private (DateOnly First, int Count, double Slot) Layout()
    {
        DateOnly today = DateOnly.FromDateTime(DateTime.Today);
        int recorded = Days.Count > 0 ? today.DayNumber - Days[0].Date.DayNumber + 1 : 0;
        int count = Math.Clamp(recorded, FewestDays, MostDays);
        return (today.AddDays(1 - count), count, Math.Max(1, ActualWidth - AxisWidth) / count);
    }

    private static void DrawText(DrawingContext context, string text, MediaBrush brush, double x, double centerY, bool rightAlign = false, bool center = false)
    {
        var formatted = new FormattedText(text, CultureInfo.CurrentCulture, System.Windows.FlowDirection.LeftToRight, new Typeface("Segoe UI"), 10, brush, 1.0);
        double left = rightAlign ? x - formatted.Width : center ? x - formatted.Width / 2 : x;
        context.DrawText(formatted, new WindowsPoint(left, centerY - formatted.Height / 2));
    }

    private MediaBrush Brush(string key) => TryFindResource(key) as MediaBrush ?? MediaBrushes.Gray;
}

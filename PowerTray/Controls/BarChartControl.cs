using System.Globalization;
using System.Windows;
using System.Windows.Media;
using PowerTray.Services;
using MediaBrush = System.Windows.Media.Brush;
using MediaBrushes = System.Windows.Media.Brushes;
using MediaPen = System.Windows.Media.Pen;
using WindowsPoint = System.Windows.Point;

namespace PowerTray.Controls;

// A small row of labelled bars with a tooltip for each.
public sealed class BarChartControl : FrameworkElement
{
    private const double AxisWidth = 44;
    private const double TopPadding = 6;
    private const double BottomPadding = 18;
    private const double LabelWidth = 44;

    public static readonly DependencyProperty BarsProperty =
        DependencyProperty.Register(nameof(Bars), typeof(IReadOnlyList<ChartBar>), typeof(BarChartControl),
            new FrameworkPropertyMetadata(Array.Empty<ChartBar>(), FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty UnitProperty =
        DependencyProperty.Register(nameof(Unit), typeof(string), typeof(BarChartControl), new FrameworkPropertyMetadata("", FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty FillProperty =
        DependencyProperty.Register(nameof(Fill), typeof(MediaBrush), typeof(BarChartControl), new FrameworkPropertyMetadata(MediaBrushes.Gray, FrameworkPropertyMetadataOptions.AffectsRender));

    public IReadOnlyList<ChartBar> Bars
    {
        get => (IReadOnlyList<ChartBar>)GetValue(BarsProperty);
        set => SetValue(BarsProperty, value);
    }

    public string Unit
    {
        get => (string)GetValue(UnitProperty);
        set => SetValue(UnitProperty, value);
    }

    public MediaBrush Fill
    {
        get => (MediaBrush)GetValue(FillProperty);
        set => SetValue(FillProperty, value);
    }

    private double PlotWidth => Math.Max(1, ActualWidth - AxisWidth);

    protected override void OnRender(DrawingContext context)
    {
        // Without a background the mouse would only see the bars.
        context.DrawRectangle(MediaBrushes.Transparent, null, new Rect(RenderSize));
        if (Bars is not { Count: > 0 } bars)
        {
            return;
        }

        var muted = TryFindResource("MutedTextBrush") as MediaBrush ?? MediaBrushes.Gray;
        var gridPen = new MediaPen(TryFindResource("PanelBorder") as MediaBrush ?? MediaBrushes.Gray, 1);
        double plotHeight = Math.Max(1, ActualHeight - TopPadding - BottomPadding);
        double bottom = TopPadding + plotHeight;
        double top = BatteryDaysChartControl.NiceMaximum(bars.Max(bar => bar.Value));
        double slot = PlotWidth / bars.Count;
        foreach (double part in new[] { 0d, 1d })
        {
            double y = bottom - plotHeight * part;
            context.DrawLine(gridPen, new WindowsPoint(0, y), new WindowsPoint(PlotWidth, y));
            FormattedText axis = Text($"{top * part:0.##} {Unit}", muted);
            context.DrawText(axis, new WindowsPoint(ActualWidth - axis.Width, y - axis.Height / 2));
        }

        int labelEvery = Math.Max(1, (int)Math.Ceiling(LabelWidth / slot));
        for (int i = 0; i < bars.Count; i++)
        {
            if (bars[i].Value > 0)
            {
                double height = Math.Max(1, bars[i].Value / top * plotHeight);
                context.DrawRectangle(Fill, null, new Rect(i * slot + slot * 0.15, bottom - height, slot * 0.7, height));
            }

            if (i % labelEvery == 0)
            {
                FormattedText label = Text(bars[i].Label, muted);
                context.DrawText(label, new WindowsPoint(Math.Max(0, (i + 0.5) * slot - label.Width / 2), bottom + 3));
            }
        }
    }

    protected override void OnMouseMove(System.Windows.Input.MouseEventArgs e)
    {
        base.OnMouseMove(e);
        int index = (int)(e.GetPosition(this).X / PlotWidth * (Bars?.Count ?? 0));
        string? text = index >= 0 && index < Bars?.Count ? Bars[index].ToolTip : null;
        if (!Equals(ToolTip, text))
        {
            ToolTip = text;
        }
    }

    private static FormattedText Text(string text, MediaBrush brush) =>
        new(text, CultureInfo.CurrentCulture, System.Windows.FlowDirection.LeftToRight, new Typeface("Segoe UI"), 10, brush, 1.0);
}

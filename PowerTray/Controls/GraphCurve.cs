using System.Globalization;
using System.Windows;
using System.Windows.Media;
using MediaBrush = System.Windows.Media.Brush;
using MediaBrushes = System.Windows.Media.Brushes;
using MediaPen = System.Windows.Media.Pen;
using WindowsPoint = System.Windows.Point;

namespace PowerTray.Controls;

// The line all graphs share, and the point that follows it under the mouse.
public static class GraphCurve
{
    // Level at every reading, so the line never swings above or below what was measured. With a bottom it is the area below the line.
    public static StreamGeometry Build(IReadOnlyList<WindowsPoint> points, double? bottom = null)
    {
        var geometry = new StreamGeometry();
        using (StreamGeometryContext context = geometry.Open())
        {
            context.BeginFigure(bottom is { } start ? new WindowsPoint(points[0].X, start) : points[0], bottom is not null, bottom is not null);
            if (bottom is not null)
            {
                context.LineTo(points[0], false, false);
            }

            for (int i = 1; i < points.Count; i++)
            {
                double middle = (points[i - 1].X + points[i].X) / 2;
                context.BezierTo(new WindowsPoint(middle, points[i - 1].Y), new WindowsPoint(middle, points[i].Y), points[i], true, true);
            }

            if (bottom is { } end)
            {
                context.LineTo(new WindowsPoint(points[^1].X, end), false, false);
            }
        }

        geometry.Freeze();
        return geometry;
    }

    // The height of the drawn line at that place, null where there is none.
    public static double? HeightAt(IReadOnlyList<WindowsPoint> line, double x)
    {
        for (int i = 1; i < line.Count; i++)
        {
            (WindowsPoint from, WindowsPoint to) = (line[i - 1], line[i]);
            if (x < from.X || x > to.X || to.X <= from.X)
            {
                continue;
            }

            // The curve has no formula from x to y, so the place on it is narrowed down.
            double wanted = (x - from.X) / (to.X - from.X), low = 0, high = 1;
            for (int step = 0; step < 12; step++)
            {
                double middle = (low + high) / 2;
                (low, high) = 1.5 * middle * (1 - middle) + middle * middle * middle < wanted ? (middle, high) : (low, middle);
            }

            return from.Y + (to.Y - from.Y) * low * low * (3 - 2 * low);
        }

        return null;
    }

    public static MediaBrush Area(MediaBrush stroke) => Fade(stroke, 0.38);

    public static MediaBrush Fade(MediaBrush brush, double opacity)
    {
        MediaBrush faint = brush.Clone();
        faint.Opacity = opacity;
        faint.Freeze();
        return faint;
    }

    public static MediaBrush Find(FrameworkElement graph, string key) => graph.TryFindResource(key) as MediaBrush ?? MediaBrushes.Gray;

    public static FormattedText Text(Visual graph, string text, MediaBrush brush, double size = 11) => new(text, CultureInfo.CurrentCulture, System.Windows.FlowDirection.LeftToRight,
        new Typeface("Segoe UI"), size, brush, VisualTreeHelper.GetDpi(graph).PixelsPerDip);

    // A line down through the point, and its text beside it.
    public static void DrawPoint(DrawingContext context, FrameworkElement graph, WindowsPoint point, MediaBrush stroke, string label, Rect plot)
    {
        context.DrawLine(new MediaPen(Fade(Find(graph, "MutedTextBrush"), 0.55), 1), new WindowsPoint(point.X, plot.Top + 1), new WindowsPoint(point.X, plot.Bottom - 1));
        context.DrawEllipse(stroke, new MediaPen(Find(graph, "TextBrush"), 1), point, 4, 4);
        FormattedText text = Text(graph, label, Find(graph, "TextBrush"));
        // On the other side near the right edge, so it never covers the point.
        double left = point.X + text.Width + 24 > plot.Right ? Math.Max(plot.Left, point.X - text.Width - 22) : point.X + 10;
        double y = Math.Clamp(point.Y - 30, plot.Top + 2, Math.Max(plot.Top + 2, plot.Bottom - 24));
        context.DrawRoundedRectangle(Find(graph, "TooltipBg"), new MediaPen(Find(graph, "PanelBorder"), 1), new Rect(left, y, text.Width + 12, 21), 4, 4);
        context.DrawText(text, new WindowsPoint(left + 6, y + 3));
    }
}

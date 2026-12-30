using System.Windows;
using WindowsPoint = System.Windows.Point;
using WindowsSize = System.Windows.Size;

namespace PowerTray.Controls;

public static class ChartLabels
{
    private const double Gap = 4;

    // The nearest free place for a label at a point, inside the plot and clear of the labels already there. Null when there is none: no label reads better than two on top of each other.
    public static Rect? Place(WindowsSize size, WindowsPoint point, Rect plot, IReadOnlyCollection<Rect> used, double distance, bool preferAbove = true)
    {
        if (size.Width > plot.Width || size.Height > plot.Height)
        {
            return null;
        }

        for (int row = 0; row < 3; row++)
        {
            double above = point.Y - distance - size.Height - row * (size.Height + Gap);
            double below = point.Y + distance + row * (size.Height + Gap);
            foreach (double y in preferAbove ? new[] { above, below } : [below, above])
            {
                foreach (double x in new[] { point.X - size.Width / 2, point.X - size.Width - distance, point.X + distance })
                {
                    var label = new Rect(new WindowsPoint(Math.Clamp(x, plot.Left, plot.Right - size.Width), y), size);
                    if (label.Top >= plot.Top && label.Bottom <= plot.Bottom && !used.Any(other => other.IntersectsWith(label)))
                    {
                        return label;
                    }
                }
            }
        }

        return null;
    }
}

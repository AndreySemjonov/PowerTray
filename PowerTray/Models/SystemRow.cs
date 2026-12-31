using System.Globalization;
using System.Windows.Media;

namespace PowerTray.Models;

// The list on the System tab.
public enum SystemView
{
    Startup,
    Services,
    Connections,
    Computer,
    Programs,
    Wake,
    Changes,
    Problems,
    Space,
    Background
}

public enum SystemColumn
{
    Name,
    First,
    Second,
    Third,
    Fourth,
    Status
}

// One line of a list on the System tab: a startup app, a service, a connection and so on. What the middle columns mean depends on the list.
public sealed record SystemRow(string Key, string Name, string Detail, string First, string Second, string Third, string Status, bool IsOn)
{
    public ImageSource? Icon { get; init; }
    // What the button does with it, empty when PowerTray cannot change it.
    public string Action { get; init; } = string.Empty;
    // For the right-click menu; the file of a process is looked up there.
    public string FilePath { get; init; } = string.Empty;
    public int ProcessId { get; init; }
    // CPU use of a service, or network use of the app behind a connection, at the last readings.
    public IReadOnlyList<float> Trend { get; init; } = [];

    // Only startup apps have a fourth one.
    public string Fourth { get; init; } = string.Empty;
    // To sort columns by that hold numbers with units.
    public IReadOnlyDictionary<SystemColumn, double>? Amounts { get; init; }

    // For screen readers.
    public string Label => string.Join(", ", new[] { Name, Detail, First, Second, Third, Fourth, Status }.Where(text => text.Length > 0));
}

public static class SystemRows
{
    // Without a column in the order they come.
    public static IReadOnlyList<SystemRow> Arrange(IEnumerable<SystemRow> rows, string filter, SystemColumn? sort, bool isAscending)
    {
        filter = filter.Trim();
        IEnumerable<SystemRow> shown = rows.Where(row => row.Label.Contains(filter, StringComparison.CurrentCultureIgnoreCase));
        if (sort is not { } column)
        {
            return shown.ToArray();
        }

        IEnumerable<(SystemRow Row, string Text, double? Number)> cells = shown.Select(row =>
        {
            string text = column switch
            {
                SystemColumn.Name => row.Name,
                SystemColumn.First => row.First,
                SystemColumn.Second => row.Second,
                SystemColumn.Third => row.Third,
                SystemColumn.Fourth => row.Fourth,
                _ => row.Status
            };
            return (row, text, row.Amounts is { } amounts && amounts.TryGetValue(column, out double amount) ? amount : double.TryParse(text.TrimEnd('%'), NumberStyles.Float, CultureInfo.CurrentCulture, out double number) ? number : (double?)null);
        });
        // Empty cells stay at the end in both directions.
        var filledFirst = cells.OrderBy(cell => cell.Text.Length == 0);
        return (isAscending
                ? filledFirst.ThenBy(cell => cell.Number).ThenBy(cell => cell.Text, StringComparer.CurrentCultureIgnoreCase)
                : filledFirst.ThenByDescending(cell => cell.Number).ThenByDescending(cell => cell.Text, StringComparer.CurrentCultureIgnoreCase))
            .ThenBy(cell => cell.Row.Name, StringComparer.CurrentCultureIgnoreCase)
            .Select(cell => cell.Row).ToArray();
    }
}

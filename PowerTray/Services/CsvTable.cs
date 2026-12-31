using System.Globalization;
using System.IO;
using System.Text;

namespace PowerTray.Services;

// A table as Excel of this PC opens it with a double-click: separator and numbers as set in Windows.
public static class CsvTable
{
    public static void Save(string path, IEnumerable<IReadOnlyList<object?>> rows) => File.WriteAllText(path, Build(rows), new UTF8Encoding(encoderShouldEmitUTF8Identifier: true));

    public static string Build(IEnumerable<IReadOnlyList<object?>> rows)
    {
        string separator = CultureInfo.CurrentCulture.TextInfo.ListSeparator;
        return string.Concat(rows.Select(row => string.Join(separator, row.Select(value => Cell(value, separator))) + "\r\n"));
    }

    private static string Cell(object? value, string separator)
    {
        string text = value switch
        {
            null => string.Empty,
            double number => Math.Round(number, 3).ToString(CultureInfo.CurrentCulture),
            DateTimeOffset time => time.LocalDateTime.ToString("yyyy-MM-dd HH:mm"),
            _ => value.ToString() ?? string.Empty
        };
        // Excel would run a name that looks like a formula.
        if (value is string && text.Length > 0 && "=+-@\t\r".Contains(text[0]))
        {
            text = "'" + text;
        }

        return text.Contains('"') || text.Contains('\n') || text.Contains(separator) ? $"\"{text.Replace("\"", "\"\"")}\"" : text;
    }
}

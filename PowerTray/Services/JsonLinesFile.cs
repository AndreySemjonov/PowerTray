using System.IO;
using System.Text.Json;

namespace PowerTray.Services;

// A history file with one JSON record per line: saving adds lines to the end instead of rewriting everything.
public sealed class JsonLinesFile<T>(string path, JsonSerializerOptions? options = null)
{
    private const int TooManyLines = 30_000; // Of a file where the new items never made up for it.
    private int _lines;

    public bool Exists => File.Exists(path);

    public List<T> Load()
    {
        var items = new List<T>();
        if (!Exists)
        {
            return items;
        }

        _lines = 0;
        string text = File.ReadAllText(path);
        foreach (string line in text.Split('\n', StringSplitOptions.RemoveEmptyEntries))
        {
            _lines++;
            try
            {
                if (JsonSerializer.Deserialize<T>(line, options) is { } item)
                {
                    items.Add(item);
                }
            }
            catch (JsonException)
            {
                // A power cut can leave one cut-off line; the others are still good.
            }
        }

        if (text.Length > 0 && text[^1] != '\n')
        {
            File.AppendAllText(path, "\n");
        }

        return items;
    }

    // "kept" is everything still needed, the added items included: the file is rewritten only when half of it is outdated.
    // When far more is outdated at once, the clock of the PC may be wrong, so nothing is deleted. After a long break the new items soon make up for it.
    public void Append(IReadOnlyCollection<T> added, IReadOnlyCollection<T> kept)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        if (_lines > kept.Count * 2 + 100 && (_lines <= kept.Count * 3 + 100 || _lines > TooManyLines))
        {
            Rewrite(kept);
        }
        else if (added.Count > 0)
        {
            File.AppendAllText(path, ToLines(added));
            _lines += added.Count;
        }
    }

    public void Rewrite(IReadOnlyCollection<T> items)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        SettingsService.WriteAllTextAtomic(path, ToLines(items));
        _lines = items.Count;
    }

    private string ToLines(IEnumerable<T> items) => string.Concat(items.Select(item => JsonSerializer.Serialize(item, options) + "\n"));
}

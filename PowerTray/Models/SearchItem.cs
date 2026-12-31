namespace PowerTray.Models;

// One thing the search box can find: its kind stands on the right, the details below the name.
public sealed record SearchItem(string Name, string Kind, string Detail, Action Open)
{
    private const int ShownPerKind = 6;
    // For screen readers.
    public string Label => $"{Name}, {Kind}, {Detail}";

    // Every word has to be there. The best match first, by its name; at most a few of each kind, so that no kind hides another.
    public static IReadOnlyList<SearchItem> Find(IEnumerable<SearchItem> items, string text)
    {
        string[] words = text.Split(' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        return words.Length == 0 ? [] : items.Where(item => words.All(word => Has(item.Name, word) || Has(item.Detail, word)))
            .Select(item => (Item: item, Rank: Rank(item.Name, string.Join(' ', words))))
            .GroupBy(found => found.Item.Kind)
            .SelectMany(kind => kind.OrderBy(found => found.Rank).ThenBy(found => found.Item.Name, StringComparer.CurrentCultureIgnoreCase).Take(ShownPerKind))
            .OrderBy(found => found.Rank).Select(found => found.Item).ToArray();
    }

    private static bool Has(string text, string word) => text.Contains(word, StringComparison.CurrentCultureIgnoreCase);

    private static int Rank(string name, string text) => name.Equals(text, StringComparison.CurrentCultureIgnoreCase) ? 0
        : name.StartsWith(text, StringComparison.CurrentCultureIgnoreCase) ? 1
        : Has($" {name}", $" {text}") ? 2
        : Has(name, text) ? 3
        : 4;
}

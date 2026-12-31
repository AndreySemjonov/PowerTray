using PowerTray.Models;
using System.Text.RegularExpressions;

namespace PowerTray.Services;

// What one part of a browser used on average.
public sealed record BrowserPart(string Name, double Watts, double CpuPercent, double GpuPercent);

// A browser is dozens of processes with the same name. Their command lines tell what each one is for; which page or extension, only the browser itself knows.
public static class BrowserParts
{
    public const string Pages = "Pages", Extensions = "Extensions", Graphics = "Graphics and video", Network = "Network", Sound = "Sound", Itself = "Browser itself", Helpers = "Helpers";
    private const char Separator = '\t';
    private const double NoticeableShare = 0.25;
    private const double NoticeableWatts = 0.2, NoticeablePercent = 1;

    private static readonly HashSet<string> Browsers = new(StringComparer.OrdinalIgnoreCase) { "chrome", "chromium", "msedge", "msedgewebview2", "brave", "vivaldi", "opera", "arc", "firefox" };

    public static bool IsBrowser(string fileName) => Browsers.Contains(fileName);

    public static string KeyOf(string app, string part) => app + Separator + part;

    // Only which kind of process it is: the rest can hold addresses.
    public static string Parse(string fileName, string commandLine)
    {
        if (fileName.Equals("firefox", StringComparison.OrdinalIgnoreCase))
        {
            // Firefox calls the process of its extensions a tab, too.
            return !commandLine.Contains(" -contentproc", StringComparison.Ordinal) ? Itself : commandLine.TrimEnd().Split(' ')[^1] switch
            {
                "tab" => Pages,
                "gpu" or "rdd" => Graphics,
                "socket" => Network,
                _ => Helpers
            };
        }

        return Regex.Match(commandLine, @"\s--type=([\w-]+)").Groups[1].Value switch
        {
            "" => Itself,
            "renderer" => Regex.IsMatch(commandLine, @"\s--extension-process\b") ? Extensions : Pages,
            "gpu-process" => Graphics,
            "utility" when commandLine.Contains("--utility-sub-type=network.", StringComparison.Ordinal) => Network,
            "utility" when commandLine.Contains("--utility-sub-type=audio.", StringComparison.Ordinal) => Sound,
            _ => Helpers
        };
    }

    // The number a browser itself has for the process of a page: what its extensions see, too.
    public static int ParsePage(string commandLine) => int.TryParse(Regex.Match(commandLine, @"\s--renderer-client-id=(\d+)").Groups[1].Value, out int page) ? page : 0;

    // Averages over the time recorded with parts, largest first. Time on the charger counts with what it would use on battery.
    public static IReadOnlyList<BrowserPart> Use(IEnumerable<UsageSlice> slices, string app, DateTimeOffset start, DateTimeOffset end, DrainModel model)
    {
        LearnedDrain? learned = model.Learned();
        string prefix = KeyOf(app, "");
        // The parts take the place of the browser, so they get their watts like any other app.
        UsageSlice[] split = slices.Where(slice => slice.PartCpuSeconds?.Keys.Any(IsPart) == true).Select(slice => (learned?.AsOnBattery(slice) ?? slice) with
        {
            AppCpuSeconds = Split(slice.AppCpuSeconds, slice.PartCpuSeconds)!,
            AppGpuSeconds = Split(slice.AppGpuSeconds, slice.PartGpuSeconds),
            AppDiskMegabytes = null,
            AppMemory = null
        }).ToArray();
        AppUsageReport all = AppUsageHistoryService.BuildTable(split, start, end, batteryOnly: false, model, AppColumn.Cpu);
        return all.Apps.Where(row => IsPart(row.Name))
            .Select(row => new BrowserPart(row.Name[prefix.Length..], all.BatteryDuration > TimeSpan.Zero ? row.WattHours / all.BatteryDuration.TotalHours : 0, row.AveragePercent, row.GpuPercent))
            .OrderByDescending(part => part.Watts).ThenByDescending(part => part.CpuPercent + part.GpuPercent)
            .ToArray();

        bool IsPart(string name) => name.StartsWith(prefix, StringComparison.OrdinalIgnoreCase);

        Dictionary<string, double>? Split(Dictionary<string, double>? apps, Dictionary<string, double>? parts) =>
            apps?.Where(entry => !entry.Key.Equals(app, StringComparison.OrdinalIgnoreCase)).Concat(parts?.Where(entry => IsPart(entry.Key)) ?? []).ToDictionary(entry => entry.Key, entry => entry.Value, StringComparer.OrdinalIgnoreCase);
    }

    // The next step for the user.
    public static string Describe(IReadOnlyList<BrowserPart> parts)
    {
        const string how = "Press Shift+Esc in the browser: its own task manager names every page and extension.";
        double whole = parts.Sum(Amount);
        BrowserPart? extensions = parts.FirstOrDefault(part => part.Name == Extensions);
        return extensions is not null && Amount(extensions) >= whole * NoticeableShare && (extensions.Watts >= NoticeableWatts || extensions.CpuPercent >= NoticeablePercent)
            ? $"Extensions take {Amount(extensions) / whole * 100:N0}% of it. {how}"
            : how;
    }

    // Watts where they are known, else the work.
    public static double Amount(BrowserPart part) => part.Watts > 0 ? part.Watts : part.CpuPercent + part.GpuPercent;
}

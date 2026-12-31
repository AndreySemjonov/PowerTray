using PowerTray.Models;

namespace PowerTray.Services;

// One app in two times: what it used on average.
public sealed record ComparedApp(string Name, double FirstWatts, double SecondWatts, double FirstCpu, double SecondCpu)
{
    public System.Windows.Media.ImageSource? Icon { get; init; }
    public double Watts => SecondWatts - FirstWatts;
    public double Cpu => SecondCpu - FirstCpu;
    public string WattsText => FirstWatts >= 0.05 || SecondWatts >= 0.05 ? $"{FirstWatts:N1} → {SecondWatts:N1} W" : string.Empty;
    public string WattsChange => ChangeText(Watts, 0.05, "N1", " W");
    public string CpuText => FirstCpu >= 0.05 || SecondCpu >= 0.05 ? $"{FirstCpu:N1} → {SecondCpu:N1}%" : string.Empty;
    public string CpuChange => ChangeText(Cpu, 0.05, "N1", "%");
    // For the color: 1 more, -1 less, 0 the same.
    public int Direction => Math.Abs(Watts) >= 0.05 ? Math.Sign(Watts) : Math.Abs(Cpu) >= 0.5 ? Math.Sign(Cpu) : 0;
    public string Label => string.Join(", ", new[] { Name, WattsText, WattsChange, CpuText }.Where(text => text.Length > 0));

    private static string ChangeText(double change, double least, string format, string unit) =>
        Math.Abs(change) < least ? string.Empty : $"{(change > 0 ? "+" : "-")}{Math.Abs(change).ToString(format)}{unit}";
}

// Which apps used more or less in the second time. Watts are null when nothing tells them.
public sealed record UsageComparison(IReadOnlyList<ComparedApp> Rows, double? FirstWatts, double? SecondWatts, bool IsEstimated, TimeSpan FirstTime, TimeSpan SecondTime)
{
    private const int MaxRows = 15;
    private static readonly TimeSpan LeastOnBattery = TimeSpan.FromMinutes(5);

    public static UsageComparison Build(IReadOnlyList<UsageSlice> slices, (DateTimeOffset From, DateTimeOffset To) first, (DateTimeOffset From, DateTimeOffset To) second, DrainModel model)
    {
        bool isMeasured = new[] { first, second }.All(time => slices.Sum(slice => slice is { OnBattery: true, DrainWattHours: > 0 } ? Math.Max(0, AppUsageHistoryService.OverlapSeconds(slice, time.From, time.To)) : 0) >= LeastOnBattery.TotalSeconds);
        // On the charger nobody measures the watts of the whole PC: then what the same work would use on battery, for both times alike.
        LearnedDrain? learned = isMeasured ? null : model.Learned();
        bool hasWatts = isMeasured || learned is not null;
        IReadOnlyList<UsageSlice> counted = learned is { } drain ? slices.Select(drain.AsOnBattery).ToArray() : slices;
        AppUsageReport before = Report(first), after = Report(second);
        Dictionary<string, AppUsageRow> old = Rows(before), now = Rows(after);
        ComparedApp[] all = old.Keys.Union(now.Keys, StringComparer.OrdinalIgnoreCase)
            .Select(name => new ComparedApp(name, WattsOf(old, name, before), WattsOf(now, name, after), old.GetValueOrDefault(name)?.AveragePercent ?? 0, now.GetValueOrDefault(name)?.AveragePercent ?? 0))
            .OrderByDescending(app => Math.Abs(app.Watts)).ThenByDescending(app => Math.Abs(app.Cpu)).ToArray();
        ComparedApp[] rows = all.Where(app => app.Direction != 0).Take(MaxRows).ToArray(), rest = all.Except(rows).ToArray();
        if (rest.Length > 0 && rows.Length > 0)
        {
            // So that the columns add up.
            rows = [.. rows, new ComparedApp($"{rest.Length} with less change", rest.Sum(app => app.FirstWatts), rest.Sum(app => app.SecondWatts), rest.Sum(app => app.FirstCpu), rest.Sum(app => app.SecondCpu))];
        }

        return new UsageComparison(rows, Total(before), Total(after), learned is not null, before.Duration, after.Duration);

        AppUsageReport Report((DateTimeOffset From, DateTimeOffset To) time) => AppUsageHistoryService.BuildReport(counted, time.From, time.To, batteryOnly: hasWatts, model, allApps: true);
        static Dictionary<string, AppUsageRow> Rows(AppUsageReport report) => report.Rows.ToDictionary(row => row.Name, StringComparer.OrdinalIgnoreCase);
        double WattsOf(Dictionary<string, AppUsageRow> rows, string name, AppUsageReport report) => hasWatts && report.Duration > TimeSpan.Zero ? (rows.GetValueOrDefault(name)?.WattHours ?? 0) / report.Duration.TotalHours : 0;
        double? Total(AppUsageReport report) => hasWatts && report.Duration > TimeSpan.Zero ? report.DrainWattHours / report.Duration.TotalHours : null;
    }

    public string Describe(double? fullWattHours)
    {
        if (FirstWatts is not { } first || SecondWatts is not { } second)
        {
            return "The watts are not known: both times need some minutes on battery. Here is the CPU use.";
        }

        double change = second - first;
        string text = Math.Abs(change) < 0.1 ? $"Both used {second:N1} W" : $"{first:N1} W, then {second:N1} W: {Math.Abs(change):N1} W {(change > 0 ? "more" : "less")}";
        string lasts = fullWattHours is { } full && first > 0.5 && second > 0.5 && Math.Abs(change) >= 0.1 ? $" A full battery lasts {Hours(full / first)}, then {Hours(full / second)}." : "";
        return $"{text}{(IsEstimated ? ", estimated: not all of it was on battery" : "")}.{lasts}";

        static string Hours(double hours) => AppUsageRow.FormatMinutes(TimeSpan.FromHours(Math.Min(hours, 99)));
    }
}

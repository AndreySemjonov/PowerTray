using PowerTray.Controls;
using PowerTray.Models;
using PowerTray.Services;

namespace PowerTray.ViewModels;

// The large graph of the Apps and History pages: a time that is over, in equal slots.
public sealed record TimeGraph(IReadOnlyList<double?> Values, DateTimeOffset Start, TimeSpan Slot, IReadOnlyList<string> TimeLabels, LiveCard Card)
{
    public int Count => Values.Count;
    public GraphSelection? Selection { get; init; }
    public IReadOnlyList<bool> Marks { get; init; } = [];
    public IReadOnlyList<UsagePeakInfo> Peaks { get; init; } = [];
    public IReadOnlyList<GraphBand> Bands { get; init; } = [];
    public IReadOnlyList<GraphEvent> Events { get; init; } = [];
    public IReadOnlyList<double?>? Overlay { get; init; }
    public IReadOnlyList<double?> Forecast { get; init; } = [];
}

// What the cards of the Live, Apps and History pages have in common.
public sealed partial class MainViewModel
{
    private const string WattsCard = "Watts", CpuCard = "CPU", GpuCard = "GPU", NpuCard = "NPU", TemperatureCard = "Temperature", MemoryCard = "Memory", DiskCard = "Disk", NetworkCard = "Network", InternetCard = "Internet", BatteryCard = "Battery";
    private static readonly double[] PercentScales = [25, 50, 100];
    private static readonly double[] TemperatureScales = [100, 120];
    private static readonly double[] WattScales = [10, 20, 30, 50, 75, 100, 150, 250];
    private static readonly double[] SpeedScales = [0.1, 0.5, 1, 5, 10, 25, 50, 100, 250, 500, 1000, 2500, 5000, 10000, 20000];
    private static readonly IReadOnlyDictionary<string, Reading> Readings = new Dictionary<string, Reading>
    {
        [BatteryCard] = new("Battery", sample => sample.BatteryPercent, "%", "N0", [100]),
        [WattsCard] = new("Power use", sample => sample.BatteryPowerWatts, " W", "N1", WattScales),
        [CpuCard] = new("CPU", sample => sample.CpuUsagePercent, "%", "N0", PercentScales),
        [TemperatureCard] = new("Temperature", sample => sample.CpuTemperatureCelsius, " °C", "N0", TemperatureScales, 30),
        [MemoryCard] = new("Memory", sample => sample.MemoryPercent, "%", "N0", [100]),
        [GpuCard] = new("GPU", sample => sample.GpuUsagePercent, "%", "N0", PercentScales),
        [NpuCard] = new("NPU", sample => sample.NpuUsagePercent, "%", "N0", PercentScales),
        [DiskCard] = new("Disk", sample => sample.DiskSpeed, " MB/s", "#,0.0", SpeedScales),
        [NetworkCard] = new("Network", sample => sample.NetworkSpeed, " MB/s", "#,0.0#", SpeedScales),
        [InternetCard] = new("Internet", sample => sample.InternetMilliseconds, " ms", "N0", [50, 100, 200, 500, 1000, 5000])
    };

    private sealed record Reading(string Name, Func<SensorSample, double?> ValueOf, string Unit, string Format, IReadOnlyList<double> Scales, double Minimum = 0)
    {
        public string Show(double value) => value.ToString(Format) + Unit;
    }

    private static readonly string[] StandardCardOrder = [BatteryCard, WattsCard, CpuCard, TemperatureCard, MemoryCard, GpuCard, NpuCard, DiskCard, NetworkCard, InternetCard];

    // The user's order, and what it does not name at its usual place in the end.
    private string[] CardOrder => _settingsService.Current.CardOrder.Intersect(StandardCardOrder).Union(StandardCardOrder).ToArray();

    private IEnumerable<LiveCard> InOrder(IEnumerable<LiveCard> cards)
    {
        string[] order = CardOrder;
        return cards.OrderBy(card => Array.IndexOf(order, card.Kind));
    }

    // Puts a card at the place of another one, the same on all pages. Cards of one kind stay together.
    public void MoveCard(string kind, string target)
    {
        string[] moved = Move(CardOrder, kind, target);
        if (moved.SequenceEqual(CardOrder))
        {
            return;
        }

        _settingsService.Current.CardOrder = [.. moved];
        _settingsService.Save(_settingsService.Current);
        RefreshLive();
        RefreshUsagePeriod();
        _ = RefreshHistoryAsync();
    }

    public static string[] Move(string[] order, string kind, string target)
    {
        int from = Array.IndexOf(order, kind), to = Array.IndexOf(order, target);
        if (from < 0 || to < 0)
        {
            return [.. order];
        }

        List<string> moved = [.. order];
        moved.RemoveAt(from);
        moved.Insert(to, kind);
        return [.. moved];
    }

    // The same choice in Settings for all pages.
    private bool IsCardShown(string kind)
    {
        AppSettings settings = _settingsService.Current;
        return kind switch
        {
            WattsCard => settings.ShowBatteryWattsTile,
            CpuCard => settings.ShowCpuGpuUsageTile,
            TemperatureCard => settings.ShowTemperatureLane,
            MemoryCard => settings.ShowMemoryCard,
            GpuCard => settings.ShowGpuLane,
            NpuCard => settings.ShowNpuCard,
            DiskCard => settings.ShowDiskCard,
            NetworkCard => settings.ShowNetworkCard,
            InternetCard => settings.ShowInternetCard,
            _ => true
        };
    }

    private static double[] ValuesOf(string kind, SensorSample?[] slots, GraphSelection? selection) => slots
        .Where((_, i) => selection is null || (i >= selection.First && i <= selection.Last))
        .Select(sample => sample is null ? null : Readings[kind].ValueOf(sample)).OfType<double>().ToArray();

    private static LiveCard PastCard(string kind, SensorSample?[] slots, DateTimeOffset start, TimeSpan slot, GraphSelection? selection)
    {
        Reading reading = Readings[kind];
        GraphPoint[] points = slots.Select((sample, i) => new GraphPoint(start + slot * (i + 0.5), sample is null ? null : reading.ValueOf(sample))).ToArray();
        double[] known = ValuesOf(kind, slots, selection);
        return new LiveCard(kind, reading.Name, known.Length == 0 ? "--" : reading.Show(known.Average()), known.Length == 0 ? "Nothing recorded" : $"Average, up to {reading.Show(known.Max())}",
            points, reading.Minimum, ScaleFor(points.Select(point => point.Value), reading.Scales), reading.Unit, reading.Format)
        {
            Period = slot * slots.Length,
            End = start + slot * slots.Length
        };
    }

    private static TimeGraph PastGraph(LiveCard card, SensorSample?[] slots, DateTimeOffset start, TimeSpan slot, IReadOnlyList<string> timeLabels)
    {
        Reading reading = Readings[card.Kind];
        // For memory, disk and network the busiest app of that time is not known.
        Func<SensorSample, string?>? busiest = card.Kind switch
        {
            CpuCard or TemperatureCard or WattsCard => sample => sample.TopCpuProcessName,
            GpuCard => sample => sample.TopGpuProcessName,
            _ => null
        };
        return new TimeGraph(card.Points.Select(point => point.Value).ToArray(), start, slot, timeLabels, card)
        {
            Marks = card.Kind == TemperatureCard ? slots.Select(sample => sample?.IsCpuSlowedByHeat == true).ToArray() : [],
            Peaks = card.Kind == BatteryCard ? [] : BuildUsagePeaks(slots, reading.ValueOf, busiest, double.MaxValue, reading.Format, reading.Unit)
        };
    }

    // What can explain a change in a graph: alerts, updates, another power plan.
    private readonly AlertLog _eventLog = new(System.IO.Path.Combine(LogService.AppDataRoot, "events.jsonl"), 500);

    private void MarkOnGraphs(string text) => _eventLog.Add(new PastAlert(DateTimeOffset.Now, string.Empty, text));

    private IReadOnlyList<GraphEvent> EventsBetween(DateTimeOffset start, DateTimeOffset end) => !_settingsService.Current.ShowGraphMarks ? [] :
        _alertLog.NewestFirst.Select(alert => new GraphEvent(alert.At, $"{alert.Title}: {(alert.Text.Length > 90 ? alert.Text[..90] + "..." : alert.Text)}")).Concat(_eventLog.NewestFirst.Select(item => new GraphEvent(item.At, item.Text)))
            .Concat(_problemsOnGraphs.Select(problem => new GraphEvent(problem.At, $"{problem.Kind}: {problem.Name}")))
            .Where(item => item.At >= start && item.At < end).OrderBy(item => item.At).ToArray();

    // What is worth knowing about the chosen time, below the graph.
    private static IEnumerable<LiveFact> DescribePast(string kind, SensorSample?[] slots, TimeSpan slot, GraphSelection? selection, IReadOnlyList<AppUsageRow> apps, TimeSpan slowed)
    {
        Reading reading = Readings[kind];
        SensorSample[] chosen = slots.Where((sample, i) => sample is not null && reading.ValueOf(sample) is not null && (selection is null || (i >= selection.First && i <= selection.Last))).ToArray()!;
        if (chosen.Length == 0)
        {
            yield break;
        }

        SensorSample highest = chosen.MaxBy(reading.ValueOf)!;
        yield return new("Average", reading.Show(chosen.Average(reading.ValueOf)!.Value));
        yield return new("Highest", $"{reading.Show(reading.ValueOf(highest)!.Value)}, {highest.Timestamp.ToString(slot * slots.Length > TimeSpan.FromDays(1) ? "ddd HH:mm" : "HH:mm")}");
        switch (kind)
        {
            case CpuCard:
                yield return new("Above 50%", AppUsageRow.FormatDuration(chosen.Count(sample => sample.CpuUsagePercent > 50) * slot));
                yield return new("Busiest app", Most(app => app.AveragePercent, app => app.CpuText));
                break;
            case TemperatureCard:
                yield return new("Slowed itself down", slowed > TimeSpan.Zero ? AppUsageRow.FormatDuration(slowed) : "no");
                yield return new("Behind the heat", string.Join(", ", apps.Where(app => app.SharePercent >= 5).OrderByDescending(app => app.AveragePercent).Take(3).Select(app => app.Name)));
                break;
            case GpuCard:
                yield return new("Busiest app", Most(app => app.GpuPercent, app => app.GpuText));
                break;
            case MemoryCard:
                yield return new("Largest app", Most(app => app.Memory.Average, app => app.MemoryText));
                yield return new("Keeps growing", Most(app => app.Memory.Growth, app => app.GrowthText) is { Length: > 0 } growing ? growing : "none");
                break;
            case DiskCard or NetworkCard:
                yield return new("Together about", AppUsageHistoryService.FormatMegabytes(chosen.Sum(sample => reading.ValueOf(sample)!.Value) * slot.TotalSeconds));
                yield return new("Busiest app", kind == DiskCard ? Most(app => app.DiskMegabytes, app => app.DiskText) : Most(app => app.NetworkMegabytes ?? 0, app => app.NetworkText));
                break;
            case WattsCard:
                yield return new("Costliest app", Most(app => app.WattHours, app => app.WattHoursText));
                break;
        }

        string Most(Func<AppUsageRow, double> amount, Func<AppUsageRow, string> text) => apps.MaxBy(amount) is { } most && text(most).Length > 0 && amount(most) > 0 ? $"{most.Name}, {text(most)}" : string.Empty;
    }

    // What is known about the apps besides their use in the chosen time.
    private IReadOnlyList<AppUsageRow> Describe(IEnumerable<AppUsageRow> rows)
    {
        ILookup<string, ProcessUsageInfo> processes = ProcessRows.Group(_processStatsService.Usage, GroupsScripts)
            .SelectMany(app => app.Where(process => process.Started != default).Select(process => (app.Key, process))).ToLookup(item => item.Key, item => item.process, StringComparer.OrdinalIgnoreCase);
        return rows.Select(row => !row.IsApp ? row : row with
        {
            Icon = _icons.Find(row.Name),
            RunningCount = processes[row.Name].Count(),
            MemoryBytes = processes[row.Name].Sum(process => process.MemoryBytes),
            Origin = processes[row.Name].Select(process => process.Origin).FirstOrDefault(origin => origin.Length > 0) ?? string.Empty,
            FileName = _processStatsService.FindFileNames(row.Name),
            IsEfficient = _efficiencyMode.IsOn(row.Name),
            IsRemembered = IsSlowedOnBattery(row.Name)
        }).ToArray();
    }
}

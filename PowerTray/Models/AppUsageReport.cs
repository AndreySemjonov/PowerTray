namespace PowerTray.Models;

public sealed record AppUsageReport(IReadOnlyList<AppUsageRow> Rows, TimeSpan Duration, TimeSpan BatteryDuration, double DrainWattHours, double CpuDrainWattHours);

// Slots of the graph, first and last included.
public sealed record GraphSelection(int First, int Last);

public sealed record SlowdownEffect(double BeforePercent, double AfterPercent, double? WattsSaved)
{
    public string CpuText => $"{BeforePercent:N1}% → {AfterPercent:N1}% CPU";
    public string Text => WattsSaved is >= 0.1 ? $"{CpuText}, about {WattsSaved:N1} W less" : CpuText;
}

public sealed record AppUsageRow(string Name, double AveragePercent, double MaxPercent, TimeSpan ActiveTime, double WattHours, double SharePercent, double BarPercent, bool IsApp)
{
    // The same app one week earlier; null when there is nothing to compare with.
    public AppUsageRow? LastWeek { get; init; }
    public bool IsEfficient { get; init; }

    // For rows that are not about CPU: what they are instead.
    public string? Note { get; init; }
    // How much longer the battery would last without this app.
    public TimeSpan ExtraTime { get; init; }
    // Set while plugged in: what it would use on battery.
    public double WattsOnBattery { get; init; }
    public bool IsOnlyIfOnBattery => WattsOnBattery > 0;
    // The watts come from a test instead of an estimate.
    public bool IsMeasured { get; init; }
    public int RunningCount { get; init; }
    public long MemoryBytes { get; init; }
    // The programs that started it.
    public string Origin { get; init; } = string.Empty;
    // Was busy in the time shown, but does not run any more.
    public bool IsEnded { get; init; }
    // The program behind the name; empty when it is not known.
    public string FileName { get; init; } = string.Empty;
    // CPU use over the last 10 minutes, for the small line, and the top of its scale.
    public IReadOnlyList<double?> Trend { get; init; } = [];
    public double TrendMaximum => Math.Max(5, Trend.Max() ?? 0);
    public string MemoryText => IsEnded ? "ended" : MemoryBytes > 0 ? AppProcess.FormatMemory(MemoryBytes) : string.Empty;
    public string RunningText => RunningCount == 0 ? "not running now" : $"{RunningCount} running, {AppProcess.FormatMemory(MemoryBytes)}";

    // CPU use before and since the app was slowed down; null until there is enough to compare.
    public SlowdownEffect? Effect { get; init; }

    // Always in Efficiency mode on battery.
    public bool IsRemembered { get; init; }
    public bool CanSlow => IsApp && !ProcessUsageInfo.IsSystemName(Name);
    public string SlowText => IsRemembered ? "Slow on battery" : IsEfficient ? "Slowed" : "Slow down";
    public string SlowLabel => $"{SlowText}: {Name}";
    public string SlowToolTip => IsRemembered ? "Runs in Efficiency mode whenever the laptop is on battery. Click to stop that."
        : IsEfficient ? "Runs in Efficiency mode. Click for normal speed."
        : "Runs the app in Efficiency mode to save battery, until it closes or PowerTray closes. Right-click to do this always on battery.";
    public string ExtraTimeText => ExtraTime < TimeSpan.FromMinutes(1) ? string.Empty
        : IsOnlyIfOnBattery ? $"{(IsMeasured ? "✓ " : "~")}{WattsOnBattery:N1} W, -{FormatMinutes(ExtraTime)}" : $"{(IsMeasured ? "✓ " : "")}+{FormatMinutes(ExtraTime)}";

    public string CpuText => Note is not null ? Note
        : Effect is not null ? $"Eco: {Effect.CpuText}"
        : LastWeek is not null ? $"Avg {AveragePercent:N1}%, before {LastWeek.AveragePercent:N1}%"
        : IsApp ? $"Avg {AveragePercent:N1}% | Max {MaxPercent:N0}%{(RunningCount > 0 ? $" | {RunningText}" : "")}" : $"Avg {AveragePercent:N1}%";

    public string EnergyText => WattHours >= 0.005 ? $"~{WattHours:N2} Wh" : string.Empty;

    public string ShareText => $"{SharePercent:N0}%";

    public string ToolTipText => string.Join(Environment.NewLine, new[]
    {
        Name,
        FileName.Length > 0 ? $"File: {FileName}" : null,
        Origin.Length > 0 ? $"Started by {Origin}" : null,
        RunningCount > 0 ? $"{RunningCount} running now, {AppProcess.FormatMemory(MemoryBytes)} memory" : null,
        Note ?? $"Average CPU: {AveragePercent:N1}%",
        ExtraTime < TimeSpan.FromMinutes(1) ? null
            : IsOnlyIfOnBattery ? $"On battery it would use about {WattsOnBattery:N1} W: {FormatMinutes(ExtraTime)} less from the level now"
            : $"Closing it now: about {FormatMinutes(ExtraTime)} more on battery",
        IsMeasured ? "✓ These watts were measured, not estimated" : null,
        Effect is not null ? $"Since Efficiency mode: {Effect.Text}" : null,
        IsApp ? $"Highest CPU: {MaxPercent:N1}%" : null,
        IsApp ? $"Time above 1% CPU: {FormatDuration(ActiveTime)}" : null,
        WattHours > 0 ? $"Estimated battery use: {WattHours:N2} Wh" : null,
        LastWeek is not null ? $"The 7 days before: {LastWeek.AveragePercent:N1}% average CPU, {LastWeek.WattHours:N2} Wh" : null,
        WattHours > 0 ? "Battery use is estimated from CPU and GPU use: good for ranking apps, not an exact measurement." : null,
        IsApp ? "Click for its processes, runs and history. Right-click for Efficiency mode." : null
    }.Where(line => line is not null));

    // For estimates, where seconds would only look exact.
    public static string FormatMinutes(TimeSpan value) => value.TotalHours >= 1 ? FormatDuration(value) : $"{(int)value.TotalMinutes} min";

    public static string FormatDuration(TimeSpan value) =>
        value.TotalHours >= 1 ? $"{(int)value.TotalHours}h {value.Minutes}m"
        : value.TotalMinutes >= 1 ? $"{(int)value.TotalMinutes}m {value.Seconds}s"
        : $"{Math.Max(0, (int)value.TotalSeconds)}s";
}

using MediaBrush = System.Windows.Media.Brush;

namespace PowerTray.Models;

public enum AppColumn
{
    Battery,
    Cpu,
    Gpu,
    Memory,
    Disk,
    Network,
    Busy
}

// In megabytes. The growth is 0 for an app that does not keep growing.
public readonly record struct AppMemory(double Average, double Highest, double Growth);

public readonly record struct AppTotals(double WattHours, double Cpu, double Gpu, double Memory, double Disk, double Network, TimeSpan Time);

public sealed record AppUsageReport(IReadOnlyList<AppUsageRow> Rows, TimeSpan Duration, TimeSpan BatteryDuration, double DrainWattHours, double CpuDrainWattHours)
{
    // Also the small ones that share a row.
    public IReadOnlyList<AppUsageRow> Apps { get; init; } = [];
}

// Something that happened at one moment of a graph.
public sealed record GraphEvent(DateTimeOffset At, string Text);

// Slots of the graph, first and last included.
public sealed record GraphSelection(int First, int Last);

public sealed record SlowdownEffect(double BeforePercent, double AfterPercent, double? WattsSaved)
{
    public string CpuText => $"{BeforePercent:N1}% → {AfterPercent:N1}% CPU";
    public string Text => WattsSaved is >= 0.1 ? $"{CpuText}, about {WattsSaved:N1} W less" : CpuText;
}

public sealed record AppUsageRow(string Name, double AveragePercent, double MaxPercent, TimeSpan ActiveTime, double WattHours, double SharePercent, bool IsApp)
{
    public double GpuPercent { get; init; }
    public double DiskMegabytes { get; init; }
    // Null when it was not asked for.
    public double? NetworkMegabytes { get; init; }
    public AppMemory Memory { get; init; }
    public System.Windows.Media.ImageSource? Icon { get; init; }
    // Of all rows together, for the colors.
    public AppTotals Totals { get; init; }
    // The same app one week earlier; null when there is nothing to compare with.
    public AppUsageRow? LastWeek { get; init; }
    public bool IsEfficient { get; init; }

    // For rows that are no app: what they are instead.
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
    // The program behind the name; empty when it is not known.
    public string FileName { get; init; } = string.Empty;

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

    public string WattHoursText => WattHours >= 0.005 ? $"{WattHours:N2} Wh" : string.Empty;
    public string CpuText => AveragePercent >= 0.05 ? $"{AveragePercent:N1}%" : IsApp ? "0%" : string.Empty;
    public string GpuText => GpuPercent >= 0.05 ? $"{GpuPercent:N1}%" : IsApp ? "0%" : string.Empty;
    public string MemoryText => Memory.Average > 0 ? FormatMegabytes(Memory.Average) : string.Empty;
    public string DiskText => DiskMegabytes >= 0.1 ? Services.AppUsageHistoryService.FormatMegabytes(DiskMegabytes) : string.Empty;
    public string NetworkText => NetworkMegabytes >= 0.1 ? Services.AppUsageHistoryService.FormatMegabytes(NetworkMegabytes.Value) : string.Empty;
    public string BusyText => ActiveTime >= TimeSpan.FromSeconds(1) ? FormatDuration(ActiveTime) : string.Empty;
    public MediaBrush WattHoursHeat => ProcessRow.HeatOf(WattHours, Totals.WattHours);
    public MediaBrush CpuHeat => ProcessRow.HeatOf(AveragePercent, Totals.Cpu);
    public MediaBrush GpuHeat => ProcessRow.HeatOf(GpuPercent, Totals.Gpu);
    public MediaBrush MemoryHeat => ProcessRow.HeatOf(Memory.Average, Totals.Memory);
    public MediaBrush DiskHeat => ProcessRow.HeatOf(DiskMegabytes, Totals.Disk);
    public MediaBrush NetworkHeat => ProcessRow.HeatOf(NetworkMegabytes ?? 0, Totals.Network);
    public MediaBrush BusyHeat => ProcessRow.HeatOf(ActiveTime.TotalSeconds, Totals.Time.TotalSeconds);

    // For screen readers.
    public string Label => $"{Name}, CPU {CpuText}, GPU {GpuText}{(MemoryText.Length > 0 ? $", memory {MemoryText}" : "")}{(WattHoursText.Length > 0 ? $", battery {WattHoursText}" : "")}";

    public string GrowthText => Memory.Growth > 0 ? $"+{FormatMegabytes(Memory.Growth)}" : string.Empty;

    // Beside the name.
    public string DetailText => Note
        ?? (Effect is not null ? $"was {Effect.CpuText}"
        : Memory.Growth > 0 ? $"memory keeps growing: {GrowthText}"
        : LastWeek is not null ? $"before {LastWeek.AveragePercent:N1}% CPU" : string.Empty);

    private static string FormatMegabytes(double megabytes) => AppProcess.FormatMemory((long)(megabytes * Services.DiskAndNetwork.Megabyte));

    public string ShareText => $"{SharePercent:N0}%";

    public string ToolTipText => string.Join(Environment.NewLine, new[]
    {
        Name,
        FileName.Length > 0 ? $"File: {FileName}" : null,
        Origin.Length > 0 ? $"Started by {Origin}" : null,
        RunningCount > 0 ? $"{RunningCount} running now, {AppProcess.FormatMemory(MemoryBytes)} memory" : null,
        Note ?? $"Average CPU: {AveragePercent:N1}%",
        Memory.Average > 0 ? $"Memory in that time: {FormatMegabytes(Memory.Average)} on average, up to {FormatMegabytes(Memory.Highest)}{(Memory.Growth > 0 ? $", keeps growing: {GrowthText}" : "")}" : null,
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
        IsApp ? "Click for its processes, runs and history. Right-click for Efficiency mode."
            : Name == Services.AppUsageHistoryService.OtherName ? "Programs that started and ended between two readings. Click to see which ones start now." : null
    }.Where(line => line is not null));

    // Days and hours: a laptop runs for weeks.
    public static string FormatUpTime(TimeSpan value) => value.TotalDays >= 1 ? $"{value.Days} d {value.Hours} h" : FormatDuration(value);

    // For estimates, where seconds would only look exact.
    public static string FormatMinutes(TimeSpan value) => value.TotalHours >= 1 ? FormatDuration(value) : $"{(int)value.TotalMinutes} min";

    public static string FormatDuration(TimeSpan value) =>
        value.TotalHours >= 1 ? $"{(int)value.TotalHours}h {value.Minutes}m"
        : value.TotalMinutes >= 1 ? $"{(int)value.TotalMinutes}m {value.Seconds}s"
        : $"{Math.Max(0, (int)value.TotalSeconds)}s";
}

public enum GraphBandKind
{
    Sleep,
    Charging,
    Held,
    Saver,
    // Only named under the mouse.
    Plan
}

// A time on a graph with something special about it.
public sealed record GraphBand(DateTimeOffset From, DateTimeOffset To, GraphBandKind Kind, string Text);

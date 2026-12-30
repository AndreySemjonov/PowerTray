namespace PowerTray.Models;

public sealed record AppUsageReport(IReadOnlyList<AppUsageRow> Rows, TimeSpan Duration, TimeSpan BatteryDuration, double DrainWattHours, double CpuDrainWattHours);

// Slots of the graph, first and last included.
public sealed record GraphSelection(int First, int Last);

public sealed record AppUsageRow(string Name, double AveragePercent, double MaxPercent, TimeSpan ActiveTime, double WattHours, double SharePercent, double BarPercent, bool IsApp)
{
    public string CpuText => AveragePercent <= 0
        ? "Screen, Wi-Fi, GPU, idle"
        : IsApp ? $"Avg {AveragePercent:N1}% | Max {MaxPercent:N0}%" : $"Avg {AveragePercent:N1}%";

    public string EnergyText => WattHours >= 0.005 ? $"~{WattHours:N2} Wh" : string.Empty;

    public string ShareText => $"{SharePercent:N0}%";

    public string ToolTipText => string.Join(Environment.NewLine, new[]
    {
        Name,
        $"Average CPU: {AveragePercent:N1}%",
        IsApp ? $"Highest CPU: {MaxPercent:N1}%" : null,
        IsApp ? $"Time above 1% CPU: {FormatDuration(ActiveTime)}" : null,
        WattHours > 0 ? $"Estimated battery use: {WattHours:N2} Wh" : null,
        "Battery use is estimated from CPU use: good for ranking apps, not an exact measurement."
    }.Where(line => line is not null));

    public static string FormatDuration(TimeSpan value) =>
        value.TotalHours >= 1 ? $"{(int)value.TotalHours}h {value.Minutes}m"
        : value.TotalMinutes >= 1 ? $"{(int)value.TotalMinutes}m {value.Seconds}s"
        : $"{Math.Max(0, (int)value.TotalSeconds)}s";
}

namespace PowerTray.Models;

public sealed class BatteryUsageSnapshot
{
    // Empty when no full charge was seen in the last week.
    public string SinceFullChargeText { get; init; } = string.Empty;
    public IReadOnlyList<BatteryUsageBucket> Buckets { get; init; } = [];
    // One total per day, today last.
    public IReadOnlyList<Services.BatteryDay> Days { get; init; } = [];
    // What a full battery holds.
    public double? FullWattHours { get; init; }
}

namespace PowerTray.Models;

public enum BatteryUsageBucketKind
{
    Observed,
    Sleep,
    Missing,
    InferredCharge,
    ChargeHold,
    NoData
}

public sealed class BatteryUsageBucket
{
    public DateTimeOffset Start { get; init; }
    public DateTimeOffset End { get; init; }
    public int BatteryPercent { get; init; }
    public double AverageWatts { get; init; }
    public bool IsPluggedIn { get; init; }
    public bool IsCharging { get; init; }
    public bool IsPowerSave { get; init; }
    public bool HasData { get; init; }
    // Measured, or known from the readings before and after it.
    public bool IsKnown => HasData || Kind is BatteryUsageBucketKind.Sleep or BatteryUsageBucketKind.InferredCharge or BatteryUsageBucketKind.ChargeHold;
    public BatteryUsageBucketKind Kind { get; init; } = BatteryUsageBucketKind.Observed;
    public WindowsPowerMode? PowerMode { get; init; }
}

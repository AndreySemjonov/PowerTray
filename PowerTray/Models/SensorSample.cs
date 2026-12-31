namespace PowerTray.Models;

public sealed record SensorSample
{
    public DateTimeOffset Timestamp { get; init; } = DateTimeOffset.Now;
    public double? CpuUsagePercent { get; init; }
    public double? GpuUsagePercent { get; init; }
    // Null without an NPU.
    public double? NpuUsagePercent { get; init; }
    public double? MemoryPercent { get; init; }
    // Both directions together, in megabytes per second.
    public double? DiskSpeed { get; init; }
    public double? NetworkSpeed { get; init; }
    // Until a server on the internet answers. Only while its card is shown.
    public double? InternetMilliseconds { get; init; }
    // The speed of every drive and network adapter by itself, only when there is more than one.
    public IReadOnlyDictionary<string, double>? Parts { get; init; }
    // Of every processor by itself.
    public IReadOnlyList<double> CorePercents { get; init; } = [];
    public double? CpuTemperatureCelsius { get; init; }
    public bool? IsCpuSlowedByHeat { get; init; }
    public Services.CpuBrake? CpuBrake { get; init; }
    public double? CpuPackagePowerWatts { get; init; }
    public double? BatteryPowerWatts { get; init; }
    // Only in the history of the battery.
    public double? BatteryPercent { get; init; }
    public bool IsPluggedIn { get; init; }
    public double? FanRpm { get; init; }
    public string? TopCpuProcessName { get; init; }
    public string? TopGpuProcessName { get; init; }
}

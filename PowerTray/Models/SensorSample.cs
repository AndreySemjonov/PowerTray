namespace PowerTray.Models;

public sealed class SensorSample
{
    public DateTimeOffset Timestamp { get; init; } = DateTimeOffset.Now;
    public double CpuUsagePercent { get; init; }
    public double? GpuUsagePercent { get; init; }
    public double? MemoryPercent { get; init; }
    // Both directions together, in megabytes per second.
    public double? DiskSpeed { get; init; }
    public double? NetworkSpeed { get; init; }
    // Of every processor by itself.
    public IReadOnlyList<double> CorePercents { get; init; } = [];
    public double? CpuTemperatureCelsius { get; init; }
    public bool? IsCpuSlowedByHeat { get; init; }
    public double? CpuPackagePowerWatts { get; init; }
    public double? BatteryPowerWatts { get; init; }
    public bool IsPluggedIn { get; init; }
    public double? FanRpm { get; init; }
    public string? TopCpuProcessName { get; init; }
    public string? TopGpuProcessName { get; init; }
}

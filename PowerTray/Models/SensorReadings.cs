namespace PowerTray.Models;

public sealed class SensorReadings
{
    public bool IsAvailable { get; init; }
    public string Status { get; init; } = "HWiNFO shared memory not available";
    public double? CpuUsagePercent { get; init; }
    public double? CpuTemperatureCelsius { get; init; }
    // Null when the source does not tell.
    public bool? IsCpuSlowedByHeat { get; init; }
    public Services.CpuBrake? CpuBrake { get; init; }
    public double? CpuPackagePowerWatts { get; init; }
    public double? GpuUsagePercent { get; init; }
    public double? BatteryPowerWatts { get; init; }
    public IReadOnlyDictionary<string, double> FanRpm { get; init; } = new Dictionary<string, double>();
}

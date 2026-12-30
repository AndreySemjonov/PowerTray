using System.Diagnostics;
using PowerTray.Models;

namespace PowerTray.Services;

// CPU use and watts come from Windows. The temperature comes from the helper service: it needs a driver that only administrators may use.
public sealed class BuiltInSensorProvider : ISensorProvider, IDisposable
{
    public const string StatusName = "Built-in sensors";
    private static readonly TimeSpan TemperatureRetry = TimeSpan.FromMinutes(5);

    private readonly WindowsBatteryUsagePipeClient _helper = new();
    private bool _hasEnergyMeter = true;
    private (long Energy, long Time)? _previousEnergy;
    private (long Busy, long Total)? _previousCpu;
    private DateTimeOffset _nextTemperatureTry;
    private string _temperatureProblem = string.Empty;

    public string Name => StatusName;

    public SensorReadings Read()
    {
        (double Degrees, bool? IsSlowed)? heat = ReadTemperature();
        double? temperature = heat?.Degrees;
        return new SensorReadings
        {
            IsAvailable = true,
            Status = temperature is null ? $"{StatusName} partial: no CPU temperature, {_temperatureProblem}" : $"{StatusName} active",
            CpuUsagePercent = ReadCpuUsage(),
            CpuTemperatureCelsius = temperature,
            IsCpuSlowedByHeat = heat?.IsSlowed,
            CpuPackagePowerWatts = ReadPackageWatts()
        };
    }

    // Pausing: the next reading starts over instead of averaging over the pause.
    public void Dispose()
    {
        _previousEnergy = null;
        _previousCpu = null;
        _nextTemperatureTry = default;
    }

    // Windows counts the energy in picowatt-hours and the time in milliseconds.
    public static double? Watts(long picowattHours, long milliseconds) =>
        picowattHours > 0 && milliseconds > 0 ? picowattHours / 1e12 * 3_600_000 / milliseconds : null;

    private (double Degrees, bool? IsSlowed)? ReadTemperature()
    {
        if (DateTimeOffset.Now < _nextTemperatureTry)
        {
            return null;
        }

        CommandResult? result = _helper.TryGetCpuTemperatureAsync().GetAwaiter().GetResult();
        if (result is { Success: true } && CpuTemperature.Parse(result.StandardOutput) is { } heat)
        {
            return heat;
        }

        _nextTemperatureTry = DateTimeOffset.Now + TemperatureRetry;
        _temperatureProblem = string.IsNullOrEmpty(result?.Message) ? "the helper service does not answer or is too old" : result.Message;
        LogService.FeatureInfoOnChange([LogFeature.CpuGpuUsage], "cpu-temperature", _temperatureProblem, $"No CPU temperature: {_temperatureProblem}.");
        return null;
    }

    private double? ReadCpuUsage()
    {
        (long busy, long total) = ProcessReader.ReadSystemTicks();
        (long Busy, long Total)? previous = _previousCpu;
        _previousCpu = (busy, total);
        return previous is { } last && total > last.Total ? Math.Clamp((busy - last.Busy) * 100d / (total - last.Total), 0, 100) : null;
    }

    private double? ReadPackageWatts()
    {
        if (!_hasEnergyMeter)
        {
            return null;
        }

        try
        {
            InstanceDataCollectionCollection meters = new PerformanceCounterCategory("Energy Meter").ReadCategory();
            InstanceData[] packages = Packages("Energy");
            (long Energy, long Time) now = (packages.Sum(package => package.RawValue), Packages("Time").Select(package => package.RawValue).FirstOrDefault());
            (long Energy, long Time)? previous = _previousEnergy;
            _previousEnergy = now;
            return previous is { } last ? Watts(now.Energy - last.Energy, now.Time - last.Time) : null;

            InstanceData[] Packages(string counter) => meters[counter]?.Values.Cast<InstanceData>()
                .Where(meter => meter.InstanceName.EndsWith("_PKG", StringComparison.OrdinalIgnoreCase)).ToArray() ?? [];
        }
        catch (Exception ex) // This PC has no energy meter, or its counters are broken.
        {
            _hasEnergyMeter = false;
            LogService.Info($"No CPU watts from Windows: {ex.Message}");
            return null;
        }
    }
}

using System.Diagnostics;
using PowerTray.Models;

namespace PowerTray.Services;

// CPU use and watts come from Windows. The temperature comes from the helper service: it needs a driver that only administrators may use.
public sealed class BuiltInSensorProvider : IDisposable
{
    public const string StatusName = "Built-in sensors";
    private static readonly TimeSpan LongestRetry = TimeSpan.FromMinutes(5);

    private readonly WindowsBatteryUsagePipeClient _helper = new();
    private bool _hasEnergyMeter = true;
    private (long Energy, long Time)? _previousEnergy;
    private (long Busy, long Total)? _previousCpu;
    private DateTimeOffset _nextTemperatureTry;
    private (double Degrees, bool? IsSlowed, CpuBrake? Brake)? _lastTemperature;
    private int _missedAnswers;
    private string _temperatureProblem = string.Empty;

    // Asking the helper costs more than all other readings together. While set, the last answer is good enough.
    public bool KeepsTemperature { get; set; }
    public bool ReadsTemperature { get; set; } = true;

    public SensorReadings Read()
    {
        (double Degrees, bool? IsSlowed, CpuBrake? Brake)? heat = ReadTemperature();
        double? temperature = heat?.Degrees;
        return new SensorReadings
        {
            IsAvailable = true,
            Status = temperature is null ? $"{StatusName} partial: no CPU temperature, {_temperatureProblem}" : $"{StatusName} active",
            CpuUsagePercent = ReadCpuUsage(),
            CpuTemperatureCelsius = temperature,
            IsCpuSlowedByHeat = heat?.IsSlowed,
            CpuBrake = heat?.Brake,
            CpuPackagePowerWatts = ReadPackageWatts()
        };
    }

    // Pausing: the next reading starts over instead of averaging over the pause.
    public void Dispose()
    {
        _previousEnergy = null;
        _previousCpu = null;
        _lastTemperature = null;
        _nextTemperatureTry = default;
        _missedAnswers = 0;
    }

    // A busy helper answers again soon. Without one every try holds up the other readings, so they get rarer.
    public static TimeSpan RetryAfter(int missedAnswers) => TimeSpan.FromSeconds(Math.Min(LongestRetry.TotalSeconds, 2.5 * Math.Pow(2, missedAnswers)));

    // Windows counts the energy in picowatt-hours and the time in milliseconds.
    public static double? Watts(long picowattHours, long milliseconds) =>
        picowattHours > 0 && milliseconds > 0 ? picowattHours / 1e12 * 3_600_000 / milliseconds : null;

    private (double Degrees, bool? IsSlowed, CpuBrake? Brake)? ReadTemperature() => _lastTemperature = KeepsTemperature && ReadsTemperature && _lastTemperature is not null ? _lastTemperature : AskTemperature();

    private (double Degrees, bool? IsSlowed, CpuBrake? Brake)? AskTemperature()
    {
        if (!ReadsTemperature || DateTimeOffset.Now < _nextTemperatureTry)
        {
            _temperatureProblem = ReadsTemperature ? _temperatureProblem : "it is turned off in Settings";
            return null;
        }

        CommandResult? result = _helper.TryGetCpuTemperatureAsync().GetAwaiter().GetResult();
        if (result is { Success: true } && CpuTemperature.Parse(result.StandardOutput) is { } heat)
        {
            _missedAnswers = 0;
            return heat;
        }

        // An answer without a temperature will not change soon: no Intel processor or no driver.
        _nextTemperatureTry = DateTimeOffset.Now + (result is null ? RetryAfter(++_missedAnswers) : LongestRetry);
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

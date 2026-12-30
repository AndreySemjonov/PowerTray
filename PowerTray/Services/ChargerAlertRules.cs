using PowerTray.Models;

namespace PowerTray.Services;

public static class ChargerAlertRules
{
    public static readonly TimeSpan PowerWindow = TimeSpan.FromMinutes(10);
    private const double DrainWatts = 2;
    private const double SlowChargeWatts = 10;
    // Above this, slow charging is normal.
    private const int SlowChargeMaxPercent = 70;

    // Alert text when the charger was connected for the whole window but the battery drained or barely charged, else null.
    // A battery held at its charge limit reads about 0 W and is fine.
    public static string? CheckPower(IReadOnlyList<SensorSample> samples, DateTimeOffset now, int batteryPercent)
    {
        SensorSample[]? recent = BatteryDrainAlertRules.CoveredWindow(samples, now, PowerWindow);
        if (recent is null || recent.Any(sample => !sample.IsPluggedIn))
        {
            return null;
        }

        double[] watts = recent.Where(sample => sample.BatteryPowerWatts is not null).Select(sample => sample.BatteryPowerWatts!.Value).ToArray();
        if (watts.Length < 5)
        {
            return null;
        }

        double average = watts.Average();
        bool Mostly(Func<double, bool> condition) => watts.Count(condition) >= watts.Length * 0.9;
        if (average <= -DrainWatts && Mostly(value => value < -0.5))
        {
            return $"The charger is connected, but the battery is draining at {-average:N1} W. The charger or cable may be too weak.";
        }

        return average < SlowChargeWatts && batteryPercent < SlowChargeMaxPercent && Mostly(value => value > 0.5)
            ? $"The battery is charging at only {average:N1} W. Check the charger and cable, or plug the charger straight into the laptop."
            : null;
    }
}

// Counts short charger dropouts. One is usually a person moving the cable; two close together point to the charger, cable or dock.
public sealed class ChargerDropoutCounter
{
    private static readonly TimeSpan MaxDropout = TimeSpan.FromSeconds(30);
    private static readonly TimeSpan CountWindow = TimeSpan.FromMinutes(30);
    private readonly List<DateTimeOffset> _dropouts = [];
    private bool? _pluggedIn;
    private DateTimeOffset? _lostAt;

    // Alert text when the charger came back from its second short dropout within the window, else null.
    public string? Observe(bool pluggedIn, DateTimeOffset now)
    {
        bool? previous = _pluggedIn;
        _pluggedIn = pluggedIn;
        if (previous is null || previous == pluggedIn)
        {
            return null;
        }

        if (!pluggedIn)
        {
            _lostAt = now;
            return null;
        }

        if (_lostAt is not { } lostAt || now - lostAt > MaxDropout)
        {
            return null;
        }

        _dropouts.Add(now);
        _dropouts.RemoveAll(time => now - time > CountWindow);
        return _dropouts.Count < 2
            ? null
            : $"The charger dropped out {_dropouts.Count} times in the last {CountWindow.TotalMinutes:N0} min. Check the plug, cable or dock.";
    }
}

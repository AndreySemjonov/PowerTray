namespace PowerTray.Services;

// Compares the reported battery watts with how fast the percentage falls. When they do not fit, the percentage wins.
// shortcut: it needs the battery to fall by about 4% first, use the remaining mWh from Windows when that is too slow.
public sealed class WattsCheck
{
    private const int NeededPercent = 3; // Less says too little, because the percentage is a whole number.
    private const int KeptPercent = 5;
    private const double LowestFit = 0.6, HighestFit = 1.67;
    private static readonly TimeSpan LongestGap = TimeSpan.FromMinutes(2);

    // The moments the percentage fell, with the energy measured up to then.
    private readonly List<(DateTimeOffset Time, int Percent, double WattHours)> _steps = [];
    private readonly object _sync = new();
    private DateTimeOffset _last;
    private int _lastPercent;
    private double _wattHours;

    // Watts are negative on battery.
    public (double? Watts, bool IsEstimate) Check(DateTimeOffset now, bool pluggedIn, int percent, double? watts, double? fullWattHours)
    {
        lock (_sync)
        {
            TimeSpan passed = now - _last;
            bool goesOn = passed >= TimeSpan.Zero && passed <= LongestGap && percent <= _lastPercent;
            _last = now;
            if (pluggedIn || percent <= 0 || fullWattHours is not > 0 || !goesOn)
            {
                _steps.Clear();
                _lastPercent = pluggedIn ? 0 : percent;
                return (watts, false);
            }

            _wattHours += Math.Max(0, -watts ?? 0) * passed.TotalHours;
            if (percent < _lastPercent)
            {
                _steps.Add((now, percent, _wattHours));
                _steps.RemoveAll(step => step.Percent - percent > KeptPercent);
                _lastPercent = percent;
            }

            if (_steps.Count < 2 || _steps[0].Percent - _steps[^1].Percent < NeededPercent)
            {
                return (watts, false);
            }

            double hours = (_steps[^1].Time - _steps[0].Time).TotalHours;
            double byPercent = (_steps[0].Percent - _steps[^1].Percent) / 100d * fullWattHours.Value / hours;
            double measured = (_steps[^1].WattHours - _steps[0].WattHours) / hours;
            return measured >= byPercent * LowestFit && measured <= byPercent * HighestFit ? (watts, false) : (-byPercent, true);
        }
    }
}

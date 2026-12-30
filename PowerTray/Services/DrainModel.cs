namespace PowerTray.Services;

// Learns "idle watts + watts per 1% CPU" of this PC from minutes on battery (a least-squares line, newer minutes count more).
// shortcut: screen brightness and GPU load are not inputs, so they blur the line; add them if the split between CPU and "not CPU" must be exact.
public sealed record DrainModel(double Minutes, double Cpu, double Watts, double CpuCpu, double CpuWatts)
{
    public const int MinutesNeeded = 120;
    private const double KeepPerMinute = 0.9995; // Half the weight is gone after about a day on battery.
    private const double MinCpuSpread = 3; // Percent. With steady CPU use there is no slope to see.
    private const double MaxCpuShare = 0.85;

    public static readonly DrainModel Empty = new(0, 0, 0, 0, 0);

    public DrainModel Add(double cpuPercent, double watts) => new(
        Minutes * KeepPerMinute + 1,
        Cpu * KeepPerMinute + cpuPercent,
        Watts * KeepPerMinute + watts,
        CpuCpu * KeepPerMinute + cpuPercent * cpuPercent,
        CpuWatts * KeepPerMinute + cpuPercent * watts);

    // Null until there is enough varied data, or when the result makes no physical sense.
    public (double IdleWatts, double WattsPerCpuPercent)? Learned()
    {
        if (Minutes < MinutesNeeded)
        {
            return null;
        }

        double variance = CpuCpu / Minutes - Cpu / Minutes * (Cpu / Minutes);
        if (variance < MinCpuSpread * MinCpuSpread)
        {
            return null;
        }

        double slope = (CpuWatts / Minutes - Cpu / Minutes * (Watts / Minutes)) / variance;
        double idle = (Watts - slope * Cpu) / Minutes;
        return slope is > 0.02 and < 5 && idle > 0.5 ? (idle, slope) : null;
    }

    // The part of the measured drain that goes to CPU work.
    public double CpuShare(double cpuPercent, double watts) => Learned() is { } learned && watts > 0
        ? Math.Clamp(learned.WattsPerCpuPercent * cpuPercent / watts, 0, MaxCpuShare)
        : Math.Clamp(cpuPercent / 50d, 0.05, MaxCpuShare); // Rule of thumb until then: 2% of the drain per 1% CPU.

    public string Describe() => Learned() is { } learned
        ? $"This PC: {learned.IdleWatts:N1} W idle + {learned.WattsPerCpuPercent:N2} W per 1% CPU."
        : Minutes < MinutesNeeded
            ? $"Rough estimate: learning this PC, {Minutes:N0} of {MinutesNeeded} min on battery."
            : "Rough estimate: CPU use on battery was too steady to learn from.";
}

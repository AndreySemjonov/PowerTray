namespace PowerTray.Services;

public readonly record struct LearnedDrain(double IdleWatts, double WattsPerCpuPercent, double WattsPerBrightnessPercent);

// Learns "idle watts + watts per 1% CPU + watts per 1% brightness" of this PC from minutes on battery (least squares, newer minutes count more).
// shortcut: GPU load is not an input, so it blurs the result; add it if games or video make the split clearly wrong.
public sealed record DrainModel(double Minutes, double Cpu, double Watts, double CpuCpu, double CpuWatts)
{
    public const int MinutesNeeded = 120;
    private const double KeepPerMinute = 0.9995; // Half the weight is gone after about a day on battery.
    private const double MinCpuSpread = 3; // Percent. With steady CPU use there is no slope to see.
    private const double MinBrightnessSpread = 5;
    private const double MaxCorrelation = 0.8; // If brightness and CPU always change together, they cannot be told apart.
    private const double MaxCpuShare = 0.85;
    private const double MaxKnownShare = 0.95;

    public static readonly DrainModel Empty = new(0, 0, 0, 0, 0);

    // The same sums for the minutes with a known brightness; versions before 0.9.9 saved none.
    public BrightnessSums? Screen { get; init; }

    public DrainModel Add(double cpuPercent, double watts, double? brightness = null) => new(
        Minutes * KeepPerMinute + 1,
        Cpu * KeepPerMinute + cpuPercent,
        Watts * KeepPerMinute + watts,
        CpuCpu * KeepPerMinute + cpuPercent * cpuPercent,
        CpuWatts * KeepPerMinute + cpuPercent * watts)
    {
        Screen = brightness is { } light ? (Screen ?? new BrightnessSums(0, 0, 0, 0, 0, 0, 0, 0, 0)).Add(cpuPercent, light, watts) : Screen
    };

    // Null until there is enough varied data, or when the result makes no physical sense.
    public LearnedDrain? Learned()
    {
        if (Screen?.Learned() is { } withScreen)
        {
            return withScreen;
        }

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
        return Checked((Watts - slope * Cpu) / Minutes, slope, 0);
    }

    // The parts of the measured drain that go to CPU work and to the screen. The screen is 0 until its watts are known.
    public (double Cpu, double Screen) Shares(double cpuPercent, double? brightness, double watts)
    {
        if (Learned() is not { } learned || watts <= 0)
        {
            return (Math.Clamp(cpuPercent / 50d, 0.05, MaxCpuShare), 0); // Rule of thumb until then: 2% of the drain per 1% CPU.
        }

        double cpu = Math.Clamp(learned.WattsPerCpuPercent * cpuPercent / watts, 0, MaxCpuShare);
        return (cpu, Math.Clamp(learned.WattsPerBrightnessPercent * (brightness ?? 0) / watts, 0, MaxKnownShare - cpu));
    }

    public string Describe() => Learned() is { } learned
        ? $"This PC: {learned.IdleWatts:N1} W idle + {learned.WattsPerCpuPercent:N2} W per 1% CPU{(learned.WattsPerBrightnessPercent > 0 ? $" + {learned.WattsPerBrightnessPercent * 100:N1} W screen at full brightness" : "")}."
        : Minutes < MinutesNeeded
            ? $"Rough estimate: learning this PC, {Minutes:N0} of {MinutesNeeded} min on battery."
            : "Rough estimate: CPU use on battery was too steady to learn from.";

    private static LearnedDrain? Checked(double idle, double perCpu, double perBrightness) =>
        idle > 0.5 && perCpu is > 0.02 and < 5 && perBrightness is >= 0 and < 0.5 ? new(idle, perCpu, perBrightness) : null;

    public sealed record BrightnessSums(double Minutes, double Cpu, double Light, double Watts, double CpuCpu, double LightLight, double CpuLight, double CpuWatts, double LightWatts)
    {
        public BrightnessSums Add(double cpu, double light, double watts) => new(
            Minutes * KeepPerMinute + 1,
            Cpu * KeepPerMinute + cpu,
            Light * KeepPerMinute + light,
            Watts * KeepPerMinute + watts,
            CpuCpu * KeepPerMinute + cpu * cpu,
            LightLight * KeepPerMinute + light * light,
            CpuLight * KeepPerMinute + cpu * light,
            CpuWatts * KeepPerMinute + cpu * watts,
            LightWatts * KeepPerMinute + light * watts);

        public LearnedDrain? Learned()
        {
            if (Minutes < MinutesNeeded)
            {
                return null;
            }

            double cpuMean = Cpu / Minutes, lightMean = Light / Minutes, wattsMean = Watts / Minutes;
            double cpuVariance = CpuCpu / Minutes - cpuMean * cpuMean;
            double lightVariance = LightLight / Minutes - lightMean * lightMean;
            double cpuLight = CpuLight / Minutes - cpuMean * lightMean;
            if (cpuVariance < MinCpuSpread * MinCpuSpread ||
                lightVariance < MinBrightnessSpread * MinBrightnessSpread ||
                cpuLight * cpuLight > MaxCorrelation * MaxCorrelation * cpuVariance * lightVariance)
            {
                return null;
            }

            double cpuWatts = CpuWatts / Minutes - cpuMean * wattsMean;
            double lightWatts = LightWatts / Minutes - lightMean * wattsMean;
            double determinant = cpuVariance * lightVariance - cpuLight * cpuLight;
            double perCpu = (cpuWatts * lightVariance - lightWatts * cpuLight) / determinant;
            double perLight = (lightWatts * cpuVariance - cpuWatts * cpuLight) / determinant;
            return Checked(wattsMean - perCpu * cpuMean - perLight * lightMean, perCpu, perLight);
        }
    }
}

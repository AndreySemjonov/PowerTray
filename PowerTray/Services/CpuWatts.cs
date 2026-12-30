using PowerTray.Models;

namespace PowerTray.Services;

// What an app costs right now. While the watts of this PC are not learned on battery yet, the power reading of the CPU itself tells what work costs, also on the charger.
public static class CpuWatts
{
    private const int MinReadings = 30;
    // With a CPU that is always as busy there is no slope to see.
    private const double MinSpread = 1;
    private const double Lowest = 0.02, Highest = 5;
    // The rule of thumb of DrainModel: 2% of the watts per 1% CPU.
    private const double SharePerPercent = 0.02;

    // Watts per 1% CPU, by least squares over the readings. Null when they do not show it.
    public static double? PerPercent(IReadOnlyList<SensorSample> samples)
    {
        (double Cpu, double Watts)[] known = samples.Where(sample => sample is { CpuPackagePowerWatts: > 0, CpuUsagePercent: not null }).Select(sample => (sample.CpuUsagePercent!.Value, sample.CpuPackagePowerWatts!.Value)).ToArray();
        if (known.Length < MinReadings)
        {
            return null;
        }

        double cpu = known.Average(item => item.Cpu), watts = known.Average(item => item.Watts);
        double spread = known.Average(item => (item.Cpu - cpu) * (item.Cpu - cpu));
        double slope = known.Average(item => (item.Cpu - cpu) * (item.Watts - watts)) / Math.Max(spread, 1e-9);
        return spread >= MinSpread * MinSpread && slope is >= Lowest and <= Highest ? slope : null;
    }

    public static Func<double, double, double> OfApp(LearnedDrain? learned, double? perPercent, double? watts)
    {
        double perCpu = learned?.WattsPerCpuPercent ?? perPercent ?? SharePerPercent * Math.Max(0, watts ?? 0);
        double perGpu = learned?.WattsPerGpuPercent ?? 0;
        return (cpuPercent, gpuPercent) => perCpu * cpuPercent + perGpu * gpuPercent;
    }
}

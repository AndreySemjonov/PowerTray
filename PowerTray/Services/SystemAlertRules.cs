using PowerTray.Models;

namespace PowerTray.Services;

// When the PC as a whole gets too hot or too full.
public static class SystemAlertRules
{
    // Little space left: under a tenth of the drive, and under 20 GB. A drive already told about has to get a quarter more first.
    public static string[] FindFullDrives(IEnumerable<(string Name, long Free, long Total)> drives, IReadOnlyCollection<string> told) =>
        drives.Where(drive => drive.Total > 0 && drive.Free < Math.Min(drive.Total / 10d, 20d * (1L << 30)) * (told.Contains(drive.Name) ? 1.25 : 1)).Select(drive => drive.Name).ToArray();

    // shortcut: about where Intel laptop CPUs slow themselves down, read the limit of the CPU if others need it.
    public const double HotCelsius = 95;
    public static readonly TimeSpan HotTime = TimeSpan.FromMinutes(3);
    private static readonly TimeSpan FullTime = TimeSpan.FromMinutes(1);
    // Readings come at least once a minute.
    private static readonly TimeSpan LongestGap = TimeSpan.FromSeconds(90);
    private const double MostOfTheTime = 0.8;

    // What to tell when the CPU was at its limit most of the last minutes, else null.
    public static string? DescribeHeat(IReadOnlyList<SensorSample> samples, DateTimeOffset now, AppUsageRow? busiest)
    {
        SensorSample[] recent = Last(samples, now, HotTime).Where(sample => sample.CpuTemperatureCelsius.HasValue).ToArray();
        if (recent.Length == 0 || recent.Average(sample => sample.CpuTemperatureCelsius >= HotCelsius || sample.IsCpuSlowedByHeat == true ? 1d : 0) < MostOfTheTime)
        {
            return null;
        }

        double slowed = recent.Average(sample => sample.IsCpuSlowedByHeat == true ? 1d : 0);
        return $"{recent.Average(sample => sample.CpuTemperatureCelsius):N0} °C for {HotTime.TotalMinutes:N0} minutes{(slowed >= 0.05 ? ", and the CPU slows itself down" : "")}.{(busiest is null ? "" : $" Most of the work: {busiest.Name}, {busiest.ShareText}.")}";
    }

    public static bool IsMemoryFull(IReadOnlyList<SensorSample> samples, DateTimeOffset now, int limitPercent)
    {
        SensorSample[] recent = Last(samples, now, FullTime);
        return limitPercent > 0 && recent.Length > 0 && recent.All(sample => sample.MemoryPercent >= limitPercent);
    }

    public static readonly TimeSpan LongestGrowth = TimeSpan.FromHours(12);
    private static readonly TimeSpan[] GrowthWindows = [LongestGrowth, TimeSpan.FromHours(3)];
    private static readonly TimeSpan ShortestGrowth = TimeSpan.FromHours(1);
    private const double LeastGrowth = 1000;

    // An app whose memory only ever went up, by a gigabyte or more and to at least twice as much: it probably never gives any back.
    public static (string Name, string Text)? FindGrowing(IReadOnlyList<UsageSlice> slices, DateTimeOffset now, IReadOnlySet<string> leftAlone)
    {
        foreach (TimeSpan window in GrowthWindows)
        {
            UsageSlice[] recent = slices.Where(slice => slice.AppMemory is not null && slice.Start >= now - window).OrderBy(slice => slice.Start).ToArray();
            if (recent.Length == 0 || now - recent[^1].Start > TimeSpan.FromMinutes(5))
            {
                continue;
            }

            foreach ((string name, AppMemory memory) in AppUsageHistoryService.MemoryOf(recent, now - window, now, batteryOnly: false).Where(app => app.Value.Growth >= LeastGrowth && !leftAlone.Contains(app.Key) && !ProcessUsageInfo.IsSystemName(app.Key)).OrderByDescending(app => app.Value.Growth))
            {
                UsageSlice first = recent.First(slice => slice.AppMemory!.ContainsKey(name));
                double before = first.AppMemory![name] / first.Seconds, after = recent[^1].AppMemory!.GetValueOrDefault(name) / recent[^1].Seconds;
                TimeSpan time = now - first.Start;
                if (after >= before * 2 && time >= ShortestGrowth)
                {
                    return (name, $"{name} grew from {Size(before)} to {Size(after)} in {AppUsageRow.FormatMinutes(time)}, without ever giving memory back. A restart of the app frees it.");
                }
            }
        }

        return null;

        static string Size(double megabytes) => AppProcess.FormatMemory((long)(megabytes * DiskAndNetwork.Megabyte));
    }

    // Empty when there are no readings of the whole time, for example after a short sleep.
    private static SensorSample[] Last(IReadOnlyList<SensorSample> samples, DateTimeOffset now, TimeSpan time)
    {
        SensorSample[] around = samples.Where(sample => sample.Timestamp > now - time - LongestGap && sample.Timestamp <= now).ToArray();
        return around.Length == 0 || around[0].Timestamp > now - time * 0.9 || around.Zip(around.Skip(1), (one, next) => next.Timestamp - one.Timestamp).Any(gap => gap > LongestGap)
            ? [] : around.Where(sample => sample.Timestamp > now - time).ToArray();
    }
}

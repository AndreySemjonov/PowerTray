using PowerTray.Models;

namespace PowerTray.Services;

public static class BatteryDrainAlertRules
{
    private static readonly TimeSpan MaxGap = TimeSpan.FromMinutes(2);
    private static readonly TimeSpan MaxStartDelay = TimeSpan.FromMinutes(1);

    // Alert text when the battery drained at least thresholdWatts on average across the whole window, else null.
    public static string? Check(IReadOnlyList<SensorSample> samples, DateTimeOffset now, double thresholdWatts, TimeSpan window)
    {
        SensorSample[]? recent = CoveredWindow(samples, now, window);
        if (recent is null)
        {
            return null;
        }

        double[] drainWatts = recent
            .Where(sample => sample.BatteryPowerWatts is not null)
            .Select(sample => -sample.BatteryPowerWatts!.Value)
            .ToArray();
        if (drainWatts.Length < 5 || drainWatts.Count(watts => watts > 0.5) < drainWatts.Length * 0.9)
        {
            return null;
        }

        double average = drainWatts.Average();
        if (average < thresholdWatts)
        {
            return null;
        }

        string? topProcess = recent
            .Select(sample => sample.TopCpuProcessName)
            .Where(name => !string.IsNullOrWhiteSpace(name))
            .GroupBy(name => name!, StringComparer.OrdinalIgnoreCase)
            .OrderByDescending(group => group.Count())
            .FirstOrDefault()?.Key;
        string text = $"Battery drain has averaged {average:N1} W for {window.TotalMinutes:N0} min.";
        return topProcess is null ? text : $"{text} Top CPU user: {topProcess}.";
    }

    // The samples of the window, or null when they do not cover it: a few seconds after a resume or a dashboard open are not enough.
    internal static SensorSample[]? CoveredWindow(IReadOnlyList<SensorSample> samples, DateTimeOffset now, TimeSpan window)
    {
        DateTimeOffset start = now - window;
        SensorSample[] recent = samples.Where(sample => sample.Timestamp >= start && sample.Timestamp <= now).ToArray();
        return recent.Length < 5 ||
            recent[0].Timestamp - start > MaxStartDelay ||
            recent.Zip(recent.Skip(1), (previous, next) => next.Timestamp - previous.Timestamp).Any(gap => gap > MaxGap)
            ? null
            : recent;
    }
}

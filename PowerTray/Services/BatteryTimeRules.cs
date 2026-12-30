using PowerTray.Models;

namespace PowerTray.Services;

public static class BatteryTimeRules
{
    private static readonly TimeSpan MinTimeOnBattery = TimeSpan.FromMinutes(2);
    private static readonly TimeSpan ShortestSession = TimeSpan.FromMinutes(10);
    private static readonly TimeSpan IgnoredPlugIn = TimeSpan.FromMinutes(2);

    // How much longer the battery would last without each app, going by the last 10 minutes.
    public static IReadOnlyDictionary<string, TimeSpan> ExtraTimes(IReadOnlyList<UsageSlice> slices, DateTimeOffset now, double remainingWattHours, DrainModel model)
    {
        AppUsageReport report = AppUsageHistoryService.BuildReport(slices, now - AppUsageHistoryService.RecentPeriod, now, batteryOnly: true, model);
        if (report.BatteryDuration < MinTimeOnBattery || report.DrainWattHours <= 0 || remainingWattHours <= 0)
        {
            return new Dictionary<string, TimeSpan>();
        }

        double watts = report.DrainWattHours / report.BatteryDuration.TotalHours;
        return report.Rows.Where(row => row.IsApp).ToDictionary(
            row => row.Name,
            row => TimeSpan.FromHours(remainingWattHours / (watts - row.WattHours / report.BatteryDuration.TotalHours) - remainingWattHours / watts),
            StringComparer.OrdinalIgnoreCase);
    }

    // What the time on battery that just ended cost, or null when it was too short to matter.
    public static string? DescribeSession(IReadOnlyList<UsageSlice> slices, DateTimeOffset now, DrainModel model)
    {
        DateTimeOffset start = now;
        double pluggedSeconds = 0;
        foreach (UsageSlice slice in slices.OrderByDescending(slice => slice.Start))
        {
            // A short plug-in does not split the session: chargers drop out, and this one was plugged in a moment ago.
            pluggedSeconds = slice.OnBattery ? 0 : pluggedSeconds + slice.Seconds;
            if (pluggedSeconds > IgnoredPlugIn.TotalSeconds)
            {
                break;
            }

            start = slice.OnBattery ? slice.Start : start;
        }

        AppUsageReport report = AppUsageHistoryService.BuildReport(slices, start, now, batteryOnly: true, model);
        if (report.BatteryDuration < ShortestSession || report.DrainWattHours <= 0)
        {
            return null;
        }

        string top = string.Join(", ", report.Rows.Where(row => row.IsApp && row.SharePercent >= 1).Take(2).Select(row => $"{row.Name} {row.ShareText}"));
        return $"{AppUsageRow.FormatMinutes(report.BatteryDuration)} on battery, {report.DrainWattHours:N1} Wh used.{(top.Length > 0 ? $" Top: {top}." : "")}";
    }
}

// Notices a long gap between two readings (the laptop slept) and what the battery lost in it.
public sealed class SleepDrainWatch
{
    private static readonly TimeSpan ShortestSleep = TimeSpan.FromHours(1);
    // Right after waking up Windows can still report the old percentage.
    private static readonly TimeSpan SettleTime = TimeSpan.FromSeconds(20);
    private const int LowestLoss = 5;
    private const double LowestLossPerHour = 0.5;

    private (DateTimeOffset At, int Percent, bool PluggedIn)? _last;
    private (DateTimeOffset At, int Percent)? _asleep;
    private DateTimeOffset _woke;

    public void Reset() => (_last, _asleep) = (null, null);

    public string? Observe(DateTimeOffset now, int percent, bool pluggedIn)
    {
        if (percent <= 0)
        {
            return null; // Battery not readable at the moment.
        }

        if (_last is { PluggedIn: false } last && now - last.At >= ShortestSleep)
        {
            _asleep = (last.At, last.Percent);
            _woke = now;
        }

        _last = (now, percent, pluggedIn);
        if (_asleep is not { } before || now - _woke < SettleTime)
        {
            return null;
        }

        _asleep = null;
        TimeSpan slept = _woke - before.At;
        int lost = before.Percent - percent;
        double perHour = lost / slept.TotalHours;
        return lost >= LowestLoss && perHour >= LowestLossPerHour
            ? $"The battery lost {lost}% in {AppUsageRow.FormatMinutes(slept)} of sleep ({perHour:N1}% per hour)."
            : null;
    }
}

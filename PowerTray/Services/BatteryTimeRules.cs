using PowerTray.Models;

namespace PowerTray.Services;

public static class BatteryTimeRules
{
    private const double MaxMeasuredFactor = 3;
    public static readonly TimeSpan BusyWindow = TimeSpan.FromMinutes(5);
    public static readonly TimeSpan ComparedTime = TimeSpan.FromMinutes(10);
    private static readonly TimeSpan MinComparedTime = TimeSpan.FromMinutes(2);
    private const double LowestComparedPercent = 1;
    // One busy core, on processors with many of them.
    private static readonly double BusyPercent = Math.Min(5, 80d / Environment.ProcessorCount);
    private static readonly TimeSpan MinTimeOnBattery = TimeSpan.FromMinutes(2);
    private static readonly TimeSpan ShortestSession = TimeSpan.FromMinutes(10);
    private static readonly TimeSpan IgnoredPlugIn = TimeSpan.FromMinutes(2);

    // What each app uses on battery, going by the last 10 minutes. Measured watts replace the estimate when they are of the same size: the app may be doing something else now.
    public static IReadOnlyDictionary<string, AppCost> Costs(IReadOnlyList<UsageSlice> slices, DateTimeOffset now, double remainingWattHours, DrainModel model, IReadOnlyList<AppTestResult>? measured = null)
    {
        AppUsageReport report = AppUsageHistoryService.BuildReport(slices, now - AppUsageHistoryService.RecentPeriod, now, batteryOnly: true, model);
        if (report.BatteryDuration < MinTimeOnBattery || report.DrainWattHours <= 0 || remainingWattHours <= 0)
        {
            return new Dictionary<string, AppCost>();
        }

        double watts = report.DrainWattHours / report.BatteryDuration.TotalHours;
        return report.Rows.Where(row => row.IsApp).ToDictionary(
            row => row.Name,
            row =>
            {
                double appWatts = row.WattHours / report.BatteryDuration.TotalHours;
                double? known = measured?.FirstOrDefault(result => result.App.Equals(row.Name, StringComparison.OrdinalIgnoreCase))?.Watts;
                bool isMeasured = known > appWatts / MaxMeasuredFactor && known < appWatts * MaxMeasuredFactor && known < watts * 0.9;
                appWatts = isMeasured ? known!.Value : appWatts;
                return new AppCost(appWatts, TimeSpan.FromHours(remainingWattHours / (watts - appWatts) - remainingWattHours / watts), isMeasured);
            },
            StringComparer.OrdinalIgnoreCase);
    }

    // The app's CPU use in the 10 minutes before it was slowed down and since then. Null without enough readings on both sides or without real use before.
    public static SlowdownEffect? CompareSlowdown(IReadOnlyList<UsageSlice> slices, string app, DateTimeOffset slowedAt, DateTimeOffset now, DrainModel model)
    {
        return Average(slowedAt - ComparedTime, slowedAt) is >= LowestComparedPercent and { } before && Average(slowedAt, now) is { } after
            ? new SlowdownEffect(before, after, model.Learned()?.WattsPerCpuPercent * (before - after))
            : null;

        double? Average(DateTimeOffset start, DateTimeOffset end)
        {
            AppUsageReport report = AppUsageHistoryService.BuildReport(slices, start, end, batteryOnly: false, model, allApps: true);
            return report.Duration < MinComparedTime ? null
                : report.Rows.FirstOrDefault(row => row.Name.Equals(app, StringComparison.OrdinalIgnoreCase))?.AveragePercent ?? 0;
        }
    }

    // Apps that were busy on battery for this long without being used.
    public static IReadOnlyList<AppUsageRow> FindIdleDrainers(IReadOnlyList<UsageSlice> slices, DateTimeOffset now, TimeSpan window, IReadOnlySet<string> inUse, DrainModel model) =>
        AppUsageHistoryService.BuildReport(slices, now - window, now, batteryOnly: false, model) is { } report && report.BatteryDuration >= window * 0.8
            ? report.Rows.Where(row => row.IsApp && row.AveragePercent >= BusyPercent && !inUse.Contains(row.Name)).ToArray()
            : [];

    // The first of them that worked nearly all of the time, so not one that was busy for a moment.
    public static AppUsageRow? FindForgotten(IReadOnlyList<UsageSlice> slices, DateTimeOffset now, TimeSpan window, IReadOnlySet<string> inUse, DrainModel model) =>
        FindIdleDrainers(slices, now, window, inUse, model).FirstOrDefault(row => !ProcessUsageInfo.IsSystemName(row.Name) && row.ActiveTime >= window * 0.8);

    public static string DescribeForgotten(AppUsageRow app, TimeSpan window, TimeSpan extraTime) =>
        $"{app.Name} has been busy for {window.TotalMinutes:N0} min on battery while you were not using it: {app.AveragePercent:N0}% CPU" +
        (app.WattHours > 0 ? $", about {app.WattHours / window.TotalHours:N1} W." : ".") +
        (extraTime >= TimeSpan.FromMinutes(1) ? $" Without it: about {AppUsageRow.FormatMinutes(extraTime)} more." : "");

    // What the time on battery that just ended cost, or null when it was too short to matter.
    public static AppUsageReport? SummarizeSession(IReadOnlyList<UsageSlice> slices, DateTimeOffset now, DrainModel model) =>
        ReportSession(slices, now, model) is { DrainWattHours: > 0 } report && report.BatteryDuration >= ShortestSession ? report : null;

    // The same while it lasts. Empty until there is something to tell.
    public static string DescribeSinceUnplugged(IReadOnlyList<UsageSlice> slices, DateTimeOffset now, DrainModel model)
    {
        AppUsageReport report = ReportSession(slices, now, model);
        string top = string.Join(" and ", TopApps(report, 2).Select(row => row.Name));
        return report.BatteryDuration < MinTimeOnBattery || report.DrainWattHours <= 0 ? string.Empty
            : $"{AppUsageRow.FormatMinutes(report.BatteryDuration)} on battery, {report.DrainWattHours:N1} Wh{(top.Length > 0 ? $", most by {top}" : "")}";
    }

    // The level when the charger was unplugged, from one reading per minute, newest first. Null when that moment was not recorded.
    public static int? FindUnpluggedAt(IEnumerable<(bool PluggedIn, int Percent)> newestFirst)
    {
        int? onBattery = null, onCharger = null;
        int plugged = 0;
        foreach ((bool pluggedIn, int level) in newestFirst)
        {
            if (!pluggedIn)
            {
                if (level < onBattery - 1) // It charged in between, for example while asleep.
                {
                    return null;
                }

                (onBattery, onCharger, plugged) = (level, null, 0);
                continue;
            }

            onCharger ??= level;
            if (++plugged > IgnoredPlugIn.TotalMinutes)
            {
                return onCharger - onBattery is >= -1 and <= 2 ? onBattery : null;
            }
        }

        return null;
    }

    // Turns "Save battery" on by itself, once per time on battery: after the user turned it off it stays off.
    public static bool ShouldSaveBattery(bool pluggedIn, int percent, int belowPercent, bool turnedOffByUser) =>
        !pluggedIn && !turnedOffByUser && percent > 0 && percent < belowPercent;

    public static IEnumerable<AppUsageRow> TopApps(AppUsageReport report, int count) => report.Rows.Where(row => row.IsApp && row.SharePercent >= 1).Take(count);

    private static AppUsageReport ReportSession(IReadOnlyList<UsageSlice> slices, DateTimeOffset now, DrainModel model)
    {
        DateTimeOffset? start = null;
        double pluggedSeconds = 0;
        UsageSlice? later = null;
        foreach (UsageSlice slice in slices.OrderByDescending(slice => slice.Start))
        {
            // Time without readings next to a plug-in counts as plugged in: the laptop charged while it was asleep. Not for the newest one, which only just ended the session.
            if (start is not null && later is not null && !(slice.OnBattery && later.OnBattery))
            {
                pluggedSeconds += Math.Max(0, (later.Start - slice.Start).TotalSeconds - slice.Seconds);
            }

            // A short plug-in does not split the session: chargers drop out, and this one was plugged in a moment ago.
            pluggedSeconds += slice.OnBattery ? 0 : slice.Seconds;
            if (pluggedSeconds > IgnoredPlugIn.TotalSeconds)
            {
                break;
            }

            later = slice;
            pluggedSeconds = slice.OnBattery ? 0 : pluggedSeconds;
            start = slice.OnBattery ? slice.Start : start;
        }

        return AppUsageHistoryService.BuildReport(slices, start ?? now, now, batteryOnly: true, model);
    }
}

public sealed record SleepLoss(DateTimeOffset Asleep, DateTimeOffset Woke, string Text);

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

    public static bool IsHighLoss(double lostPercent, TimeSpan slept) => lostPercent >= LowestLoss && lostPercent / slept.TotalHours >= LowestLossPerHour;

    public void Reset() => (_last, _asleep) = (null, null);

    public SleepLoss? Observe(DateTimeOffset now, int percent, bool pluggedIn)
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
        return IsHighLoss(lost, slept)
            ? new SleepLoss(before.At, _woke, $"The battery lost {lost}% in {AppUsageRow.FormatMinutes(slept)} of sleep ({perHour:N1}% per hour).")
            : null;
    }
}

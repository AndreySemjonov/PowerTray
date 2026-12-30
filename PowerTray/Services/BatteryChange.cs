using PowerTray.Models;

namespace PowerTray.Services;

// Notices that the battery lasts clearly shorter than before, and what the extra watts go to.
public static class BatteryChange
{
    public static readonly TimeSpan Period = TimeSpan.FromDays(14);
    private static readonly TimeSpan Recent = TimeSpan.FromDays(3);
    private static readonly TimeSpan MinRecent = TimeSpan.FromHours(1);
    private static readonly TimeSpan MinBefore = TimeSpan.FromHours(3);
    private const double SmallestRatio = 1.25;
    private const double SmallestWatts = 1;
    // Of all the extra watts: below that it is not the reason.
    private const double SmallestShare = 0.2;
    private const double NewBelowWatts = 0.1;
    private const double BrighterFrom = 15;
    private const int ShownReasons = 2;

    // Null when nothing changed for the worse, or with too little time on battery to say so.
    public static string? Describe(IReadOnlyList<UsageSlice> slices, DateTimeOffset now, DrainModel model)
    {
        // A screen that was off more often would look like a change too.
        UsageSlice[] used = slices.Where(slice => slice.OnBattery && !slice.Away && slice.DrainWattHours > 0).ToArray();
        AppUsageReport after = AppUsageHistoryService.BuildReport(used, now - Recent, now, batteryOnly: true, model, allApps: true);
        AppUsageReport before = AppUsageHistoryService.BuildReport(used, now - Period, now - Recent, batteryOnly: true, model, allApps: true);
        if (after.BatteryDuration < MinRecent || before.BatteryDuration < MinBefore)
        {
            return null;
        }

        double watts = Watts(after, after.DrainWattHours), old = Watts(before, before.DrainWattHours);
        if (watts < old * SmallestRatio || watts - old < SmallestWatts)
        {
            return null;
        }

        double? brightness = Brightness(now - Recent, now), oldBrightness = Brightness(now - Period, now - Recent);
        bool isBrighter = brightness - oldBrightness >= BrighterFrom;
        string brighter = isBrighter ? $" ({brightness:N0}% bright instead of {oldBrightness:N0}%)" : string.Empty;
        string[] reasons = after.Rows
            .Select(row => (Row: row, Now: Watts(after, row.WattHours), Old: Watts(before, before.Rows.FirstOrDefault(other => other.IsApp == row.IsApp && other.Name.Equals(row.Name, StringComparison.OrdinalIgnoreCase))?.WattHours ?? 0)))
            .Where(item => item.Now - item.Old >= (watts - old) * SmallestShare)
            .OrderByDescending(item => item.Now - item.Old)
            .Take(ShownReasons)
            .Select(item => item switch
            {
                { Row.IsApp: true, Old: < NewBelowWatts } => $"{item.Row.Name}, which is new: {item.Now:N1} W",
                { Row.IsApp: true } => $"{item.Row.Name}: {item.Now:N1} W instead of {item.Old:N1} W",
                { Row.Name: AppUsageHistoryService.ScreenName } => $"the screen{brighter}: {item.Now:N1} W instead of {item.Old:N1} W",
                { Row.Name: AppUsageHistoryService.OtherHardwareName } when isBrighter => $"probably the screen{brighter}",
                { Row.Name: AppUsageHistoryService.OtherHardwareName } => "no app, but the hardware: the screen, Wi-Fi or something plugged in",
                _ => "many small or short-lived programs"
            })
            .ToArray();
        return $"In the last {Recent.TotalDays:N0} days the PC used {watts:N1} W on battery, before that {old:N1} W: a charge lasts about {(1 - old / watts) * 100:N0}% shorter." +
            (reasons.Length > 0 ? $"{Environment.NewLine}The reason: {string.Join("; ", reasons)}." : "");

        static double Watts(AppUsageReport report, double wattHours) => wattHours / report.BatteryDuration.TotalHours;

        double? Brightness(DateTimeOffset start, DateTimeOffset end)
        {
            UsageSlice[] known = used.Where(slice => slice.Brightness is not null && slice.Start >= start && slice.Start < end).ToArray();
            return known.Length == 0 ? null : known.Sum(slice => slice.Brightness!.Value * slice.Seconds) / known.Sum(slice => slice.Seconds);
        }
    }
}

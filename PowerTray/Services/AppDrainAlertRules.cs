using PowerTray.Models;

namespace PowerTray.Services;

public static class AppDrainAlertRules
{
    public static readonly TimeSpan Window = AppUsageHistoryService.RecentPeriod;

    // The app that averaged at least thresholdPercent CPU over the last 10 minutes, all of them on battery, else null.
    public static AppUsageRow? Check(IReadOnlyList<UsageSlice> slices, DateTimeOffset now, double thresholdPercent, DrainModel model, IReadOnlySet<string>? quiet = null)
    {
        DateTimeOffset start = now - Window;
        AppUsageReport report = AppUsageHistoryService.BuildReport(slices, start, now, batteryOnly: false, model);
        return report.Duration >= Window * 0.9 && report.BatteryDuration >= report.Duration
            ? report.Rows.FirstOrDefault(row => row.IsApp && row.AveragePercent >= thresholdPercent && quiet?.Contains(row.Name) != true)
            : null;
    }

    public static string Describe(AppUsageRow app, TimeSpan extraTime)
    {
        string text = $"{app.Name} has averaged {app.AveragePercent:N0}% CPU for {Window.TotalMinutes:N0} min on battery";
        text = app.WattHours > 0 ? $"{text}, about {app.WattHours / Window.TotalHours:N1} W." : $"{text}.";
        return extraTime >= TimeSpan.FromMinutes(1) ? $"{text} Without it: about {AppUsageRow.FormatMinutes(extraTime)} more." : text;
    }
}

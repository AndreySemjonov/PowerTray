using PowerTray.Models;

namespace PowerTray.Services;

// The apps that used the most battery in the last 7 days, against the 7 days before.
public static class WeeklyReport
{
    public static readonly TimeSpan Period = TimeSpan.FromDays(7);
    private static readonly TimeSpan MinOnBattery = TimeSpan.FromHours(1);
    private const int ShownApps = 5;
    private const double SmallChange = 0.1;
    private const double SmallestWattHours = 0.1; // Below that a percentage says nothing.

    // A new week starts on Monday.
    public static bool IsDue(DateTimeOffset? last, DateTimeOffset now) =>
        last is null || last.Value.LocalDateTime < now.LocalDateTime.Date.AddDays(-(((int)now.LocalDateTime.DayOfWeek + 6) % 7));

    // Null when there was too little time on battery to say something.
    public static string? Describe(IReadOnlyList<UsageSlice> slices, DateTimeOffset now, DrainModel model)
    {
        AppUsageReport week = AppUsageHistoryService.BuildReport(slices, now - Period, now, batteryOnly: true, model);
        AppUsageReport before = AppUsageHistoryService.BuildReport(slices, now - Period * 2, now - Period, batteryOnly: true, model, allApps: true);
        AppUsageRow[] apps = week.Rows.Where(row => row.IsApp).Take(ShownApps).ToArray();
        if (week.BatteryDuration < MinOnBattery || week.DrainWattHours <= 0 || apps.Length == 0)
        {
            return null;
        }

        bool comparable = before.BatteryDuration >= MinOnBattery && before.DrainWattHours > 0;
        return string.Join(Environment.NewLine, apps
            .Select(app => $"{app.Name}: {app.WattHours:N1} Wh ({app.ShareText}){(comparable ? Change(app) : "")}")
            .Prepend($"{Total(week)} on battery{(comparable ? $" (week before: {Total(before)})" : "")}"));

        static string Total(AppUsageReport report) => $"{report.DrainWattHours:N1} Wh in {AppUsageRow.FormatMinutes(report.BatteryDuration)}";

        string Change(AppUsageRow app)
        {
            double old = before.Rows.FirstOrDefault(row => row.IsApp && row.Name.Equals(app.Name, StringComparison.OrdinalIgnoreCase))?.WattHours ?? 0;
            double ratio = app.WattHours / Math.Max(old, SmallestWattHours);
            return old < SmallestWattHours ? app.WattHours >= SmallestWattHours ? ", new" : ""
                : ratio >= 3 ? $", {ratio:N0} times as much"
                : ratio >= 1 + SmallChange ? $", {(ratio - 1) * 100:N0}% more"
                : ratio <= 1 - SmallChange ? $", {(1 - ratio) * 100:N0}% less"
                : ", about the same";
        }
    }
}

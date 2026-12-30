using System.Globalization;
using PowerTray.Models;

namespace PowerTray.Services;

public sealed record ChartBar(string Label, double Value, string ToolTip);

// One app over the last two weeks: its battery use per day and the hours of the day it is busy.
public sealed record AppHistory(string Summary, IReadOnlyList<ChartBar> Days, IReadOnlyList<ChartBar> Hours)
{
    public const int ShownDays = 14;

    public static AppHistory Build(IReadOnlyList<UsageSlice> slices, string app, DateTimeOffset now, DrainModel model)
    {
        DateTime first = now.LocalDateTime.Date.AddDays(1 - ShownDays);
        ChartBar[] days = Enumerable.Range(0, ShownDays).Select(i =>
        {
            DateTime day = first.AddDays(i);
            (AppUsageReport report, AppUsageRow? row) = Find(new DateTimeOffset(day), new DateTimeOffset(day.AddDays(1)));
            string date = day.ToString("ddd d MMM", CultureInfo.CurrentCulture);
            return new ChartBar(day.ToString("d MMM", CultureInfo.CurrentCulture), row?.WattHours ?? 0,
                report.BatteryDuration == TimeSpan.Zero ? $"{date}: no time on battery recorded"
                    : $"{date}: {row?.WattHours ?? 0:N2} Wh, {row?.SharePercent ?? 0:N0}% of the battery use in {AppUsageRow.FormatMinutes(report.BatteryDuration)}");
        }).ToArray();

        double[] busy = new double[24], recorded = new double[24];
        foreach (UsageSlice slice in slices.Where(slice => slice.Start.LocalDateTime >= first))
        {
            int hour = slice.Start.LocalDateTime.Hour;
            recorded[hour] += slice.Seconds;
            busy[hour] += slice.AppCpuSeconds.GetValueOrDefault(app);
        }

        ChartBar[] hours = Enumerable.Range(0, 24).Select(hour =>
        {
            double percent = recorded[hour] > 0 ? busy[hour] / recorded[hour] : 0;
            return new ChartBar($"{hour:00}", percent, $"{hour:00}:00 - {(hour + 1) % 24:00}:00: {(recorded[hour] > 0 ? $"{percent:N1}% CPU on average" : "nothing recorded")}");
        }).ToArray();

        (_, AppUsageRow? total) = Find(new DateTimeOffset(first), now);
        ChartBar busiest = hours.MaxBy(hour => hour.Value)!;
        string summary = total is null ? $"No battery use recorded in the last {ShownDays} days."
            : $"~{total.WattHours:N1} Wh in the last {ShownDays} days, {total.ShareText} of all battery use.";
        return new AppHistory(busiest.Value > 0 ? $"{summary} Busiest around {busiest.Label}:00." : summary, days, hours);

        (AppUsageReport Report, AppUsageRow? Row) Find(DateTimeOffset start, DateTimeOffset end)
        {
            AppUsageReport report = AppUsageHistoryService.BuildReport(slices, start, end, batteryOnly: true, model, allApps: true);
            return (report, report.Rows.FirstOrDefault(row => row.IsApp && row.Name.Equals(app, StringComparison.OrdinalIgnoreCase)));
        }
    }
}

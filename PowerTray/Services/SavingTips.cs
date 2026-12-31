using PowerTray.Models;

namespace PowerTray.Services;

public enum SavingTipKind
{
    CloseWhenAway,
    SlowOnBattery,
    Brightness,
    RefreshRate,
    Startup,
    Sleep
}

// PerDay: battery time, zero when it is not known. Value: the brightness or the rate to set.
public sealed record SavingTip(SavingTipKind Kind, string Title, string Detail, TimeSpan PerDay = default, string App = "", int Value = 0)
{
    // What slowing an app down saves is not known before, only what the app costs now.
    public string GainText => PerDay < TimeSpan.FromMinutes(1) ? string.Empty : $"{(Kind == SavingTipKind.SlowOnBattery ? "takes" : "saves")} {AppUsageRow.FormatMinutes(PerDay)} a day";
}

// The changes that would save the most battery, going by the last 7 days.
public static class SavingTips
{
    public static readonly TimeSpan Period = TimeSpan.FromDays(7);
    public static readonly TimeSpan MinOnBattery = TimeSpan.FromHours(1);
    private const int Shown = 5;
    // So other advice has room.
    private const int ShownSlowApps = 2;
    private static readonly TimeSpan SmallestGain = TimeSpan.FromMinutes(5);
    // Of what an app used: below that being away is not the point.
    private const double SmallestAwayShare = 0.3;
    private const double BrightFrom = 60;
    private const int BrightnessStep = 20;
    private const double SlowStartSeconds = 20;

    // With the time and the number of days on battery that they come from.
    public static (IReadOnlyList<SavingTip> Tips, TimeSpan OnBattery, int Days) FromUse(IReadOnlyList<UsageSlice> slices, DateTimeOffset now, DrainModel model, IReadOnlyCollection<string> slowed, IReadOnlySet<string> quiet)
    {
        DateTimeOffset start = now - Period;
        UsageSlice[] onBattery = slices.Where(slice => slice.OnBattery && slice.DrainWattHours > 0 && slice.Start >= start).ToArray();
        AppUsageReport all = AppUsageHistoryService.BuildReport(onBattery, start, now, batteryOnly: true, model, allApps: true);
        int days = Math.Min(onBattery.Select(slice => slice.Start.LocalDateTime.Date).Distinct().Count(), (int)Period.TotalDays); // Half of the first day and half of the last one.
        if (all.BatteryDuration < MinOnBattery || all.DrainWattHours <= 0)
        {
            return ([], all.BatteryDuration, days);
        }

        double watts = all.DrainWattHours / all.BatteryDuration.TotalHours;
        var away = AppUsageHistoryService.BuildReport(onBattery.Where(slice => slice.Away), start, now, batteryOnly: true, model, allApps: true).Rows.Where(row => row.IsApp).ToDictionary(row => row.Name, row => row.WattHours, StringComparer.OrdinalIgnoreCase);
        var tips = new List<SavingTip>();
        foreach (AppUsageRow app in all.Rows.Where(row => row.IsApp && !ProcessUsageInfo.IsSystemName(row.Name) && !quiet.Contains(row.Name)))
        {
            double awayWattHours = away.GetValueOrDefault(app.Name);
            if (awayWattHours >= app.WattHours * SmallestAwayShare && PerDay(awayWattHours) >= SmallestGain)
            {
                tips.Add(new(SavingTipKind.CloseWhenAway, $"Close {app.Name} when you are away", $"It used {awayWattHours:N1} Wh of the battery while the screen was off or Windows was locked.", PerDay(awayWattHours), app.Name));
            }
            else if (tips.Count(tip => tip.Kind == SavingTipKind.SlowOnBattery) < ShownSlowApps && !slowed.Contains(app.Name, StringComparer.OrdinalIgnoreCase) && PerDay(app.WattHours) >= SmallestGain)
            {
                tips.Add(new(SavingTipKind.SlowOnBattery, $"Let {app.Name} run slower on battery", $"It used {app.WattHours:N1} Wh, {app.SharePercent:N0}% of the battery you used. In Efficiency mode it takes less, but works longer.", PerDay(app.WattHours), app.Name));
            }
        }

        UsageSlice[] lit = onBattery.Where(slice => slice is { Away: false, Brightness: not null }).ToArray();
        double litHours = lit.Sum(slice => slice.Seconds) / 3600, brightness = litHours > 0 ? lit.Sum(slice => slice.Brightness!.Value * slice.Seconds) / litHours / 3600 : 0;
        if (brightness >= BrightFrom)
        {
            int target = (int)(brightness - BrightnessStep) / 10 * 10;
            TimeSpan gain = PerDay((brightness - target) * (model.Learned()?.WattsPerBrightnessPercent ?? 0) * litHours);
            tips.Add(new(SavingTipKind.Brightness, $"Use {target}% screen brightness on battery", $"It was {brightness:N0}% on average.", gain, Value: target));
        }

        return (tips, all.BatteryDuration, days);

        TimeSpan PerDay(double wattHours) => TimeSpan.FromHours(wattHours / watts / days);
    }

    // The heaviest program at the last sign-in that the user can turn off.
    public static SavingTip? FromStartup(IReadOnlyDictionary<StartupApp, StartupCost> costs) =>
        costs.Where(app => app.Key is { IsOn: true, CanSwitch: true } && app.Value.CpuSeconds >= SlowStartSeconds).OrderByDescending(app => app.Value.CpuSeconds).Select(app => app.Key).FirstOrDefault() is not { } heaviest ? null
            : new(SavingTipKind.Startup, $"Do not start {heaviest.Name} with Windows", $"It kept a processor busy for {costs[heaviest].CpuSeconds:N0} s in the first {StartupCosts.Watched.TotalMinutes:N0} minutes after you signed in.", App: heaviest.Name);

    // Known gains first. An app that runs slower still runs, so it counts for half.
    public static IReadOnlyList<SavingTip> Best(IEnumerable<SavingTip?> tips) => tips.OfType<SavingTip>()
        .OrderByDescending(tip => tip.PerDay * (tip.Kind == SavingTipKind.SlowOnBattery ? 0.5 : 1)).Take(Shown).ToArray();
}

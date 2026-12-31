using PowerTray.Models;
using PowerTray.Services;

namespace PowerTray.ViewModels;

// "Make it last until": a time the user picks, and whether the battery gets there.
public sealed partial class MainViewModel
{
    private const string NoTime = "no time set";
    private const int ShownTimes = 24;
    private static readonly TimeSpan TimeStep = TimeSpan.FromMinutes(30);
    // Below that the watts of the next minutes decide it.
    private static readonly TimeSpan TooEarly = TimeSpan.FromMinutes(10);
    private DateTimeOffset? _lastUntil;
    // Tells once when it stops being enough, not at every reading.
    private bool _wasEnough;
    private BatteryPlan? _batteryPlan;

    public IReadOnlyList<string> LastUntilChoices { get; private set; } = [NoTime];

    public string LastUntilChoice
    {
        get => _lastUntil is { } time ? time.ToString("t") : NoTime;
        set
        {
            // Null while the list changes.
            if (value is null || value == LastUntilChoice)
            {
                return;
            }

            _lastUntil = TimesFrom(DateTimeOffset.Now).Where(time => time.ToString("t") == value).Select(time => (DateTimeOffset?)time).FirstOrDefault();
            _wasEnough = false;
            RefreshLastUntil(DateTimeOffset.Now);
        }
    }

    public string LastUntilText => _lastUntil is null ? "Pick a time and PowerTray tells whether the battery gets there, and what would help."
        : _batteryPlan?.Text ?? "Waiting for the first watts on battery...";
    public bool IsLastUntilVisible => IsBatteryCardSelected && !Battery.IsPluggedIn;

    private static IEnumerable<DateTimeOffset> TimesFrom(DateTimeOffset now, int count = ShownTimes)
    {
        var first = new DateTimeOffset(now.LocalDateTime.Date.Add(TimeStep * (Math.Floor(now.LocalDateTime.TimeOfDay / TimeStep) + 1)));
        return Enumerable.Range(0, count).Select(i => first + TimeStep * i);
    }

    private void RefreshLastUntil(DateTimeOffset now)
    {
        if (_lastUntil <= now)
        {
            _lastUntil = null;
        }

        string[] choices = [NoTime, .. TimesFrom(now).Select(time => time.ToString("t"))];
        if (!choices.SequenceEqual(LastUntilChoices))
        {
            LastUntilChoices = choices;
            OnPropertyChanged(nameof(LastUntilChoices));
        }

        _batteryPlan = _lastUntil is { } until && !Battery.IsPluggedIn && BatteryTimeLeft is { TotalHours: > 0 } left ? PlanUntil(until, now, left) : null;
        if (_batteryPlan is { } plan)
        {
            if (_wasEnough && _lastUntil - plan.RunsOut > TooEarly)
            {
                _wasEnough = false;
                ShowAlert(new Alert($"The battery does not last until {_lastUntil:t}", plan.Text, TimeSpan.FromMinutes(1), []));
            }

            _wasEnough |= plan.IsEnough;
        }

        foreach (string property in new[] { nameof(LastUntilChoice), nameof(LastUntilText), nameof(IsLastUntilVisible) })
        {
            OnPropertyChanged(property);
        }
    }

    // The same average as the time left in the title, or the two would contradict each other.
    private BatteryPlan? PlanUntil(DateTimeOffset until, DateTimeOffset now, TimeSpan left)
    {
        double full = (Battery.BatteryHealth.FullChargeCapacityMilliWattHours ?? Battery.BatteryHealth.DesignCapacityMilliWattHours ?? 0) / 1000d;
        return BatteryPlan.Create(now, until, full, RemainingWattHours, RemainingWattHours / left.TotalHours, ScreenBrightness.Percent,
            _processStatsService.UsageHistory.DrainModel.Learned()?.WattsPerBrightnessPercent ?? 0, GetAppCosts(now, GroupsScripts));
    }
}

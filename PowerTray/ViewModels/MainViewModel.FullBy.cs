using System.Windows.Input;
using PowerTray.Models;
using PowerTray.Services;

namespace PowerTray.ViewModels;

// "Have it full by": the battery stays at its Dell limit and is charged to 100% just before a time the user picks. Once, not every day.
public sealed partial class MainViewModel
{
    private const int ShownFullByTimes = 48; // Half hours of one day.
    private readonly KeepAwake _keepAwake = new("PowerTray will charge the battery to full at the time you picked");
    private ChargeSpeed? _chargeSpeed;
    private bool _isCheckingFullBy;
    private string _fullByProblem = string.Empty;
    private ICommand? _showFullByCommand;

    private DateTimeOffset? FullBy => _settingsService.Current.FullChargeBy;
    public bool IsFullBySet => FullBy is not null;
    public bool CanSetFullBy => IsDellRowVisible && IsCardShown(WattsCard);
    public bool IsFullByVisible => CanSetFullBy && IsBatteryCardSelected;
    public IReadOnlyList<string> FullByChoices { get; private set; } = [NoTime];
    public string FullByMenuText => FullBy is { } time ? $"✓ Charge to Full by {time:t}" : "Charge to Full by a Time...";

    public string FullByChoice
    {
        get => FullBy is { } time ? time.ToString("t") : NoTime;
        set
        {
            // Null while the list changes.
            if (value is not null && value != FullByChoice)
            {
                _ = SetFullByAsync(TimesFrom(DateTimeOffset.Now, ShownFullByTimes).Where(time => time.ToString("t") == value).Select(time => (DateTimeOffset?)time).FirstOrDefault());
            }
        }
    }

    public string FullByText => _fullByProblem.Length > 0 ? _fullByProblem
        : FullBy is not { } time ? "Pick a time: until then the battery stays at its limit, and it reaches 100% just before."
        : _chargeSpeed is not { } speed ? "Asking for the charge mode..."
        : DescribeFullBy(ChargePlan.StartFor(time, Battery.Percentage, speed), DateTimeOffset.Now, Battery.IsPluggedIn);

    public static string DescribeFullBy(DateTimeOffset start, DateTimeOffset now, bool pluggedIn) => pluggedIn
        ? start <= now ? "Starting to charge to 100%..." : $"Charging to 100% starts about {start:t}. Until then PowerTray keeps the PC awake: leave the lid open and do not put it to sleep."
        : start <= now ? "Plug in the charger now, or there is not enough time." : $"Plug in the charger before {start:t}.";

    public ICommand ShowFullByCommand => _showFullByCommand ??= new RelayCommand(() =>
    {
        (_selectedCardKind, _selectedCardPart) = (WattsCard, string.Empty);
        ShowPage(DashboardPage.Live);
        RefreshSelectedCard();
    });

    private async Task SetFullByAsync(DateTimeOffset? time)
    {
        _fullByProblem = string.Empty;
        SaveFullBy(time);
        if (time is null)
        {
            return;
        }

        string? problem = await WhyNotFullByAsync();
        if (FullBy != time) // Something else was picked meanwhile.
        {
            return;
        }

        if (problem is not null)
        {
            _fullByProblem = problem;
            SaveFullBy(null);
            return;
        }

        StartChargeTopUpWatch();
        RunChargeTopUpCheck(_batteryService.GetStatus(cachedBatteryHealth: Battery.BatteryHealth, includeTelemetry: false));
    }

    // Asked now: at night nobody is there to answer a question of Windows.
    private async Task<string?> WhyNotFullByAsync()
    {
        if (IsChargeTopUpActive)
        {
            return "It is already charging to full.";
        }

        CommandResult? current = await _cctkService.ReadChargeWithoutPromptAsync();
        return current is null ? "This needs the PowerTray helper service, which setup installs: it changes the charge limit without asking for administrator rights."
            : !current.Success ? $"Dell's tool did not answer: {current.Message}"
            : DellChargeRules.RestorableMode(current.StandardOutput) is not null ? null
            : "This Dell charge mode has no limit that PowerTray can put back. Pick another one from the battery menu first, for example Balanced.";
    }

    private void SaveFullBy(DateTimeOffset? time)
    {
        _settingsService.Current.FullChargeBy = time;
        _settingsService.Save(_settingsService.Current);
        if (time is null)
        {
            _keepAwake.Set(false);
        }

        RefreshFullBy(DateTimeOffset.Now);
    }

    // Every minute, and at once when the charger changes or the PC wakes up.
    private async Task CheckFullByAsync(BatteryStatus status)
    {
        if (FullBy is not { } time || _isCheckingFullBy || status.HealthStatus is "Unavailable" or "Unknown" or "No battery")
        {
            return;
        }

        _isCheckingFullBy = true;
        try
        {
            ChargeSpeed speed = _chargeSpeed ??= await Task.Run(() => ChargePlan.Learn(_batteryUsageService.GetSnapshot(DateTime.Today.AddDays(1 - BatteryUsageService.RetentionDays), BatteryUsageService.RetentionDays).Buckets));
            DateTimeOffset now = DateTimeOffset.Now;
            if (FullBy != time)
            {
                return;
            }

            if (IsChargeTopUpActive || now >= time)
            {
                SaveFullBy(null);
                if (!IsChargeTopUpActive && status.Percentage < 100)
                {
                    Warn("The battery is not full", $"It is at {status.Percentage}% at {now:t}. The PC was asleep, or the charger was not plugged in. Charge to Full Once in the battery menu starts it now.");
                }

                return;
            }

            _keepAwake.Set(status.IsPluggedIn);
            if (!status.IsPluggedIn || now < ChargePlan.StartFor(time, status.Percentage, speed))
            {
                return;
            }

            CommandResult result = await ChargeToFullOnceAsync(allowElevation: false);
            // One attempt only, like the way back.
            SaveFullBy(null);
            if (result.Success)
            {
                MarkOnGraphs($"Charging to full for {time:t}");
            }
            else
            {
                ShowAlert(new Alert("Could not start the full charge", result.Message, TimeSpan.FromMinutes(1), [new("Charge now", "Windows may ask for administrator rights", () => _ = ChargeToFullOnceAsync())]));
            }
        }
        finally
        {
            _isCheckingFullBy = false;
            RefreshFullBy(DateTimeOffset.Now);
        }
    }

    private void RefreshFullBy(DateTimeOffset now)
    {
        string[] choices = [NoTime, .. TimesFrom(now, ShownFullByTimes).Select(time => time.ToString("t"))];
        if (!choices.SequenceEqual(FullByChoices))
        {
            FullByChoices = choices;
            OnPropertyChanged(nameof(FullByChoices));
        }

        foreach (string property in new[] { nameof(FullByChoice), nameof(FullByText), nameof(FullByMenuText), nameof(IsFullByVisible) })
        {
            OnPropertyChanged(property);
        }
    }
}

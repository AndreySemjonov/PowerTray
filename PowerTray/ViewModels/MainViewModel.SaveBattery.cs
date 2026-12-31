using System.Windows.Input;
using PowerTray.Models;
using PowerTray.Services;

namespace PowerTray.ViewModels;

// The "Save battery" button: one click for everything that saves battery, one more puts it back. So does the charger.
public sealed partial class MainViewModel
{
    private const int SavingRefreshRate = 60;
    private const int LowestSavingBrightness = 20;
    private const int BrightnessTolerance = 2;
    private bool _isSwitchingSaveBattery;
    // shortcut: forgotten when PowerTray restarts on battery, save it in the settings if that bothers anyone.
    private bool _saveBatteryTurnedOff;
    private ICommand? _toggleSaveBatteryCommand;

    public bool IsSavingBattery => _settingsService.Current.BeforeSavingBattery is not null;
    // On the charger it would do nothing.
    public bool IsSaveBatteryVisible => _settingsService.Current.ShowSaveBattery && (IsSavingBattery || !Battery.IsPluggedIn);
    public string SaveBatteryText => IsSavingBattery ? "Saving battery" : "Save battery";
    public string SaveBatteryToolTip => (IsSavingBattery ? "On. Click to put everything back; plugging in the charger does that too." : "For use on battery. One more click puts everything back.") +
        string.Concat(new[]
        {
            "Power plan: Power efficiency",
            _settingsService.Current.SaveBatteryBrightness < 100 ? $"Screen: {_settingsService.Current.SaveBatteryBrightness}% of the brightness now" : null,
            _settingsService.Current.SaveBatteryLowersRefreshRate ? $"Screen: {SavingRefreshRate} Hz" : null,
            _settingsService.Current.SaveBatterySlowsApps ? "Busy apps you are not using: Efficiency mode, after about 5 minutes" : null
        }.Where(line => line is not null).Select(line => $"{Environment.NewLine}- {line}"));

    public ICommand ToggleSaveBatteryCommand => _toggleSaveBatteryCommand ??= new RelayCommand(async () =>
    {
        _saveBatteryTurnedOff = IsSavingBattery;
        await (IsSavingBattery ? StopSavingBatteryAsync(Battery.IsPluggedIn) : StartSavingBatteryAsync());
    });

    private void SaveBatteryWhenLow(BatteryStatus status)
    {
        _saveBatteryTurnedOff &= !status.IsPluggedIn;
        int limit = _settingsService.Current.SaveBatteryBelowPercent;
        // Not during an app test: a darker screen would spoil the comparison.
        if (!IsSavingBattery && !_isSwitchingSaveBattery && !IsMeasuring && !Battery.IsPluggedIn &&
            BatteryTimeRules.ShouldSaveBattery(status.IsPluggedIn, status.Percentage, limit, _saveBatteryTurnedOff))
        {
            Warn("Save battery", $"Battery below {limit}%: Save battery is on. The \"Saving battery\" button or the charger puts everything back.", isUrgent: true);
            _ = StartSavingBatteryAsync();
        }
    }

    // Never raises it. A dark screen stays as it is.
    public static int SavingBrightness(int brightness, int percent) => Math.Max(Math.Min(brightness, LowestSavingBrightness), brightness * percent / 100);

    private async Task StartSavingBatteryAsync()
    {
        if (_isSwitchingSaveBattery || Battery.IsPluggedIn)
        {
            return;
        }

        _isSwitchingSaveBattery = true;
        try
        {
            await _appPowerPlan.PutBackAsync(); // The user's own plan is what has to come back later.
            int? brightness = ScreenBrightness.IsOff ? null : (int?)ScreenBrightness.Percent;
            int lowered = SavingBrightness(brightness ?? 0, _settingsService.Current.SaveBatteryBrightness);
            // Saved before anything changes, so it can be put back after a restart too.
            SaveBeforeSavingBattery(new BeforeSavingBattery(ReadWindowsPowerMode(pluggedIn: false), lowered < brightness ? brightness : null, lowered));
            await ApplyWindowsPowerModeAsync(WindowsPowerMode.BestPowerEfficiency, saveWifiRule: false);
            if (lowered < brightness)
            {
                await Task.Run(() => ScreenBrightness.Set(lowered));
            }

            UpdateRefreshRate(pluggedIn: false, force: true);
            UpdateEfficiencyMode(pluggedIn: false);
        }
        finally
        {
            _isSwitchingSaveBattery = false;
        }
    }

    // Puts back only what still is as "Save battery" left it: later changes by the user stay.
    private async Task StopSavingBatteryAsync(bool pluggedIn)
    {
        if (_isSwitchingSaveBattery || _settingsService.Current.BeforeSavingBattery is not { } before)
        {
            return;
        }

        _isSwitchingSaveBattery = true;
        try
        {
            SaveBeforeSavingBattery(null);
            _slowedWhileLow.Clear();
            UpdateEfficiencyMode(pluggedIn);
            UpdateRefreshRate(pluggedIn, force: true);
            if (before.PowerMode is { } mode && ReadWindowsPowerMode(pluggedIn: false) == WindowsPowerMode.BestPowerEfficiency)
            {
                if (pluggedIn)
                {
                    _windowsPowerModeService.SetConfiguredMode(pluggedIn: false, mode); // Only for the next time on battery.
                }
                else
                {
                    await ApplyWindowsPowerModeAsync(mode, saveWifiRule: false);
                }
            }

            if (before.Brightness is { } brightness && ScreenBrightness.Percent is { } now && Math.Abs(now - before.LoweredBrightness) <= BrightnessTolerance)
            {
                await Task.Run(() => ScreenBrightness.Set(brightness));
            }
        }
        catch (Exception ex)
        {
            LogService.Error(ex, "Failed to put everything back after saving battery.");
            Notify($"Not everything could be put back after saving battery: {ex.Message}");
        }
        finally
        {
            _isSwitchingSaveBattery = false;
        }
    }

    private void SaveBeforeSavingBattery(BeforeSavingBattery? before)
    {
        MarkOnGraphs(before is null ? "Save battery off" : "Save battery on");
        _settingsService.Current.BeforeSavingBattery = before;
        _settingsService.Save(_settingsService.Current);
        foreach (string property in new[] { nameof(IsSavingBattery), nameof(IsSaveBatteryVisible), nameof(SaveBatteryText), nameof(SaveBatteryToolTip), nameof(TrayText) })
        {
            OnPropertyChanged(property);
        }
    }
}

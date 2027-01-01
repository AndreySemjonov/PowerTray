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
    // Windows tells the brightness for the new power source, or of a screen that was off, a moment later.
    private static readonly TimeSpan BrightnessSettles = TimeSpan.FromSeconds(3);
    private bool _isSwitchingSaveBattery;
    private bool _isPuttingBrightnessBack;
    // The charger or a click came while it was still switching on. The value: plugged in.
    private bool? _stopSavingNext;
    // Fields, so that the checks leave the real screen alone.
    private Func<bool> _readPluggedIn;
    private Func<double?> _readBrightness = () => ScreenBrightness.IsOff ? null : ScreenBrightness.Percent;
    // Not the dark one while nobody is there.
    private double? ReadBrightness() => _screenDimmerService.BrightnessAfterAway ?? _readBrightness();
    private Action<int> _setBrightness;
    private Action<bool, int, bool> _applyRefreshRate = ScreenRefreshRate.Apply;
    // shortcut: forgotten when PowerTray restarts on battery, save it in the settings if that bothers anyone.
    private bool _saveBatteryTurnedOff;
    private ICommand? _toggleSaveBatteryCommand;

    public bool IsSavingBattery => _settingsService.Current.BeforeSavingBattery is not null;
    // On the charger it would do nothing.
    public bool IsSaveBatteryVisible => _settingsService.Current.ShowSaveBattery && (IsSavingBattery || !Battery.IsPluggedIn);
    public string SaveBatteryText => IsSavingBattery ? "On" : "Off";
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
        if (_settingsService.Current.ShowSaveBattery && !IsSavingBattery && !_isSwitchingSaveBattery && !IsMeasuring && !Battery.IsPluggedIn &&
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

        await StopModeAsync(); // One at a time, or neither knows what to put back.
        if (_isSwitchingSaveBattery)
        {
            return;
        }

        _isSwitchingSaveBattery = true;
        _stopSavingNext = null;
        try
        {
            await _appPowerPlan.PutBackAsync(); // The user's own plan is what has to come back later.
            if (Battery.IsPluggedIn)
            {
                return;
            }

            int? brightness = (int?)ReadBrightness();
            if (_settingsService.Current.BrightnessToPutBack is { } waiting)
            {
                // Still dark from the last time: that is not what has to come back later.
                brightness = ShouldPutBack(waiting, brightness, pluggedIn: false) == false ? brightness : waiting.Before;
                _settingsService.Current.BrightnessToPutBack = null;
            }

            int lowered = SavingBrightness(brightness ?? 0, _settingsService.Current.SaveBatteryBrightness);
            // Saved before anything changes, so it can be put back after a restart too.
            SaveBeforeSavingBattery(new BeforeSavingBattery(ReadWindowsPowerMode(pluggedIn: false), lowered < brightness ? brightness : null, lowered));
            await ApplyWindowsPowerModeAsync(WindowsPowerMode.BestPowerEfficiency, saveWifiRule: false);
            if (lowered < brightness)
            {
                await Task.Run(() => _setBrightness(lowered));
            }

            UpdateRefreshRate(pluggedIn: false, force: true);
            UpdateEfficiencyMode(pluggedIn: false);
        }
        finally
        {
            _isSwitchingSaveBattery = false;
        }

        if (_stopSavingNext is { } pluggedIn)
        {
            await StopSavingBatteryAsync(pluggedIn);
        }
    }

    // True: now. False: the user chose another one meanwhile. Null: not known yet, because the screen is off, or because Windows keeps another brightness for the charger.
    public static bool? ShouldPutBack(BrightnessToPutBack waiting, double? now, bool pluggedIn) =>
        now is not { } percent ? null : Math.Abs(percent - waiting.Lowered) <= BrightnessTolerance ? true : pluggedIn ? null : false;

    private async Task PutBrightnessBackAsync(bool atOnce = false)
    {
        if (_settingsService.Current.BrightnessToPutBack is null || _isPuttingBrightnessBack)
        {
            return;
        }

        _isPuttingBrightnessBack = true;
        try
        {
            if (!atOnce)
            {
                await Task.Delay(BrightnessSettles);
            }

            if (!_isSwitchingSaveBattery && _settingsService.Current.BrightnessToPutBack is { } waiting &&
                ShouldPutBack(waiting, ReadBrightness(), _readPluggedIn()) is { } putBack)
            {
                _settingsService.Current.BrightnessToPutBack = null;
                _settingsService.Save(_settingsService.Current);
                if (putBack)
                {
                    await Task.Run(() => _setBrightness(waiting.Before));
                }
            }
        }
        catch (Exception ex)
        {
            LogService.Error(ex, "Could not put the screen brightness back.");
        }
        finally
        {
            _isPuttingBrightnessBack = false;
        }
    }

    // Puts back only what still is as "Save battery" left it: later changes by the user stay.
    private async Task StopSavingBatteryAsync(bool pluggedIn)
    {
        if (_isSwitchingSaveBattery)
        {
            _stopSavingNext = pluggedIn;
            return;
        }

        if (_settingsService.Current.BeforeSavingBattery is not { } before)
        {
            return;
        }

        _isSwitchingSaveBattery = true;
        try
        {
            _settingsService.Current.BrightnessToPutBack = before.Brightness is { } old ? new(old, before.LoweredBrightness) : null;
            SaveBeforeSavingBattery(null);
            _slowedWhileLow.Clear();
            UpdateEfficiencyMode(pluggedIn);
            UpdateRefreshRate(pluggedIn, force: true, wasLowered: _settingsService.Current.SaveBatteryLowersRefreshRate);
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

        await PutBrightnessBackAsync(atOnce: !pluggedIn);
    }

    private void OnScreenTurnedOn() => _timer.Dispatcher.BeginInvoke(() =>
    {
        _screenDimmerService.ComeBack();
        _ = PutBrightnessBackAsync();
    });

    private void OnBrightnessChanged() => _timer.Dispatcher.BeginInvoke(() =>
    {
        if (!IsLessonRunning) // It puts the brightness back itself.
        {
            _screenDimmerService.FollowScreen();
        }
    });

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

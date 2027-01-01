using System.Windows.Input;
using PowerTray.Models;
using PowerTray.Services;

namespace PowerTray.ViewModels;

// Modes: several settings with one click, one more puts them back. And the keys that work everywhere in Windows.
public sealed partial class MainViewModel
{
    private const int DimmerKeyStep = 5;
    // Apps of the mode that the user made fast again.
    private readonly HashSet<string> _fastInMode = new(StringComparer.OrdinalIgnoreCase);
    private readonly SemaphoreSlim _modeSwitch = new(1);
    private ICommand? _toggleModeCommand;
    private ICommand? _saveModeCommand;
    private ICommand? _openModeSettingsCommand;

    public IReadOnlyList<WorkMode> Modes => _settingsService.Current.Modes;
    public WorkMode? CurrentMode => _settingsService.Current.BeforeMode?.Mode;
    public bool HasMode => CurrentMode is not null;
    public bool ShowModes => _settingsService.Current.ShowModes;
    public string ModeButtonText => CurrentMode?.Name ?? "None";
    public string ModeButtonToolTip => CurrentMode is { } mode
        ? $"{mode.Name} is on: {TextOf(mode)}.{Environment.NewLine}Click to end it, which puts everything back, or to choose another one."
        : "Power plan, CPU boost, dimmer, colors, refresh rate, slowed apps and Wi-Fi with one click.";

    public ICommand ToggleModeCommand => _toggleModeCommand ??= new RelayCommand(async parameter =>
    {
        if (parameter is WorkMode mode)
        {
            await (mode.Name == CurrentMode?.Name ? StopModeAsync() : StartModeAsync(mode));
        }
    });

    // Saves how the PC is set now, and opens Settings for the name.
    public ICommand SaveModeCommand => _saveModeCommand ??= new RelayCommand(() =>
    {
        string name = Enumerable.Range(1, 100).Select(number => $"My mode {number}").First(free => Modes.All(mode => mode.Name != free));
        _settingsService.Current.Modes.Add(new WorkMode(name, CurrentWindowsPowerMode, _screenDimmerService.IsFeatureEnabled ? (int)_screenDimmerService.DimLevel : null,
            ScreenRefreshRate.Current is { } rate && ScreenRefreshRate.LowerRates().Contains(rate) ? rate : 0, string.Join(", ", _slowedByHand.Order()), Colors: _screenDimmerService.IsFeatureEnabled ? _screenDimmerService.Colors : null, CpuBoost: HasCpuBoost ? !IsCpuBoostOff : null));
        _settingsService.Save(_settingsService.Current);
        NotifyModeChanged();
        OpenSettingsRequested?.Invoke(this, "Modes");
    });

    public ICommand OpenModeSettingsCommand => _openModeSettingsCommand ??= new RelayCommand(() => OpenSettingsRequested?.Invoke(this, "Modes"));

    public static string TextOf(WorkMode mode)
    {
        string text = string.Join(", ", new[]
        {
            mode.Plan is { } plan ? WindowsPowerModeService.ToDisplayName(plan) : null,
            mode.CpuBoost is { } boost ? $"CPU boost {(boost ? "on" : "off")}" : null,
            mode.Dimmer is { } level ? $"dimmer {level}%" : null,
            mode.Colors is { } colors ? ModeRow.NameOf(colors).ToLowerInvariant() : null,
            mode.RefreshRate > 0 ? $"{mode.RefreshRate} Hz" : null,
            mode.DevicesOff != LaptopDevices.None ? $"{string.Join(" and ", Each(mode.DevicesOff).Select(NameOf))} off" : null,
            mode.Slowed.Count > 0 ? $"slows {string.Join(", ", mode.Slowed)}" : null
        }.Where(part => part is not null));
        return text.Length > 0 ? text : "changes nothing yet";
    }

    private async Task StartModeAsync(WorkMode mode, bool byWifi = false)
    {
        await _modeSwitch.WaitAsync();
        try
        {
            await PutModeBackAsync();
            await StopSavingBatteryAsync(Battery.IsPluggedIn); // Both would decide about the same things.
            await _appPowerPlan.PutBackAsync();
            _fastInMode.Clear();
            // Saved before anything changes, so it can be put back after a restart too.
            LaptopDevices devices = await DevicesToTurnOffAsync(mode, byWifi);
            SaveBeforeMode(new BeforeMode(mode, mode.Plan is null ? null : ReadWindowsPowerMode(true), mode.Plan is null ? null : ReadWindowsPowerMode(false),
                mode.Dimmer is not null && _screenDimmerService.IsFeatureEnabled ? _screenDimmerService.DimLevel : null, byWifi,
                mode.Colors is not null && _screenDimmerService.IsFeatureEnabled ? _screenDimmerService.Colors : null, devices));
            if (mode.Plan is { } plan)
            {
                await SetPlanAsync(!Battery.IsPluggedIn, plan); // The charger can change while the mode is on.
                await SetPlanAsync(Battery.IsPluggedIn, plan);
            }

            if (mode.Dimmer is { } level && _screenDimmerService.IsFeatureEnabled)
            {
                _screenDimmerService.SetDimLevel(level);
            }

            if (mode.Colors is { } colors)
            {
                _screenDimmerService.SetColors(colors);
            }

            UpdateRefreshRate(Battery.IsPluggedIn, force: true);
            UpdateEfficiencyMode(Battery.IsPluggedIn);
            await UpdatePowerSettingsAsync();
            await SwitchDevicesAsync(devices, isOn: false);
        }
        catch (Exception ex)
        {
            LogService.Error(ex, "Could not start a mode.");
            Notify($"Not everything of {mode.Name} could be set: {ex.Message}");
        }
        finally
        {
            _modeSwitch.Release();
        }
    }

    private async Task StopModeAsync()
    {
        await _modeSwitch.WaitAsync();
        try
        {
            await PutModeBackAsync();
        }
        finally
        {
            _modeSwitch.Release();
        }
    }

    // Only what still is as the mode set it: later changes by the user stay.
    private async Task PutModeBackAsync()
    {
        try
        {
            if (_settingsService.Current.BeforeMode is not { } before)
            {
                return;
            }

            SaveBeforeMode(null);
            await SwitchDevicesAsync(before.DevicesOff, isOn: true);
            foreach ((bool pluggedIn, WindowsPowerMode? plan) in new[] { (!Battery.IsPluggedIn, Battery.IsPluggedIn ? before.BatteryPlan : before.PluggedInPlan), (Battery.IsPluggedIn, Battery.IsPluggedIn ? before.PluggedInPlan : before.BatteryPlan) })
            {
                if (plan is { } old && ReadWindowsPowerMode(pluggedIn) == before.Mode.Plan)
                {
                    await SetPlanAsync(pluggedIn, old);
                }
            }

            if (before.Dimmer is { } level && Math.Abs(_screenDimmerService.DimLevel - before.Mode.Dimmer.GetValueOrDefault()) < 1)
            {
                _screenDimmerService.SetDimLevel(level);
            }

            if (before.Colors is { } colors && _screenDimmerService.Colors == before.Mode.Colors)
            {
                _screenDimmerService.SetColors(colors);
            }

            if (before.Mode.RefreshRate > 0)
            {
                await Task.Run(() => _applyRefreshRate(true, 0, true)); // First the screen's own rate: the one for battery may be higher than the one of the mode.
                UpdateRefreshRate(Battery.IsPluggedIn, force: true);
            }

            UpdateEfficiencyMode(Battery.IsPluggedIn);
            await UpdatePowerSettingsAsync();
        }
        catch (Exception ex)
        {
            LogService.Error(ex, "Could not put everything back after a mode.");
            Notify($"Not everything could be put back: {ex.Message}");
        }
    }

    // Only on another network: a mode the user ended or chose here stays that way.
    private async void OnWifiChanged(object? sender, string wifi)
    {
        if (!ShowModes)
        {
            return;
        }

        WorkMode? wanted = wifi.Length == 0 ? null : Modes.FirstOrDefault(mode => mode.Wifi.Equals(wifi, StringComparison.OrdinalIgnoreCase));
        if (wanted is not null && wanted.Name != CurrentMode?.Name)
        {
            await StartModeAsync(wanted, byWifi: true);
            Notify($"{wanted.Name} is on, because of the Wi-Fi network.");
        }
        else if (wanted is null && _settingsService.Current.BeforeMode is { ByWifi: true, Mode: var ended })
        {
            await StopModeAsync();
            Notify($"{ended.Name} has ended: this is another network.");
        }
    }

    private void SaveBeforeMode(BeforeMode? before)
    {
        MarkOnGraphs(before is null ? $"{CurrentMode?.Name} off" : $"{before.Mode.Name} on");
        _settingsService.Current.BeforeMode = before;
        _settingsService.Save(_settingsService.Current);
        NotifyModeChanged();
    }

    private void NotifyModeChanged()
    {
        foreach (string property in new[] { nameof(Modes), nameof(CurrentMode), nameof(HasMode), nameof(ShowModes), nameof(ModeButtonText), nameof(ModeButtonToolTip) })
        {
            OnPropertyChanged(property);
        }
    }

    // Every shortcut the user gave keys. The tray icon asks Windows for them.
    public IEnumerable<(string Name, string Keys, bool Repeats, Action Run)> Shortcuts() =>
    [
        .. _settingsService.Current.Shortcuts.Where(shortcut => shortcut.Keys.Length > 0 && (shortcut.Action != ShortcutAction.SaveBattery || WantsSaveBattery) && (shortcut.Action != ShortcutAction.CpuBoost || WantsCpuBoost))
            .Select(shortcut => (TextOf(shortcut.Action), shortcut.Keys, shortcut.Action is ShortcutAction.DimmerDarker or ShortcutAction.DimmerBrighter, (Action)(() => _ = RunShortcutAsync(shortcut.Action)))),
        .. Modes.Where(mode => ShowModes && mode.Keys.Length > 0).Select(mode => (mode.Name, mode.Keys, false, (Action)(() => _ = RunModeKeyAsync(mode))))
    ];

    public static string TextOf(ShortcutAction action) => action switch
    {
        ShortcutAction.DimmerDarker => "Screen darker",
        ShortcutAction.DimmerBrighter => "Screen brighter",
        ShortcutAction.DimmerOnOff => "Dimmer on or off",
        ShortcutAction.NextPowerPlan => "Next power plan",
        ShortcutAction.SaveBattery => "Save battery on or off",
        ShortcutAction.CpuBoost => "CPU boost on or off",
        ShortcutAction.SlowAppInFront => "Slow down the app in front, or make it fast again",
        _ => "Small window on or off"
    };

    private async Task RunModeKeyAsync(WorkMode mode)
    {
        bool ends = mode.Name == CurrentMode?.Name;
        await (ends ? StopModeAsync() : StartModeAsync(mode));
        Notify(ends ? $"{mode.Name} is off, everything is back." : $"{mode.Name} is on.");
    }

    private async Task RunShortcutAsync(ShortcutAction action)
    {
        switch (action)
        {
            case ShortcutAction.DimmerDarker or ShortcutAction.DimmerBrighter when _screenDimmerService.IsFeatureEnabled:
                _screenDimmerService.SetDimLevel(_screenDimmerService.DimLevel + (action == ShortcutAction.DimmerDarker ? DimmerKeyStep : -DimmerKeyStep));
                break;
            case ShortcutAction.DimmerOnOff when _screenDimmerService.IsFeatureEnabled:
                _screenDimmerService.Toggle();
                break;
            case ShortcutAction.NextPowerPlan:
                Notify((await ApplyWindowsPowerModeAsync(NextPlan(CurrentWindowsPowerMode))).Message);
                break;
            case ShortcutAction.SaveBattery when Battery.IsPluggedIn && !IsSavingBattery:
                Notify("Save battery is for use on battery.");
                break;
            case ShortcutAction.SaveBattery:
                bool wasOn = IsSavingBattery;
                ToggleSaveBatteryCommand.Execute(null);
                Notify(wasOn ? "Save battery is off." : "Save battery is on.");
                break;
            case ShortcutAction.SlowAppInFront when _foreground?.InFront.Select(_processStatsService.ReadName).OfType<string>().LastOrDefault(name => !ProcessUsageInfo.IsSystemName(name)) is { } app:
                ToggleSlowCommand.Execute(new AppUsageRow(app, 0, 0, TimeSpan.Zero, 0, 0, true));
                break;
            case ShortcutAction.CpuBoost when HasCpuBoost:
                await ToggleCpuBoostAsync();
                Notify($"CPU boost is {(IsCpuBoostOff ? "off" : "on")} {BoostTarget}.");
                break;
            case ShortcutAction.SmallWindow:
                ToggleSmallWindowCommand.Execute(null);
                break;
        }
    }

    public static WindowsPowerMode NextPlan(WindowsPowerMode? now) => now switch
    {
        WindowsPowerMode.BestPowerEfficiency => WindowsPowerMode.Balanced,
        WindowsPowerMode.Balanced => WindowsPowerMode.BestPerformance,
        _ => WindowsPowerMode.BestPowerEfficiency
    };
}

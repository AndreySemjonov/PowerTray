using PowerTray.Models;
using PowerTray.Services;

namespace PowerTray.ViewModels;

// Everything PowerTray changes now, on the System tab, and the way back.
public sealed partial class MainViewModel
{
    private const string SlowedKind = "slowed", PausedKind = "paused", LimitKind = "limit", PriorityKind = "priority", PlanKind = "plan", SavingKind = "saving", AwakeKind = "awake", ModeKind = "mode", BoostKind = "boost", ScreenSavingKind = "screen", PowerKind = "power", DeviceKind = "device", KeepAwakeKind = "awake-all";
    private const string ChangesNote = "What PowerTray changes on this PC. When PowerTray closes, all of it goes back by itself, and what you set for an app comes back at the next start. \"Put back\" ends it for good.";

    public bool IsChangesView => _systemView == SystemView.Changes;

    private (IReadOnlyList<SystemRow>, string) ReadChanges()
    {
        var rows = new List<SystemRow>();
        if (IsSavingBattery)
        {
            Add(SavingKind, "Save battery", $"Power efficiency, darker screen{(_settingsService.Current.SaveBatterySlowsApps ? ", apps you are not using are slowed" : "")}", "Until the charger or a click");
        }

        if (IsKeptAwake)
        {
            Add(KeepAwakeKind, "Keep awake", "The PC does not fall asleep by itself", AwakeUntilText);
        }

        if (CurrentMode is { } mode)
        {
            Add(ModeKind, mode.Name, $"Mode: {TextOf(mode)}", "Until you end it");
        }

        foreach (bool pluggedIn in new[] { false, true })
        {
            if (WantsCpuBoost && (pluggedIn ? _settingsService.Current.NoCpuBoostOnCharger : _settingsService.Current.NoCpuBoostOnBattery))
            {
                Add(BoostKind, $"CPU boost {PowerText(pluggedIn)}", "Off", "Until you turn it on", CurrentMode?.CpuBoost != true);
            }

            if (WantedScreenSaving(pluggedIn) is { } level)
            {
                Add(ScreenSavingKind, $"Screen {PowerText(pluggedIn)}", $"Power saving of the graphics driver: {(level == ScreenPowerSaving.Off ? "off" : $"level {level}")}", "Until you change it in Settings");
            }
        }

        foreach (LaptopDevices device in Each(_settingsService.Current.DevicesOff))
        {
            Add($"{DeviceKind} {(int)device}", NameOf(device), "Off", "Until you turn it on");
        }

        foreach (PowerChoice choice in _settingsService.Current.PowerChoices)
        {
            PowerControlInfo info = PowerControlInfo.Of(choice.Control);
            Add($"{PowerKind} {(int)choice.Control} {choice.PluggedIn}", $"{info.Name} {PowerText(choice.PluggedIn)}", $"{info.NameOf(choice.Value)}{(choice.PluggedIn == Battery.IsPluggedIn && _powerChecks.TryGetValue(choice.Control, out string? check) ? $", {check}" : "")}", "Until you change it in Settings");
        }

        foreach (string app in _efficiencyMode.Apps.Union(_settingsService.Current.EfficiencyModeAppsOnBattery, StringComparer.OrdinalIgnoreCase))
        {
            Add(SlowedKind, app, "Efficiency mode", _slowedByHand.Contains(app) ? "Until it closes" : CurrentMode?.Slowed.Contains(app, StringComparer.OrdinalIgnoreCase) == true ? "While the mode is on" : IsSlowedOnBattery(app) ? "Always on battery" : _slowedWhileLow.Contains(app) ? "While you do not use it" : SlowedOverBudget.Contains(app, StringComparer.OrdinalIgnoreCase) ? "Battery budget used up" : "With the app it was started in", _efficiencyMode.IsOn(app));
        }

        foreach (string app in _pausedApps.Processes.Select(process => _processStatsService.ReadName(process.Id)).OfType<string>().Distinct(StringComparer.OrdinalIgnoreCase))
        {
            Add(PausedKind, app, "Paused", "Until you continue it");
        }

        foreach (AppRule rule in _settingsService.Current.AppRules)
        {
            if (rule.Processors > 0)
            {
                Add(LimitKind, rule.App, $"{rule.Processors} of {Environment.ProcessorCount} processors", "Whenever it runs", _processorLimits.Apps.Contains(rule.App, StringComparer.OrdinalIgnoreCase));
            }

            if (rule.Priority > 0)
            {
                Add(PriorityKind, rule.App, $"Priority: {PriorityName(rule.Priority)}", "Whenever it runs", _appPriorities.Apps.Contains(rule.App, StringComparer.OrdinalIgnoreCase));
            }

            if (rule.Plan is { } plan)
            {
                Add(PlanKind, rule.App, $"Power plan: {WindowsPowerModeService.ToDisplayName(plan)}", "Whenever it runs", _appPowerPlan.Current?.App.Equals(rule.App, StringComparison.OrdinalIgnoreCase) == true);
            }
        }

        foreach (DoneWatch watch in _doneWatches.Where(watch => watch.Action != DoneAction.Tell).DistinctBy(watch => watch.App))
        {
            Add(AwakeKind, watch.App, "The PC stays awake for it", "Until it is done");
        }

        int working = rows.Count(row => row.IsOn);
        return (rows, rows.Count == 0 ? "PowerTray changes nothing now" : $"{working} now{(rows.Count > working ? $", {rows.Count - working} when the app runs" : "")}");

        void Add(string kind, string app, string what, string until, bool isOn = true) =>
            rows.Add(new SystemRow($"{kind} {app}", app, what, until, string.Empty, string.Empty, isOn ? "Now" : "Waiting", isOn) { Icon = _icons.Find(app), Action = "Put back" });
    }

    private static string PowerText(bool pluggedIn) => pluggedIn ? "with the charger" : "on battery";

    private async Task PutBackAsync(SystemRow row)
    {
        string app = row.Name;
        switch (row.Key.Split(' ')[0])
        {
            case SavingKind:
                _saveBatteryTurnedOff = true;
                await StopSavingBatteryAsync(Battery.IsPluggedIn);
                break;
            case KeepAwakeKind:
                await KeepAwakeAsync(null);
                break;
            case ModeKind:
                await StopModeAsync();
                break;
            case BoostKind:
                SetNoBoost(app.EndsWith(PowerText(true), StringComparison.Ordinal), isOff: false);
                _settingsService.Save(_settingsService.Current);
                await UpdatePowerSettingsAsync();
                break;
            case ScreenSavingKind:
                _ = app.EndsWith(PowerText(true), StringComparison.Ordinal) ? _settingsService.Current.ScreenSavingOnCharger = -1 : _settingsService.Current.ScreenSavingOnBattery = -1;
                _settingsService.Save(_settingsService.Current);
                await UpdatePowerSettingsAsync();
                break;
            case DeviceKind:
                await SwitchByHandAsync(Each(_settingsService.Current.DevicesOff).First(device => NameOf(device) == app), isOn: true);
                break;
            case PowerKind when row.Key.Split(' ') is [_, var control, var pluggedIn, ..]:
                _settingsService.Current.PowerChoices.RemoveAll(choice => $"{(int)choice.Control}" == control && $"{choice.PluggedIn}" == pluggedIn);
                _settingsService.Save(_settingsService.Current);
                await UpdatePowerSettingsAsync();
                break;
            case SlowedKind:
                _slowedByHand.Remove(app);
                _slowedWhileLow.Remove(app);
                _keptFast.Add(app);
                _fastInMode.Add(app);
                _settingsService.Current.EfficiencyModeAppsOnBattery.RemoveAll(name => name.Equals(app, StringComparison.OrdinalIgnoreCase));
                _settingsService.Save(_settingsService.Current);
                _efficiencyMode.Restore(app);
                _slowedAt.Remove(app);
                break;
            case PausedKind:
                _pausedApps.Remove(_pausedApps.Processes.Where(process => app.Equals(_processStatsService.ReadName(process.Id), StringComparison.OrdinalIgnoreCase)));
                break;
            case LimitKind:
                SaveRule(RuleOf(app) with { Processors = 0 });
                UpdateProcessorLimits();
                break;
            case PriorityKind:
                SaveRule(RuleOf(app) with { Priority = 0 });
                UpdateAppPriorities();
                break;
            case PlanKind:
                SaveRule(RuleOf(app) with { Plan = null });
                await UpdateAppPlanAsync();
                break;
            case AwakeKind:
                _doneWatches.RemoveAll(watch => watch.Action != DoneAction.Tell && watch.App.Equals(app, StringComparison.OrdinalIgnoreCase));
                KeepsReadingChanged();
                break;
        }

        LogService.Info($"Put back: {row.Name}, {row.Detail}.");
    }

    public async Task PutEverythingBackAsync()
    {
        IReadOnlyList<SystemRow> rows = ReadChanges().Item1;
        foreach (SystemRow row in rows)
        {
            await PutBackAsync(row);
        }

        StatusMessage = rows.Count == 0 ? "PowerTray changes nothing now." : "Everything is as it was before PowerTray changed it.";
        await RefreshSystemAsync();
    }
}

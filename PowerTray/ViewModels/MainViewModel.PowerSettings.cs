using System.Windows.Input;
using PowerTray.Models;
using PowerTray.Services;

namespace PowerTray.ViewModels;

// CPU boost, the power saving of the screen, and when screen and PC turn off: settings of Windows and the graphics driver that PowerTray changes while it runs.
public sealed partial class MainViewModel
{
    private const int BoostOff = 0;
    private static readonly PowerPlanSetting BoostSetting = new("54533251-82be-4824-96c1-47b60b740d00", "be337238-0d82-4146-a960-4f3749d470c7");
    // Not read-only, so that the checks leave the real ones alone.
    private HeldSetting _cpuBoost;
    private HeldSetting _screenSaving;
    private IReadOnlyList<(PowerControl Control, HeldSetting Setting)> _powerControls;
    private ICommand? _toggleCpuBoostCommand;

    // Not where Windows itself has it off: there is nothing to switch then.
    public bool HasCpuBoost => _cpuBoost.Own(Battery.IsPluggedIn) > BoostOff;
    public bool IsCpuBoostVisible => _settingsService.Current.ShowCpuBoost && HasCpuBoost;
    public bool IsCpuBoostOff => _settingsService.Current.HeldCpuBoost.Exists(held => held.PluggedIn == Battery.IsPluggedIn);
    public string CpuBoostText => IsCpuBoostOff ? "Off" : "On";
    public string CpuBoostToolTip => (IsCpuBoostOff
        ? $"CPU boost is off {BoostTarget}{(CurrentMode is { CpuBoost: false } mode ? $", because of {mode.Name}" : "")}: heavy work takes longer, with less power, heat and noise.{Environment.NewLine}Click to turn it on again."
        : $"CPU boost is on {BoostTarget}: for heavy work the CPU runs faster than its basic speed, with more power and heat.{Environment.NewLine}Click to turn it off.") +
        $"{Environment.NewLine}Battery and charger each have their own choice. When PowerTray closes, it is as before.";

    private string BoostTarget => PowerText(Battery.IsPluggedIn);

    public ICommand ToggleCpuBoostCommand => _toggleCpuBoostCommand ??= new RelayCommand(async () => await ToggleCpuBoostAsync());

    private Task ToggleCpuBoostAsync()
    {
        SetNoBoost(Battery.IsPluggedIn, !IsCpuBoostOff);
        if (_settingsService.Current.BeforeMode is { Mode.CpuBoost: not null } before)
        {
            _settingsService.Current.BeforeMode = before with { Mode = before.Mode with { CpuBoost = null } }; // The click counts more than the mode.
        }

        _settingsService.Save(_settingsService.Current);
        return UpdatePowerSettingsAsync();
    }

    private void SetNoBoost(bool pluggedIn, bool isOff)
    {
        _ = pluggedIn ? _settingsService.Current.NoCpuBoostOnCharger = isOff : _settingsService.Current.NoCpuBoostOnBattery = isOff;
    }

    private int? WantedBoost(bool pluggedIn)
    {
        AppSettings settings = _settingsService.Current;
        return !settings.ShowCpuBoost || (CurrentMode?.CpuBoost ?? !(pluggedIn ? settings.NoCpuBoostOnCharger : settings.NoCpuBoostOnBattery)) ? null : BoostOff;
    }

    private int? WantedScreenSaving(bool pluggedIn) =>
        (pluggedIn ? _settingsService.Current.ScreenSavingOnCharger : _settingsService.Current.ScreenSavingOnBattery) is >= ScreenPowerSaving.Off and var level ? level : null;

    private HeldSetting HoldInPlan(PowerPlanSetting setting, string id) => new(setting.Read, setting.Write, setting.Plans,
        () => _settingsService.Current.HeldPower.TryGetValue(id, out List<HeldValue>? held) ? held : _settingsService.Current.HeldPower[id] = [], () => _settingsService.Save(_settingsService.Current));

    private int? WantedPower(PowerControl control, bool pluggedIn) =>
        control == PowerControl.CpuPreference && !pluggedIn && _cpuTest is { } test ? test.Value
        : control == PowerControl.Sleep && IsKeptAwake ? PowerControlInfo.Never // On battery Windows ends a request to stay awake 5 minutes after this time.
        : _settingsService.Current.PowerChoices.Find(choice => choice.Control == control && choice.PluggedIn == pluggedIn)?.Value;

    // After every change of the settings, the mode or the charger. Costs nothing when both are left alone.
    private async Task UpdatePowerSettingsAsync()
    {
        bool wasOff = IsCpuBoostOff;
        await Apply(_cpuBoost, WantedBoost, "CPU boost");
        if (wasOff != IsCpuBoostOff)
        {
            MarkOnGraphs($"CPU boost {(IsCpuBoostOff ? "off" : "on")}");
        }

        NotifyCpuBoostChanged();
        await Apply(_screenSaving, WantedScreenSaving, "The power saving of the screen");
        foreach ((PowerControl control, HeldSetting setting) in _powerControls)
        {
            await Apply(setting, pluggedIn => WantedPower(control, pluggedIn), $"\"{PowerControlInfo.Of(control).Name}\"");
        }

        _ = CheckPowerAsync();

        async Task Apply(HeldSetting setting, Func<bool, int?> wanted, string name)
        {
            try
            {
                await setting.UpdateAsync(wanted);
            }
            catch (Exception ex)
            {
                LogService.Error(ex, $"{name} could not be changed.");
                Notify($"{name} could not be changed: {ex.Message}");
            }
        }
    }

    private void PutPowerSettingsBack()
    {
        foreach (HeldSetting setting in _powerControls.Select(control => control.Setting).Append(_cpuBoost).Append(_screenSaving))
        {
            try
            {
                setting.Close();
            }
            catch (Exception ex)
            {
                LogService.Error(ex, "Could not put a power setting of Windows or the graphics driver back. The next start tries again.");
            }
        }
    }

    private void NotifyCpuBoostChanged()
    {
        foreach (string property in new[] { nameof(IsCpuBoostVisible), nameof(IsCpuBoostOff), nameof(CpuBoostText), nameof(CpuBoostToolTip) })
        {
            OnPropertyChanged(property);
        }
    }

    // What the history writes down, to tell later which one makes the battery last longest.
    private string? UsageMode => IsSavingBattery ? "Save battery" : CurrentMode?.Name
        ?? (CurrentWindowsPowerMode is { } plan ? $"{WindowsPowerModeService.ToDisplayName(plan)} plan{(IsCpuBoostOff ? ", boost off" : "")}" : null);
}

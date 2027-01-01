using PowerTray.Models;
using PowerTray.Services;

namespace PowerTray.ViewModels;

// What is turned off on the Features page: not only hidden, it does no work either.
public sealed partial class MainViewModel
{
    public bool IsOn(Feature feature) => _settingsService.Current.IsOn(feature);

    // In the order of SystemView.
    public IReadOnlyList<bool> SystemLists => Enum.GetValues<SystemView>().Select(IsListOn).ToArray();
    public bool IsSearchOn => IsOn(Feature.Search);
    public bool HasAppRuns => IsOn(Feature.AppRuns);

    private bool IsListOn(SystemView view) => ShowSystemTab && IsOn((Feature)view);

    // After every change of the settings, and at the start.
    private void ApplyFeatures()
    {
        AppSettings settings = _settingsService.Current;
        _processStatsService.ReadsGpu = settings.ShowGpuLane || settings.ShowNpuCard || settings.ShowGpuColumn;
        _processStatsService.UsageHistory.KeepsRuns = HasAppRuns;
        if (!settings.ShowModes && HasMode)
        {
            _ = StopModeAsync();
        }

        if (!settings.ShowSaveBattery && IsSavingBattery)
        {
            _ = StopSavingBatteryAsync(Battery.IsPluggedIn);
        }

        if (!HasDeviceSwitches && settings.DevicesOff != LaptopDevices.None)
        {
            _ = TurnDevicesOnAsync();
        }

        if (!HasKeepAwake && IsKeptAwake)
        {
            _ = KeepAwakeAsync(null);
        }

        if (ShowSystemTab && !IsListOn(_systemView))
        {
            SystemViewIndex = (int)Enum.GetValues<SystemView>().First(IsListOn);
        }

        if (!HasAppRuns && IsAppRunsView)
        {
            AppPageView = 0;
        }

        foreach (string property in new[] { nameof(SystemLists), nameof(ShowSystemTab), nameof(IsSearchOn), nameof(HasDeviceSwitches), nameof(HasKeepAwake), nameof(HasAppRuns), nameof(Modes), nameof(IsDellChargeModeAvailable) })
        {
            OnPropertyChanged(property);
        }

        NotifyControlsChanged();
    }
}

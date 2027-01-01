using PowerTray.Models;
using PowerTray.Services;

namespace PowerTray.ViewModels;

// "Did it help?": the battery watts before and after what the user changed.
public sealed partial class MainViewModel
{
    private readonly ChangeWatch _changeWatch = new();

    private void ObserveChanges(bool pluggedIn, DateTimeOffset now)
    {
        // Tests and lessons change things themselves, or need the PC left alone. The dark screen of somebody who is away is no change by the user.
        if (pluggedIn || !IsOn(Feature.ChangeMeasuring) || IsMeasuring || _screenDimmerService.IsAway)
        {
            _changeWatch.Reset();
            return;
        }

        var state = new PcState(CurrentWindowsPowerMode, (int?)ScreenBrightness.Percent, _screenDimmerService is { IsDimming: true, PausedFor: null } dimmer ? (int)dimmer.OverlayLevel : 0,
            IsSavingBattery, _slowedByHand.Concat(_settingsService.Current.EfficiencyModeAppsOnBattery).ToHashSet(StringComparer.OrdinalIgnoreCase), IsCpuBoostOff, WantedScreenSaving(pluggedIn: false));
        if (_changeWatch.Observe(now, state, _processStatsService.UsageHistory.GetSlices) is not { } result)
        {
            return;
        }

        KeepMeasurement(new AppTestResult(result.Name, now.LocalDateTime.Date, result.Text, result.Watts) { IsChange = true });
        // The screen is changed all day long: its results are only in the lists.
        if (result.Watts != 0 && !result.IsScreenOnly)
        {
            Notify(result.Text);
            _effectsReported.UnionWith(result.Slowed);
        }
    }
}

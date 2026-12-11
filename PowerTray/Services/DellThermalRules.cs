using PowerTray.Models;

namespace PowerTray.Services;

// Which Dell thermal profile each automation rule asks for, and how profiles are shown.
public static class DellThermalRules
{
    public static DellThermalProfile ForWindowsPowerMode(AppSettings settings, WindowsPowerMode mode) => mode switch
    {
        WindowsPowerMode.BestPowerEfficiency => settings.PowerEfficiencyThermalProfile,
        WindowsPowerMode.Balanced => settings.BalancedThermalProfile,
        WindowsPowerMode.BestPerformance => settings.PerformanceThermalProfile,
        _ => settings.BalancedThermalProfile
    };

    public static DellThermalProfile? ForPowerSource(AppSettings settings, bool pluggedIn, WindowsPowerMode? mode) =>
        settings.DellThermalControlMode switch
        {
            DellThermalControlMode.Manual => pluggedIn ? settings.ManualPluggedInThermalProfile : settings.ManualBatteryThermalProfile,
            DellThermalControlMode.SyncWithWindowsPowerPlan when mode is { } windowsMode => ForWindowsPowerMode(settings, windowsMode),
            _ => null
        };

    public static DellThermalProfile? ForWifiAction(AppSettings settings, WifiDellThermalAction action, WindowsPowerMode? mode) => action switch
    {
        WifiDellThermalAction.SyncWithPowerPlan => mode is { } windowsMode ? ForWindowsPowerMode(settings, windowsMode) : null,
        WifiDellThermalAction.Optimized => DellThermalProfile.Optimized,
        WifiDellThermalAction.Cool => DellThermalProfile.Cool,
        WifiDellThermalAction.Quiet => DellThermalProfile.Quiet,
        WifiDellThermalAction.UltraPerformance => DellThermalProfile.UltraPerformance,
        _ => null
    };

    public static string DisplayName(DellThermalProfile profile) => profile switch
    {
        DellThermalProfile.Optimized => "Optimized",
        DellThermalProfile.Cool => "Cool",
        DellThermalProfile.Quiet => "Quiet",
        DellThermalProfile.UltraPerformance => "Ultra Performance",
        _ => "Unknown"
    };

    // Turns a cctk readback such as "ThermalManagement=Performance" into a display name.
    public static string FormatReadback(string raw)
    {
        if (raw.Contains("UltraPerformance", StringComparison.OrdinalIgnoreCase) ||
            raw.Contains("Ultra Performance", StringComparison.OrdinalIgnoreCase) ||
            raw[(raw.LastIndexOf('=') + 1)..].Trim().Equals("Performance", StringComparison.OrdinalIgnoreCase))
        {
            return "Ultra Performance";
        }

        foreach (string name in new[] { "Optimized", "Cool", "Quiet" })
        {
            if (raw.Contains(name, StringComparison.OrdinalIgnoreCase))
            {
                return name;
            }
        }

        return string.IsNullOrWhiteSpace(raw) ? "Unknown" : raw;
    }
}

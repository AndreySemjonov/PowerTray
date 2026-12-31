namespace PowerTray.Models;

// Several settings with one click. What is null or empty stays as it is.
public sealed record WorkMode(string Name, WindowsPowerMode? Plan = null, int? Dimmer = null, int RefreshRate = 0, string SlowApps = "", string Wifi = "", string Keys = "")
{
    public IReadOnlyList<string> Slowed => SlowApps.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
        .Select(app => app.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) ? app[..^4] : app).ToArray();
}

// The mode that is on, and what was there before it.
public sealed record BeforeMode(WorkMode Mode, WindowsPowerMode? PluggedInPlan, WindowsPowerMode? BatteryPlan, double? Dimmer, bool ByWifi);

public enum ShortcutAction
{
    DimmerDarker,
    DimmerBrighter,
    DimmerOnOff,
    NextPowerPlan,
    SaveBattery,
    SlowAppInFront,
    SmallWindow
}

public sealed record AppShortcut(ShortcutAction Action, string Keys);

namespace PowerTray.Models;

// What can be turned off on the Features page and has no setting of its own. New ones at the end: the number is saved.
public enum Feature
{
    // The lists of the System tab, in the order of SystemView.
    StartupList,
    ServiceList,
    ConnectionList,
    ComputerList,
    ShortLivedList,
    WakeList,
    ChangesList,
    ProblemList,
    SpaceList,
    BackgroundList,
    StartupCosts,
    AppRuns,
    CloseMeasuring,
    ChangeMeasuring,
    Devices,
    Search,
    TrayReadings,
    TrayCharging,
    TrayPowerPlan,
    TraySaveBattery,
    TrayCpuBoost,
    TrayModes,
    TrayDevices,
    TrayThermal,
    TraySmallWindow,
    TrayDimmer,
    TrayWifi,
    KeepAwake,
    TrayKeepAwake,
    CpuControls
}

public sealed record FeatureInfo(Feature Feature, string Name, string Text)
{
    public static IReadOnlyList<FeatureInfo> All { get; } =
    [
        new(Feature.StartupList, "Startup apps", "What starts with Windows, what it costs, and a switch for each"),
        new(Feature.ServiceList, "Services", "The services of Windows and of your programs, to stop or start"),
        new(Feature.ConnectionList, "Connections", "Which app talks to which address"),
        new(Feature.ComputerList, "This PC", "Drives, battery, SSD health, and the batteries of mouse and headset"),
        new(Feature.ShortLivedList, "Short-lived", "Programs that start and end too fast for the other lists"),
        new(Feature.WakeList, "May wake it", "Devices, tasks and timers that may wake the PC from sleep"),
        new(Feature.ChangesList, "By PowerTray", "Everything PowerTray changes now, and the way back"),
        new(Feature.ProblemList, "Problems", "Crashes and errors from the log of Windows, also as marks on the graphs"),
        new(Feature.SpaceList, "Space", "The largest folders. Without it they are not measured once a week either"),
        new(Feature.BackgroundList, "Background", "Store apps that may work while their window is closed"),
        new(Feature.StartupCosts, "Measure the startup apps", "Looks at all programs every 10 seconds in the first 5 minutes after you sign in"),
        new(Feature.AppRuns, "Runs of each app", "Writes down when an app was busy, for how long, and what that cost"),
        new(Feature.CloseMeasuring, "Measure apps when they close", "On battery: compares the watts before and after you close an app"),
        new(Feature.ChangeMeasuring, "Did it help?", "On battery: compares the watts before and after you change something, and tells you"),
        new(Feature.Devices, "Device switches", "Wi-Fi, Bluetooth, touch screen and camera: off with a click in the Controls panel, or by a mode"),
        new(Feature.Search, "Search", "The button in the top bar and Ctrl+K"),
        new(Feature.TrayReadings, "Background readings", ""),
        new(Feature.TrayCharging, "Charging (Dell)", ""),
        new(Feature.TrayPowerPlan, "Power plan", ""),
        new(Feature.TraySaveBattery, "Save battery", ""),
        new(Feature.TrayCpuBoost, "CPU boost", ""),
        new(Feature.TrayModes, "Modes", ""),
        new(Feature.TrayDevices, "Devices", ""),
        new(Feature.TrayThermal, "Cooling (Dell)", ""),
        new(Feature.TraySmallWindow, "Small window", ""),
        new(Feature.TrayDimmer, "Screen dimmer", ""),
        new(Feature.TrayWifi, "Wi-Fi profiles", ""),
        new(Feature.KeepAwake, "Keep awake", "The PC does not fall asleep by itself until you want it again"),
        new(Feature.TrayKeepAwake, "Keep awake", ""),
        new(Feature.CpuControls, "CPU slider", "Saving or speed, and the highest speed, in the Controls panel. What you chose on the page Laptop stays")
    ];
}

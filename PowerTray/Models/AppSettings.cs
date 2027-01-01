using System.Text.Json.Serialization;
using PowerTray.Services;

namespace PowerTray.Models;

public sealed class AppSettings
{
    public string CctkPath { get; set; } = string.Empty;
    public bool StartWithWindows { get; set; }
    public bool StartMinimized { get; set; } = true;
    public int SensorSampleIntervalSeconds { get; set; } = 2;
    public bool EnableBackgroundReadings { get; set; }
    public bool EnableHwinfoIntegration { get; set; } = true;
    public bool EnableHwinfoAutoRestart { get; set; } = true;
    public bool EnableHwinfoPersonalRecoveryScript { get; set; }
    public string HwinfoPersonalRecoveryScriptPath { get; set; } = string.Empty;
    // The name in files from before 0.16.0, so the choice stays.
    [JsonPropertyName("enableLibreHardwareMonitorIntegration")]
    public bool EnableBuiltInSensors { get; set; } = true;
    public int HealthStart { get; set; } = 50;
    public int HealthStop { get; set; } = 80;
    public int BalancedStart { get; set; } = 70;
    public int BalancedStop { get; set; } = 90;
    public DellThermalControlMode DellThermalControlMode { get; set; } = DellThermalControlMode.Off;
    public DellThermalProfile PowerEfficiencyThermalProfile { get; set; } = DellThermalProfile.Quiet;
    public DellThermalProfile BalancedThermalProfile { get; set; } = DellThermalProfile.Optimized;
    public DellThermalProfile PerformanceThermalProfile { get; set; } = DellThermalProfile.UltraPerformance;
    public DellThermalProfile ManualPluggedInThermalProfile { get; set; } = DellThermalProfile.UltraPerformance;
    public DellThermalProfile ManualBatteryThermalProfile { get; set; } = DellThermalProfile.Quiet;
    public bool UseBiosSetupPassword { get; set; }
    public string EncryptedBiosSetupPassword { get; set; } = string.Empty;
    private bool? _showTemperatureLane;
    private bool? _showGpuLane;

    // The cards on the Live tab. The first two names are from when they were tiles; the second one hid three charts then, so the other two follow it until they are saved once.
    public bool ShowBatteryWattsTile { get; set; } = true;
    public bool ShowCpuGpuUsageTile { get; set; } = true;
    public bool ShowTemperatureLane { get => _showTemperatureLane ?? ShowCpuGpuUsageTile; set => _showTemperatureLane = value; }
    public bool ShowGpuLane { get => _showGpuLane ?? ShowCpuGpuUsageTile; set => _showGpuLane = value; }
    public bool ShowMemoryCard { get; set; } = true;
    public bool ShowNpuCard { get; set; } = true;
    public bool ShowDiskCard { get; set; } = true;
    public bool ShowNetworkCard { get; set; } = true;
    // Off: PowerTray goes online only when the user wants it.
    public bool ShowInternetCard { get; set; }
    // Needs the extension in the browser.
    public bool ShowBrowserSites { get; set; }
    // The cards of all pages, by their kinds, once the user moved one.
    public List<string> CardOrder { get; set; } = [];
    // The columns of the process list.
    public bool ShowWattsColumn { get; set; } = true;
    public bool ShowGpuColumn { get; set; } = true;
    public bool ShowMemoryColumn { get; set; } = true;
    public bool ShowDiskColumn { get; set; } = true;
    public bool ShowNetworkColumn { get; set; } = true;
    public bool ShowWakesColumn { get; set; } = true;
    // PowerShell, Python and so on as part of the terminal or editor they were started in.
    public bool GroupScripts { get; set; } = true;
    public bool ShowTrendColumn { get; set; } = true;
    // Apps with a window above, everything else below.
    public bool SeparateBackground { get; set; } = true;
    // The dashed line on today's battery graph.
    public bool ShowBatteryForecast { get; set; } = true;
    // Alerts, updates and power plan changes on the graphs of the Apps and History tabs.
    public bool ShowGraphMarks { get; set; } = true;
    // The History tab; the name is from before there were tabs.
    public bool ShowBatteryUsageSection { get; set; } = true;
    public bool ShowAppsTab { get; set; } = true;
    public bool ShowSystemTab { get; set; } = true;
    public bool ShowLiveCards { get; set; } = true;
    public bool ShowLiveGraph { get; set; } = true;
    // The process list on the Live tab; the name is from when it held the five busiest apps.
    public bool ShowTopDrain { get; set; } = true;
    public bool ShowSaveBattery { get; set; } = true;
    public bool ShowModes { get; set; } = true;
    public bool ShowCpuBoost { get; set; } = true;
    public bool ShowDellControls { get; set; } = true;
    public bool ShowWindowBehaviorButton { get; set; } = true;
    public bool ShowWifiProfilesButton { get; set; } = true;
    public DashboardWindowBehavior DashboardWindowBehavior { get; set; } = DashboardWindowBehavior.AutoHide;
    // Prepares the window with Windows and keeps it: it opens faster and takes more memory.
    public bool KeepWindowReady { get; set; }
    // Null until the window was closed once: then it opens next to the tray.
    public WindowPlace? DashboardPlace { get; set; }
    // Null until the window was closed once.
    public DashboardView? DashboardView { get; set; }
    public bool ShowSmallWindowButton { get; set; } = true;
    // Watts, heat and CPU of the last minute as lines.
    public bool ShowSmallWindowGraphs { get; set; } = true;
    public WindowPlace? SmallWindowPlace { get; set; }
    public bool IsSmallWindowOpen { get; set; }
    public AppTheme Theme { get; set; } = AppTheme.FollowSystem;
    public bool ShowWindowsThemeToggle { get; set; } = true;
    public WindowsThemeAutomationMode WindowsThemeAutomationMode { get; set; } = WindowsThemeAutomationMode.Off;
    public List<WindowsThemeWifiRule> WindowsThemeWifiRules { get; set; } = [];
    public string LastDellThermalSetting { get; set; } = string.Empty;
    public bool EnableScreenDimmer { get; set; }
    public double ScreenDimmerLevel { get; set; }
    // What the dimmer button goes back to.
    public double ScreenDimmerLastLevel { get; set; } = 45;
    public bool ExtendBrightnessKeysWithDimmer { get; set; }
    // The first part of the dimmer lowers the brightness of the built-in screen, only the rest makes the picture darker.
    public bool DimmerLowersScreenFirst { get; set; } = true;
    // The levels below are saved in that scale. False without a built-in screen: then all of it makes the picture darker.
    public bool IsDimmerScreenFirst { get; set; }
    public DimmerColors DimmerColors { get; set; }
    // On battery, after so long without mouse and keyboard. 0 = never.
    public int DimmerAwayMinutes { get; set; } = 2;
    // Set while it is that dark: after a crash the brightness has to come back.
    public bool IsDimmerAway { get; set; }
    // The last level before the mark, for the way back from the dark.
    public double DimmerLightLevel { get; set; } = 20;
    public bool EnableDimmerSchedule { get; set; }
    // Both in minutes after midnight.
    public int DimmerEveningStart { get; set; } = 20 * 60;
    public int DimmerEveningEnd { get; set; } = 7 * 60;
    public int DimmerEveningLevel { get; set; } = 45;
    public DimmerColors DimmerEveningColors { get; set; }
    // How long the evening takes to get dark. 0 = at once.
    public int DimmerEveningMinutes { get; set; } = 30;
    // Where the evening has got to on its way. Null when it is there, or when the user chose another level meanwhile.
    public double? DimmerFadeLevel { get; set; }
    public DimmerColors? DimmerColorsBeforeEvening { get; set; }
    // Set while the schedule dims: what comes back in the morning.
    public double? DimmerLevelBeforeEvening { get; set; }
    // Another level on battery than with the charger. The last one of each comes back when the charger is plugged in or out.
    public bool EnableDimmerPerPower { get; set; }
    public double? DimmerLevelOnBattery { get; set; }
    public double? DimmerLevelOnCharger { get; set; }
    // Which of the two the level now belongs to.
    public bool? DimmerPluggedIn { get; set; }
    public int DrainAlertWatts { get; set; }
    public int AppDrainAlertPercent { get; set; } = 20;
    // 0 = off.
    public int ForgottenAppMinutes { get; set; } = 30;
    public bool LearnReminderShown { get; set; }
    public bool EnableHeatAlert { get; set; } = true;
    // 0 = off.
    public int MemoryAlertPercent { get; set; } = 90;
    public bool EnableChargerAlert { get; set; } = true;
    public bool EnableBatterySummary { get; set; } = true;
    public bool EnableSleepDrainAlert { get; set; } = true;
    public bool EnableNightReport { get; set; } = true;
    public DateTimeOffset? LastNightReport { get; set; }
    public bool EnableMemoryGrowthAlert { get; set; } = true;
    public bool EnableDriveAlert { get; set; } = true;
    public bool EnableSpaceAlert { get; set; } = true;
    // Drives the user was told about.
    public List<string> FullDrives { get; set; } = [];
    // What was told about the drives, so it is told once.
    public string DriveProblem { get; set; } = string.Empty;
    public bool EnableWeeklyReport { get; set; } = true;
    public DateTimeOffset? LastWeeklyReport { get; set; }
    public bool EnableBatteryChangeAlert { get; set; } = true;
    public DateTimeOffset? LastBatteryChange { get; set; }
    public bool EnableAppUpdateAlert { get; set; } = true;
    public bool EnableDeviceBatteryAlert { get; set; } = true;
    public bool HoldAlertsInFullScreen { get; set; } = true;
    // Off, because it goes online.
    public bool EnableUpdateCheck { get; set; }
    public DateTimeOffset? LastUpdateCheck { get; set; }
    public List<string> EfficiencyModeAppsOnBattery { get; set; } = [];
    public List<AppRule> AppRules { get; set; } = [];
    // Scheduled tasks that may not wake the PC any more, to be able to undo it.
    public List<string> WakeTasksTurnedOff { get; set; } = [];
    // Set while an app has another power plan than the user's.
    public BeforeAppPlan? BeforeAppPlan { get; set; }
    // What "Save battery" does besides the power plan. The brightness is a percentage of the one before, 100 = no change.
    public int SaveBatteryBrightness { get; set; } = 50;
    public bool SaveBatteryLowersRefreshRate { get; set; } = true;
    public bool SaveBatterySlowsApps { get; set; } = true;
    // Ctrl+Alt+P. Off, because other programs use it too.
    public bool EnableOpenShortcut { get; set; }
    // All three: 0 = off.
    public int SaveBatteryBelowPercent { get; set; }
    public int SlowBackgroundAppsBelowPercent { get; set; }
    public int BatteryRefreshRate { get; set; }
    public bool NoCpuBoostOnBattery { get; set; }
    public bool NoCpuBoostOnCharger { get; set; }
    // Levels of Intel's graphics driver: 0 = off, -1 = as the driver has it.
    public int ScreenSavingOnBattery { get; set; } = -1;
    public int ScreenSavingOnCharger { get; set; } = -1;
    // What both were before, while PowerTray changes them.
    public List<HeldValue> HeldCpuBoost { get; set; } = [];
    public List<HeldValue> HeldScreenSaving { get; set; } = [];
    // From the Features page: only what is off, so that something new starts on.
    public List<Feature> FeaturesOff { get; set; } = [];
    // 1: a hidden tile of the top bar also stopped what it did by itself.
    public int SettingsVersion { get; set; }
    public bool IsOn(Feature feature) => !FeaturesOff.Contains(feature);
    // By hand, without Wi-Fi and Bluetooth: Windows remembers those.
    public LaptopDevices DevicesOff { get; set; }
    // Screen, sleep, lid and CPU of the power plan: what the user chose, and by the name of the setting in Windows what was there before.
    public List<PowerChoice> PowerChoices { get; set; } = [];
    // What the last CPU test said, for the Laptop page.
    public string CpuTestText { get; set; } = string.Empty;
    public Dictionary<string, List<HeldValue>> HeldPower { get; set; } = [];
    public string ChargeTopUpRestoreMode { get; set; } = string.Empty;
    // Set while a charge to full waits for its time.
    public DateTimeOffset? FullChargeBy { get; set; }
    // Set while "Save battery" is on.
    public BeforeSavingBattery? BeforeSavingBattery { get; set; }
    // Examples to start with. The user changes or deletes them in Settings.
    public List<WorkMode> Modes { get; set; } =
    [
        new("Travel", WindowsPowerMode.BestPowerEfficiency, 25, 60),
        new("Meeting", WindowsPowerMode.Balanced, 0),
        new("Work", WindowsPowerMode.BestPerformance)
    ];
    public BeforeMode? BeforeMode { get; set; }
    public List<AppShortcut> Shortcuts { get; set; } = [];
    // Set when it is off again, but the brightness could not come back yet.
    public BrightnessToPutBack? BrightnessToPutBack { get; set; }
    // Set while PowerTray learns the watts of this PC.
    public int? BrightnessBeforeLesson { get; set; }
    // The last one of each app.
    public List<AppTestResult> AppTestResults { get; set; } = [];
}

public sealed record WindowPlace(double Left, double Top, double Width, double Height, bool IsMaximized);

// What was chosen on the pages of the window. Filters, dates and marked times are not kept: they are for the moment.
public sealed record DashboardView
{
    public double LiveGraphShare { get; init; } = 0.5;
    public double AppsGraphShare { get; init; } = 0.5;
    public double HistoryGraphShare { get; init; } = 0.5;
    public bool KeepsControlsOpen { get; init; }
    public string? LiveCard { get; init; }
    public string? LiveCardPart { get; init; }
    // The graph below the first one, null without a second one.
    public string? SecondCard { get; init; }
    public string? SecondCardPart { get; init; }
    public bool IsOverallCpu { get; init; }
    public int LivePeriod { get; init; }
    public ProcessColumn ProcessSort { get; init; } = ProcessColumn.Watts;
    public bool IsProcessSortAscending { get; init; }
    public bool IsProcessDetailsOpen { get; init; }
    // The opened apps and the closed groups.
    public string[]? ExpandedProcesses { get; init; }
    public string? UsageCard { get; init; }
    public AppColumn UsageSort { get; init; } = AppColumn.Cpu;
    public int UsagePeriod { get; init; }
    public int UsageList { get; init; }
    public bool UsageOnBatteryOnly { get; init; }
    public bool UsageAwayOnly { get; init; }
    public int AppPage { get; init; }
    public string? HistoryCard { get; init; }
    public AppColumn HistorySort { get; init; }
    public int History { get; init; }
    public int HistoryList { get; init; }
    public SystemView System { get; init; }
}

// Watts: what the PC used less without the app, 0 without a clear difference, null in results from before 0.14. ByItself: from closing the app, not from a test.
public sealed record AppTestResult(string App, DateTime Date, string Text, double? Watts = null, bool ByItself = false)
{
    // Not an app but something the user changed, such as the power plan: the watts can be below 0 then.
    public bool IsChange { get; init; }
    [JsonIgnore]
    public string WhenText => IsChange ? $"Changed on {Date:d MMM}" : $"{(ByItself ? "Measured when it closed on" : "Tested on")} {Date:d MMM}";
    [JsonIgnore]
    public string WattsText => Watts is null ? "" : Watts > 0 ? $"{Watts:N1} W" : Watts < 0 ? $"{-Watts:N1} W more" : "none";
}

// What the user set for one app. No processors: all of them. No plan: the app does not change it. Budget: watt-hours of the battery per day, 0 = none.
public sealed record AppRule(string App, int Processors = 0, WindowsPowerMode? Plan = null, bool IsQuiet = false, double Budget = 0, bool SlowsOverBudget = false, bool HasNoDimmer = false, uint Priority = 0)
{
    [JsonIgnore]
    public bool IsNeeded => Processors > 0 || Plan is not null || IsQuiet || Budget > 0 || HasNoDimmer || Priority > 0;
}

// The app, the plan it got, and what comes back when it closes.
public sealed record BeforeAppPlan(string App, WindowsPowerMode Plan, WindowsPowerMode Before, bool PluggedIn);

// What "Save battery" puts back. The brightness is null when it was not lowered.
public sealed record BeforeSavingBattery(WindowsPowerMode? PowerMode, int? Brightness, int LoweredBrightness);

public sealed record BrightnessToPutBack(int Before, int Lowered);

public enum AppTheme
{
    FollowSystem,
    Light,
    Dark
}

public enum WindowsThemeAutomationMode
{
    Off,
    WifiNetwork
}

public enum WindowsThemeMode
{
    Light,
    Dark
}

public sealed class WindowsThemeWifiRule
{
    public string Ssid { get; set; } = string.Empty;
    public WindowsThemeMode? Theme { get; set; } = WindowsThemeMode.Dark;
    public WindowsPowerMode? PluggedInPowerMode { get; set; }
    public WindowsPowerMode? BatteryPowerMode { get; set; }
    public WifiDellThermalAction PluggedInDellThermalAction { get; set; } = WifiDellThermalAction.DoNotChange;
    public WifiDellThermalAction BatteryDellThermalAction { get; set; } = WifiDellThermalAction.DoNotChange;
}

public enum WifiDellThermalAction
{
    DoNotChange,
    SyncWithPowerPlan,
    Optimized,
    Cool,
    Quiet,
    UltraPerformance
}

public enum DellThermalControlMode
{
    Off,
    SyncWithWindowsPowerPlan,
    Manual
}

public enum DellThermalProfile
{
    Optimized,
    Cool,
    Quiet,
    UltraPerformance
}

public enum DashboardWindowBehavior
{
    AutoHide,
    ManualClose,
    StayOnTop
}

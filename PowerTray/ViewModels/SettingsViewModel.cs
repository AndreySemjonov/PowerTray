using System.Collections.ObjectModel;
using System.Reflection;
using System.Text.Json;
using System.Windows.Input;
using Microsoft.Win32;
using PowerTray.Models;
using PowerTray.Services;

namespace PowerTray.ViewModels;

public sealed class SettingsViewModel : ObservableObject
{
    private readonly SettingsService _settingsService;
    private readonly StartupService _startupService;
    private string _cctkPath;
    private bool _startWithWindows;
    private bool _startMinimized;
    private int _sensorSampleIntervalSeconds;
    private bool _enableBackgroundReadings;
    private bool _enableHwinfoIntegration;
    private bool _enableHwinfoAutoRestart;
    private bool _enableHwinfoPersonalRecoveryScript;
    private string _hwinfoPersonalRecoveryScriptPath;
    private bool _enableBuiltInSensors;
    private int _healthStart;
    private int _healthStop;
    private int _balancedStart;
    private int _balancedStop;
    private DellThermalControlMode _dellThermalControlMode;
    private DellThermalProfile _powerEfficiencyThermalProfile;
    private DellThermalProfile _balancedThermalProfile;
    private DellThermalProfile _performanceThermalProfile;
    private DellThermalProfile _manualPluggedInThermalProfile;
    private DellThermalProfile _manualBatteryThermalProfile;
    private bool _useBiosSetupPassword;
    private string _biosSetupPassword = string.Empty;
    private bool _hasSavedBiosSetupPassword;
    private bool _showBatteryWattsTile;
    private bool _showCpuGpuUsageTile;
    private bool _showTemperatureLane;
    private bool _showGpuLane;
    private bool _showMemoryCard;
    private bool _showNpuCard;
    private bool _showDiskCard;
    private bool _showNetworkCard;
    private bool _showInternetCard;
    private bool _showBrowserSites;
    private bool _showWattsColumn;
    private bool _showGpuColumn;
    private bool _showMemoryColumn;
    private bool _showDiskColumn;
    private bool _showNetworkColumn;
    private bool _showWakesColumn;
    private bool _groupScripts;
    private bool _showTrendColumn;
    private bool _separateBackground;
    private bool _showBatteryUsageSection;
    private AppTheme _theme;
    private bool _enableScreenDimmer;
    private bool _showAppsTab;
    private bool _showSystemTab;
    private bool _showTopDrain;
    private bool _showSaveBattery;
    private bool _showModes;
    private bool _showCpuBoost;
    private bool _showLiveCards;
    private bool _showLiveGraph;
    private bool _noCpuBoostOnBattery;
    private bool _noCpuBoostOnCharger;
    private int _screenSavingOnBattery;
    private int _screenSavingOnCharger;
    private bool _showDellControls;
    private bool _showWindowBehaviorButton;
    private bool _showSmallWindowButton;
    private bool _showSmallWindowGraphs;
    private bool _showBatteryForecast;
    private bool _showGraphMarks;
    private bool _keepWindowReady;
    private bool _showWifiProfilesButton;
    private bool _showWindowsThemeToggle;
    private bool _extendBrightnessKeysWithDimmer;
    private bool _enableDimmerSchedule;
    private bool _enableDimmerPerPower;
    private bool _dimmerLowersScreenFirst;
    private int _dimmerEveningStart;
    private int _dimmerEveningEnd;
    private int _dimmerEveningLevel;
    private int _dimmerEveningMinutes;
    private DimmerColors _dimmerEveningColors;
    private int _dimmerAwayMinutes;
    private int _drainAlertWatts;
    private int _appDrainAlertPercent;
    private int _forgottenAppMinutes;
    private int _memoryAlertPercent;
    private bool _enableChargerAlert;
    private bool _enableHeatAlert;
    private bool _enableBatterySummary;
    private bool _enableBatteryChangeAlert;
    private bool _enableAppUpdateAlert;
    private bool _enableDeviceBatteryAlert;
    private bool _enableSleepDrainAlert;
    private bool _enableDriveAlert;
    private bool _enableSpaceAlert;
    private bool _enableMemoryGrowthAlert;
    private bool _enableNightReport;
    private bool _enableWeeklyReport;
    private bool _holdAlertsInFullScreen;
    private int _saveBatteryBelowPercent;
    private int _saveBatteryBrightness;
    private bool _saveBatteryLowersRefreshRate;
    private bool _saveBatterySlowsApps;
    private bool _enableOpenShortcut;
    private bool _enableUpdateCheck;
    private int _slowBackgroundAppsBelowPercent;
    private int _batteryRefreshRate;
    private readonly HashSet<string> _removedEfficiencyApps = [];
    private readonly HashSet<string> _removedAppRules = [];
    private string _status = string.Empty;
    // What this window showed when it opened or saved last.
    private Dictionary<string, string> _asShown;

    public SettingsViewModel(SettingsService settingsService, StartupService startupService, Func<Task<string>>? readWifi = null)
    {
        _settingsService = settingsService;
        _startupService = startupService;
        AppSettings settings = settingsService.Current;
        _cctkPath = settings.CctkPath;
        _startWithWindows = startupService.IsEnabled();
        _startMinimized = settings.StartMinimized;
        _sensorSampleIntervalSeconds = settings.SensorSampleIntervalSeconds;
        _enableBackgroundReadings = settings.EnableBackgroundReadings;
        _enableHwinfoIntegration = settings.EnableHwinfoIntegration;
        _enableHwinfoAutoRestart = settings.EnableHwinfoAutoRestart;
        _enableHwinfoPersonalRecoveryScript = settings.EnableHwinfoPersonalRecoveryScript;
        _hwinfoPersonalRecoveryScriptPath = settings.HwinfoPersonalRecoveryScriptPath;
        _enableBuiltInSensors = settings.EnableBuiltInSensors;
        _healthStart = settings.HealthStart;
        _healthStop = settings.HealthStop;
        _balancedStart = settings.BalancedStart;
        _balancedStop = settings.BalancedStop;
        _dellThermalControlMode = settings.DellThermalControlMode;
        _powerEfficiencyThermalProfile = settings.PowerEfficiencyThermalProfile;
        _balancedThermalProfile = settings.BalancedThermalProfile;
        _performanceThermalProfile = settings.PerformanceThermalProfile;
        _manualPluggedInThermalProfile = settings.ManualPluggedInThermalProfile;
        _manualBatteryThermalProfile = settings.ManualBatteryThermalProfile;
        _useBiosSetupPassword = settings.UseBiosSetupPassword;
        _hasSavedBiosSetupPassword = !string.IsNullOrWhiteSpace(settings.EncryptedBiosSetupPassword);
        _showBatteryWattsTile = settings.ShowBatteryWattsTile;
        _showCpuGpuUsageTile = settings.ShowCpuGpuUsageTile;
        _showTemperatureLane = settings.ShowTemperatureLane;
        _showGpuLane = settings.ShowGpuLane;
        _showMemoryCard = settings.ShowMemoryCard;
        _showNpuCard = settings.ShowNpuCard;
        _showDiskCard = settings.ShowDiskCard;
        _showNetworkCard = settings.ShowNetworkCard;
        _showInternetCard = settings.ShowInternetCard;
        _showBrowserSites = settings.ShowBrowserSites;
        _showWattsColumn = settings.ShowWattsColumn;
        _showGpuColumn = settings.ShowGpuColumn;
        _showMemoryColumn = settings.ShowMemoryColumn;
        _showDiskColumn = settings.ShowDiskColumn;
        _showNetworkColumn = settings.ShowNetworkColumn;
        _showWakesColumn = settings.ShowWakesColumn;
        _groupScripts = settings.GroupScripts;
        _showTrendColumn = settings.ShowTrendColumn;
        _separateBackground = settings.SeparateBackground;
        _showBatteryUsageSection = settings.ShowBatteryUsageSection;
        _showAppsTab = settings.ShowAppsTab;
        _showSystemTab = settings.ShowSystemTab;
        _showTopDrain = settings.ShowTopDrain;
        _showSaveBattery = settings.ShowSaveBattery;
        _showModes = settings.ShowModes;
        _showCpuBoost = settings.ShowCpuBoost;
        _showLiveCards = settings.ShowLiveCards;
        _showLiveGraph = settings.ShowLiveGraph;
        _noCpuBoostOnBattery = settings.NoCpuBoostOnBattery;
        _noCpuBoostOnCharger = settings.NoCpuBoostOnCharger;
        _screenSavingOnBattery = settings.ScreenSavingOnBattery;
        _screenSavingOnCharger = settings.ScreenSavingOnCharger;
        ScreenSavingsOnBattery = ScreenSavings(pluggedIn: false, _screenSavingOnBattery);
        ScreenSavingsOnCharger = ScreenSavings(pluggedIn: true, _screenSavingOnCharger);
        Features = FeatureInfo.All.Select(info => new FeatureRow(info, settings.IsOn(info.Feature))).ToArray();
        ChooseFeaturesCommand = new RelayCommand(choice => ChooseFeatures(choice as string));
        PowerRows = PowerControlInfo.All.Select(info => new PowerRow(info, settings)).Where(row => row.IsThere).ToArray();
        _showDellControls = settings.ShowDellControls;
        _showWindowBehaviorButton = settings.ShowWindowBehaviorButton;
        _showSmallWindowButton = settings.ShowSmallWindowButton;
        _showSmallWindowGraphs = settings.ShowSmallWindowGraphs;
        _showBatteryForecast = settings.ShowBatteryForecast;
        _showGraphMarks = settings.ShowGraphMarks;
        _keepWindowReady = settings.KeepWindowReady;
        _showWifiProfilesButton = settings.ShowWifiProfilesButton;
        _showWindowsThemeToggle = settings.ShowWindowsThemeToggle;
        _theme = settings.Theme;
        _enableScreenDimmer = settings.EnableScreenDimmer;
        _extendBrightnessKeysWithDimmer = settings.ExtendBrightnessKeysWithDimmer;
        _enableDimmerSchedule = settings.EnableDimmerSchedule;
        _enableDimmerPerPower = settings.EnableDimmerPerPower;
        _dimmerLowersScreenFirst = settings.DimmerLowersScreenFirst;
        _dimmerEveningStart = settings.DimmerEveningStart;
        _dimmerEveningEnd = settings.DimmerEveningEnd;
        _dimmerEveningLevel = settings.DimmerEveningLevel;
        _dimmerEveningMinutes = settings.DimmerEveningMinutes;
        _dimmerEveningColors = settings.DimmerEveningColors;
        _dimmerAwayMinutes = settings.DimmerAwayMinutes;
        _drainAlertWatts = settings.DrainAlertWatts;
        _appDrainAlertPercent = settings.AppDrainAlertPercent;
        _forgottenAppMinutes = settings.ForgottenAppMinutes;
        _memoryAlertPercent = settings.MemoryAlertPercent;
        _enableChargerAlert = settings.EnableChargerAlert;
        _enableHeatAlert = settings.EnableHeatAlert;
        _enableBatterySummary = settings.EnableBatterySummary;
        _enableBatteryChangeAlert = settings.EnableBatteryChangeAlert;
        _enableAppUpdateAlert = settings.EnableAppUpdateAlert;
        _enableDeviceBatteryAlert = settings.EnableDeviceBatteryAlert;
        _enableSleepDrainAlert = settings.EnableSleepDrainAlert;
        _enableDriveAlert = settings.EnableDriveAlert;
        _enableSpaceAlert = settings.EnableSpaceAlert;
        _enableMemoryGrowthAlert = settings.EnableMemoryGrowthAlert;
        _enableNightReport = settings.EnableNightReport;
        _enableWeeklyReport = settings.EnableWeeklyReport;
        _holdAlertsInFullScreen = settings.HoldAlertsInFullScreen;
        _saveBatteryBelowPercent = settings.SaveBatteryBelowPercent;
        _saveBatteryBrightness = settings.SaveBatteryBrightness;
        _saveBatteryLowersRefreshRate = settings.SaveBatteryLowersRefreshRate;
        _saveBatterySlowsApps = settings.SaveBatterySlowsApps;
        _enableOpenShortcut = settings.EnableOpenShortcut;
        _enableUpdateCheck = settings.EnableUpdateCheck;
        _slowBackgroundAppsBelowPercent = settings.SlowBackgroundAppsBelowPercent;
        _batteryRefreshRate = settings.BatteryRefreshRate;
        EfficiencyApps = new ObservableCollection<string>(settings.EfficiencyModeAppsOnBattery.Order());
        // A saved rate stays in the list when the screen is off or gone at the moment.
        BatteryRefreshRates = ScreenRefreshRate.LowerRates().Append(_batteryRefreshRate).Where(rate => rate > 0).Distinct().Order()
            .Select(rate => new RefreshRateOption(rate, $"{rate} Hz")).Prepend(new RefreshRateOption(0, "Do not change")).ToArray();
        var networks = new ObservableCollection<ModeRow.Choice<string>>(settings.Modes.Select(mode => mode.Wifi).Concat(settings.WindowsThemeWifiRules.Select(rule => rule.Ssid))
            .Where(name => name.Length > 0).Distinct(StringComparer.OrdinalIgnoreCase).Select(ModeRow.StartsOn).Prepend(new(string.Empty, "Starts with a click")));
        _ = AddWifiNowAsync(networks, readWifi);
        Modes = new ObservableCollection<ModeRow>(settings.Modes.Select(mode => new ModeRow(mode, networks)));
        AddModeCommand = new RelayCommand(() => Modes.Add(new ModeRow(new WorkMode(Enumerable.Range(1, 100).Select(number => $"My mode {number}").First(name => Modes.All(row => row.Name != name))), networks)));
        RemoveModeCommand = new RelayCommand(parameter => Modes.Remove((ModeRow)parameter!));
        Shortcuts = Enum.GetValues<ShortcutAction>().Select(action => new ShortcutRow(action, settings.Shortcuts.FirstOrDefault(shortcut => shortcut.Action == action)?.Keys ?? string.Empty)).ToArray();
        RemoveEfficiencyAppCommand = new RelayCommand(app =>
        {
            if (app is string name && EfficiencyApps.Remove(name))
            {
                _removedEfficiencyApps.Add(name);
                OnPropertyChanged(nameof(EfficiencyAppsText));
            }
        });

        AppRules = new ObservableCollection<AppRuleOption>(settings.AppRules.OrderBy(rule => rule.App).Select(rule => new AppRuleOption(rule.App, string.Join(", ", new[]
        {
            rule.Processors > 0 ? $"{rule.Processors} of {Environment.ProcessorCount} processors" : null,
            rule.Plan is { } plan ? $"{WindowsPowerModeService.ToDisplayName(plan)} while it runs" : null,
            rule.Budget > 0 ? $"{rule.Budget:N0} Wh a day on battery{(rule.SlowsOverBudget ? ", then slower" : "")}" : null,
            rule.IsQuiet ? "no warnings" : null,
            rule.HasNoDimmer ? "no dimmer in front" : null,
            rule.Priority > 0 ? $"priority {MainViewModel.PriorityName(rule.Priority).ToLowerInvariant()}" : null
        }.Where(text => text is not null)))));
        RemoveAppRuleCommand = new RelayCommand(parameter =>
        {
            if (parameter is AppRuleOption rule && AppRules.Remove(rule))
            {
                _removedAppRules.Add(rule.App);
                OnPropertyChanged(nameof(AppRulesText));
            }
        });

        BrowseCommand = new RelayCommand(Browse);
        BrowseHwinfoRecoveryScriptCommand = new RelayCommand(BrowseHwinfoRecoveryScript);
        ClearBiosSetupPasswordCommand = new RelayCommand(ClearBiosSetupPassword);
        SaveCommand = new RelayCommand(Save);
        ExportCommand = new RelayCommand(Export);
        ImportCommand = new RelayCommand(Import);
        TimesOfDay = Enumerable.Range(0, 48).Select(half => half * 30).Append(_dimmerEveningStart).Append(_dimmerEveningEnd).Distinct().Order()
            .Select(minute => new TimeOption(minute, ScreenDimmerService.TimeText(minute))).ToArray();
        EveningMinutes = Minutes([0, 15, 30, 60], _dimmerEveningMinutes, "At once");
        AwayMinutes = Minutes([0, 1, 2, 3, 5, 10], _dimmerAwayMinutes, "Never");
        _asShown = AsText(CollectSettings(settings.EncryptedBiosSetupPassword));

        IReadOnlyList<ModeRow.Choice<int>> ScreenSavings(bool pluggedIn, int chosen)
        {
            if ((settings.HeldScreenSaving.Find(held => held.PluggedIn == pluggedIn)?.Before ?? ScreenPowerSaving.Read(pluggedIn)) is not { } own || ScreenPowerSaving.Highest() is not { } highest)
            {
                return [];
            }

            return Enumerable.Range(0, highest + 1).Append(chosen).Where(level => level >= 0).Distinct().Order().Select(level => new ModeRow.Choice<int>(level, ScreenPowerSaving.NameOf(level, highest)))
                .Prepend(new(-1, $"Do not change ({ScreenPowerSaving.NameOf(own, highest).ToLowerInvariant()})")).ToArray();
        }

        static IReadOnlyList<TimeOption> Minutes(int[] values, int now, string zero) =>
            values.Append(now).Distinct().Order().Select(value => new TimeOption(value, value == 0 ? zero : value == 1 ? "1 minute" : $"{value} minutes")).ToArray();
    }

    public IReadOnlyList<FeatureRow> Features { get; }
    public IEnumerable<FeatureRow> SystemFeatures => Features.Where(row => row.Feature < Feature.StartupCosts);
    public IEnumerable<FeatureRow> WorkFeatures => Features.Where(row => row.Feature is >= Feature.StartupCosts and < Feature.Devices);
    public IEnumerable<FeatureRow> ButtonFeatures => Features.Where(row => row.Feature is Feature.CpuControls or Feature.Devices or Feature.KeepAwake or Feature.Search);
    public IEnumerable<FeatureRow> TrayFeatures => Features.Where(row => row.Feature >= Feature.TrayReadings && row.Feature is not (Feature.KeepAwake or Feature.CpuControls));
    public ICommand ChooseFeaturesCommand { get; }
    // Screen, sleep and lid first, then the CPU.
    public IReadOnlyList<PowerRow> PowerRows { get; }
    public string CpuTestText => _settingsService.Current.CpuTestText;
    public IEnumerable<PowerRow> SleepRows => PowerRows.Where(row => row.Control < PowerControl.CpuPreference);
    public IEnumerable<PowerRow> CpuRows => PowerRows.Where(row => row.Control >= PowerControl.CpuPreference);
    public IReadOnlyList<TimeOption> EveningMinutes { get; }
    public IReadOnlyList<TimeOption> AwayMinutes { get; }
    public IReadOnlyList<ModeRow.Choice<DimmerColors>> EveningColors { get; } = Enum.GetValues<DimmerColors>().Select(colors => new ModeRow.Choice<DimmerColors>(colors, ModeRow.NameOf(colors))).ToArray();

    public event EventHandler? Saved;

    public IEnumerable<AppThemeOption> Themes { get; } =
    [
        new(AppTheme.FollowSystem, "Follow Windows"),
        new(AppTheme.Light, "Light"),
        new(AppTheme.Dark, "Dark")
    ];
    public IEnumerable<DellThermalControlModeOption> DellThermalControlModes { get; } =
    [
        new(DellThermalControlMode.Off, "Off"),
        new(DellThermalControlMode.SyncWithWindowsPowerPlan, "Sync with Windows power plan"),
        new(DellThermalControlMode.Manual, "Separate Dell thermal profile")
    ];

    public IEnumerable<DellThermalProfileOption> DellThermalProfiles { get; } =
    [
        new(DellThermalProfile.Optimized, "Optimized"),
        new(DellThermalProfile.Cool, "Cool"),
        new(DellThermalProfile.Quiet, "Quiet"),
        new(DellThermalProfile.UltraPerformance, "Ultra Performance")
    ];

    public string CctkPath
    {
        get => _cctkPath;
        set => SetProperty(ref _cctkPath, value);
    }

    public bool StartWithWindows
    {
        get => _startWithWindows;
        set => SetProperty(ref _startWithWindows, value);
    }

    public bool StartMinimized
    {
        get => _startMinimized;
        set => SetProperty(ref _startMinimized, value);
    }

    public int SensorSampleIntervalSeconds
    {
        get => _sensorSampleIntervalSeconds;
        set => SetProperty(ref _sensorSampleIntervalSeconds, value);
    }

    public bool EnableHwinfoIntegration
    {
        get => _enableHwinfoIntegration;
        set => SetProperty(ref _enableHwinfoIntegration, value);
    }

    public bool EnableHwinfoAutoRestart
    {
        get => _enableHwinfoAutoRestart;
        set => SetProperty(ref _enableHwinfoAutoRestart, value);
    }

    public bool EnableHwinfoPersonalRecoveryScript
    {
        get => _enableHwinfoPersonalRecoveryScript;
        set => SetProperty(ref _enableHwinfoPersonalRecoveryScript, value);
    }

    public string HwinfoPersonalRecoveryScriptPath
    {
        get => _hwinfoPersonalRecoveryScriptPath;
        set => SetProperty(ref _hwinfoPersonalRecoveryScriptPath, value);
    }

    public bool EnableBuiltInSensors
    {
        get => _enableBuiltInSensors;
        set => SetProperty(ref _enableBuiltInSensors, value);
    }

    public int HealthStart
    {
        get => _healthStart;
        set => SetProperty(ref _healthStart, value);
    }

    public int HealthStop
    {
        get => _healthStop;
        set => SetProperty(ref _healthStop, value);
    }

    public int BalancedStart
    {
        get => _balancedStart;
        set => SetProperty(ref _balancedStart, value);
    }

    public int BalancedStop
    {
        get => _balancedStop;
        set => SetProperty(ref _balancedStop, value);
    }

    public DellThermalControlMode DellThermalControlMode
    {
        get => _dellThermalControlMode;
        set => SetProperty(ref _dellThermalControlMode, value);
    }

    public DellThermalProfile PowerEfficiencyThermalProfile
    {
        get => _powerEfficiencyThermalProfile;
        set => SetProperty(ref _powerEfficiencyThermalProfile, value);
    }

    public DellThermalProfile BalancedThermalProfile
    {
        get => _balancedThermalProfile;
        set => SetProperty(ref _balancedThermalProfile, value);
    }

    public DellThermalProfile PerformanceThermalProfile
    {
        get => _performanceThermalProfile;
        set => SetProperty(ref _performanceThermalProfile, value);
    }

    public bool EnableBackgroundReadings
    {
        get => _enableBackgroundReadings;
        set => SetProperty(ref _enableBackgroundReadings, value);
    }

    public DellThermalProfile ManualPluggedInThermalProfile
    {
        get => _manualPluggedInThermalProfile;
        set => SetProperty(ref _manualPluggedInThermalProfile, value);
    }

    public DellThermalProfile ManualBatteryThermalProfile
    {
        get => _manualBatteryThermalProfile;
        set => SetProperty(ref _manualBatteryThermalProfile, value);
    }

    public bool UseBiosSetupPassword
    {
        get => _useBiosSetupPassword;
        set => SetProperty(ref _useBiosSetupPassword, value);
    }

    public string BiosSetupPassword
    {
        get => _biosSetupPassword;
        set
        {
            if (SetProperty(ref _biosSetupPassword, value))
            {
                OnPropertyChanged(nameof(BiosSetupPasswordStatusText));
            }
        }
    }

    public bool HasSavedBiosSetupPassword
    {
        get => _hasSavedBiosSetupPassword;
        private set
        {
            if (SetProperty(ref _hasSavedBiosSetupPassword, value))
            {
                OnPropertyChanged(nameof(BiosSetupPasswordStatusText));
            }
        }
    }

    public string BiosSetupPasswordStatusText => !string.IsNullOrEmpty(BiosSetupPassword)
        ? "New password will be encrypted and saved."
        : HasSavedBiosSetupPassword
            ? "Saved password is encrypted for this Windows user."
            : "No BIOS setup password saved.";

    public bool ShowBatteryWattsTile
    {
        get => _showBatteryWattsTile;
        set => SetProperty(ref _showBatteryWattsTile, value);
    }

    public bool ShowCpuGpuUsageTile
    {
        get => _showCpuGpuUsageTile;
        set => SetProperty(ref _showCpuGpuUsageTile, value);
    }

    public bool ShowTemperatureLane
    {
        get => _showTemperatureLane;
        set => SetProperty(ref _showTemperatureLane, value);
    }

    public bool ShowGpuLane
    {
        get => _showGpuLane;
        set => SetProperty(ref _showGpuLane, value);
    }

    public bool ShowMemoryCard
    {
        get => _showMemoryCard;
        set => SetProperty(ref _showMemoryCard, value);
    }

    public bool ShowNpuCard
    {
        get => _showNpuCard;
        set => SetProperty(ref _showNpuCard, value);
    }

    public bool ShowDiskCard
    {
        get => _showDiskCard;
        set => SetProperty(ref _showDiskCard, value);
    }

    public bool ShowBrowserSites
    {
        get => _showBrowserSites;
        set => SetProperty(ref _showBrowserSites, value);
    }

    public bool ShowInternetCard
    {
        get => _showInternetCard;
        set => SetProperty(ref _showInternetCard, value);
    }

    public bool ShowNetworkCard
    {
        get => _showNetworkCard;
        set => SetProperty(ref _showNetworkCard, value);
    }

    public bool ShowWattsColumn
    {
        get => _showWattsColumn;
        set => SetProperty(ref _showWattsColumn, value);
    }

    public bool ShowGpuColumn
    {
        get => _showGpuColumn;
        set => SetProperty(ref _showGpuColumn, value);
    }

    public bool ShowMemoryColumn
    {
        get => _showMemoryColumn;
        set => SetProperty(ref _showMemoryColumn, value);
    }

    public bool GroupScripts
    {
        get => _groupScripts;
        set => SetProperty(ref _groupScripts, value);
    }

    public bool ShowTrendColumn
    {
        get => _showTrendColumn;
        set => SetProperty(ref _showTrendColumn, value);
    }

    public bool ShowSmallWindowGraphs
    {
        get => _showSmallWindowGraphs;
        set => SetProperty(ref _showSmallWindowGraphs, value);
    }

    public bool ShowBatteryForecast
    {
        get => _showBatteryForecast;
        set => SetProperty(ref _showBatteryForecast, value);
    }

    public bool ShowGraphMarks
    {
        get => _showGraphMarks;
        set => SetProperty(ref _showGraphMarks, value);
    }

    public bool KeepWindowReady
    {
        get => _keepWindowReady;
        set => SetProperty(ref _keepWindowReady, value);
    }

    public bool SeparateBackground
    {
        get => _separateBackground;
        set => SetProperty(ref _separateBackground, value);
    }

    public bool ShowNetworkColumn
    {
        get => _showNetworkColumn;
        set => SetProperty(ref _showNetworkColumn, value);
    }

    public bool ShowWakesColumn
    {
        get => _showWakesColumn;
        set => SetProperty(ref _showWakesColumn, value);
    }

    public bool ShowDiskColumn
    {
        get => _showDiskColumn;
        set => SetProperty(ref _showDiskColumn, value);
    }

    public bool ShowBatteryUsageSection
    {
        get => _showBatteryUsageSection;
        set => SetProperty(ref _showBatteryUsageSection, value);
    }

    public bool ShowAppsTab
    {
        get => _showAppsTab;
        set => SetProperty(ref _showAppsTab, value);
    }

    public bool ShowSystemTab
    {
        get => _showSystemTab;
        set => SetProperty(ref _showSystemTab, value);
    }

    public bool ShowTopDrain
    {
        get => _showTopDrain;
        set => SetProperty(ref _showTopDrain, value);
    }

    // The network now can be chosen for a mode. Asking Windows for it takes a moment.
    private static async Task AddWifiNowAsync(ObservableCollection<ModeRow.Choice<string>> networks, Func<Task<string>>? readWifi)
    {
        if (readWifi is not null && await readWifi() is { Length: > 0 } wifi && !networks.Any(network => network.Value.Equals(wifi, StringComparison.OrdinalIgnoreCase)))
        {
            networks.Add(ModeRow.StartsOn(wifi));
        }
    }

    public bool ShowModes
    {
        get => _showModes;
        set => SetProperty(ref _showModes, value);
    }

    public ObservableCollection<ModeRow> Modes { get; }
    public ICommand AddModeCommand { get; }
    public ICommand RemoveModeCommand { get; }
    public IReadOnlyList<ShortcutRow> Shortcuts { get; }

    public bool ShowLiveCards
    {
        get => _showLiveCards;
        set => SetProperty(ref _showLiveCards, value);
    }

    public bool ShowLiveGraph
    {
        get => _showLiveGraph;
        set => SetProperty(ref _showLiveGraph, value);
    }

    public bool ShowCpuBoost
    {
        get => _showCpuBoost;
        set => SetProperty(ref _showCpuBoost, value);
    }

    public bool NoCpuBoostOnBattery
    {
        get => _noCpuBoostOnBattery;
        set => SetProperty(ref _noCpuBoostOnBattery, value);
    }

    public bool NoCpuBoostOnCharger
    {
        get => _noCpuBoostOnCharger;
        set => SetProperty(ref _noCpuBoostOnCharger, value);
    }

    public int ScreenSavingOnBattery
    {
        get => _screenSavingOnBattery;
        set => SetProperty(ref _screenSavingOnBattery, value);
    }

    public int ScreenSavingOnCharger
    {
        get => _screenSavingOnCharger;
        set => SetProperty(ref _screenSavingOnCharger, value);
    }

    // Empty without Intel's driver and a screen that can do it.
    public IReadOnlyList<ModeRow.Choice<int>> ScreenSavingsOnBattery { get; }
    public IReadOnlyList<ModeRow.Choice<int>> ScreenSavingsOnCharger { get; }
    public bool HasScreenSavingOnBattery => ScreenSavingsOnBattery.Count > 0;
    public bool HasScreenSavingOnCharger => ScreenSavingsOnCharger.Count > 0;

    public bool ShowSaveBattery
    {
        get => _showSaveBattery;
        set => SetProperty(ref _showSaveBattery, value);
    }

    public bool ShowDellControls
    {
        get => _showDellControls;
        set => SetProperty(ref _showDellControls, value);
    }

    public bool ShowSmallWindowButton
    {
        get => _showSmallWindowButton;
        set => SetProperty(ref _showSmallWindowButton, value);
    }

    public bool ShowWindowBehaviorButton
    {
        get => _showWindowBehaviorButton;
        set => SetProperty(ref _showWindowBehaviorButton, value);
    }

    public bool ShowWifiProfilesButton
    {
        get => _showWifiProfilesButton;
        set => SetProperty(ref _showWifiProfilesButton, value);
    }

    public bool ShowWindowsThemeToggle
    {
        get => _showWindowsThemeToggle;
        set => SetProperty(ref _showWindowsThemeToggle, value);
    }

    public AppTheme Theme
    {
        get => _theme;
        set => SetProperty(ref _theme, value);
    }

    public bool EnableScreenDimmer
    {
        get => _enableScreenDimmer;
        set
        {
            if (SetProperty(ref _enableScreenDimmer, value))
            {
                OnPropertyChanged(nameof(CanExtendBrightnessKeysWithDimmer));
            }
        }
    }

    public int DimmerEveningLevel
    {
        get => _dimmerEveningLevel;
        set => SetProperty(ref _dimmerEveningLevel, value);
    }

    public int DimmerEveningMinutes
    {
        get => _dimmerEveningMinutes;
        set => SetProperty(ref _dimmerEveningMinutes, value);
    }

    public DimmerColors DimmerEveningColors
    {
        get => _dimmerEveningColors;
        set => SetProperty(ref _dimmerEveningColors, value);
    }

    public int DimmerAwayMinutes
    {
        get => _dimmerAwayMinutes;
        set => SetProperty(ref _dimmerAwayMinutes, value);
    }

    public int DimmerEveningEnd
    {
        get => _dimmerEveningEnd;
        set => SetProperty(ref _dimmerEveningEnd, value);
    }

    public int DimmerEveningStart
    {
        get => _dimmerEveningStart;
        set => SetProperty(ref _dimmerEveningStart, value);
    }

    public bool DimmerLowersScreenFirst
    {
        get => _dimmerLowersScreenFirst;
        set => SetProperty(ref _dimmerLowersScreenFirst, value);
    }

    public bool EnableDimmerPerPower
    {
        get => _enableDimmerPerPower;
        set => SetProperty(ref _enableDimmerPerPower, value);
    }

    public bool EnableDimmerSchedule
    {
        get => _enableDimmerSchedule;
        set => SetProperty(ref _enableDimmerSchedule, value);
    }

    public bool ExtendBrightnessKeysWithDimmer
    {
        get => _extendBrightnessKeysWithDimmer;
        set => SetProperty(ref _extendBrightnessKeysWithDimmer, value);
    }

    public bool CanExtendBrightnessKeysWithDimmer => EnableScreenDimmer;

    public int DrainAlertWatts
    {
        get => _drainAlertWatts;
        set => SetProperty(ref _drainAlertWatts, value);
    }

    public int MemoryAlertPercent
    {
        get => _memoryAlertPercent;
        set => SetProperty(ref _memoryAlertPercent, value);
    }

    public int ForgottenAppMinutes
    {
        get => _forgottenAppMinutes;
        set => SetProperty(ref _forgottenAppMinutes, value);
    }

    public int AppDrainAlertPercent
    {
        get => _appDrainAlertPercent;
        set => SetProperty(ref _appDrainAlertPercent, value);
    }

    public bool EnableHeatAlert
    {
        get => _enableHeatAlert;
        set => SetProperty(ref _enableHeatAlert, value);
    }

    public bool EnableChargerAlert
    {
        get => _enableChargerAlert;
        set => SetProperty(ref _enableChargerAlert, value);
    }

    public bool EnableBatterySummary
    {
        get => _enableBatterySummary;
        set => SetProperty(ref _enableBatterySummary, value);
    }

    public bool EnableAppUpdateAlert
    {
        get => _enableAppUpdateAlert;
        set => SetProperty(ref _enableAppUpdateAlert, value);
    }

    public bool EnableDeviceBatteryAlert
    {
        get => _enableDeviceBatteryAlert;
        set => SetProperty(ref _enableDeviceBatteryAlert, value);
    }

    public bool EnableBatteryChangeAlert
    {
        get => _enableBatteryChangeAlert;
        set => SetProperty(ref _enableBatteryChangeAlert, value);
    }

    public bool EnableNightReport
    {
        get => _enableNightReport;
        set => SetProperty(ref _enableNightReport, value);
    }

    public bool EnableMemoryGrowthAlert
    {
        get => _enableMemoryGrowthAlert;
        set => SetProperty(ref _enableMemoryGrowthAlert, value);
    }

    public bool EnableSpaceAlert
    {
        get => _enableSpaceAlert;
        set => SetProperty(ref _enableSpaceAlert, value);
    }

    public bool EnableDriveAlert
    {
        get => _enableDriveAlert;
        set => SetProperty(ref _enableDriveAlert, value);
    }

    public bool EnableSleepDrainAlert
    {
        get => _enableSleepDrainAlert;
        set => SetProperty(ref _enableSleepDrainAlert, value);
    }

    public bool HoldAlertsInFullScreen
    {
        get => _holdAlertsInFullScreen;
        set => SetProperty(ref _holdAlertsInFullScreen, value);
    }

    public bool EnableWeeklyReport
    {
        get => _enableWeeklyReport;
        set => SetProperty(ref _enableWeeklyReport, value);
    }

    public int SaveBatteryBelowPercent
    {
        get => _saveBatteryBelowPercent;
        set => SetProperty(ref _saveBatteryBelowPercent, value);
    }

    public int SaveBatteryBrightness
    {
        get => _saveBatteryBrightness;
        set => SetProperty(ref _saveBatteryBrightness, value);
    }

    public bool SaveBatteryLowersRefreshRate
    {
        get => _saveBatteryLowersRefreshRate;
        set => SetProperty(ref _saveBatteryLowersRefreshRate, value);
    }

    public bool SaveBatterySlowsApps
    {
        get => _saveBatterySlowsApps;
        set => SetProperty(ref _saveBatterySlowsApps, value);
    }

    public bool EnableOpenShortcut
    {
        get => _enableOpenShortcut;
        set => SetProperty(ref _enableOpenShortcut, value);
    }

    public bool EnableUpdateCheck
    {
        get => _enableUpdateCheck;
        set => SetProperty(ref _enableUpdateCheck, value);
    }

    public int SlowBackgroundAppsBelowPercent
    {
        get => _slowBackgroundAppsBelowPercent;
        set => SetProperty(ref _slowBackgroundAppsBelowPercent, value);
    }

    public int BatteryRefreshRate
    {
        get => _batteryRefreshRate;
        set => SetProperty(ref _batteryRefreshRate, value);
    }

    public IReadOnlyList<RefreshRateOption> BatteryRefreshRates { get; }

    // Apps that always run in Efficiency mode on battery. Added from the app list on the usage page, removed there or here.
    public ObservableCollection<string> EfficiencyApps { get; }
    public string EfficiencyAppsText => EfficiencyApps.Count == 0 ? "None yet. Right-click an app on the Apps tab to add it." : string.Empty;
    public ICommand RemoveEfficiencyAppCommand { get; }
    public ObservableCollection<AppRuleOption> AppRules { get; }
    public string AppRulesText => AppRules.Count == 0 ? "None yet. Right-click an app in a list to set its processors, power plan, battery budget, warnings or dimmer." : string.Empty;
    public ICommand RemoveAppRuleCommand { get; }

    public string Status
    {
        get => _status;
        private set => SetProperty(ref _status, value);
    }

    public ICommand BrowseCommand { get; }
    public ICommand BrowseHwinfoRecoveryScriptCommand { get; }
    public ICommand ClearBiosSetupPasswordCommand { get; }
    public ICommand SaveCommand { get; }
    public ICommand ExportCommand { get; }
    public ICommand ImportCommand { get; }
    // Every half hour.
    public IReadOnlyList<TimeOption> TimesOfDay { get; }

    private const string SettingsFilter = "PowerTray settings (*.json)|*.json";

    private void Export()
    {
        var dialog = new Microsoft.Win32.SaveFileDialog { Filter = SettingsFilter, FileName = "PowerTray settings.json", Title = "Save the settings to a file" };
        if (dialog.ShowDialog() != true)
        {
            return;
        }

        try
        {
            _settingsService.Export(dialog.FileName);
            Status = "Saved to the file, without the BIOS password.";
        }
        catch (Exception ex)
        {
            Status = $"Could not write the file: {ex.Message}";
        }
    }

    private void Import()
    {
        var dialog = new Microsoft.Win32.OpenFileDialog { Filter = SettingsFilter, Title = "Load settings from a file", CheckFileExists = true };
        if (dialog.ShowDialog() != true)
        {
            return;
        }

        try
        {
            AppSettings settings = _settingsService.Import(dialog.FileName);
            if (System.Windows.MessageBox.Show("Replace your settings with the ones in this file?\n\nThe BIOS password, the path of cctk.exe and your own recovery script stay as they are.", "PowerTray", System.Windows.MessageBoxButton.OKCancel, System.Windows.MessageBoxImage.Question) != System.Windows.MessageBoxResult.OK)
            {
                return;
            }

            if (System.IO.File.Exists(_settingsService.SettingsPath))
            {
                System.IO.File.Copy(_settingsService.SettingsPath, _settingsService.SettingsPath + ".old", overwrite: true);
            }

            _settingsService.Save(settings);
            _startupService.SetEnabled(settings.StartWithWindows);
        }
        catch (Exception ex)
        {
            Status = $"Could not load the file: {ex.Message}";
            return;
        }

        Saved?.Invoke(this, EventArgs.Empty);
    }

    private void Browse()
    {
        var dialog = new Microsoft.Win32.OpenFileDialog
        {
            Filter = "Dell Command Configure (cctk.exe)|cctk.exe|Executable files (*.exe)|*.exe|All files (*.*)|*.*",
            Title = "Select cctk.exe",
            CheckFileExists = true
        };

        if (dialog.ShowDialog() == true)
        {
            CctkPath = dialog.FileName;
        }
    }

    private void BrowseHwinfoRecoveryScript()
    {
        var dialog = new Microsoft.Win32.OpenFileDialog
        {
            Filter = "Scripts and executables (*.ps1;*.cmd;*.bat;*.exe)|*.ps1;*.cmd;*.bat;*.exe|PowerShell scripts (*.ps1)|*.ps1|Executable files (*.exe)|*.exe|All files (*.*)|*.*",
            Title = "Select personal HWiNFO recovery script",
            CheckFileExists = true
        };

        if (dialog.ShowDialog() == true)
        {
            HwinfoPersonalRecoveryScriptPath = dialog.FileName;
        }
    }

    private void ClearBiosSetupPassword()
    {
        BiosSetupPassword = string.Empty;
        HasSavedBiosSetupPassword = false;
        Status = "Saved BIOS setup password will be removed when you save settings.";
    }

    // What the three buttons on the Features page set. Not the dimmer and the Dell controls: those belong to the PC, not to taste.
    private static readonly string[] Switches =
    [
        nameof(ShowCpuBoost), nameof(ShowSaveBattery), nameof(ShowModes), nameof(ShowCpuGpuUsageTile), nameof(ShowTemperatureLane), nameof(ShowBatteryWattsTile), nameof(ShowMemoryCard), nameof(ShowGpuLane),
        nameof(ShowNpuCard), nameof(ShowDiskCard), nameof(ShowNetworkCard), nameof(ShowInternetCard), nameof(ShowAppsTab), nameof(ShowBatteryUsageSection), nameof(ShowSystemTab), nameof(ShowTopDrain),
        nameof(ShowWattsColumn), nameof(ShowGpuColumn), nameof(ShowMemoryColumn), nameof(ShowDiskColumn), nameof(ShowNetworkColumn), nameof(ShowWakesColumn), nameof(ShowTrendColumn), nameof(ShowBatteryForecast),
        nameof(ShowGraphMarks), nameof(ShowLiveCards), nameof(ShowLiveGraph), nameof(ShowSmallWindowButton), nameof(ShowWindowBehaviorButton), nameof(ShowWindowsThemeToggle), nameof(ShowWifiProfilesButton)
    ];
    private static readonly string[] SimpleSwitches =
    [
        nameof(ShowSaveBattery), nameof(ShowCpuGpuUsageTile), nameof(ShowTemperatureLane), nameof(ShowBatteryWattsTile), nameof(ShowMemoryCard), nameof(ShowAppsTab), nameof(ShowBatteryUsageSection),
        nameof(ShowTopDrain), nameof(ShowWattsColumn), nameof(ShowMemoryColumn), nameof(ShowLiveCards), nameof(ShowLiveGraph)
    ];
    private static readonly Feature[] SimpleFeatures = [Feature.TrayReadings, Feature.TrayCharging, Feature.TrayPowerPlan, Feature.TraySaveBattery, Feature.TrayThermal, Feature.TrayDimmer];

    private void ChooseFeatures(string? choice)
    {
        var usual = new AppSettings();
        foreach (string name in Switches)
        {
            typeof(SettingsViewModel).GetProperty(name)!.SetValue(this, choice switch
            {
                "Simple" => SimpleSwitches.Contains(name),
                "Normal" => typeof(AppSettings).GetProperty(name)!.GetValue(usual),
                _ => true
            });
        }

        foreach (FeatureRow row in Features)
        {
            row.IsOn = choice != "Simple" || SimpleFeatures.Contains(row.Feature);
        }

        Status = $"{choice}: look through the list, then save.";
    }

    private void Save()
    {
        if (!CctkCommand.IsValidCustomRange(HealthStart, HealthStop) || !CctkCommand.IsValidCustomRange(BalancedStart, BalancedStop))
        {
            Status = "Preset ranges: start must be 50-95, stop 55-100, and stop at least 5 above start.";
            return;
        }

        if (DrainAlertWatts is not 0 and (< 3 or > 150))
        {
            Status = "Drain alert must be 0 (off) or 3-150 W.";
            return;
        }

        if (ForgottenAppMinutes is not 0 and (< 10 or > 120))
        {
            Status = "Forgotten app alert must be 0 (off) or 10-120 minutes.";
            return;
        }

        if (MemoryAlertPercent is not 0 and (< 50 or > 99))
        {
            Status = "Memory alert must be 0 (off) or 50-99% in use.";
            return;
        }

        if (AppDrainAlertPercent is < 0 or > 100)
        {
            Status = "App alert must be 0 (off) or 1-100% CPU.";
            return;
        }

        if (SaveBatteryBelowPercent is < 0 or > 100)
        {
            Status = "Save battery must be 0 (off) or 1-100% battery.";
            return;
        }

        if (SaveBatteryBrightness is < 10 or > 100)
        {
            Status = "Save battery: the screen brightness must be 10-100% of the brightness before.";
            return;
        }

        if (SlowBackgroundAppsBelowPercent is < 0 or > 100)
        {
            Status = "Slow background apps must be 0 (off) or 1-100% battery.";
            return;
        }

        if (DimmerEveningLevel is < 5 or > 90)
        {
            Status = "Screen dimmer in the evening must be 5-90%.";
            return;
        }

        if (Modes.Any(row => string.IsNullOrWhiteSpace(row.Name)) || Modes.DistinctBy(row => row.Name.Trim(), StringComparer.CurrentCultureIgnoreCase).Count() < Modes.Count)
        {
            Status = "Every mode needs its own name.";
            return;
        }

        if (Modes.Select(row => row.Keys).Concat(Shortcuts.Select(row => row.Keys)).Append(EnableOpenShortcut ? "Ctrl+Alt+P" : string.Empty).Where(keys => keys.Length > 0).GroupBy(keys => keys).FirstOrDefault(group => group.Count() > 1) is { } twice)
        {
            Status = $"{twice.Key} is used twice.";
            return;
        }

        string encryptedBiosSetupPassword = _settingsService.Current.EncryptedBiosSetupPassword;
        if (!string.IsNullOrEmpty(BiosSetupPassword))
        {
            encryptedBiosSetupPassword = SecretProtectionService.Protect(BiosSetupPassword);
        }
        else if (!HasSavedBiosSetupPassword)
        {
            encryptedBiosSetupPassword = string.Empty;
        }

        AppSettings settings = BuildSettings(encryptedBiosSetupPassword);
        _settingsService.Save(settings);
        _removedEfficiencyApps.Clear();
        _removedAppRules.Clear();
        _asShown = AsText(CollectSettings(encryptedBiosSetupPassword));
        _startupService.SetEnabled(StartWithWindows);
        StartWithWindows = _startupService.IsEnabled();
        BiosSetupPassword = string.Empty;
        HasSavedBiosSetupPassword = !string.IsNullOrWhiteSpace(settings.EncryptedBiosSetupPassword);
        Status = StartWithWindows == settings.StartWithWindows
            ? "Saved."
            : "Saved, but Windows startup registration did not persist.";
        Saved?.Invoke(this, EventArgs.Empty);
    }

    // Only what was changed in this window: the rest may have been changed elsewhere while it was open, for example in the tray menu.
    private AppSettings BuildSettings(string encryptedBiosSetupPassword)
    {
        AppSettings settings = CollectSettings(encryptedBiosSetupPassword);
        Dictionary<string, string> now = AsText(settings);
        foreach (PropertyInfo property in typeof(AppSettings).GetProperties().Where(property => now[property.Name] == _asShown[property.Name]))
        {
            property.SetValue(settings, property.GetValue(_settingsService.Current));
        }

        settings.StartWithWindows = StartWithWindows; // Read from Windows, so the saved value can be an old one.
        return settings;
    }

    private static Dictionary<string, string> AsText(AppSettings settings) =>
        typeof(AppSettings).GetProperties().ToDictionary(property => property.Name, property => JsonSerializer.Serialize(property.GetValue(settings)));

    // Every setting of this window must be listed here, or it is not saved.
    private AppSettings CollectSettings(string encryptedBiosSetupPassword)
    {
        return new AppSettings
        {
            CctkPath = CctkPath,
            StartWithWindows = StartWithWindows,
            StartMinimized = StartMinimized,
            SensorSampleIntervalSeconds = Math.Clamp(SensorSampleIntervalSeconds, 1, 60),
            EnableBackgroundReadings = EnableBackgroundReadings,
            EnableHwinfoIntegration = EnableHwinfoIntegration,
            EnableHwinfoAutoRestart = EnableHwinfoAutoRestart,
            EnableHwinfoPersonalRecoveryScript = EnableHwinfoPersonalRecoveryScript,
            HwinfoPersonalRecoveryScriptPath = HwinfoPersonalRecoveryScriptPath,
            EnableBuiltInSensors = EnableBuiltInSensors,
            HealthStart = HealthStart,
            HealthStop = HealthStop,
            BalancedStart = BalancedStart,
            BalancedStop = BalancedStop,
            DellThermalControlMode = DellThermalControlMode,
            PowerEfficiencyThermalProfile = PowerEfficiencyThermalProfile,
            BalancedThermalProfile = BalancedThermalProfile,
            PerformanceThermalProfile = PerformanceThermalProfile,
            ManualPluggedInThermalProfile = ManualPluggedInThermalProfile,
            ManualBatteryThermalProfile = ManualBatteryThermalProfile,
            UseBiosSetupPassword = UseBiosSetupPassword,
            EncryptedBiosSetupPassword = encryptedBiosSetupPassword,
            ShowBatteryWattsTile = ShowBatteryWattsTile,
            ShowCpuGpuUsageTile = ShowCpuGpuUsageTile,
            ShowTemperatureLane = ShowTemperatureLane,
            ShowGpuLane = ShowGpuLane,
            ShowMemoryCard = ShowMemoryCard,
            ShowNpuCard = ShowNpuCard,
            ShowDiskCard = ShowDiskCard,
            ShowNetworkCard = ShowNetworkCard,
            ShowInternetCard = ShowInternetCard,
            ShowBrowserSites = ShowBrowserSites,
            ShowWattsColumn = ShowWattsColumn,
            ShowGpuColumn = ShowGpuColumn,
            ShowMemoryColumn = ShowMemoryColumn,
            ShowDiskColumn = ShowDiskColumn,
            ShowNetworkColumn = ShowNetworkColumn,
            ShowWakesColumn = ShowWakesColumn,
            GroupScripts = GroupScripts,
            ShowTrendColumn = ShowTrendColumn,
            SeparateBackground = SeparateBackground,
            ShowBatteryUsageSection = ShowBatteryUsageSection,
            Theme = Theme,
            ShowAppsTab = ShowAppsTab,
            ShowSystemTab = ShowSystemTab,
            ShowTopDrain = ShowTopDrain,
            ShowSaveBattery = ShowSaveBattery,
            ShowModes = ShowModes,
            ShowCpuBoost = ShowCpuBoost,
            ShowLiveCards = ShowLiveCards,
            ShowLiveGraph = ShowLiveGraph,
            NoCpuBoostOnBattery = NoCpuBoostOnBattery,
            NoCpuBoostOnCharger = NoCpuBoostOnCharger,
            ScreenSavingOnBattery = ScreenSavingOnBattery,
            ScreenSavingOnCharger = ScreenSavingOnCharger,
            FeaturesOff = Features.Where(row => !row.IsOn).Select(row => row.Feature).ToList(),
            SettingsVersion = _settingsService.Current.SettingsVersion,
            // The ones this PC does not have can come from a file of another one.
            PowerChoices = PowerRows.SelectMany(row => row.Choices()).Concat(_settingsService.Current.PowerChoices.Where(choice => !PowerRows.Any(row => row.Control == choice.Control))).ToList(),
            Modes = Modes.Select(row => row.ToMode()).ToList(),
            Shortcuts = Shortcuts.Where(row => row.Keys.Length > 0).Select(row => new AppShortcut(row.Action, row.Keys)).ToList(),
            ShowDellControls = ShowDellControls,
            ShowWindowBehaviorButton = ShowWindowBehaviorButton,
            ShowSmallWindowButton = ShowSmallWindowButton,
            ShowSmallWindowGraphs = ShowSmallWindowGraphs,
            ShowBatteryForecast = ShowBatteryForecast,
            ShowGraphMarks = ShowGraphMarks,
            KeepWindowReady = KeepWindowReady,
            ShowWifiProfilesButton = ShowWifiProfilesButton,
            ShowWindowsThemeToggle = ShowWindowsThemeToggle,
            EnableScreenDimmer = EnableScreenDimmer,
            ExtendBrightnessKeysWithDimmer = EnableScreenDimmer && ExtendBrightnessKeysWithDimmer,
            EnableDimmerSchedule = EnableDimmerSchedule,
            EnableDimmerPerPower = EnableDimmerPerPower,
            DimmerLowersScreenFirst = DimmerLowersScreenFirst,
            DimmerEveningStart = DimmerEveningStart,
            DimmerEveningEnd = DimmerEveningEnd,
            DimmerEveningLevel = DimmerEveningLevel,
            DimmerEveningMinutes = DimmerEveningMinutes,
            DimmerEveningColors = DimmerEveningColors,
            DimmerAwayMinutes = DimmerAwayMinutes,
            DrainAlertWatts = DrainAlertWatts,
            AppDrainAlertPercent = AppDrainAlertPercent,
            ForgottenAppMinutes = ForgottenAppMinutes,
            MemoryAlertPercent = MemoryAlertPercent,
            EnableChargerAlert = EnableChargerAlert,
            EnableHeatAlert = EnableHeatAlert,
            EnableBatterySummary = EnableBatterySummary,
            EnableBatteryChangeAlert = EnableBatteryChangeAlert,
            EnableAppUpdateAlert = EnableAppUpdateAlert,
            EnableDeviceBatteryAlert = EnableDeviceBatteryAlert,
            EnableSleepDrainAlert = EnableSleepDrainAlert,
            EnableDriveAlert = EnableDriveAlert,
            EnableSpaceAlert = EnableSpaceAlert,
            EnableMemoryGrowthAlert = EnableMemoryGrowthAlert,
            EnableNightReport = EnableNightReport,
            EnableWeeklyReport = EnableWeeklyReport,
            HoldAlertsInFullScreen = HoldAlertsInFullScreen,
            EfficiencyModeAppsOnBattery = _settingsService.Current.EfficiencyModeAppsOnBattery.Except(_removedEfficiencyApps).ToList(),
            AppRules = _settingsService.Current.AppRules.Where(rule => !_removedAppRules.Contains(rule.App)).ToList(),
            SaveBatteryBelowPercent = SaveBatteryBelowPercent,
            SaveBatteryBrightness = SaveBatteryBrightness,
            SaveBatteryLowersRefreshRate = SaveBatteryLowersRefreshRate,
            SaveBatterySlowsApps = SaveBatterySlowsApps,
            EnableOpenShortcut = EnableOpenShortcut,
            EnableUpdateCheck = EnableUpdateCheck,
            SlowBackgroundAppsBelowPercent = SlowBackgroundAppsBelowPercent,
            BatteryRefreshRate = BatteryRefreshRate
        };
    }

    public sealed record DellThermalControlModeOption(DellThermalControlMode Value, string DisplayName)
    {
        public override string ToString() => DisplayName;
    }

    public sealed record DellThermalProfileOption(DellThermalProfile Value, string DisplayName)
    {
        public override string ToString() => DisplayName;
    }

    public sealed record AppRuleOption(string App, string Text);

    public sealed record TimeOption(int Value, string DisplayName)
    {
        public override string ToString() => DisplayName;
    }

    public sealed record RefreshRateOption(int Value, string DisplayName)
    {
        public override string ToString() => DisplayName;
    }

    public sealed record AppThemeOption(AppTheme Value, string DisplayName)
    {
        public override string ToString() => DisplayName;
    }
}

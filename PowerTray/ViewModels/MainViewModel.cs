using System.Collections.ObjectModel;
using System.Diagnostics;
using System.Reflection;
using System.Windows;
using System.Windows.Input;
using System.Windows.Threading;
using Microsoft.Win32;
using PowerTray.Models;
using PowerTray.Services;

namespace PowerTray.ViewModels;

public sealed partial class MainViewModel : ObservableObject
{
    private static readonly TimeSpan ProcessRefreshInterval = TimeSpan.FromSeconds(5);
    private static readonly TimeSpan LiveProcessRefreshInterval = TimeSpan.FromSeconds(2);
    private static readonly TimeSpan DiagnosticProcessRefreshInterval = TimeSpan.FromSeconds(1);
    private static readonly TimeSpan WindowsBatteryUsageRefreshInterval = TimeSpan.FromMinutes(15);
    private static readonly TimeSpan DellThermalStartupRetryDelay = TimeSpan.FromSeconds(10);
    private const int DellThermalStartupRetryAttempts = 6;
    private const double SlowRefreshThresholdMs = 1000;
    private const double SlowUiRefreshThresholdMs = 200;

    private readonly SettingsService _settingsService;
    private readonly CctkService _cctkService;
    private readonly BatteryService _batteryService;
    private readonly SensorService _sensorService;
    private readonly ProcessStatsService _processStatsService;
    private readonly WindowsPowerModeService _windowsPowerModeService;
    private readonly BatteryUsageService _batteryUsageService;
    private readonly IWindowsBatteryUsageService _windowsBatteryUsageService;
    private readonly ScreenDimmerService _screenDimmerService;
    private readonly WindowsThemeAutomationService _windowsThemeAutomationService;
    private readonly DispatcherTimer _timer = new();
    private readonly ClockWatch _clock = new();
    private readonly List<SensorSample> _samples = [];
    private readonly List<BatteryAverageSample> _batteryAverageSamples = [];
    private bool _isRefreshing;
    private bool _started;
    private bool _isSyncingDellThermalForPowerSource;
    private bool _isApplyingWifiProfile;
    private WifiProfileAppliedEventArgs? _pendingWifiProfile;
    private bool _isRefreshingWindowsBatteryUsage;
    private DateTimeOffset _lastProcessRefresh = DateTimeOffset.MinValue;
    private DateTimeOffset _lastBatteryHealthRead = DateTimeOffset.MinValue;
    private DateTimeOffset _lastWindowsBatteryUsageRefresh = DateTimeOffset.MinValue;
    private bool? _lastObservedPowerSourcePluggedIn;
    private DashboardPage _page;
    private bool _isDashboardVisible;
    private bool _isBackgroundRecordingEnabled;
    private bool _deferredGraphRefresh;
    private bool _clearSamplesOnNextDashboardOpen;
    private int _selectedUsageView;
    private TimeSpan? _averageBatteryTimeRemaining;
    private double? _averageBatteryDischargeWatts;

    private BatteryStatus _battery = new();
    private string _dellChargeSetting = "Unknown";
    private string _dellThermalSetting = "Unknown";
    private string _statusMessage = "Ready";
    private string _hwinfoStatus = "Checking sensors...";
    private double _cpuUsagePercent;
    private double _processesCpuPercent;
    private double? _gpuUsagePercent;
    private double? _cpuTemperatureCelsius;
    private double? _cpuPackagePowerWatts;
    private double? _batteryPowerWatts;
    private SystemMemoryInfo _memory = new();
    private IReadOnlyList<double?> _batteryWattsGraphValues = [];
    private IReadOnlyList<double?> _batteryDrainGraphValues = [];
    private IReadOnlyList<UsagePeakInfo> _batteryDrainPeaks = [];
    private string _windowsBatteryUsageStatusText = "Windows battery usage not loaded yet.";
    private string _windowsBatteryUsageAuditText = string.Empty;
    private WindowsPowerMode? _currentWindowsPowerMode;

    public MainViewModel(SettingsService settingsService, CctkService cctkService, BatteryService batteryService, SensorService sensorService, ProcessStatsService processStatsService, WindowsPowerModeService windowsPowerModeService, BatteryUsageService batteryUsageService, IWindowsBatteryUsageService windowsBatteryUsageService, ScreenDimmerService screenDimmerService, WindowsThemeAutomationService windowsThemeAutomationService)
    {
        _settingsService = settingsService;
        _cctkService = cctkService;
        _batteryService = batteryService;
        _sensorService = sensorService;
        _processStatsService = processStatsService;
        _windowsPowerModeService = windowsPowerModeService;
        _batteryUsageService = batteryUsageService;
        _windowsBatteryUsageService = windowsBatteryUsageService;
        _screenDimmerService = screenDimmerService;
        _windowsThemeAutomationService = windowsThemeAutomationService;
        _appPowerPlan = new AppPowerPlan(settingsService, ReadWindowsPowerMode, SetPlanAsync);
        _cpuBoost = new HeldSetting(BoostSetting.Read, BoostSetting.Write, BoostSetting.Plans, () => settingsService.Current.HeldCpuBoost, () => settingsService.Save(settingsService.Current));
        _screenSaving = new HeldSetting((pluggedIn, _) => ScreenPowerSaving.Read(pluggedIn), (pluggedIn, _, level) => ScreenPowerSaving.Set(pluggedIn, level), _ => [Guid.Empty], () => settingsService.Current.HeldScreenSaving, () => settingsService.Save(settingsService.Current));
        _powerControls = PowerControlInfo.All.SelectMany(info => info.Settings.Select(id => (info.Control, HoldInPlan(info.Setting(id), id)))).ToArray();
        _readPluggedIn = () => _batteryService.GetStatus(cachedBatteryHealth: Battery.BatteryHealth, includeTelemetry: false).IsPluggedIn; // Battery can be a few seconds old.
        _isBackgroundRecordingEnabled = settingsService.Current.EnableBackgroundReadings;
        _screenDimmerService.StateChanged += (_, _) => NotifyScreenDimmerChanged();
        _setBrightness = percent =>
        {
            _screenDimmerService.AcceptBrightness(percent);
            ScreenBrightness.Set(percent);
        };
        _windowsThemeAutomationService.StateChanged += (_, _) => NotifyWindowsThemeToggleChanged();
        _windowsThemeAutomationService.WifiProfileApplied += WindowsThemeAutomationService_WifiProfileApplied;
        _windowsThemeAutomationService.WifiChanged += OnWifiChanged;

        TopCpuProcesses = new ObservableCollection<ProcessUsageInfo>();
        TopGpuProcesses = new ObservableCollection<ProcessUsageInfo>();
        EnergyImpactProcesses = new ObservableCollection<ProcessUsageInfo>();
        BatteryDrainEvents = new ObservableCollection<BatteryDrainEventInfo>();
        WindowsBatteryUsageProcesses = new ObservableCollection<WindowsBatteryUsageInfo>();

        if (!string.IsNullOrWhiteSpace(_settingsService.Current.LastDellThermalSetting))
        {
            _dellThermalSetting = _settingsService.Current.LastDellThermalSetting;
        }

        RefreshDellChargeCommand = new RelayCommand(async () => await RefreshDellChargeAsync());
        ApplyBatteryPresetCommand = new RelayCommand(async parameter => await ApplyBatteryPresetAsync(parameter));
        ChargeToFullOnceCommand = new RelayCommand(async () => await ChargeToFullOnceAsync());
        ApplyWindowsPowerModeCommand = new RelayCommand(async parameter => await ApplyWindowsPowerModeAsync(parameter));
        ApplyDellThermalProfileCommand = new RelayCommand(async parameter => await ApplyDellThermalProfileAsync(parameter));
        OpenSettingsCommand = new RelayCommand(() => OpenSettingsRequested?.Invoke(this, string.Empty));
        OpenWindowsThemeSettingsCommand = new RelayCommand(() => OpenWindowsThemeSettingsRequested?.Invoke(this, EventArgs.Empty));
        ToggleWindowsThemeCommand = new RelayCommand(async () => await ToggleWindowsThemeAsync());
        ToggleBackgroundRecordingCommand = new RelayCommand(ToggleBackgroundRecording);
        SetDashboardWindowBehaviorCommand = new RelayCommand(SetDashboardWindowBehavior);
        ShowLiveCommand = new RelayCommand(() => ShowPage(DashboardPage.Live));
        ShowBatteryWattsDetailsCommand = new RelayCommand(() => ShowPage(DashboardPage.Watts));
        ShowUsageDetailsCommand = new RelayCommand(() => ShowPage(DashboardPage.Apps));
        ShowHistoryCommand = new RelayCommand(() => ShowPage(DashboardPage.History));

        if (_settingsService.Current.DashboardView is { } view)
        {
            RestoreView(view);
        }

        Dimmer = new DimmerViewModel(screenDimmerService);
        ConfigureTimer();
    }

    // With what to look for in them, or nothing.
    public event EventHandler<string>? OpenSettingsRequested;
    public event EventHandler? OpenWindowsThemeSettingsRequested;

    public bool IsLivePageVisible => _page == DashboardPage.Live;
    public bool IsLiveTabSelected => _page is DashboardPage.Live or DashboardPage.Watts;
    public bool IsUsageDetailsVisible => _page == DashboardPage.Apps;
    public bool IsBatteryWattsDetailsVisible => _page == DashboardPage.Watts;
    public bool IsBatteryUsageDetailsVisible => _page == DashboardPage.History;
    public DimmerViewModel Dimmer { get; }

    // One change for the window, so its height never jumps by way of another page.
    private void ShowPage(DashboardPage page)
    {
        if (_page == page)
        {
            return;
        }

        _page = page;
        ConfigureTimer();
        OnPropertyChanged(nameof(IsLivePageVisible));
        OnPropertyChanged(nameof(IsLiveTabSelected));
        OnPropertyChanged(nameof(IsUsageDetailsVisible));
        OnPropertyChanged(nameof(IsBatteryWattsDetailsVisible));
        OnPropertyChanged(nameof(IsBatteryUsageDetailsVisible));
        OnPropertyChanged(nameof(IsSystemPageVisible));
        NotifyBatteryWattsDetailMetricsChanged();
        if (!IsDashboardVisible)
        {
            return;
        }

        switch (page)
        {
            case DashboardPage.Live:
                RefreshLive();
                RefreshProcesses();
                break;
            case DashboardPage.History:
                _ = RefreshKeepsAwakeAsync();
                _historyListOf = null;
                _ = RefreshHistoryAsync();
                break;
            case DashboardPage.System:
                NotifySystemChanged();
                _ = RefreshSystemAsync();
                break;
            default:
                RefreshGraphBindingsFromSamples();
                RefreshUsagePeriod();
                _ = RefreshAsync();
                RefreshUsageViewIfShown();
                break;
        }
    }

    // The list on the Apps tab: 0 apps, 1 what to do, 2 Windows data, 3 live score, 4 measured.
    public int SelectedUsageView
    {
        get => _selectedUsageView;
        set
        {
            if (value >= 0 && SetProperty(ref _selectedUsageView, value))
            {
                OnPropertyChanged(nameof(IsAppsView));
                OnPropertyChanged(nameof(IsTipsView));
                OnPropertyChanged(nameof(IsWindowsView));
                OnPropertyChanged(nameof(IsLiveView));
                OnPropertyChanged(nameof(IsMeasuredView));
                OnPropertyChanged(nameof(IsAppDetailsVisible));
                OnPropertyChanged(nameof(IsUsageListVisible));
                OnPropertyChanged(nameof(IsUsageTableVisible));
                RefreshUsageViewIfShown();
            }
        }
    }

    public bool IsAppsView => SelectedUsageView == 0;
    public bool IsTipsView => SelectedUsageView == TipsView;
    public bool IsWindowsView => SelectedUsageView == 2;
    public bool IsLiveView => SelectedUsageView == 3;
    public bool IsMeasuredView => SelectedUsageView == 4;
    private const int TipsView = 1;

    private void RefreshUsageViewIfShown()
    {
        if (IsDashboardVisible && IsUsageDetailsVisible && IsWindowsView)
        {
            _ = RefreshWindowsBatteryUsageAsync(force: false);
        }
        else if (IsDashboardVisible && IsUsageDetailsVisible && IsTipsView)
        {
            _ = RefreshTipsAsync();
        }
    }

    public bool IsDashboardVisible
    {
        get => _isDashboardVisible;
        set
        {
            if (!SetProperty(ref _isDashboardVisible, value))
            {
                return;
            }

            ConfigureTimer();
            OnPropertyChanged(nameof(IsMonitoringPaused));
            if (!value)
            {
                if (!IsBackgroundRecordingEnabled)
                {
                    _clearSamplesOnNextDashboardOpen = true;
                }

                return;
            }

            if (_clearSamplesOnNextDashboardOpen)
            {
                ClearSampleHistory();
            }
            else
            {
                RefreshGraphBindingsFromSamples();
            }

            _historyDate = DateTime.Today;
            _historySelection = null;
            _ = RefreshHistoryAsync();
            RefreshProcesses();
            RefreshSinceUnplugged(DateTimeOffset.Now);
            RefreshUsagePeriod();
            _ = RefreshAsync();
        }
    }

    public bool IsBackgroundRecordingEnabled
    {
        get => _isBackgroundRecordingEnabled;
        private set
        {
            if (!SetProperty(ref _isBackgroundRecordingEnabled, value))
            {
                return;
            }

            ConfigureTimer();
            OnPropertyChanged(nameof(IsMonitoringPaused));
            OnPropertyChanged(nameof(BackgroundRecordingStatusText));

            if (value)
            {
                _ = RefreshAsync();
            }
            else if (!IsDashboardVisible)
            {
                _clearSamplesOnNextDashboardOpen = true;
            }
        }
    }

    public BatteryStatus Battery
    {
        get => _battery;
        private set
        {
            bool chargerChanged = _battery.IsPluggedIn != value.IsPluggedIn;
            if (SetProperty(ref _battery, value))
            {
                if (chargerChanged)
                {
                    ConfigureTimer();
                    RefreshLive();
                    NotifyCpuBoostChanged();
                }

                OnPropertyChanged(nameof(BatteryPercentText));
                OnPropertyChanged(nameof(BatteryLevelPercent));
                OnPropertyChanged(nameof(BatteryTimeText));
                OnPropertyChanged(nameof(IsSaveBatteryVisible));
                NotifyTopCardsChanged();
                OnPropertyChanged(nameof(BatteryCycleText));
                OnPropertyChanged(nameof(BatteryDrainSummaryTopText));
                OnPropertyChanged(nameof(BatteryDrainSummaryBottomText));
                OnPropertyChanged(nameof(BatteryHealthSummaryText));
                OnPropertyChanged(nameof(BatteryHealthToolTip));
                OnPropertyChanged(nameof(BatteryHealthHistoryPoints));
                OnPropertyChanged(nameof(BatteryHealthTrendText));
                OnPropertyChanged(nameof(HistorySummary));
                OnPropertyChanged(nameof(PowerModeTargetText));
                OnPropertyChanged(nameof(PowerModeButtonToolTip));
                OnPropertyChanged(nameof(FooterStatusText));
                NotifyBatteryWattsDetailMetricsChanged();
            }
        }
    }

    public string StatusMessage
    {
        get => _statusMessage;
        private set => SetProperty(ref _statusMessage, value);
    }

    public string HwinfoStatus
    {
        get => _hwinfoStatus;
        private set
        {
            if (SetProperty(ref _hwinfoStatus, value))
            {
                OnPropertyChanged(nameof(HwinfoChipText));
                OnPropertyChanged(nameof(FooterStatusText));
            }
        }
    }

    public double CpuUsagePercent
    {
        get => _cpuUsagePercent;
        private set
        {
            if (SetProperty(ref _cpuUsagePercent, value))
            {
            }
        }
    }

    public double? GpuUsagePercent
    {
        get => _gpuUsagePercent;
        private set
        {
            if (SetProperty(ref _gpuUsagePercent, value))
            {
                OnPropertyChanged(nameof(GpuUsageText));
            }
        }
    }

    public double? CpuTemperatureCelsius
    {
        get => _cpuTemperatureCelsius;
        private set
        {
            if (SetProperty(ref _cpuTemperatureCelsius, value))
            {
            }
        }
    }

    public double? CpuPackagePowerWatts
    {
        get => _cpuPackagePowerWatts;
        private set
        {
            if (SetProperty(ref _cpuPackagePowerWatts, value))
            {
            }
        }
    }

    public double? BatteryPowerWatts
    {
        get => _batteryPowerWatts;
        private set
        {
            if (SetProperty(ref _batteryPowerWatts, value))
            {
                NotifyTopCardsChanged();
                OnPropertyChanged(nameof(BatteryDrainSummaryTopText));
                OnPropertyChanged(nameof(BatteryDrainSummaryBottomText));
                OnPropertyChanged(nameof(BatteryTimeText));
            }
        }
    }

    public SystemMemoryInfo Memory
    {
        get => _memory;
        private set
        {
            if (SetProperty(ref _memory, value))
            {
                OnPropertyChanged(nameof(MemoryText));
            }
        }
    }

    public IReadOnlyList<double?> BatteryWattsGraphValues
    {
        get => _batteryWattsGraphValues;
        private set => SetProperty(ref _batteryWattsGraphValues, value);
    }

    public IReadOnlyList<double?> BatteryDrainGraphValues
    {
        get => _batteryDrainGraphValues;
        private set => SetProperty(ref _batteryDrainGraphValues, value);
    }

    public IReadOnlyList<UsagePeakInfo> BatteryDrainPeaks
    {
        get => _batteryDrainPeaks;
        private set => SetProperty(ref _batteryDrainPeaks, value);
    }

    public string WindowsBatteryUsageStatusText
    {
        get => _windowsBatteryUsageStatusText;
        private set => SetProperty(ref _windowsBatteryUsageStatusText, value);
    }

    public string WindowsBatteryUsageAuditText
    {
        get => _windowsBatteryUsageAuditText;
        private set => SetProperty(ref _windowsBatteryUsageAuditText, value);
    }

    public WindowsPowerMode? CurrentWindowsPowerMode
    {
        get => _currentWindowsPowerMode;
        private set
        {
            bool isKnown = _currentWindowsPowerMode is not null;
            if (SetProperty(ref _currentWindowsPowerMode, value))
            {
                if (isKnown && value is { } mode) // The first reading after the start is no change.
                {
                    MarkOnGraphs($"Power plan: {WindowsPowerModeService.ToDisplayName(mode)}");
                }

                OnPropertyChanged(nameof(PowerModeText));
                OnPropertyChanged(nameof(PowerModeButtonToolTip));
                OnPropertyChanged(nameof(PowerEfficiencyMenuText));
                OnPropertyChanged(nameof(BalancedPowerModeMenuText));
                OnPropertyChanged(nameof(PerformancePowerModeMenuText));
                OnPropertyChanged(nameof(FooterStatusText));
            }
        }
    }

    public ObservableCollection<ProcessUsageInfo> TopCpuProcesses { get; }
    public ObservableCollection<ProcessUsageInfo> TopGpuProcesses { get; }
    public ObservableCollection<ProcessUsageInfo> EnergyImpactProcesses { get; }
    public ObservableCollection<BatteryDrainEventInfo> BatteryDrainEvents { get; }
    public ObservableCollection<WindowsBatteryUsageInfo> WindowsBatteryUsageProcesses { get; }

    public ICommand RefreshDellChargeCommand { get; }
    public ICommand ApplyBatteryPresetCommand { get; }
    public ICommand ChargeToFullOnceCommand { get; }
    public ICommand ApplyWindowsPowerModeCommand { get; }
    public ICommand ApplyDellThermalProfileCommand { get; }
    public ICommand OpenSettingsCommand { get; }
    public ICommand OpenWindowsThemeSettingsCommand { get; }
    public ICommand ToggleWindowsThemeCommand { get; }
    public ICommand ToggleBackgroundRecordingCommand { get; }
    public ICommand SetDashboardWindowBehaviorCommand { get; }
    public ICommand ShowUsageDetailsCommand { get; }
    public ICommand ShowBatteryWattsDetailsCommand { get; }
    public ICommand ShowLiveCommand { get; }
    public ICommand ShowHistoryCommand { get; }


    public string BatteryPercentText => Battery.Percentage > 0 ? $"{Battery.Percentage}%" : "--%";
    public double BatteryLevelPercent => Math.Clamp(Battery.Percentage, 0, 100);
    public string ModeChipText => FriendlyChargeMode.Replace("Mode: ", string.Empty);
    public string HwinfoChipText
    {
        get
        {
            if (HwinfoStatus.Contains(BuiltInSensorProvider.StatusName, StringComparison.OrdinalIgnoreCase))
            {
                return HwinfoStatus.Contains("partial", StringComparison.OrdinalIgnoreCase) ? "Sensors: no CPU temperature" : "Sensors OK";
            }

            if (HwinfoStatus.Contains("Windows fallback", StringComparison.OrdinalIgnoreCase))
            {
                return "Windows fallback";
            }

            if (HwinfoStatus.Contains("shared memory", StringComparison.OrdinalIgnoreCase))
            {
                return "HWiNFO no shared memory";
            }

            return HwinfoStatus.Contains("detected", StringComparison.OrdinalIgnoreCase) ? "HWiNFO OK" : "HWiNFO unavailable";
        }
    }
    public string AdminChipText => IsAdministrator ? "Admin" : "User";
    public string AppVersionText => $"v{GetAppVersion()}";
    public DashboardWindowBehavior DashboardWindowBehavior => _settingsService.Current.DashboardWindowBehavior;
    public bool ShouldAutoHideDashboard => DashboardWindowBehavior == DashboardWindowBehavior.AutoHide;
    // Only a window that stays is worth a place among the others.
    public bool IsDashboardInTaskbar => !ShouldAutoHideDashboard;
    public bool IsDashboardTopmost => DashboardWindowBehavior == DashboardWindowBehavior.StayOnTop;
    public bool IsDashboardAutoHideSelected => DashboardWindowBehavior == DashboardWindowBehavior.AutoHide;
    public bool IsDashboardManualCloseSelected => DashboardWindowBehavior == DashboardWindowBehavior.ManualClose;
    public bool IsDashboardStayOnTopSelected => DashboardWindowBehavior == DashboardWindowBehavior.StayOnTop;
    public string DashboardBehaviorButtonToolTip => DashboardWindowBehavior switch
    {
        DashboardWindowBehavior.AutoHide => "Window behavior: auto hide",
        DashboardWindowBehavior.ManualClose => "Window behavior: close manually",
        DashboardWindowBehavior.StayOnTop => "Window behavior: stay on top",
        _ => "Window behavior"
    };
    // A charge to full that is under way has to go back to the limit, also with the tile turned off.
    public bool IsDellChargeModeAvailable => _cctkService.IsConfigured && (_settingsService.Current.ShowDellControls || IsChargeTopUpActive || IsFullBySet);
    public bool IsDellThermalControlVisible => IsDellChargeModeAvailable && _settingsService.Current.DellThermalControlMode != DellThermalControlMode.Off;
    // In a narrow window the slider of the dimmer needs its place; the tray menu still has it.
    public bool HasRoomForThermal => IsDellThermalControlVisible && (IsDashboardWide || !IsScreenDimmerEnabled);
    public bool IsDellThermalManualVisible => IsDellChargeModeAvailable && _settingsService.Current.DellThermalControlMode == DellThermalControlMode.Manual;
    public bool IsDellThermalSyncVisible => IsDellChargeModeAvailable && _settingsService.Current.DellThermalControlMode == DellThermalControlMode.SyncWithWindowsPowerPlan;
    public bool ShowHistoryTab => _settingsService.Current.ShowBatteryUsageSection;
    public bool ShowAppsTab => _settingsService.Current.ShowAppsTab;
    public bool ShowWindowBehaviorButton => _settingsService.Current.ShowWindowBehaviorButton;
    public bool ShowWifiProfilesButton => _settingsService.Current.ShowWifiProfilesButton;
    public bool ShowWindowsThemeToggle => _settingsService.Current.ShowWindowsThemeToggle;
    public bool AreWifiProfilesOn => _settingsService.Current.WindowsThemeAutomationMode == WindowsThemeAutomationMode.WifiNetwork;
    public bool IsScreenDimmerEnabled => _settingsService.Current.EnableScreenDimmer;
    public bool IsDellRowVisible => IsDellChargeModeAvailable && _settingsService.Current.ShowDellControls;
    public string WindowsThemeToggleToolTip => WindowsThemeService.IsLightMode() ? "Switch Windows to dark mode" : "Switch Windows to light mode";
    public string CctkStatusText => _cctkService.IsConfigured ? "OK" : "missing";
    public string SampleIntervalText => $"Sample {_settingsService.Current.SensorSampleIntervalSeconds}s";
    public string PowerModeText => CurrentWindowsPowerMode is { } mode
        ? WindowsPowerModeService.ToDisplayName(mode)
        : "Unavailable";
    public string PowerModeTargetText => Battery.IsPluggedIn ? "plugged in" : "on battery";
    public string PowerModeButtonToolTip => $"Windows power mode for {PowerModeTargetText}: {PowerModeText}" +
        (_appPowerPlan.Current is { } plan ? $"{Environment.NewLine}{WindowsPowerModeService.ToDisplayName(plan.Plan)} while {plan.App} runs, then {WindowsPowerModeService.ToDisplayName(plan.Before)} again" : "");
    public string PowerEfficiencyMenuText => FormatPowerModeMenuText(WindowsPowerMode.BestPowerEfficiency);
    public string BalancedPowerModeMenuText => FormatPowerModeMenuText(WindowsPowerMode.Balanced);
    public string PerformancePowerModeMenuText => FormatPowerModeMenuText(WindowsPowerMode.BestPerformance);
    public string HealthBatteryPresetMenuText => $"Battery Health: Custom {_settingsService.Current.HealthStart}-{_settingsService.Current.HealthStop}";
    public string BalancedBatteryPresetMenuText => $"Balanced: Custom {_settingsService.Current.BalancedStart}-{_settingsService.Current.BalancedStop}";
    public string DellThermalProfileText => DellThermalRules.FormatReadback(DellThermalSetting);
    public string OptimizedThermalProfileMenuText => FormatDellThermalProfileMenuText(DellThermalProfile.Optimized);
    public string CoolThermalProfileMenuText => FormatDellThermalProfileMenuText(DellThermalProfile.Cool);
    public string QuietThermalProfileMenuText => FormatDellThermalProfileMenuText(DellThermalProfile.Quiet);
    public string UltraPerformanceThermalProfileMenuText => FormatDellThermalProfileMenuText(DellThermalProfile.UltraPerformance);
    public string DellThermalButtonToolTip => IsDellThermalSyncVisible ? $"{DellThermalSetting}{Environment.NewLine}Follows the power plan" : DellThermalSetting;
    // For error reports: what works on this PC.
    public string AboutToolTip => $"PowerTray {AppVersionText}{Environment.NewLine}{FooterStatusText}";
    public string FooterStatusText => $"{AdminChipText} | {HwinfoChipText} | {SampleIntervalText} | Window 10 min | power: {PowerModeText} | cctk: {CctkStatusText}";
    public string FriendlyChargeMode => FormatFriendlyChargeMode(DellChargeSetting);
    public string TopAppUsageEmptyText => EnergyImpactProcesses.Count == 0 ? "No resource impact data yet" : string.Empty;
    public string WindowsBatteryUsageEmptyText => WindowsBatteryUsageProcesses.Count == 0 ? WindowsBatteryUsageStatusText : string.Empty;
    public string BatteryWattsNowDetailText => BatteryPowerWatts is { } value ? $"{value:N1} W" : "--";
    public string BatteryWattsAverageDetailText => FormatAverageWatts(AverageOverTime(BatteryWattsGraphValues, _sampleSeconds));
    public string BatteryWattsMinDrainDetailText => FormatMinDrainWatts(BatteryWattsGraphValues);
    public string BatteryWattsMaxChargeDetailText => FormatMaxChargeWatts(BatteryWattsGraphValues);
    public string BatteryWattsRateDetailText => CalculateBatteryPercentRateText(Battery, _averageBatteryDischargeWatts);
    public string BatteryDrainAverageDetailText => FormatAverageWatts(AverageOverTime(BatteryWattsGraphValues, _sampleSeconds, watts => watts < -0.1));
    public string BatteryDrainTimeAbove12Text => FormatTimeAboveDrainWatts(BatteryWattsGraphValues, _sampleSeconds, 12);
    public string BatteryDrainSamplesDetailText => FormatSampleCount(BatteryWattsGraphValues);
    public string BatteryDrainEventsEmptyText => BatteryDrainEvents.Count == 0 ? "Collecting battery drain events..." : string.Empty;

    public string BatteryTimeText
    {
        get
        {
            if (Battery.IsPluggedIn)
            {
                return BatteryPowerWatts switch
                {
                    > 0.5 => "Charging",
                    _ => "Plugged in"
                };
            }

            TimeSpan? remaining = _averageBatteryTimeRemaining ?? Battery.EstimatedTimeRemaining;
            return remaining is { } value
                ? $"{value.Hours + value.Days * 24}h {value.Minutes}m remaining"
                : "Time remaining unavailable";
        }
    }

    public string BatteryDrainSummaryTopText
    {
        get
        {
            string current = BatteryPowerWatts is { } watts ? $"{watts:N1} W" : "-- W";
            string average = _averageBatteryDischargeWatts is { } avg ? $"-{avg:N1} W" : "-- W";
            return $"Cur: {current} | 10m Avg: {average}";
        }
    }

    public string BatteryDrainSummaryBottomText =>
        $"Rate: {CalculateBatteryPercentRateText(Battery, _averageBatteryDischargeWatts)}";


    public string BatteryCycleText => Battery.BatteryHealth.CycleCount is { } cycles
        ? $"Cycles {cycles:N0}"
        : "Cycles unavailable";

    public string BatteryHealthSummaryText
    {
        get
        {
            if (Battery.BatteryHealth.HealthPercent is { } health && Battery.BatteryHealth.CycleCount is { } cycles)
            {
                return $"Health {health:N0}% · {cycles:N0} cycles";
            }

            if (Battery.BatteryHealth.HealthPercent is { } healthOnly)
            {
                return $"Health {healthOnly:N0}%";
            }

            return Battery.BatteryHealth.CycleCount is { } cyclesOnly
                ? $"{cyclesOnly:N0} cycles"
                : "Health unavailable";
        }
    }


    public string BatteryHealthToolTip =>
        $"{Battery.BatteryHealth.Source}\nFull charge: {FormatCapacity(Battery.BatteryHealth.FullChargeCapacityMilliWattHours)}\nDesign: {FormatCapacity(Battery.BatteryHealth.DesignCapacityMilliWattHours)}\n{BatteryCycleText}";

    public IReadOnlyList<BatteryHealthPoint> BatteryHealthHistoryPoints => _batteryHealthHistory.Points;
    public string BatteryHealthTrendText => _batteryHealthHistory.TrendText;

    public string GpuUsageText => GpuUsagePercent is { } value ? $"{value:N0}%" : "--%";
    public string BackgroundRecordingStatusText => IsBackgroundRecordingEnabled ? "Background readings on" : "Background readings off";
    public bool IsMonitoringPaused => !IsDashboardVisible && !IsBackgroundRecordingEnabled && !KeepsReading;
    public string MemoryText => $"{Memory.UsedText} / {Memory.TotalText} ({Memory.UsedPercent:N0}%)";
    public bool IsAdministrator => CctkService.IsAdministrator();

    public void Start(bool allowStartupElevation)
    {
        if (_started)
        {
            return;
        }

        PutAppPlanBack(); // Only left over after a crash, like the next one.
        if (CrashRestart.PutBack() is > 0 and var processes)
        {
            LogService.Info($"PowerTray did not end normally the last time. {processes} processes have their own priority and processors again.");
        }

        _started = true;
        ApplyFeatures();
        SystemEvents.PowerModeChanged += OnPowerModeChanged;
        SystemEvents.SessionSwitch += OnSessionSwitch;
        ScreenBrightness.TurnedOn += OnScreenTurnedOn;
        ScreenBrightness.Changed += OnBrightnessChanged;
        _foreground = new ForegroundWatch();
        _foreground.Changed += OnForegroundChanged;
        PauseDimmerForApp();
        _ = RestoreBrightnessAfterLessonAsync();
        _ = PutBrightnessBackAsync();
        _ = KeepDevicesOffAsync();
        RefreshPowerControls();
        if (IsDellChargeModeAvailable)
        {
            _ = RefreshDellChargeAsync(allowElevation: allowStartupElevation);
            _ = RefreshDellThermalAsync(retryOnFailure: true, allowElevation: allowStartupElevation, useCachedOnFailure: !allowStartupElevation);
        }

        if (IsChargeTopUpActive || IsFullBySet)
        {
            StartChargeTopUpWatch();
        }

        _ = RefreshAsync();
        ConfigureTimer();
    }

    public void Stop()
    {
        EndLesson(message: null);
        _cpuWork.Dispose();
        _started = false;
        SystemEvents.PowerModeChanged -= OnPowerModeChanged;
        SystemEvents.SessionSwitch -= OnSessionSwitch;
        ScreenBrightness.TurnedOn -= OnScreenTurnedOn;
        ScreenBrightness.Changed -= OnBrightnessChanged;
        _foreground?.Dispose();
        _applyRefreshRate(true, 0, false);
        PutPowerSettingsBack();
        _chargeTopUpTimer.Stop();
        _keepAwake.Dispose();
        _awakeTimer.Stop();
        _keptAwake.Dispose();
        _awakeUntilDone.Dispose();
        ConfigureTimer();
        _batteryUsageService.Flush();
        _processStatsService.Flush();
        _efficiencyMode.RestoreAll();
        _appPriorities.RestoreAll();
        _processorLimits.RestoreAll();
        RememberChanges();
        PutAppPlanBack();
        _pausedApps.Dispose();
    }

    // The slowed ones first: what they had before that can be a priority the user chose, and that goes back too.
    private void RememberChanges() => CrashRestart.Remember(_efficiencyMode.Changes.Concat(_appPriorities.Changes).Concat(_processorLimits.Changes));

    public void TellRestarted() => Warn("PowerTray was restarted", "It stopped by itself, and Windows started it again. What it had changed is back to normal, and your rules work again. The reason is in the log file.");

    private void OnSessionSwitch(object sender, SessionSwitchEventArgs e)
    {
        if (e.Reason is SessionSwitchReason.SessionLock or SessionSwitchReason.SessionUnlock)
        {
            _processStatsService.IsLocked = e.Reason == SessionSwitchReason.SessionLock;
        }
    }

    private void OnPowerModeChanged(object sender, PowerModeChangedEventArgs e)
    {
        if (e.Mode == PowerModes.Suspend)
        {
            // History is saved every few minutes; a laptop that dies asleep would lose the rest.
            _batteryUsageService.Flush();
            _processStatsService.Flush();
            return;
        }

        if (e.Mode is not (PowerModes.StatusChange or PowerModes.Resume))
        {
            return;
        }

        _timer.Dispatcher.BeginInvoke(() =>
        {
            if (!_started)
            {
                return;
            }

            RefreshPowerControls();
        });
    }

    private void RefreshPowerControls()
    {
        // Charger notifications must keep automation working even while telemetry is paused.
        BatteryStatus status = _batteryService.GetStatus(cachedBatteryHealth: Battery.BatteryHealth, includeTelemetry: false);
        if (IsMonitoringPaused)
        {
            Battery = status;
        }

        WindowsPowerMode? mode = ReadWindowsPowerMode(status.IsPluggedIn);
        CurrentWindowsPowerMode = mode;
        SyncDellThermalForPowerSourceChangeIfNeeded(status.IsPluggedIn, mode);
        RunChargeTopUpCheck(status);
        UpdateRefreshRate(status.IsPluggedIn);
        _ = UpdatePowerSettingsAsync();
        _screenDimmerService.FollowPower(status.IsPluggedIn);
        if (status.IsPluggedIn)
        {
            _ = StopSavingBatteryAsync(pluggedIn: true);
            UpdateEfficiencyMode(pluggedIn: true); // At once, also while readings are paused.
        }

        SaveBatteryWhenLow(status);
        _ = PutBrightnessBackAsync();

        // Only here, where the state was just read: a refresh can deliver an older one and look like a dropout.
        NotifyChargerProblem(_chargerDropouts.Observe(status.IsPluggedIn, DateTimeOffset.Now));
    }

    private void SetDashboardWindowBehavior(object? parameter)
    {
        if (parameter is not DashboardWindowBehavior behavior)
        {
            if (parameter is string value && Enum.TryParse(value, out DashboardWindowBehavior parsed))
            {
                behavior = parsed;
            }
            else
            {
                return;
            }
        }

        if (_settingsService.Current.DashboardWindowBehavior == behavior)
        {
            return;
        }

        _settingsService.Current.DashboardWindowBehavior = behavior;
        _settingsService.Save(_settingsService.Current);
        NotifyDashboardWindowBehaviorChanged();
        StatusMessage = behavior switch
        {
            DashboardWindowBehavior.AutoHide => "Dashboard will hide when focus moves away.",
            DashboardWindowBehavior.ManualClose => "Dashboard will stay open until closed manually.",
            DashboardWindowBehavior.StayOnTop => "Dashboard will stay on top.",
            _ => "Dashboard behavior updated."
        };
    }

    public WindowPlace? DashboardPlace => _settingsService.Current.DashboardPlace;

    public void RememberDashboard(WindowPlace place)
    {
        _settingsService.Current.DashboardPlace = place;
        _settingsService.Current.DashboardView = CurrentView();
        _settingsService.Save(_settingsService.Current);
    }

    private void ToggleBackgroundRecording()
    {
        _settingsService.Current.EnableBackgroundReadings = !IsBackgroundRecordingEnabled;
        _settingsService.Save(_settingsService.Current);
        IsBackgroundRecordingEnabled = _settingsService.Current.EnableBackgroundReadings;
        StatusMessage = BackgroundRecordingStatusText;
    }

    public bool IsOpenShortcutEnabled => _settingsService.Current.EnableOpenShortcut;
    public bool KeepsWindowReady => _settingsService.Current.KeepWindowReady;

    public void ReloadSettings()
    {
        IsBackgroundRecordingEnabled = _settingsService.Current.EnableBackgroundReadings;
        ConfigureTimer();
        StatusMessage = "Settings saved.";
        ApplyFeatures();
        UpdateRefreshRate(Battery.IsPluggedIn, force: true);
        _ = UpdatePowerSettingsAsync();
        UpdateEfficiencyMode(Battery.IsPluggedIn);
        UpdateProcessorLimits();
        UpdateAppPriorities();
        PauseDimmerForApp();
        OnPropertyChanged(nameof(SaveBatteryToolTip));
        OnPropertyChanged(nameof(IsOpenShortcutEnabled));
        NotifyModeChanged();
        _windowsThemeAutomationService.UpdateListening(); // A mode may have a Wi-Fi network now.
        _processStatsService.Sites.Update(_settingsService.Current.ShowBrowserSites);
        OnPropertyChanged(nameof(KeepsWindowReady));
        NotifyDashboardWindowBehaviorChanged();
        _screenDimmerService.ApplySettings();
        _screenDimmerService.FollowPower(Battery.IsPluggedIn);
        NotifyScreenDimmerChanged();
        NotifyWindowsThemeToggleChanged();
        OnPropertyChanged(nameof(IsDellChargeModeAvailable));
        NotifyBatteryPresetMenuTextChanged();
        OnPropertyChanged(nameof(FriendlyChargeMode));
        OnPropertyChanged(nameof(ModeChipText));
        NotifyDellThermalSettingsChanged();
        NotifyDashboardSectionVisibilityChanged();
        OnPropertyChanged(nameof(CctkStatusText));
        OnPropertyChanged(nameof(FooterStatusText));
        if ((_page == DashboardPage.History && !ShowHistoryTab) || (_page == DashboardPage.Apps && !ShowAppsTab) || (_page == DashboardPage.System && !ShowSystemTab))
        {
            ShowPage(DashboardPage.Live);
        }

        if (IsDellChargeModeAvailable)
        {
            _ = RefreshDellChargeAsync(allowElevation: false); // No administrator prompt only for reading it.
            if (_settingsService.Current.DellThermalControlMode == DellThermalControlMode.Off)
            {
                DellThermalSetting = "Unavailable";
            }
            else
            {
                _ = ApplyDellThermalProfileForPowerSourceAsync(Battery.IsPluggedIn, CurrentWindowsPowerMode, allowElevation: false);
            }
        }
        else
        {
            DellChargeSetting = "Unavailable";
            DellThermalSetting = "Unavailable";
        }
    }

    private void ConfigureTimer()
    {
        _timer.Stop();
        _timer.Interval = GetRefreshTimerInterval();
        _timer.Tick -= OnTimerTick;
        _timer.Tick += OnTimerTick;
        if (_started && !IsMonitoringPaused)
        {
            _timer.Start();
        }
        else if (!_isRefreshing)
        {
            SuspendMonitoring();
        }
    }

    private void SuspendMonitoring()
    {
        _sensorService.Suspend();
        _processStatsService.Suspend();
        _cpuCores.Reset();
        _diskAndNetwork.Reset();
        _batteryUsageService.PauseRecording();
        _sleepDrain.Reset();
        _wasOnBattery = false;
        PutAppPlanBack();
    }

    private async void OnTimerTick(object? sender, EventArgs e) => await RefreshAsync();

    private TimeSpan GetRefreshTimerInterval() =>
        IsMeasuring ? AppTestInterval
            // The graphs glide best with a reading every second. On battery they still glide with one every two seconds.
            : IsLiveShown && !Battery.IsPluggedIn ? LiveProcessRefreshInterval
            : IsDetailedDiagnosticsActive || IsLiveShown ? DiagnosticProcessRefreshInterval
            : TimeSpan.FromSeconds(Math.Clamp(_settingsService.Current.SensorSampleIntervalSeconds, 1, 60));

    private TimeSpan GetProcessRefreshInterval() =>
        IsDetailedDiagnosticsActive ? DiagnosticProcessRefreshInterval : IsLiveShown ? LiveProcessRefreshInterval : ProcessRefreshInterval;

    // The small graphs in the lists of the System page move too.
    private bool IsLiveShown => IsDashboardVisible && !IsMeasuring && (IsLivePageVisible || (IsSystemPageVisible && HasSystemTrend));

    // Not during a test: reading less often costs less, and both parts have to be alike.
    private bool IsDetailedDiagnosticsActive => IsDashboardVisible && !IsMeasuring && (IsUsageDetailsVisible || IsBatteryWattsDetailsVisible);

    public async Task<CommandResult> ApplyWindowsPowerModeAsync(object? parameter, bool saveWifiRule = true)
    {
        if (parameter is not WindowsPowerMode mode)
        {
            if (parameter is string value && Enum.TryParse(value, out WindowsPowerMode parsed))
            {
                mode = parsed;
            }
            else
            {
                return Report(false, "Unknown Windows power mode.");
            }
        }

        bool pluggedIn = Battery.IsPluggedIn;
        if (saveWifiRule) // Clicked by the user.
        {
            _appPowerPlan.UserChose();
        }

        try
        {
            string message = _windowsPowerModeService.SetConfiguredMode(pluggedIn, mode);
            StatusMessage = message;
            RefreshWindowsPowerMode(pluggedIn);
            CommandResult? thermalSync = await SyncDellThermalProfileIfNeededAsync(mode);
            message = $"{message} {thermalSync?.Message}".Trim();
            WifiDellThermalAction? syncedThermalAction = _settingsService.Current.DellThermalControlMode == DellThermalControlMode.SyncWithWindowsPowerPlan
                ? WifiDellThermalAction.SyncWithPowerPlan
                : null;
            if (saveWifiRule &&
                _settingsService.Current.WindowsThemeAutomationMode == WindowsThemeAutomationMode.WifiNetwork &&
                await _windowsThemeAutomationService.SaveCurrentWifiPowerModeRuleAsync(mode, pluggedIn, syncedThermalAction))
            {
                message = $"{message} Saved for {_windowsThemeAutomationService.CurrentWifiSsid} ({PowerModeTargetText}).";
            }

            return Report(thermalSync?.Success != false, message);
        }
        catch (Exception ex)
        {
            LogService.Error(ex, "Failed to apply Windows power mode.");
            return Report(false, ex.Message);
        }
    }

    private CommandResult Report(bool success, string message)
    {
        StatusMessage = message;
        return new CommandResult { Success = success, Message = message };
    }

    private async Task RefreshAsync()
    {
        if (_isRefreshing || !_started || IsMonitoringPaused)
        {
            return;
        }

        _isRefreshing = true;
        try
        {
            DateTimeOffset now = DateTimeOffset.Now;
            if (_clock.WasSet(now, TimeSpan.FromMilliseconds(Environment.TickCount64)))
            {
                LogService.Info("The clock of this PC was set, so the history is read again.");
                _samples.Clear();
                _lastProcessRefresh = default;
                _lastBatteryHealthRead = default;
                await Task.Run(() =>
                {
                    _batteryUsageService.Reload();
                    _processStatsService.UsageHistory.Reload();
                });
            }

            bool dashboardVisible = IsDashboardVisible;
            bool recordActivity = dashboardVisible || IsBackgroundRecordingEnabled || KeepsReading;
            TimeSpan processRefreshInterval = GetProcessRefreshInterval();
            bool shouldRefreshProcesses = recordActivity && (now - _lastProcessRefresh >= processRefreshInterval || (dashboardVisible && TopCpuProcesses.Count == 0));
            // Capacity and cycle count change over days and cost three slow WMI queries: hourly is enough once they are known.
            TimeSpan healthMaxAge = Battery.BatteryHealth.FullChargeCapacityMilliWattHours is > 0 ? TimeSpan.FromHours(1) : TimeSpan.FromMinutes(1);
            BatteryHealthInfo? cachedHealth = now - _lastBatteryHealthRead < healthMaxAge ? Battery.BatteryHealth : null;
            // It costs a little, so only while somebody looks at it.
            SensorSample[] sinceProcesses = _samples.Where(sample => sample.Timestamp > _lastProcessRefresh).ToArray();
            bool readNetworkUse = dashboardVisible && ((IsLivePageVisible && ShowTopDrain && _settingsService.Current.ShowNetworkColumn) || (IsSystemPageVisible && _systemView == SystemView.Connections));
            // With the window closed only the history needs them, and that is written with the processes. The counters miss nothing in between.
            bool isQuiet = !dashboardVisible && !KeepsReading && !shouldRefreshProcesses;
            string chosenCard = dashboardVisible && IsLivePageVisible ? _selectedCardKind : string.Empty;
            _processStatsService.Mode = UsageMode;
            RefreshSnapshot snapshot = await Task.Run(() =>
            {
                Stopwatch totalWatch = Stopwatch.StartNew();
                Stopwatch stepWatch = Stopwatch.StartNew();
                SensorReadings sensors = _sensorService.Read(isQuiet);
                IReadOnlyList<double> cores = _cpuCores.Read();
                if (!isQuiet)
                {
                    _diskAndNetwork.Read(_settingsService.Current.ShowDiskCard, _settingsService.Current.ShowNetworkCard);
                }

                SystemMemoryInfo memory = ProcessStatsService.GetMemoryInfo();
                _memoryParts = chosenCard == MemoryCard ? MemoryCounters.ReadParts() : null;
                _gpuMemory = chosenCard == GpuCard ? MemoryCounters.ReadGpu() : null;
                if (dashboardVisible)
                {
                    _cpuCores.ReadSpeed();
                }

                double sensorMs = stepWatch.Elapsed.TotalMilliseconds;

                stepWatch.Restart();
                BatteryStatus battery = _batteryService.GetStatus(sensors.BatteryPowerWatts, cachedHealth);
                _batteryHealthHistory.Record(battery.BatteryHealth, DateTime.Today);
                double batteryStatusMs = stepWatch.Elapsed.TotalMilliseconds;

                ProcessStatsSnapshot? processStats = null;
                double processMs = 0;
                if (shouldRefreshProcesses)
                {
                    stepWatch.Restart();
                    (double overallCpu,
                        IReadOnlyList<ProcessUsageInfo> topCpu,
                        IReadOnlyList<ProcessUsageInfo> topGpu,
                        IReadOnlyList<ProcessUsageInfo> energyImpact) = _processStatsService.Sample(battery, sensors.GpuUsagePercent, ReadingsFor(sinceProcesses, sensors, _diskAndNetwork.TakeAverages(), memory), readNetworkUse ? _diskAndNetwork.ReadProcesses() : null);
                    processStats = new ProcessStatsSnapshot(
                        overallCpu,
                        topCpu,
                        topGpu,
                        energyImpact);
                    processMs = stepWatch.Elapsed.TotalMilliseconds;
                }

                stepWatch.Restart();
                WindowsPowerMode? powerMode = ReadWindowsPowerMode(battery.IsPluggedIn);
                double powerModeMs = stepWatch.Elapsed.TotalMilliseconds;

                stepWatch.Restart();
                _batteryUsageService.Record(battery, powerMode);
                double batteryUsageMs = stepWatch.Elapsed.TotalMilliseconds;
                totalWatch.Stop();

                return new RefreshSnapshot(
                    sensors,
                    cores,
                    memory,
                    battery,
                    processStats,
                    powerMode,
                    DateTimeOffset.Now,
                    new RefreshTiming(
                        totalWatch.Elapsed.TotalMilliseconds,
                        sensorMs,
                        batteryStatusMs,
                        processMs,
                        powerModeMs,
                        batteryUsageMs,
                        shouldRefreshProcesses));
            });

            if (!_started || IsMonitoringPaused)
            {
                return;
            }

            Stopwatch uiWatch = Stopwatch.StartNew();
            SensorReadings sensors = snapshot.Sensors;
            BatteryStatus battery = snapshot.Battery;
            if (cachedHealth is null)
            {
                _lastBatteryHealthRead = now;
            }

            HwinfoStatus = sensors.Status;

            if (recordActivity && snapshot.ProcessStats is { } processStats)
            {
                _lastProcessRefresh = snapshot.Timestamp;

                if (dashboardVisible)
                {
                    _processesCpuPercent = processStats.OverallCpu;
                    RefreshProcesses();
                    RefreshSlowCheck();
                    RefreshSinceUnplugged(snapshot.Timestamp);
                    RefreshUsagePeriod(force: false);
                    ReplaceIfChanged(TopCpuProcesses, processStats.TopCpu, AreProcessRowsEquivalent);
                    ReplaceIfChanged(TopGpuProcesses, processStats.TopGpu, AreProcessRowsEquivalent);
                    ReplaceIfChanged(EnergyImpactProcesses, processStats.EnergyImpact, AreProcessRowsEquivalent);
                    OnPropertyChanged(nameof(TopAppUsageEmptyText));
                }
            }

            Memory = snapshot.Memory;
            CpuUsagePercent = sensors.CpuUsagePercent ?? snapshot.ProcessStats?.OverallCpu ?? CpuUsagePercent;
            GpuUsagePercent = sensors.GpuUsagePercent ?? _processStatsService.GpuPercent;
            CpuTemperatureCelsius = sensors.CpuTemperatureCelsius;
            CpuPackagePowerWatts = sensors.CpuPackagePowerWatts;
            Battery = battery;
            BatteryPowerWatts = Battery.ChargeRateWatts;
            SaveBatteryWhenLow(battery);
            _ = PutBrightnessBackAsync();
            CurrentWindowsPowerMode = snapshot.PowerMode;
            SyncDellThermalForPowerSourceChangeIfNeeded(battery.IsPluggedIn, snapshot.PowerMode);
            if (dashboardVisible)
            {
                _ = RefreshHistoryAsync(force: false);
            }

            if (IsLivePageVisible && IsDashboardVisible && _settingsService.Current.ShowInternetCard)
            {
                _internetCheck.Start();
            }

            if (recordActivity)
            {
                AddSample(new SensorSample
                {
                    Timestamp = snapshot.Timestamp,
                    CpuUsagePercent = sensors.CpuUsagePercent ?? snapshot.ProcessStats?.OverallCpu ?? CpuUsagePercent,
                    GpuUsagePercent = GpuUsagePercent,
                    NpuUsagePercent = _processStatsService.NpuPercent,
                    MemoryPercent = snapshot.Memory.UsedPercent,
                    DiskSpeed = _diskAndNetwork.Disk?.Total,
                    NetworkSpeed = _diskAndNetwork.Network?.Total,
                    InternetMilliseconds = _internetCheck.Latest?.InternetMs,
                    Parts = PartsOf(_diskAndNetwork),
                    CorePercents = snapshot.Cores,
                    CpuTemperatureCelsius = sensors.CpuTemperatureCelsius,
                    IsCpuSlowedByHeat = sensors.IsCpuSlowedByHeat,
                    CpuBrake = sensors.CpuBrake,
                    CpuPackagePowerWatts = sensors.CpuPackagePowerWatts,
                    BatteryPowerWatts = Battery.ChargeRateWatts,
                    IsPluggedIn = battery.IsPluggedIn,
                    FanRpm = sensors.FanRpm.Values.FirstOrDefault(),
                    TopCpuProcessName = GetFreshTopCpuProcessName(snapshot.ProcessStats),
                    TopGpuProcessName = GetFreshTopGpuProcessName(snapshot.ProcessStats)
                }, dashboardVisible);
                CheckDrainAlert(battery.IsPluggedIn, snapshot.Timestamp);
                CheckHeat(snapshot.Timestamp);
                CheckMemory(snapshot.Timestamp);
                _ = CheckNightAsync(snapshot.Timestamp);
                _ = CheckDrivesAsync(snapshot.Timestamp);
                _ = CheckSpaceAsync(snapshot.Timestamp, battery.IsPluggedIn);
                _ = ReadProblemsAsync(snapshot.Timestamp);
                if (snapshot.ProcessStats is not null)
                {
                    UpdateEfficiencyMode(battery.IsPluggedIn);
                    UpdateProcessorLimits();
                    UpdateAppPriorities();
                    RememberChanges();
                    _ = UpdateAppPlanAsync();
                    CheckDone(snapshot.Timestamp);
                    CheckAppDrainAlert(battery.IsPluggedIn, snapshot.Timestamp);
                    CheckForgottenApps(battery.IsPluggedIn, snapshot.Timestamp);
                    CheckBudgets(battery.IsPluggedIn, snapshot.Timestamp);
                    CheckMemoryGrowth(snapshot.Timestamp);
                    CheckBatterySession(battery.IsPluggedIn, snapshot.Timestamp);
                    CheckWeeklyReport(snapshot.Timestamp);
                    CheckBatteryChange(snapshot.Timestamp);
                    _ = CheckAppVersionsAsync(snapshot.Timestamp);
                    _ = CheckBluetoothAsync(snapshot.Timestamp);
                    ObserveAppTest(battery.IsPluggedIn, snapshot.Timestamp);
                    ObserveChanges(battery.IsPluggedIn, snapshot.Timestamp);
                    _ = AskDriversAsync(snapshot.Timestamp);
                    ObserveLesson(battery.IsPluggedIn, snapshot.Timestamp);
                    _ = ObserveCpuTestAsync(battery.IsPluggedIn, snapshot.Timestamp);
                    _ = CheckForUpdateAsync(snapshot.Timestamp);
                }

                RefreshLastUntil(snapshot.Timestamp);
                RefreshFullBy(snapshot.Timestamp);
                CheckSleepDrain(battery, snapshot.Timestamp);
                NotifyChargerProblem(ChargerAlertRules.CheckPower(_samples, snapshot.Timestamp, battery.Percentage));
            }

            RefreshSmallWindow();
            _ = RefreshKeepsAwakeAsync();
            RefreshUsageViewIfShown();
            if (snapshot.ProcessStats is not null)
            {
                _ = RefreshSystemAsync();
            }

            uiWatch.Stop();
            LogRefreshTiming(snapshot.Timing, uiWatch.Elapsed.TotalMilliseconds, dashboardVisible);
        }
        catch (Exception ex)
        {
            LogService.Error(ex, "Failed to refresh dashboard data.");
            StatusMessage = ex.Message;
        }
        finally
        {
            _isRefreshing = false;
            if (!_started || IsMonitoringPaused)
            {
                SuspendMonitoring();
            }
        }
    }

    // The sensors are read more often than the processes: what they said since then, for the history.
    private static SystemReadings ReadingsFor(IReadOnlyList<SensorSample> since, SensorReadings now, (double? Disk, double? Network) speeds, SystemMemoryInfo memory) => new(
        speeds.Disk,
        speeds.Network,
        since.Select(sample => sample.CpuTemperatureCelsius).Append(now.CpuTemperatureCelsius).Average(),
        since.Select(sample => sample.IsCpuSlowedByHeat).Append(now.IsCpuSlowedByHeat).Average(isSlowed => isSlowed == true ? 1d : 0),
        memory.UsedPercent);

    private void LogRefreshTiming(RefreshTiming timing, double uiMs, bool dashboardVisible)
    {
        if (timing.TotalMs < SlowRefreshThresholdMs && uiMs < SlowUiRefreshThresholdMs)
        {
            return;
        }

        LogService.FeatureInfoAny(
            [LogFeature.BatteryWatts, LogFeature.CpuGpuUsage, LogFeature.BatteryUsage],
            $"Refresh timing visible={dashboardVisible} total={timing.TotalMs:N0}ms sensor={timing.SensorMs:N0}ms battery={timing.BatteryStatusMs:N0}ms process={timing.ProcessMs:N0}ms powerMode={timing.PowerModeMs:N0}ms usageRecord={timing.BatteryUsageMs:N0}ms ui={uiMs:N0}ms processSampled={timing.ProcessSampled} deferredGraphs={_deferredGraphRefresh} samples={_samples.Count:N0}");
    }

    private async Task RefreshWindowsBatteryUsageAsync(bool force)
    {
        DateTimeOffset now = DateTimeOffset.Now;
        if (_isRefreshingWindowsBatteryUsage ||
            (!force && now - _lastWindowsBatteryUsageRefresh < WindowsBatteryUsageRefreshInterval && WindowsBatteryUsageProcesses.Count > 0))
        {
            return;
        }

        _isRefreshingWindowsBatteryUsage = true;
        try
        {
            WindowsBatteryUsageStatusText = "Loading Windows battery usage...";
            OnPropertyChanged(nameof(WindowsBatteryUsageEmptyText));
            WindowsBatteryUsageSnapshot snapshot = await Task.Run(() => _windowsBatteryUsageService.GetSnapshot());
            ReplaceIfChanged(WindowsBatteryUsageProcesses, snapshot.Apps, AreWindowsBatteryUsageRowsEquivalent);
            WindowsBatteryUsageStatusText = snapshot.StatusText;
            WindowsBatteryUsageAuditText = snapshot.AuditText;
            _lastWindowsBatteryUsageRefresh = DateTimeOffset.Now;
            OnPropertyChanged(nameof(WindowsBatteryUsageEmptyText));
        }
        catch (Exception ex)
        {
            LogService.FeatureError(LogFeature.BatteryUsage, ex, "Failed to load Windows battery usage.");
            WindowsBatteryUsageStatusText = ex.Message;
            WindowsBatteryUsageAuditText = string.Empty;
            OnPropertyChanged(nameof(WindowsBatteryUsageEmptyText));
        }
        finally
        {
            _isRefreshingWindowsBatteryUsage = false;
        }
    }

    public void RefreshCurrentWindowsPowerMode() => RefreshWindowsPowerMode(Battery.IsPluggedIn);

    private void RefreshWindowsPowerMode(bool pluggedIn)
    {
        CurrentWindowsPowerMode = ReadWindowsPowerMode(pluggedIn);
    }

    private WindowsPowerMode? ReadWindowsPowerMode(bool pluggedIn)
    {
        try
        {
            return _windowsPowerModeService.GetConfiguredMode(pluggedIn);
        }
        catch (Exception ex)
        {
            LogService.Error(ex, "Failed to read Windows power mode.");
            return null;
        }
    }

    private static void Replace<T>(ObservableCollection<T> collection, IEnumerable<T> values)
    {
        collection.Clear();
        foreach (T value in values)
        {
            collection.Add(value);
        }
    }

    private static void ReplaceIfChanged<T>(ObservableCollection<T> collection, IEnumerable<T> values, Func<T, T, bool> equivalent)
    {
        T[] next = values.ToArray();
        if (collection.Count == next.Length)
        {
            bool unchanged = true;
            for (int i = 0; i < next.Length; i++)
            {
                if (!equivalent(collection[i], next[i]))
                {
                    unchanged = false;
                    break;
                }
            }

            if (unchanged)
            {
                return;
            }
        }

        Replace(collection, next);
    }

    private static bool AreProcessRowsEquivalent(ProcessUsageInfo left, ProcessUsageInfo right) =>
        left.ProcessId == right.ProcessId
        && left.Name.Equals(right.Name, StringComparison.Ordinal)
        && Math.Round(left.CpuPercent, 1) == Math.Round(right.CpuPercent, 1)
        && Math.Round(left.GpuPercent, 1) == Math.Round(right.GpuPercent, 1)
        && string.Equals(left.GpuEngine, right.GpuEngine, StringComparison.Ordinal)
        && left.MemoryBytes / (1024 * 1024) == right.MemoryBytes / (1024 * 1024)
        && Math.Round(left.EstimatedEnergyImpactBarPercent, 0) == Math.Round(right.EstimatedEnergyImpactBarPercent, 0)
        && Math.Round(left.EstimatedEnergyPercent, 1) == Math.Round(right.EstimatedEnergyPercent, 1);

    private static bool AreBatteryDrainEventsEquivalent(BatteryDrainEventInfo left, BatteryDrainEventInfo right) =>
        left.Title.Equals(right.Title, StringComparison.Ordinal)
        && left.ValueText.Equals(right.ValueText, StringComparison.Ordinal)
        && left.DetailText.Equals(right.DetailText, StringComparison.Ordinal)
        && left.ContextText.Equals(right.ContextText, StringComparison.Ordinal)
        && Math.Round(left.BarPercent, 0) == Math.Round(right.BarPercent, 0);

    private static bool AreWindowsBatteryUsageRowsEquivalent(WindowsBatteryUsageInfo left, WindowsBatteryUsageInfo right) =>
        left.Name.Equals(right.Name, StringComparison.Ordinal)
        && left.IsOther == right.IsOther
        && left.PercentText.Equals(right.PercentText, StringComparison.Ordinal)
        && Math.Round(left.BarPercent, 0) == Math.Round(right.BarPercent, 0)
        && left.DetailText.Equals(right.DetailText, StringComparison.Ordinal);

    private static bool AreUsagePeakListsEquivalent(IReadOnlyList<UsagePeakInfo> left, IReadOnlyList<UsagePeakInfo> right)
    {
        if (left.Count != right.Count)
        {
            return false;
        }

        for (int i = 0; i < left.Count; i++)
        {
            if (left[i].Rank != right[i].Rank
                || left[i].Index != right[i].Index
                || Math.Round(left[i].Value, 0) != Math.Round(right[i].Value, 0)
                || !string.Equals(left[i].ProcessName, right[i].ProcessName, StringComparison.Ordinal)
                || !left[i].TimeAgoText.Equals(right[i].TimeAgoText, StringComparison.Ordinal))
            {
                return false;
            }
        }

        return true;
    }

    private static bool IsUnknownOrUnavailable(string value) =>
        value.Equals("Unknown", StringComparison.OrdinalIgnoreCase) ||
        value.Equals("Unavailable", StringComparison.OrdinalIgnoreCase);

    private void NotifyDashboardWindowBehaviorChanged()
    {
        OnPropertyChanged(nameof(DashboardWindowBehavior));
        OnPropertyChanged(nameof(ShouldAutoHideDashboard));
        OnPropertyChanged(nameof(IsDashboardInTaskbar));
        OnPropertyChanged(nameof(IsDashboardTopmost));
        OnPropertyChanged(nameof(IsDashboardAutoHideSelected));
        OnPropertyChanged(nameof(IsDashboardManualCloseSelected));
        OnPropertyChanged(nameof(IsDashboardStayOnTopSelected));
        OnPropertyChanged(nameof(DashboardBehaviorButtonToolTip));
    }

    private void NotifyDashboardSectionVisibilityChanged()
    {
        foreach (string property in new[]
        {
            nameof(ShowHistoryTab), nameof(ShowAppsTab), nameof(ShowSystemTab), nameof(ShowWindowBehaviorButton), nameof(ShowWifiProfilesButton),
            nameof(ShowSmallWindowButton), nameof(ShowWindowsThemeToggle), nameof(AreWifiProfilesOn),
            nameof(ShowWattsColumn), nameof(ShowGpuColumn), nameof(ShowMemoryColumn), nameof(ShowDiskColumn), nameof(ShowWakesColumn), nameof(ShowTrendColumn)
        })
        {
            OnPropertyChanged(property);
        }

        NotifyLayoutChanged();
        RefreshProcesses();
        RefreshLive();
        RefreshSmallWindow();
        _ = RefreshHistoryAsync();
    }

    private void NotifyBatteryPresetMenuTextChanged()
    {
        OnPropertyChanged(nameof(HealthBatteryPresetMenuText));
        OnPropertyChanged(nameof(BalancedBatteryPresetMenuText));
    }

    private void NotifyScreenDimmerChanged()
    {
        OnPropertyChanged(nameof(IsScreenDimmerEnabled));
    }

    private async Task ToggleWindowsThemeAsync()
    {
        bool nextUseLightMode = !WindowsThemeService.IsLightMode();
        WindowsThemeService.SetLightMode(nextUseLightMode);
        bool savedWifiRule = _settingsService.Current.WindowsThemeAutomationMode == WindowsThemeAutomationMode.WifiNetwork &&
            await _windowsThemeAutomationService.SaveCurrentWifiThemeRuleAsync(nextUseLightMode ? WindowsThemeMode.Light : WindowsThemeMode.Dark);
        if (!savedWifiRule)
        {
            _windowsThemeAutomationService.MarkManualOverrideUntilNetworkChanges();
        }

        ThemeService.Apply(_settingsService.Current.Theme);
        NotifyWindowsThemeToggleChanged();
        string modeText = nextUseLightMode ? "light" : "dark";
        StatusMessage = savedWifiRule
            ? $"Windows theme set to {modeText} mode and saved for {_windowsThemeAutomationService.CurrentWifiSsid}."
            : $"Windows theme set to {modeText} mode.";
    }

    private void NotifyWindowsThemeToggleChanged()
    {
        OnPropertyChanged(nameof(ShowWindowsThemeToggle));
        OnPropertyChanged(nameof(AreWifiProfilesOn));
        OnPropertyChanged(nameof(WindowsThemeToggleToolTip));
    }

    private void NotifyBatteryWattsDetailMetricsChanged()
    {
        OnPropertyChanged(nameof(BatteryWattsNowDetailText));
        OnPropertyChanged(nameof(BatteryWattsAverageDetailText));
        OnPropertyChanged(nameof(BatteryWattsMinDrainDetailText));
        OnPropertyChanged(nameof(BatteryWattsMaxChargeDetailText));
        OnPropertyChanged(nameof(BatteryWattsRateDetailText));
        OnPropertyChanged(nameof(BatteryDrainAverageDetailText));
        OnPropertyChanged(nameof(BatteryDrainTimeAbove12Text));
        OnPropertyChanged(nameof(BatteryDrainSamplesDetailText));
        OnPropertyChanged(nameof(BatteryDrainEventsEmptyText));
    }

    private string FormatPowerModeMenuText(WindowsPowerMode mode)
    {
        string prefix = CurrentWindowsPowerMode == mode ? "✓ " : string.Empty;
        return prefix + WindowsPowerModeService.ToDisplayName(mode);
    }

    private static string FormatCapacity(int? milliWattHours)
    {
        if (milliWattHours is not { } value)
        {
            return "Unavailable";
        }

        return value >= 1000 ? $"{value / 1000d:N1} Wh" : $"{value:N0} mWh";
    }

    private static string GetAppVersion()
    {
        Version? version = Assembly.GetExecutingAssembly().GetName().Version;
        return version is null ? "0.1.0" : $"{version.Major}.{version.Minor}.{version.Build}";
    }

    private sealed record RefreshSnapshot(
        SensorReadings Sensors,
        IReadOnlyList<double> Cores,
        SystemMemoryInfo Memory,
        BatteryStatus Battery,
        ProcessStatsSnapshot? ProcessStats,
        WindowsPowerMode? PowerMode,
        DateTimeOffset Timestamp,
        RefreshTiming Timing);

    private sealed record RefreshTiming(
        double TotalMs,
        double SensorMs,
        double BatteryStatusMs,
        double ProcessMs,
        double PowerModeMs,
        double BatteryUsageMs,
        bool ProcessSampled);

    private sealed record ProcessStatsSnapshot(
        double OverallCpu,
        IReadOnlyList<ProcessUsageInfo> TopCpu,
        IReadOnlyList<ProcessUsageInfo> TopGpu,
        IReadOnlyList<ProcessUsageInfo> EnergyImpact);
}

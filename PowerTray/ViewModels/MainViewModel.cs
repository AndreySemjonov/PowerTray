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
    // They follow the fixed heights in DashboardWindow.xaml, margins included.
    private const double NowBaseHeight = 146;
    private const double TopDrainHeight = 64;
    private const double NowGraphsHeight = 220;
    private const double QuickBarHeight = 53;
    private const double DimmerRowHeight = 38;
    private const double DellRowHeight = 40;
    private const double DashboardFullHeight = 870;
    private static readonly TimeSpan ProcessRefreshInterval = TimeSpan.FromSeconds(5);
    private static readonly TimeSpan DiagnosticProcessRefreshInterval = TimeSpan.FromSeconds(1);
    private static readonly TimeSpan WindowsBatteryUsageRefreshInterval = TimeSpan.FromMinutes(15);
    private static readonly TimeSpan DellThermalStartupRetryDelay = TimeSpan.FromSeconds(10);
    private static readonly TimeSpan CpuDriverRecentWindow = TimeSpan.FromMinutes(2);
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
    private double? _gpuUsagePercent;
    private double? _cpuTemperatureCelsius;
    private double? _cpuPackagePowerWatts;
    private double? _batteryPowerWatts;
    private SystemMemoryInfo _memory = new();
    private IReadOnlyList<double?> _cpuGraphValues = [];
    private IReadOnlyList<double?> _gpuGraphValues = [];
    private IReadOnlyList<double?> _temperatureGraphValues = [];
    private IReadOnlyList<double?> _batteryWattsGraphValues = [];
    private IReadOnlyList<double?> _batteryDrainGraphValues = [];
    private IReadOnlyList<double?> _cpuPowerGraphValues = [];
    private IReadOnlyList<double?> _fanGraphValues = [];
    private IReadOnlyList<UsagePeakInfo> _batteryDrainPeaks = [];
    private string _cpuGraphSummary = "Cur -- | Avg -- | Min -- | Max --";
    private string _systemUsageGraphSummary = "CPU cur -- | GPU cur -- | CPU avg -- | GPU avg --";
    private string _batteryWattsGraphSummary = "Cur -- | Avg -- | Min -- | Max --";
    private string _temperatureGraphSummary = "Cur -- | Avg -- | Min -- | Max --";
    private string _cpuPowerGraphSummary = "Cur -- | Avg -- | Min -- | Max --";
    private string _energyImpactTitle = "Resource Impact";
    private string _energyImpactColumnHeader = "Score";
    private string _windowsBatteryUsageStatusText = "Windows battery usage not loaded yet.";
    private string _windowsBatteryUsageAuditText = string.Empty;
    private string _selectedBatteryUsageTitle = "Battery Usage Details";
    private string _selectedBatteryUsageSummary = "Select a battery usage block.";
    private string _selectedBatteryUsageImpactStatusText = "Select a battery usage block.";
    private string _selectedBatteryUsageImpactAuditText = string.Empty;
    private DateTimeOffset? _selectedBatteryUsageStart;
    private DateTimeOffset? _selectedBatteryUsageEnd;
    private BatteryUsageSelection? _loadingBatteryUsageSelection;
    private bool _isWholeDaySelected = true;
    private WindowsPowerMode? _currentWindowsPowerMode;
    private BatteryUsageSnapshot _batteryUsage = new();
    private DateTime _selectedBatteryUsageDate = DateTime.Today;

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
        _isBackgroundRecordingEnabled = settingsService.Current.EnableBackgroundReadings;
        _screenDimmerService.StateChanged += (_, _) => NotifyScreenDimmerChanged();
        _windowsThemeAutomationService.StateChanged += (_, _) => NotifyWindowsThemeToggleChanged();
        _windowsThemeAutomationService.WifiProfileApplied += WindowsThemeAutomationService_WifiProfileApplied;

        TopCpuProcesses = new ObservableCollection<ProcessUsageInfo>();
        TopMemoryProcesses = new ObservableCollection<ProcessUsageInfo>();
        TopGpuProcesses = new ObservableCollection<ProcessUsageInfo>();
        EnergyImpactProcesses = new ObservableCollection<ProcessUsageInfo>();
        BatteryDrainEvents = new ObservableCollection<BatteryDrainEventInfo>();
        WindowsBatteryUsageProcesses = new ObservableCollection<WindowsBatteryUsageInfo>();
        SelectedWindowsBatteryUsageProcesses = new ObservableCollection<WindowsBatteryUsageInfo>();
        FanReadings = new ObservableCollection<string>();

        if (!string.IsNullOrWhiteSpace(_settingsService.Current.LastDellThermalSetting))
        {
            _dellThermalSetting = _settingsService.Current.LastDellThermalSetting;
        }

        RefreshDellChargeCommand = new RelayCommand(async () => await RefreshDellChargeAsync());
        ApplyBatteryPresetCommand = new RelayCommand(async parameter => await ApplyBatteryPresetAsync(parameter));
        ChargeToFullOnceCommand = new RelayCommand(async () => await ChargeToFullOnceAsync());
        ApplyWindowsPowerModeCommand = new RelayCommand(async parameter => await ApplyWindowsPowerModeAsync(parameter));
        ApplyDellThermalProfileCommand = new RelayCommand(async parameter => await ApplyDellThermalProfileAsync(parameter));
        OpenSettingsCommand = new RelayCommand(() => OpenSettingsRequested?.Invoke(this, EventArgs.Empty));
        OpenWindowsThemeSettingsCommand = new RelayCommand(() => OpenWindowsThemeSettingsRequested?.Invoke(this, EventArgs.Empty));
        ToggleWindowsThemeCommand = new RelayCommand(async () => await ToggleWindowsThemeAsync());
        ToggleBackgroundRecordingCommand = new RelayCommand(ToggleBackgroundRecording);
        SetDashboardWindowBehaviorCommand = new RelayCommand(SetDashboardWindowBehavior);
        ShowNowCommand = new RelayCommand(() => ShowPage(DashboardPage.Now));
        ShowBatteryWattsDetailsCommand = new RelayCommand(() => ShowPage(DashboardPage.Watts));
        ShowUsageDetailsCommand = new RelayCommand(() => ShowPage(DashboardPage.Apps));
        ShowHistoryCommand = new RelayCommand(() => ShowPage(DashboardPage.History));
        UpdateBatteryUsageRangeCommand = new RelayCommand(async parameter => await SelectBatteryUsageRangeAsync(parameter as BatteryUsageSelection));
        PreviousBatteryUsageDayCommand = new RelayCommand(async () => await ShowBatteryUsageDayAsync(SelectedBatteryUsageDate.AddDays(-1)));
        NextBatteryUsageDayCommand = new RelayCommand(async () => await ShowBatteryUsageDayAsync(SelectedBatteryUsageDate.AddDays(1)));
        TodayBatteryUsageCommand = new RelayCommand(async () => await ShowBatteryUsageDayAsync(DateTime.Today));

        Dimmer = new DimmerViewModel(screenDimmerService);
        ConfigureTimer();
    }

    public event EventHandler? OpenSettingsRequested;
    public event EventHandler? OpenWindowsThemeSettingsRequested;

    public bool IsNowPageVisible => _page == DashboardPage.Now;
    public bool IsNowTabSelected => _page is DashboardPage.Now or DashboardPage.Watts;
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
        OnPropertyChanged(nameof(IsNowPageVisible));
        OnPropertyChanged(nameof(IsNowTabSelected));
        OnPropertyChanged(nameof(IsUsageDetailsVisible));
        OnPropertyChanged(nameof(IsBatteryWattsDetailsVisible));
        OnPropertyChanged(nameof(IsBatteryUsageDetailsVisible));
        NotifyBatteryWattsDetailMetricsChanged();
        OnPropertyChanged(nameof(DashboardWindowHeight));
        if (!IsDashboardVisible)
        {
            return;
        }

        switch (page)
        {
            case DashboardPage.Now:
                RefreshTopDrain(DateTimeOffset.Now);
                break;
            case DashboardPage.History:
                _ = RefreshKeepsAwakeAsync();
                if (_isWholeDaySelected)
                {
                    _ = SelectWholeDayAsync();
                }

                break;
            default:
                RefreshUsagePeriod();
                _ = RefreshAsync();
                RefreshWindowsListIfShown();
                break;
        }
    }

    // The list on the Apps tab: 0 apps, 1 GPU, 2 Windows data, 3 live score.
    public int SelectedUsageView
    {
        get => _selectedUsageView;
        set
        {
            if (value >= 0 && SetProperty(ref _selectedUsageView, value))
            {
                OnPropertyChanged(nameof(IsAppsView));
                OnPropertyChanged(nameof(IsGpuView));
                OnPropertyChanged(nameof(IsWindowsView));
                OnPropertyChanged(nameof(IsLiveView));
                OnPropertyChanged(nameof(IsRecordedView));
                OnPropertyChanged(nameof(IsCpuGraphVisible));
                OnPropertyChanged(nameof(UsageStatsText));
                OnPropertyChanged(nameof(IsAppDetailsVisible));
                OnPropertyChanged(nameof(IsUsageListVisible));
                RefreshWindowsListIfShown();
            }
        }
    }

    public bool IsAppsView => SelectedUsageView == 0;
    public bool IsGpuView => SelectedUsageView == 1;
    public bool IsWindowsView => SelectedUsageView == 2;
    public bool IsLiveView => SelectedUsageView == 3;
    public bool IsRecordedView => IsAppsView || IsGpuView;
    public bool IsCpuGraphVisible => !IsGpuView;

    private void RefreshWindowsListIfShown()
    {
        if (IsDashboardVisible && IsUsageDetailsVisible && IsWindowsView)
        {
            _ = RefreshWindowsBatteryUsageAsync(force: false);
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

                ShowPage(DashboardPage.Now); // The next time it opens there.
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

            ResetBatteryUsageDateOnDashboardOpen();
            RefreshTopDrain(DateTimeOffset.Now);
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
            if (SetProperty(ref _battery, value))
            {
                OnPropertyChanged(nameof(BatterySummary));
                OnPropertyChanged(nameof(BatteryPercentText));
                OnPropertyChanged(nameof(BatteryLevelPercent));
                OnPropertyChanged(nameof(PowerStateChipText));
                OnPropertyChanged(nameof(BatteryFlowChipText));
                OnPropertyChanged(nameof(PowerSaveChipText));
                OnPropertyChanged(nameof(BatteryTimeText));
                OnPropertyChanged(nameof(BatteryUsageRemainingText));
                OnPropertyChanged(nameof(BatteryUsageRuntimeSummaryText));
                OnPropertyChanged(nameof(CanSaveBattery));
                OnPropertyChanged(nameof(BatteryPowerText));
                NotifyTopCardsChanged();
                OnPropertyChanged(nameof(BatteryHealthText));
                OnPropertyChanged(nameof(BatteryCycleText));
                OnPropertyChanged(nameof(BatteryDrainSummaryTopText));
                OnPropertyChanged(nameof(BatteryDrainSummaryBottomText));
                OnPropertyChanged(nameof(BatteryHealthSummaryText));
                OnPropertyChanged(nameof(BatteryCapacityText));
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
                OnPropertyChanged(nameof(CpuUsageText));
                OnPropertyChanged(nameof(CpuGaugeValue));
                OnPropertyChanged(nameof(CpuNowDetailText));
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
                OnPropertyChanged(nameof(GpuNowDetailText));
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
                OnPropertyChanged(nameof(CpuTemperatureText));
                OnPropertyChanged(nameof(CpuTemperatureDisplay));
                OnPropertyChanged(nameof(ThermalTemperatureText));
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
                OnPropertyChanged(nameof(CpuPowerText));
                OnPropertyChanged(nameof(CpuPackagePowerDisplay));
                OnPropertyChanged(nameof(ThermalPackagePowerText));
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
                OnPropertyChanged(nameof(BatteryPowerText));
                NotifyTopCardsChanged();
                OnPropertyChanged(nameof(BatteryDrainSummaryText));
                OnPropertyChanged(nameof(BatteryDrainSummaryTopText));
                OnPropertyChanged(nameof(BatteryDrainSummaryBottomText));
                OnPropertyChanged(nameof(BatteryFlowChipText));
                OnPropertyChanged(nameof(BatteryTimeText));
                OnPropertyChanged(nameof(BatteryUsageRemainingText));
                OnPropertyChanged(nameof(BatteryUsageRuntimeSummaryText));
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

    public IReadOnlyList<double?> CpuGraphValues
    {
        get => _cpuGraphValues;
        private set => SetProperty(ref _cpuGraphValues, value);
    }

    public IReadOnlyList<double?> GpuGraphValues
    {
        get => _gpuGraphValues;
        private set => SetProperty(ref _gpuGraphValues, value);
    }

    public IReadOnlyList<double?> TemperatureGraphValues
    {
        get => _temperatureGraphValues;
        private set => SetProperty(ref _temperatureGraphValues, value);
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

    public IReadOnlyList<double?> CpuPowerGraphValues
    {
        get => _cpuPowerGraphValues;
        private set => SetProperty(ref _cpuPowerGraphValues, value);
    }

    public IReadOnlyList<double?> FanGraphValues
    {
        get => _fanGraphValues;
        private set => SetProperty(ref _fanGraphValues, value);
    }

    public IReadOnlyList<UsagePeakInfo> BatteryDrainPeaks
    {
        get => _batteryDrainPeaks;
        private set => SetProperty(ref _batteryDrainPeaks, value);
    }

    public string CpuGraphSummary
    {
        get => _cpuGraphSummary;
        private set => SetProperty(ref _cpuGraphSummary, value);
    }

    public string SystemUsageGraphSummary
    {
        get => _systemUsageGraphSummary;
        private set
        {
            if (SetProperty(ref _systemUsageGraphSummary, value))
            {
                OnPropertyChanged(nameof(SystemUsageGraphSummaryTop));
                OnPropertyChanged(nameof(SystemUsageGraphSummaryBottom));
            }
        }
    }

    public string BatteryWattsGraphSummary
    {
        get => _batteryWattsGraphSummary;
        private set
        {
            if (SetProperty(ref _batteryWattsGraphSummary, value))
            {
                OnPropertyChanged(nameof(BatteryWattsGraphSummaryTop));
                OnPropertyChanged(nameof(BatteryWattsGraphSummaryBottom));
            }
        }
    }

    public string CpuPowerGraphSummary
    {
        get => _cpuPowerGraphSummary;
        private set => SetProperty(ref _cpuPowerGraphSummary, value);
    }

    public string TemperatureGraphSummary
    {
        get => _temperatureGraphSummary;
        private set
        {
            if (SetProperty(ref _temperatureGraphSummary, value))
            {
                OnPropertyChanged(nameof(TemperatureGraphSummaryTop));
                OnPropertyChanged(nameof(TemperatureGraphSummaryBottom));
            }
        }
    }

    public string EnergyImpactTitle
    {
        get => _energyImpactTitle;
        private set => SetProperty(ref _energyImpactTitle, value);
    }

    public string EnergyImpactColumnHeader
    {
        get => _energyImpactColumnHeader;
        private set => SetProperty(ref _energyImpactColumnHeader, value);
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

    public string SelectedBatteryUsageTitle
    {
        get => _selectedBatteryUsageTitle;
        private set => SetProperty(ref _selectedBatteryUsageTitle, value);
    }

    public string SelectedBatteryUsageSummary
    {
        get => _selectedBatteryUsageSummary;
        private set => SetProperty(ref _selectedBatteryUsageSummary, value);
    }

    public string SelectedBatteryUsageImpactStatusText
    {
        get => _selectedBatteryUsageImpactStatusText;
        private set => SetProperty(ref _selectedBatteryUsageImpactStatusText, value);
    }

    public string SelectedBatteryUsageImpactAuditText
    {
        get => _selectedBatteryUsageImpactAuditText;
        private set => SetProperty(ref _selectedBatteryUsageImpactAuditText, value);
    }

    public DateTimeOffset? SelectedBatteryUsageStart
    {
        get => _selectedBatteryUsageStart;
        private set => SetProperty(ref _selectedBatteryUsageStart, value);
    }

    public DateTimeOffset? SelectedBatteryUsageEnd
    {
        get => _selectedBatteryUsageEnd;
        private set => SetProperty(ref _selectedBatteryUsageEnd, value);
    }

    public WindowsPowerMode? CurrentWindowsPowerMode
    {
        get => _currentWindowsPowerMode;
        private set
        {
            if (SetProperty(ref _currentWindowsPowerMode, value))
            {
                OnPropertyChanged(nameof(PowerModeText));
                OnPropertyChanged(nameof(PowerModeChipText));
                OnPropertyChanged(nameof(PowerModeButtonToolTip));
                OnPropertyChanged(nameof(PowerEfficiencyMenuText));
                OnPropertyChanged(nameof(BalancedPowerModeMenuText));
                OnPropertyChanged(nameof(PerformancePowerModeMenuText));
                OnPropertyChanged(nameof(FooterStatusText));
            }
        }
    }

    public BatteryUsageSnapshot BatteryUsage
    {
        get => _batteryUsage;
        private set
        {
            if (SetProperty(ref _batteryUsage, value))
            {
                OnPropertyChanged(nameof(BatteryUsageTitle));
                OnPropertyChanged(nameof(BatteryUsageSessionText));
                OnPropertyChanged(nameof(BatteryUsageActiveText));
                OnPropertyChanged(nameof(BatteryUsageIdleText));
                OnPropertyChanged(nameof(BatteryUsageEstimatedDrainText));
                OnPropertyChanged(nameof(BatteryUsageSleepDrainText));
                OnPropertyChanged(nameof(BatteryUsageChargeBehaviorText));
                OnPropertyChanged(nameof(BatteryUsageSinceFullChargeText));
                OnPropertyChanged(nameof(BatteryUsageRemainingText));
                OnPropertyChanged(nameof(BatteryUsageRuntimeSummaryText));
                OnPropertyChanged(nameof(BatteryUsageBuckets));
                OnPropertyChanged(nameof(BatteryDays));
                OnPropertyChanged(nameof(BatteryUsageDateText));
            }
        }
    }

    public DateTime SelectedBatteryUsageDate
    {
        get => _selectedBatteryUsageDate;
        private set
        {
            DateTime date = value.Date;
            if (date > DateTime.Today)
            {
                date = DateTime.Today;
            }

            if (SetProperty(ref _selectedBatteryUsageDate, date))
            {
                OnPropertyChanged(nameof(BatteryUsageDateText));
                OnPropertyChanged(nameof(CanShowNextBatteryUsageDay));
                OnPropertyChanged(nameof(BatteryUsageRemainingText));
                OnPropertyChanged(nameof(BatteryUsageRuntimeSummaryText));
            }
        }
    }

    public ObservableCollection<ProcessUsageInfo> TopCpuProcesses { get; }
    public ObservableCollection<ProcessUsageInfo> TopMemoryProcesses { get; }
    public ObservableCollection<ProcessUsageInfo> TopGpuProcesses { get; }
    public ObservableCollection<ProcessUsageInfo> EnergyImpactProcesses { get; }
    public ObservableCollection<BatteryDrainEventInfo> BatteryDrainEvents { get; }
    public ObservableCollection<WindowsBatteryUsageInfo> WindowsBatteryUsageProcesses { get; }
    public ObservableCollection<WindowsBatteryUsageInfo> SelectedWindowsBatteryUsageProcesses { get; }
    public ObservableCollection<string> FanReadings { get; }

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
    public ICommand UpdateBatteryUsageRangeCommand { get; }
    public ICommand ShowNowCommand { get; }
    public ICommand ShowHistoryCommand { get; }
    public ICommand PreviousBatteryUsageDayCommand { get; }
    public ICommand NextBatteryUsageDayCommand { get; }
    public ICommand TodayBatteryUsageCommand { get; }

    public string BatterySummary => Battery.Percentage > 0
        ? $"{Battery.Percentage}% - {(Battery.IsPluggedIn ? "Plugged in" : "On battery")}"
        : Battery.IsPluggedIn ? "Plugged in" : "Battery status unavailable";

    public string BatteryPercentText => Battery.Percentage > 0 ? $"{Battery.Percentage}%" : "--%";
    public double BatteryLevelPercent => Math.Clamp(Battery.Percentage, 0, 100);
    public string PowerStateChipText => Battery.IsPluggedIn ? "AC" : "Battery";
    public string PowerSaveChipText => Battery.IsPowerSave ? "Energy saver on" : "Energy saver off";
    public string BatteryFlowChipText => BatteryPowerWatts switch
    {
        > 0.5 => "Charge",
        < -0.5 => "On battery",
        _ => Battery.IsPluggedIn ? "Hold" : "Idle"
    };
    public string ModeChipText => FriendlyChargeMode.Replace("Mode: ", string.Empty);
    public string HwinfoChipText
    {
        get
        {
            if (HwinfoStatus.Contains("LibreHardwareMonitor", StringComparison.OrdinalIgnoreCase))
            {
                if (HwinfoStatus.Contains("active", StringComparison.OrdinalIgnoreCase))
                {
                    return "LHM OK";
                }

                return HwinfoStatus.Contains("partial", StringComparison.OrdinalIgnoreCase) ? "LHM partial" : "LHM unavailable";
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
    public bool IsDellChargeModeAvailable => _cctkService.IsConfigured;
    public bool IsDellThermalControlVisible => IsDellChargeModeAvailable && _settingsService.Current.DellThermalControlMode != DellThermalControlMode.Off;
    public bool IsDellThermalManualVisible => IsDellChargeModeAvailable && _settingsService.Current.DellThermalControlMode == DellThermalControlMode.Manual;
    public bool IsDellThermalSyncVisible => IsDellChargeModeAvailable && _settingsService.Current.DellThermalControlMode == DellThermalControlMode.SyncWithWindowsPowerPlan;
    public bool ShowBatteryWattsTile => _settingsService.Current.ShowBatteryWattsTile;
    public bool ShowCpuGpuUsageTile => _settingsService.Current.ShowCpuGpuUsageTile;
    public bool ShowHistoryTab => _settingsService.Current.ShowBatteryUsageSection;
    public bool ShowAppsTab => _settingsService.Current.ShowAppsTab;
    public bool ShowTopDrain => _settingsService.Current.ShowTopDrain;
    public bool ShowWindowBehaviorButton => _settingsService.Current.ShowWindowBehaviorButton;
    public bool ShowWifiProfilesButton => _settingsService.Current.ShowWifiProfilesButton;
    public bool ShowWindowsThemeToggle => _settingsService.Current.ShowWindowsThemeToggle;
    public bool AreWifiProfilesOn => _settingsService.Current.WindowsThemeAutomationMode == WindowsThemeAutomationMode.WifiNetwork;
    public bool IsScreenDimmerEnabled => _settingsService.Current.EnableScreenDimmer;
    public bool IsDellRowVisible => IsDellChargeModeAvailable && _settingsService.Current.ShowDellControls;
    public string WindowsThemeToggleToolTip => WindowsThemeService.IsLightMode() ? "Switch Windows to dark mode" : "Switch Windows to light mode";
    public bool IsDashboardGraphRowVisible => ShowBatteryWattsTile || ShowCpuGpuUsageTile;
    public Visibility BatteryWattsTileVisibility => ShowBatteryWattsTile ? Visibility.Visible : Visibility.Collapsed;
    public Visibility CpuGpuUsageTileVisibility => ShowCpuGpuUsageTile ? Visibility.Visible : Visibility.Collapsed;
    public GridLength BatteryWattsTileColumnWidth => ShowBatteryWattsTile ? new GridLength(1, GridUnitType.Star) : new GridLength(0);
    public GridLength CpuGpuUsageTileColumnWidth => ShowCpuGpuUsageTile ? new GridLength(1, GridUnitType.Star) : new GridLength(0);
    public GridLength DashboardTileGapWidth => ShowBatteryWattsTile && ShowCpuGpuUsageTile ? new GridLength(10) : new GridLength(0);
    public double DashboardWindowHeight => !IsNowPageVisible
        ? DashboardFullHeight
        : NowBaseHeight + QuickBarHeight +
          (ShowTopDrain ? TopDrainHeight : 0) +
          (IsDashboardGraphRowVisible ? NowGraphsHeight : 0) +
          (IsScreenDimmerEnabled ? DimmerRowHeight : 0) +
          (IsDellRowVisible ? DellRowHeight : 0);
    public string CctkStatusText => _cctkService.IsConfigured ? "OK" : "missing";
    public string SampleIntervalText => $"Sample {_settingsService.Current.SensorSampleIntervalSeconds}s";
    public string PowerModeText => CurrentWindowsPowerMode is { } mode
        ? WindowsPowerModeService.ToDisplayName(mode)
        : "Unavailable";
    public string PowerModeChipText => CurrentWindowsPowerMode switch
    {
        WindowsPowerMode.BestPowerEfficiency => "Efficiency",
        WindowsPowerMode.Balanced => "Balanced",
        WindowsPowerMode.BestPerformance => "Performance",
        _ => "Power --"
    };
    public string PowerModeTargetText => Battery.IsPluggedIn ? "plugged in" : "on battery";
    public string PowerModeButtonToolTip => $"Windows power mode for {PowerModeTargetText}: {PowerModeText}";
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
    public string BatteryUsageTitle => BatteryUsage.Title;
    public IReadOnlyList<BatteryDay> BatteryDays => BatteryUsage.Days;
    public string BatteryUsageSessionText => BatteryUsage.SessionText;
    public string BatteryUsageActiveText => BatteryUsage.ActiveText;
    public string BatteryUsageIdleText => BatteryUsage.IdleText;
    public string BatteryUsageEstimatedDrainText => BatteryUsage.EstimatedDrainText;
    public string BatteryUsageSleepDrainText => BatteryUsage.SleepDrainText;
    public string BatteryUsageChargeBehaviorText => BatteryUsage.ChargeBehaviorText;
    public string BatteryUsageSinceFullChargeText => BatteryUsage.SinceFullChargeText;
    public string BatteryUsageRemainingText => SelectedBatteryUsageDate == DateTime.Today
        ? $"Remaining: {BatteryTimeText.Replace(" remaining", "", StringComparison.Ordinal)}"
        : "Remaining: current day only";
    public string BatteryUsageRuntimeSummaryText => $"{BatteryUsageSinceFullChargeText} | {BatteryUsageRemainingText}";
    public IReadOnlyList<BatteryUsageBucket> BatteryUsageBuckets => BatteryUsage.Buckets;
    public string BatteryWattsGraphSummaryTop => SplitGraphSummary(BatteryWattsGraphSummary, 0);
    public string BatteryWattsGraphSummaryBottom => SplitGraphSummary(BatteryWattsGraphSummary, 1);
    public string SystemUsageGraphSummaryTop => SplitGraphSummary(SystemUsageGraphSummary, 0);
    public string SystemUsageGraphSummaryBottom => SplitGraphSummary(SystemUsageGraphSummary, 1);
    public string TemperatureGraphSummaryTop => SplitGraphSummary(TemperatureGraphSummary, 0);
    public string TemperatureGraphSummaryBottom => SplitGraphSummary(TemperatureGraphSummary, 1);
    public string BatteryUsageDateText => SelectedBatteryUsageDate == DateTime.Today
        ? "Today"
        : SelectedBatteryUsageDate.ToString("MMM d");
    public bool CanShowNextBatteryUsageDay => SelectedBatteryUsageDate < DateTime.Today;
    public string TopAppUsageEmptyText => EnergyImpactProcesses.Count == 0 ? "No resource impact data yet" : string.Empty;
    public string WindowsBatteryUsageEmptyText => WindowsBatteryUsageProcesses.Count == 0 ? WindowsBatteryUsageStatusText : string.Empty;
    public string SelectedWindowsBatteryUsageEmptyText => SelectedWindowsBatteryUsageProcesses.Count == 0 ? SelectedBatteryUsageImpactStatusText : string.Empty;
    public string CpuNowDetailText => $"{CpuUsagePercent:N0}%";
    public string GpuNowDetailText => GpuUsagePercent is { } value ? $"{value:N0}%" : "--";
    public string CpuMaxDetailText => FormatMaxPercent(UsageCpuValues);
    public string GpuMaxDetailText => FormatMaxPercent(UsageGpuValues);
    public string CpuAverageDetailText => FormatAveragePercent(UsageCpuValues);
    public string GpuAverageDetailText => FormatAveragePercent(UsageGpuValues);
    public string CpuTimeAbove50Text => FormatTimeAbove(UsageCpuValues, 50, SelectedUsagePeriod.Slot);
    public string GpuTimeAbove50Text => FormatTimeAbove(UsageGpuValues, 50, SelectedUsagePeriod.Slot);
    public string CpuRecordedDetailText => FormatTimeAbove(UsageCpuValues, -1, SelectedUsagePeriod.Slot);
    public string GpuRecordedDetailText => FormatTimeAbove(UsageGpuValues, -1, SelectedUsagePeriod.Slot);
    public string BatteryWattsNowDetailText => BatteryPowerWatts is { } value ? $"{value:N1} W" : "--";
    public string BatteryWattsAverageDetailText => FormatAverageWatts(AverageOverTime(BatteryWattsGraphValues, _sampleSeconds));
    public string BatteryWattsMinDrainDetailText => FormatMinDrainWatts(BatteryWattsGraphValues);
    public string BatteryWattsMaxChargeDetailText => FormatMaxChargeWatts(BatteryWattsGraphValues);
    public string BatteryWattsRateDetailText => CalculateBatteryPercentRateText(Battery, _averageBatteryDischargeWatts);
    public string BatteryWattsRuntimeDetailText => BatteryTimeText.Replace(" remaining", "", StringComparison.Ordinal);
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

    private TimeSpan? BatteryTimeLeft => _averageBatteryTimeRemaining ?? Battery.EstimatedTimeRemaining;

    public string NowTitleText => Battery.IsPluggedIn ? BatteryTimeText
        : BatteryTimeLeft is { } left ? $"{(int)left.TotalHours}h {left.Minutes}m left"
        : "On battery";

    public string NowDetailText => string.Join(" · ", new[]
    {
        BatteryPercentText,
        Battery.IsPluggedIn || BatteryTimeLeft is null ? null : "on battery", // Else the title says it.
        BatteryPowerWatts switch
        {
            > 0.5 and { } watts => $"charging with {watts:N1} W",
            < -0.5 and { } watts => $"using {-watts:N1} W",
            _ => null
        },
        BatteryHealthSummaryText
    }.Where(text => !string.IsNullOrEmpty(text)));

    public string BatteryPowerText => BatteryPowerWatts is { } watts
        ? $"{watts:N1} W"
        : "Watts unavailable";
    public string BatteryRateValueText => $"Rate {CalculateBatteryPercentRateText(Battery, _averageBatteryDischargeWatts)}";
    public string ThermalTemperatureText => CpuTemperatureCelsius is { } value ? $"{value:N0} °C" : "-- °C";
    public string ThermalPackagePowerText => CpuPackagePowerWatts is { } value ? $"Package {value:N1} W" : "Package -- W";
    public string BatteryDrainSummaryText
    {
        get
        {
            return $"{BatteryDrainSummaryTopText} | {BatteryDrainSummaryBottomText}";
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

    public string BatteryHealthText => Battery.BatteryHealth.HealthPercent is { } health
        ? $"Health {health:N0}%"
        : "Health unavailable";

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

    public string BatteryCapacityText =>
        Battery.BatteryHealth.FullChargeCapacityMilliWattHours is { } fullCharge
        && Battery.BatteryHealth.DesignCapacityMilliWattHours is { } design
            ? $"{FormatCapacity(fullCharge)} / {FormatCapacity(design)}"
            : "Capacity unavailable";

    public string BatteryHealthToolTip =>
        $"{Battery.BatteryHealth.Source}\nFull charge: {FormatCapacity(Battery.BatteryHealth.FullChargeCapacityMilliWattHours)}\nDesign: {FormatCapacity(Battery.BatteryHealth.DesignCapacityMilliWattHours)}\n{BatteryCycleText}";

    public IReadOnlyList<BatteryHealthPoint> BatteryHealthHistoryPoints => _batteryHealthHistory.Points;
    public string BatteryHealthTrendText => _batteryHealthHistory.TrendText;

    public string CpuUsageText => $"{CpuUsagePercent:N1}%";
    public string GpuUsageText => GpuUsagePercent is { } value ? $"{value:N0}%" : "--%";
    public double CpuGaugeValue => Math.Clamp(CpuUsagePercent, 0, 100);
    public string CpuTemperatureText => CpuTemperatureCelsius is { } value ? $"{value:N0} C" : "Temp unavailable";
    public string CpuTemperatureDisplay => CpuTemperatureCelsius is { } value ? $"{value:N0} °C" : "-- °C";
    public string CpuPowerText => CpuPackagePowerWatts is { } value ? $"{value:N1} W" : "Power unavailable";
    public string CpuPackagePowerDisplay => CpuPackagePowerWatts is { } value ? $"{value:N1} W pkg" : "-- W pkg";
    public string TopCpuProcessText => TopCpuProcesses.FirstOrDefault() is { } process
        ? process.Name
        : "--";
    public string PrimaryGpuProcessText => TopGpuProcesses.FirstOrDefault() is { } process
        ? $"{process.Name} {process.GpuText}"
        : "--";
    public string PrimaryGpuProcessToolTip => TopGpuProcesses.FirstOrDefault() is { } process
        ? $"{process.Name}{Environment.NewLine}GPU: {process.GpuDetailText}{Environment.NewLine}CPU: {process.CpuText}{Environment.NewLine}Memory: {process.MemoryText}"
        : "No per-process GPU usage detected.";
    public string BackgroundRecordingStatusText => IsBackgroundRecordingEnabled ? "Background readings on" : "Background readings off";
    public bool IsMonitoringPaused => !IsDashboardVisible && !IsBackgroundRecordingEnabled && !IsAppTestRunning;
    public string MemoryText => $"{Memory.UsedText} / {Memory.TotalText} ({Memory.UsedPercent:N0}%)";
    public bool IsAdministrator => CctkService.IsAdministrator();

    public void Start(bool allowStartupElevation)
    {
        if (_started)
        {
            return;
        }

        _started = true;
        SystemEvents.PowerModeChanged += OnPowerModeChanged;
        SystemEvents.SessionSwitch += OnSessionSwitch;
        _foreground = new ForegroundWatch();
        _foreground.Changed += OnForegroundChanged;
        RefreshPowerControls();
        if (IsDellChargeModeAvailable)
        {
            _ = RefreshDellChargeAsync(allowElevation: allowStartupElevation);
            _ = RefreshDellThermalAsync(retryOnFailure: true, allowElevation: allowStartupElevation, useCachedOnFailure: !allowStartupElevation);
        }

        if (IsChargeTopUpActive)
        {
            StartChargeTopUpWatch();
        }

        _ = RefreshAsync();
        ConfigureTimer();
    }

    public void Stop()
    {
        _started = false;
        SystemEvents.PowerModeChanged -= OnPowerModeChanged;
        SystemEvents.SessionSwitch -= OnSessionSwitch;
        _foreground?.Dispose();
        ScreenRefreshRate.Apply(pluggedIn: true, batteryRate: 0);
        _chargeTopUpTimer.Stop();
        ConfigureTimer();
        _batteryUsageService.Flush();
        _processStatsService.Flush();
        _efficiencyMode.RestoreAll();
    }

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
        if (status.IsPluggedIn)
        {
            _ = StopSavingBatteryAsync(pluggedIn: true);
            UpdateEfficiencyMode(pluggedIn: true); // At once, also while readings are paused.
        }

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

    private void ToggleBackgroundRecording()
    {
        _settingsService.Current.EnableBackgroundReadings = !IsBackgroundRecordingEnabled;
        _settingsService.Save(_settingsService.Current);
        IsBackgroundRecordingEnabled = _settingsService.Current.EnableBackgroundReadings;
        StatusMessage = BackgroundRecordingStatusText;
    }

    public void ReloadSettings()
    {
        IsBackgroundRecordingEnabled = _settingsService.Current.EnableBackgroundReadings;
        ConfigureTimer();
        StatusMessage = "Settings saved.";
        UpdateRefreshRate(Battery.IsPluggedIn, force: true);
        UpdateEfficiencyMode(Battery.IsPluggedIn);
        NotifyDashboardWindowBehaviorChanged();
        _screenDimmerService.ApplySettings();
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
        if ((_page == DashboardPage.History && !ShowHistoryTab) || (_page == DashboardPage.Apps && !ShowAppsTab))
        {
            ShowPage(DashboardPage.Now);
        }

        if (IsDellChargeModeAvailable)
        {
            _ = RefreshDellChargeAsync();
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
        _batteryUsageService.PauseRecording();
        _sleepDrain.Reset();
        _wasOnBattery = false;
    }

    private async void OnTimerTick(object? sender, EventArgs e) => await RefreshAsync();

    private TimeSpan GetRefreshTimerInterval() =>
        IsAppTestRunning ? AppTestInterval
            : IsDetailedDiagnosticsActive
            ? DiagnosticProcessRefreshInterval
            : TimeSpan.FromSeconds(Math.Clamp(_settingsService.Current.SensorSampleIntervalSeconds, 1, 60));

    private TimeSpan GetProcessRefreshInterval() =>
        IsDetailedDiagnosticsActive ? DiagnosticProcessRefreshInterval : ProcessRefreshInterval;

    // Not during a test: reading less often costs less, and both parts have to be alike.
    private bool IsDetailedDiagnosticsActive => IsDashboardVisible && !IsAppTestRunning && (IsUsageDetailsVisible || IsBatteryWattsDetailsVisible);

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
            DateTime selectedDate = SelectedBatteryUsageDate;
            DateTimeOffset now = DateTimeOffset.Now;
            bool dashboardVisible = IsDashboardVisible;
            bool recordActivity = dashboardVisible || IsBackgroundRecordingEnabled || IsAppTestRunning;
            TimeSpan processRefreshInterval = GetProcessRefreshInterval();
            bool shouldRefreshProcesses = recordActivity && (now - _lastProcessRefresh >= processRefreshInterval || (dashboardVisible && TopCpuProcesses.Count == 0));
            // Capacity and cycle count change over days and cost three slow WMI queries: hourly is enough once they are known.
            TimeSpan healthMaxAge = Battery.BatteryHealth.FullChargeCapacityMilliWattHours is > 0 ? TimeSpan.FromHours(1) : TimeSpan.FromMinutes(1);
            BatteryHealthInfo? cachedHealth = now - _lastBatteryHealthRead < healthMaxAge ? Battery.BatteryHealth : null;
            RefreshSnapshot snapshot = await Task.Run(() =>
            {
                Stopwatch totalWatch = Stopwatch.StartNew();
                Stopwatch stepWatch = Stopwatch.StartNew();
                SensorReadings sensors = _sensorService.Read();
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
                        IReadOnlyList<ProcessUsageInfo> topMemory,
                        IReadOnlyList<ProcessUsageInfo> topGpu,
                        IReadOnlyList<ProcessUsageInfo> energyImpact,
                        string energyImpactTitle,
                        string energyImpactColumnHeader) = _processStatsService.Sample(battery, sensors.GpuUsagePercent);
                    processStats = new ProcessStatsSnapshot(
                        overallCpu,
                        topCpu,
                        topMemory,
                        topGpu,
                        energyImpact,
                        energyImpactTitle,
                        energyImpactColumnHeader,
                        _processStatsService.GetMemoryInfo());
                    processMs = stepWatch.Elapsed.TotalMilliseconds;
                }

                stepWatch.Restart();
                WindowsPowerMode? powerMode = ReadWindowsPowerMode(battery.IsPluggedIn);
                double powerModeMs = stepWatch.Elapsed.TotalMilliseconds;

                stepWatch.Restart();
                BatteryUsageSnapshot batteryUsage = _batteryUsageService.Record(battery, selectedDate, powerMode);
                double batteryUsageMs = stepWatch.Elapsed.TotalMilliseconds;
                totalWatch.Stop();

                return new RefreshSnapshot(
                    selectedDate,
                    sensors,
                    battery,
                    processStats,
                    powerMode,
                    batteryUsage,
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
                    Memory = processStats.Memory;
                    EnergyImpactTitle = processStats.EnergyImpactTitle;
                    EnergyImpactColumnHeader = processStats.EnergyImpactColumnHeader;

                    RefreshTopDrain(snapshot.Timestamp);
                    RefreshSinceUnplugged(snapshot.Timestamp);
                    RefreshUsagePeriod(force: false);
                    ReplaceIfChanged(TopCpuProcesses, processStats.TopCpu, AreProcessRowsEquivalent);
                    ReplaceIfChanged(TopMemoryProcesses, processStats.TopMemory, AreProcessRowsEquivalent);
                    ReplaceIfChanged(TopGpuProcesses, processStats.TopGpu, AreProcessRowsEquivalent);
                    ReplaceIfChanged(EnergyImpactProcesses, processStats.EnergyImpact, AreProcessRowsEquivalent);
                    OnPropertyChanged(nameof(TopAppUsageEmptyText));
                    OnPropertyChanged(nameof(TopCpuProcessText));
                    OnPropertyChanged(nameof(PrimaryGpuProcessText));
                    OnPropertyChanged(nameof(PrimaryGpuProcessToolTip));
                }
            }

            CpuUsagePercent = sensors.CpuUsagePercent ?? snapshot.ProcessStats?.OverallCpu ?? CpuUsagePercent;
            GpuUsagePercent = sensors.GpuUsagePercent;
            CpuTemperatureCelsius = sensors.CpuTemperatureCelsius;
            CpuPackagePowerWatts = sensors.CpuPackagePowerWatts;
            Battery = battery;
            BatteryPowerWatts = Battery.ChargeRateWatts;
            CurrentWindowsPowerMode = snapshot.PowerMode;
            SyncDellThermalForPowerSourceChangeIfNeeded(battery.IsPluggedIn, snapshot.PowerMode);
            if (snapshot.SelectedDate == SelectedBatteryUsageDate)
            {
                BatteryUsage = snapshot.BatteryUsage;
            }

            if (dashboardVisible)
            {
                ReplaceIfChanged(FanReadings, sensors.FanRpm.Count == 0
                    ? ["Fan RPM unavailable"]
                    : sensors.FanRpm.Select(f => $"{f.Key}: {f.Value:N0} RPM"),
                    StringComparer.Ordinal.Equals);
            }

            if (recordActivity)
            {
                AddSample(new SensorSample
                {
                    Timestamp = snapshot.Timestamp,
                    CpuUsagePercent = sensors.CpuUsagePercent ?? snapshot.ProcessStats?.OverallCpu ?? CpuUsagePercent,
                    GpuUsagePercent = sensors.GpuUsagePercent,
                    CpuTemperatureCelsius = sensors.CpuTemperatureCelsius,
                    CpuPackagePowerWatts = sensors.CpuPackagePowerWatts,
                    BatteryPowerWatts = Battery.ChargeRateWatts,
                    IsPluggedIn = battery.IsPluggedIn,
                    FanRpm = sensors.FanRpm.Values.FirstOrDefault(),
                    TopCpuProcessName = GetFreshTopCpuProcessName(snapshot.ProcessStats),
                    TopGpuProcessName = GetFreshTopGpuProcessName(snapshot.ProcessStats)
                }, dashboardVisible);
                CheckDrainAlert(battery.IsPluggedIn, snapshot.Timestamp);
                if (snapshot.ProcessStats is not null)
                {
                    UpdateEfficiencyMode(battery.IsPluggedIn);
                    CheckAppDrainAlert(battery.IsPluggedIn, snapshot.Timestamp);
                    CheckBatterySession(battery.IsPluggedIn, snapshot.Timestamp);
                    CheckWeeklyReport(snapshot.Timestamp);
                    ObserveAppTest(battery.IsPluggedIn, snapshot.Timestamp);
                }

                CheckSleepDrain(battery, snapshot.Timestamp);
                NotifyChargerProblem(ChargerAlertRules.CheckPower(_samples, snapshot.Timestamp, battery.Percentage));
            }

            _ = RefreshKeepsAwakeAsync();
            RefreshWindowsListIfShown();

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

    private void ResetBatteryUsageDateOnDashboardOpen()
    {
        if (SelectedBatteryUsageDate == DateTime.Today)
        {
            return;
        }

        SelectedBatteryUsageDate = DateTime.Today;
        _isWholeDaySelected = true;
    }

    private async Task RefreshSelectedBatteryUsageSnapshotAsync()
    {
        try
        {
            DateTime selectedDate = SelectedBatteryUsageDate;
            BatteryUsageSnapshot snapshot = await Task.Run(() => _batteryUsageService.GetSnapshot(selectedDate));
            if (selectedDate == SelectedBatteryUsageDate)
            {
                BatteryUsage = snapshot;
            }
        }
        catch (Exception ex)
        {
            LogService.FeatureError(LogFeature.BatteryUsage, ex, "Failed to refresh battery usage snapshot.");
            StatusMessage = ex.Message;
        }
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

    private Task SelectWholeDayAsync()
    {
        _ = LoadSleepsAsync(SelectedBatteryUsageDate);
        DateTimeOffset start = new(SelectedBatteryUsageDate);
        DateTimeOffset end = new(SelectedBatteryUsageDate.AddDays(1));
        return SelectBatteryUsageRangeAsync(new BatteryUsageSelection
        {
            Start = start,
            End = end > DateTimeOffset.Now ? DateTimeOffset.Now : end,
            Title = SelectedBatteryUsageDate == DateTime.Today ? "Today" : SelectedBatteryUsageDate.ToString("dddd d MMMM"),
            Summary = DescribeWholeDay(SelectedBatteryUsageDate)
        }, wholeDay: true);
    }

    private async Task SelectBatteryUsageRangeAsync(BatteryUsageSelection? selection, bool wholeDay = false)
    {
        if (selection is null)
        {
            return;
        }

        _isWholeDaySelected = wholeDay;
        _loadingBatteryUsageSelection = selection;
        SelectedBatteryUsageStart = wholeDay ? null : selection.Start; // Marks a part of the chart.
        SelectedBatteryUsageEnd = wholeDay ? null : selection.End;
        SelectedBatteryUsageTitle = selection.Title;
        SelectedBatteryUsageSummary = selection.Summary;
        NotifyHistoryTitle();
        SelectedBatteryUsageImpactStatusText = "Loading Windows battery impact...";
        SelectedBatteryUsageImpactAuditText = string.Empty;
        ReplaceIfChanged(SelectedWindowsBatteryUsageProcesses, Array.Empty<WindowsBatteryUsageInfo>(), AreWindowsBatteryUsageRowsEquivalent);
        OnPropertyChanged(nameof(SelectedWindowsBatteryUsageEmptyText));
        try
        {
            WindowsBatteryUsageSnapshot snapshot = await Task.Run(() => _windowsBatteryUsageService.GetSnapshot(selection.Start, selection.End));
            if (ReferenceEquals(_loadingBatteryUsageSelection, selection))
            {
                ReplaceIfChanged(SelectedWindowsBatteryUsageProcesses, snapshot.Apps, AreWindowsBatteryUsageRowsEquivalent);
                SelectedBatteryUsageImpactStatusText = snapshot.Apps.Count == 0
                    ? BuildSelectedWindowsBatteryUsageEmptyText(snapshot, selection)
                    : snapshot.StatusText;
                SelectedBatteryUsageImpactAuditText = snapshot.AuditText;
                OnPropertyChanged(nameof(SelectedWindowsBatteryUsageEmptyText));
            }
        }
        catch (Exception ex)
        {
            LogService.FeatureError(LogFeature.BatteryUsage, ex, "Failed to load selected Windows battery usage.");
            SelectedBatteryUsageImpactStatusText = ex.Message;
            SelectedBatteryUsageImpactAuditText = string.Empty;
            OnPropertyChanged(nameof(SelectedWindowsBatteryUsageEmptyText));
        }
    }

    private static string BuildSelectedWindowsBatteryUsageEmptyText(WindowsBatteryUsageSnapshot snapshot, BatteryUsageSelection selection)
    {
        if (snapshot.StatusText.Contains("administrator", StringComparison.OrdinalIgnoreCase))
        {
            return "Windows battery impact needs elevated access. Install or restart the PowerTray helper service, or run PowerTray as Administrator.";
        }

        return $"No Windows app impact found for {selection.Start:HH:mm} - {selection.End:HH:mm}.";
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
        && left.WorkingSetBytes / (1024 * 1024) == right.WorkingSetBytes / (1024 * 1024)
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

    private void NotifyUsageDetailMetricsChanged()
    {
        OnPropertyChanged(nameof(CpuMaxDetailText));
        OnPropertyChanged(nameof(GpuMaxDetailText));
        OnPropertyChanged(nameof(CpuAverageDetailText));
        OnPropertyChanged(nameof(GpuAverageDetailText));
        OnPropertyChanged(nameof(CpuTimeAbove50Text));
        OnPropertyChanged(nameof(GpuTimeAbove50Text));
        OnPropertyChanged(nameof(CpuRecordedDetailText));
        OnPropertyChanged(nameof(GpuRecordedDetailText));
    }

    private void NotifyDashboardWindowBehaviorChanged()
    {
        OnPropertyChanged(nameof(DashboardWindowBehavior));
        OnPropertyChanged(nameof(ShouldAutoHideDashboard));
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
            nameof(ShowHistoryTab), nameof(ShowAppsTab), nameof(ShowTopDrain), nameof(ShowSaveBattery), nameof(ShowWindowBehaviorButton), nameof(ShowWifiProfilesButton),
            nameof(ShowWindowsThemeToggle), nameof(AreWifiProfilesOn), nameof(IsDellRowVisible), nameof(IsDashboardGraphRowVisible),
            nameof(BatteryWattsTileVisibility), nameof(CpuGpuUsageTileVisibility), nameof(BatteryWattsTileColumnWidth),
            nameof(CpuGpuUsageTileColumnWidth), nameof(DashboardTileGapWidth), nameof(DashboardWindowHeight)
        })
        {
            OnPropertyChanged(property);
        }

        RefreshTopDrain(DateTimeOffset.Now);
    }

    private void NotifyBatteryPresetMenuTextChanged()
    {
        OnPropertyChanged(nameof(HealthBatteryPresetMenuText));
        OnPropertyChanged(nameof(BalancedBatteryPresetMenuText));
    }

    private void NotifyScreenDimmerChanged()
    {
        OnPropertyChanged(nameof(IsScreenDimmerEnabled));
        OnPropertyChanged(nameof(DashboardWindowHeight));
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

    private void NotifyTopCardsChanged()
    {
        OnPropertyChanged(nameof(NowTitleText));
        OnPropertyChanged(nameof(NowDetailText));
        OnPropertyChanged(nameof(BatteryRateValueText));
    }

    private void NotifyBatteryWattsDetailMetricsChanged()
    {
        OnPropertyChanged(nameof(BatteryWattsNowDetailText));
        OnPropertyChanged(nameof(BatteryWattsAverageDetailText));
        OnPropertyChanged(nameof(BatteryWattsMinDrainDetailText));
        OnPropertyChanged(nameof(BatteryWattsMaxChargeDetailText));
        OnPropertyChanged(nameof(BatteryWattsRateDetailText));
        OnPropertyChanged(nameof(BatteryWattsRuntimeDetailText));
        OnPropertyChanged(nameof(BatteryDrainAverageDetailText));
        OnPropertyChanged(nameof(BatteryDrainTimeAbove12Text));
        OnPropertyChanged(nameof(BatteryDrainSamplesDetailText));
        OnPropertyChanged(nameof(BatteryDrainEventsEmptyText));
    }

    private static string SplitGraphSummary(string summary, int row)
    {
        string[] parts = summary.Split('|', StringSplitOptions.TrimEntries);
        if (parts.Length < 4)
        {
            return row == 0 ? "Cur -- | Avg --" : "Min -- | Max --";
        }

        return row == 0
            ? $"{parts[0]} | {parts[1]}"
            : $"{parts[2]} | {parts[3]}";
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
        DateTime SelectedDate,
        SensorReadings Sensors,
        BatteryStatus Battery,
        ProcessStatsSnapshot? ProcessStats,
        WindowsPowerMode? PowerMode,
        BatteryUsageSnapshot BatteryUsage,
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
        IReadOnlyList<ProcessUsageInfo> TopMemory,
        IReadOnlyList<ProcessUsageInfo> TopGpu,
        IReadOnlyList<ProcessUsageInfo> EnergyImpact,
        string EnergyImpactTitle,
        string EnergyImpactColumnHeader,
        SystemMemoryInfo Memory);
}

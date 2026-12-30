using System.Collections.ObjectModel;
using System.Windows.Input;
using PowerTray.Models;
using PowerTray.Services;

namespace PowerTray.ViewModels;

// The Now tab: the battery and why it does or does not charge, its charts on one time axis, and the apps that cost the most.
public sealed partial class MainViewModel
{
    private const string WattsLane = "Watts", CpuLane = "CPU", GpuLane = "GPU", TemperatureLane = "Temperature";
    private const int ShownNowApps = 5;
    private const double SmallLaneHeight = 42;
    // Half a minute of the ten.
    private const double PointerReach = 0.05;
    private string? _largeLane;
    private double? _nowPointer;
    private int? _unpluggedAtPercent;
    private ICommand? _toggleLaneCommand;
    private ICommand? _showLaneDetailsCommand;
    private ICommand? _showNowAppCommand;

    private TimeSpan? BatteryTimeLeft => _averageBatteryTimeRemaining ?? Battery.EstimatedTimeRemaining;

    public string NowTitleText => !Battery.IsPluggedIn && BatteryTimeLeft is { } left ? $"{(int)left.TotalHours}h {left.Minutes}m left" : BatteryPercentText;

    public string NowDetailText => Battery.IsPluggedIn
        ? DellChargeRules.DescribeCharging(BatteryPowerWatts, Battery.Percentage)
        : string.Join(", ", new[]
        {
            BatteryTimeLeft is null ? "On battery" : BatteryPercentText,
            BatteryPowerWatts is < -0.5 and { } watts ? $"using {(Battery.IsWattsEstimated ? "about " : "")}{-watts:N1} W" : null,
            BatteryTimeLeft is { TotalHours: < 24 } left ? $"empty at about {DateTime.Now + left:t}" : null
        }.Where(text => text is not null));

    public string NowHintText => !Battery.IsPluggedIn ? SinceUnpluggedText
        : IsChargeTopUpActive ? ChargeModeLabel(DellChargeSetting)
        : DellChargeRules.DescribeLimits(DellChargeSetting, ChargeModeLabel(DellChargeSetting), BatteryPowerWatts > DellChargeRules.ChargingWatts);

    // For the tray icon.
    public string TrayText => string.Join(Environment.NewLine, new[]
    {
        $"PowerTray: {NowTitleText}",
        IsMonitoringPaused ? "Readings paused until you open it" : NowDetailText,
        Battery.IsPluggedIn ? NowHintText : null,
        string.Join(", ", new[]
        {
            CurrentWindowsPowerMode is null ? null : PowerModeText,
            IsSavingBattery ? "saving battery" : null,
            !IsMonitoringPaused && CpuTemperatureCelsius is { } degrees ? $"CPU {degrees:N0} °C" : null
        }.Where(text => text is not null))
    }.Where(line => !string.IsNullOrEmpty(line)));

    private (int Start, int Stop)? ChargeLimits =>
        !IsChargeTopUpActive && DellChargeRules.TryParseCustomRange(DellChargeSetting, out int start, out int stop) ? (start, stop) : null;

    // Where it was unplugged, or the charge limits.
    public IReadOnlyList<int> NowBatteryMarks =>
        !Battery.IsPluggedIn ? _unpluggedAtPercent is { } percent ? [percent] : []
        : ChargeLimits is { } limits ? [limits.Start, limits.Stop]
        : [];

    public string NowBatteryText => !Battery.IsPluggedIn || ChargeLimits is not { } limits ? NowDetailText
        : BatteryPowerWatts > DellChargeRules.ChargingWatts ? $"{NowDetailText}, stops at {limits.Stop}%"
        : $"{NowDetailText}, limits {limits.Start}-{limits.Stop}%";

    // The button is small, so the limits stand for the name of the mode.
    public string ChargeButtonText => ChargeLimits is { } limits ? $"Charge {limits.Start}-{limits.Stop}%" : $"Charging: {ModeChipText}";

    public string ChargeButtonToolTip => $"Dell charge mode: {ModeChipText}";

    private void NotifyTopCardsChanged()
    {
        foreach (string property in new[] { nameof(NowTitleText), nameof(NowDetailText), nameof(NowHintText), nameof(NowBatteryMarks), nameof(NowBatteryText), nameof(ChargeButtonText), nameof(ChargeButtonToolTip), nameof(TrayText) })
        {
            OnPropertyChanged(property);
        }
    }

    public ObservableCollection<RowItem<NowLane>> NowLanes { get; } = [];
    public bool HasNowLanes => NowLanes.Count > 0;

    // The time below the pointer and the busiest app then; empty without a pointer.
    public string NowMomentText { get; private set; } = string.Empty;

    // Where the mouse is over the charts, 0 (10 minutes ago) to 1 (now). The numbers of all lanes are those of that moment.
    public double? NowPointer
    {
        get => _nowPointer;
        set
        {
            bool isSameReading = NearestReading(GraphPositions, _nowPointer) == NearestReading(GraphPositions, value);
            _nowPointer = value;
            if (!isSameReading)
            {
                RefreshNowLanes();
            }
        }
    }

    // Null when there is no reading close to it.
    public static int? NearestReading(IReadOnlyList<double> positions, double? pointer)
    {
        if (pointer is not { } at || positions.Count == 0)
        {
            return null;
        }

        int nearest = Enumerable.Range(0, positions.Count).MinBy(i => Math.Abs(positions[i] - at));
        return Math.Abs(positions[nearest] - at) <= PointerReach ? nearest : null;
    }

    // All lanes together always have the same height, so the window does not jump.
    public static double LaneHeight(int count, bool isAnyLarge, bool isLarge) =>
        !isAnyLarge ? NowLanesHeight / count : isLarge ? NowLanesHeight - SmallLaneHeight * (count - 1) : SmallLaneHeight;

    private bool IsWattsLaneOfBattery => !Battery.IsPluggedIn || BatteryPowerWatts > DellChargeRules.ChargingWatts;

    public ICommand ToggleLaneCommand => _toggleLaneCommand ??= new RelayCommand(parameter =>
    {
        _largeLane = parameter as string == _largeLane ? null : parameter as string;
        RefreshNowLanes();
    });

    public ICommand ShowLaneDetailsCommand => _showLaneDetailsCommand ??= new RelayCommand(parameter =>
    {
        if (parameter is WattsLane && IsWattsLaneOfBattery)
        {
            ShowPage(DashboardPage.Watts);
            return;
        }

        SelectedUsageView = parameter is GpuLane ? 1 : 0;
        ShowPage(DashboardPage.Apps);
    });

    private void RefreshNowLanes()
    {
        AppSettings settings = _settingsService.Current;
        int? moment = NearestReading(GraphPositions, _nowPointer);
        // On battery the watts it uses point up, on the charger the watts it gets.
        IReadOnlyList<double?> watts = !IsWattsLaneOfBattery ? CpuPowerGraphValues : Battery.IsPluggedIn ? BatteryWattsGraphValues : BatteryWattsGraphValues.Select(value => 0 - value).ToArray();
        NowLane[] lanes = new[]
        {
            Lane(settings.ShowCpuGpuUsageTile, CpuLane, "CPU", CpuGraphValues, "%", "N0", 25),
            Lane(settings.ShowTemperatureLane, TemperatureLane, "Temperature", TemperatureGraphValues, " °C", "N0", 20),
            Lane(settings.ShowBatteryWattsTile, WattsLane, !IsWattsLaneOfBattery ? "CPU power" : Battery.IsPluggedIn ? "Charging" : "Battery", watts, " W", "N1", 10),
            Lane(settings.ShowGpuLane, GpuLane, "GPU", GpuGraphValues, "%", "N0", 25)
        }.OfType<NowLane>().ToArray();
        bool isAnyLarge = lanes.Any(lane => lane.IsLarge);
        UpdateItems(NowLanes, lanes.Select(lane => lane with { Height = LaneHeight(lanes.Length, isAnyLarge, lane.IsLarge) }));
        NowMomentText = moment is { } at && at < _samples.Count ? DescribeMoment(at) : string.Empty;
        OnPropertyChanged(nameof(HasNowLanes));
        OnPropertyChanged(nameof(NowMomentText));

        // The smallest range keeps noise from looking like a peak. Lanes without readings are left out, but not while the first ones are still coming.
        NowLane? Lane(bool isShown, string kind, string name, IReadOnlyList<double?> values, string unit, string format, double smallestRange)
        {
            double[] known = values.OfType<double>().ToArray();
            if (!isShown || (known.Length == 0 && (_samples.Count > 0 || NowLanes.All(item => item.Row.Kind != kind))))
            {
                return null;
            }

            double lowest = known.DefaultIfEmpty().Min();
            double minimum = kind == TemperatureLane ? lowest : Math.Min(0, lowest);
            double? shown = moment is { } index ? values.ElementAtOrDefault(index) : values.LastOrDefault(value => value.HasValue);
            return new NowLane(kind, name, shown is { } number ? number.ToString(format) + unit : "--",
                AverageOverTime(values, _sampleSeconds) is { } average ? $"avg {average.ToString(format)}{Environment.NewLine}max {known.Max().ToString(format)}" : string.Empty,
                values, minimum, Math.Max(minimum + smallestRange, known.DefaultIfEmpty().Max()), 0, kind == _largeLane);
        }
    }

    // Apps are read less often than the sensors, so the name comes from the closest reading that has one.
    private string DescribeMoment(int index)
    {
        string? app = _samples.Select((sample, i) => (sample.TopCpuProcessName, Distance: Math.Abs(i - index)))
            .Where(item => item.TopCpuProcessName is not null && item.Distance <= 3)
            .OrderBy(item => item.Distance)
            .FirstOrDefault().TopCpuProcessName;
        return $"{_samples[index].Timestamp:HH:mm:ss}{(app is null ? "" : $", busiest: {app}")}";
    }

    public ObservableCollection<RowItem<AppUsageRow>> NowApps { get; } = [];
    public string NowAppsTitle { get; private set; } = string.Empty;
    public string NowAppsHint { get; private set; } = string.Empty;
    public string NowAppsCostHeader { get; private set; } = string.Empty;

    public ICommand ShowNowAppCommand => _showNowAppCommand ??= new RelayCommand(parameter =>
    {
        if (parameter is string app)
        {
            ShowAppUsage(app);
        }
    });

    private void RefreshNowApps(DateTimeOffset now)
    {
        if (!IsNowPageVisible || !IsDashboardVisible || !ShowTopDrain)
        {
            return;
        }

        IReadOnlyDictionary<string, AppCost> costs = GetAppCosts(now);
        TimeSpan window = costs.Count > 0 ? AppUsageHistoryService.RecentPeriod : CpuDriverRecentWindow;
        AppUsageHistoryService history = _processStatsService.UsageHistory;
        AppUsageReport report = AppUsageHistoryService.BuildReport(history.GetSlices(now - window), now - window, now, batteryOnly: false, history.DrainModel, allApps: true);
        UpdateItems(NowApps, SelectNowApps(report.Rows, costs).Select(row => row with
        {
            WattsOnBattery = Battery.IsPluggedIn ? costs.GetValueOrDefault(row.Name).Watts : 0,
            IsMeasured = costs.GetValueOrDefault(row.Name).IsMeasured,
            RunningCount = _processStatsService.Processes[row.Name].Count(),
            MemoryBytes = _processStatsService.Processes[row.Name].Sum(process => process.MemoryBytes),
            Origin = _processStatsService.Processes[row.Name].Select(process => process.Origin).FirstOrDefault(origin => origin.Length > 0) ?? string.Empty,
            IsEfficient = _efficiencyMode.IsOn(row.Name),
            IsRemembered = IsSlowedOnBattery(row.Name)
        }));
        NowAppsTitle = _lesson is { } lesson ? $"Learning this PC: {AppUsageRow.FormatMinutes(lesson.Left(now) + TimeSpan.FromMinutes(1))} left. Leave it alone."
            : NowApps.Count == 0 ? "No busy apps now"
            : costs.Count == 0 ? "Busiest apps now" : "Busiest apps, last 10 min";
        NowAppsHint = costs.Count == 0 ? RemainingWattHours > 0 ? $"Battery cost: {history.DrainModel.LearningText}" : NowAppsTitle
            : Battery.IsPluggedIn ? "What the apps of the last 10 minutes would cost on battery"
            : "Most battery use in the last 10 minutes, and the time you gain by closing it";
        NowAppsCostHeader = NowApps.Count == 0 || costs.Count == 0 ? "" : Battery.IsPluggedIn ? "On battery" : "You gain";
        OnPropertyChanged(nameof(NowAppsTitle));
        OnPropertyChanged(nameof(NowAppsHint));
        OnPropertyChanged(nameof(NowAppsCostHeader));
        OnPropertyChanged(nameof(IsLessonVisible));
        OnPropertyChanged(nameof(LessonButtonText));
    }

    // First the apps whose closing gains the most battery time, then the busiest. Parts of Windows cannot be closed, so they get no time.
    public static IReadOnlyList<AppUsageRow> SelectNowApps(IEnumerable<AppUsageRow> rows, IReadOnlyDictionary<string, AppCost> costs) =>
        rows.Where(row => row.IsApp)
            .Select(row => row with { ExtraTime = row.CanSlow ? costs.GetValueOrDefault(row.Name).Time : TimeSpan.Zero })
            .Where(row => row.ExtraTime >= MinExtraTime || row.AveragePercent >= 1)
            .OrderByDescending(row => row.ExtraTime)
            .ThenByDescending(row => row.AveragePercent)
            .Take(ShownNowApps)
            .ToArray();
}

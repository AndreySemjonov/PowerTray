using System.Collections.ObjectModel;
using System.Windows.Input;
using PowerTray.Controls;
using PowerTray.Models;
using PowerTray.Services;

namespace PowerTray.ViewModels;

// The Now tab: the battery and why it does or does not charge, one chart, and the apps that cost the most.
public sealed partial class MainViewModel
{
    public const string WattsChart = "Watts", CpuChart = "CPU", GpuChart = "GPU", TemperatureChart = "Temperature";
    private const int ShownNowApps = 3;
    private string? _chosenNowChart;
    private int? _unpluggedAtPercent;
    private ICommand? _showNowChartCommand;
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

    public IReadOnlyList<BatteryMark> NowBatteryMarks =>
        !Battery.IsPluggedIn ? _unpluggedAtPercent is { } percent ? [new(percent, $"Unplugged at {percent}%")] : []
        : !IsChargeTopUpActive && DellChargeRules.TryParseCustomRange(DellChargeSetting, out int start, out int stop) ? [new(start, $"{start}%"), new(stop, $"{stop}%")]
        : [];

    private void NotifyTopCardsChanged()
    {
        foreach (string property in new[] { nameof(NowTitleText), nameof(NowDetailText), nameof(NowHintText), nameof(NowBatteryMarks), nameof(TrayText) })
        {
            OnPropertyChanged(property);
        }
    }

    // Only charts with something to show.
    public IReadOnlyList<string> NowCharts { get; private set; } = [];

    // Watts matter on battery, the CPU on the charger. A pick by hand holds until the window closes or the charger changes.
    public string? SelectedNowChart
    {
        get
        {
            string automatic = Battery.IsPluggedIn ? CpuChart : WattsChart;
            return _chosenNowChart is not null && NowCharts.Contains(_chosenNowChart) ? _chosenNowChart
                : NowCharts.Contains(automatic) ? automatic : NowCharts.FirstOrDefault();
        }
        set
        {
            if (value is not null && value != SelectedNowChart) // The list sends null while its items change.
            {
                _chosenNowChart = value;
                RefreshNowChart();
            }
        }
    }

    // On battery the watts it uses point up, on the charger the watts it gets.
    public IReadOnlyList<double?> NowChartValues => SelectedNowChart switch
    {
        WattsChart => Battery.IsPluggedIn ? BatteryWattsGraphValues : BatteryWattsGraphValues.Select(watts => 0 - watts).ToArray(),
        CpuChart => CpuGraphValues,
        GpuChart => GpuGraphValues,
        TemperatureChart => TemperatureGraphValues,
        _ => []
    };

    public double? NowChartMinimum => SelectedNowChart == TemperatureChart || NowChartValues.Any(value => value < 0) ? null : 0;

    public string NowChartText
    {
        get
        {
            (string unit, string format) = SelectedNowChart switch { WattsChart => (" W", "N1"), TemperatureChart => (" °C", "N0"), _ => ("%", "N0") };
            IReadOnlyList<double?> values = NowChartValues;
            if (AverageOverTime(values, _sampleSeconds) is not { } average)
            {
                return "No readings yet";
            }

            string package = SelectedNowChart is CpuChart or TemperatureChart && CpuPackagePowerWatts is { } watts ? $", CPU package {watts:N1} W" : string.Empty;
            return $"Now {Format(values.Last(value => value.HasValue))}, average {Format(average)}, highest {Format(values.Max())}{package}";

            string Format(double? value) => value!.Value.ToString(format) + unit;
        }
    }

    public ICommand ShowNowChartCommand => _showNowChartCommand ??= new RelayCommand(() =>
    {
        if (SelectedNowChart == WattsChart)
        {
            ShowPage(DashboardPage.Watts);
            return;
        }

        SelectedUsageView = SelectedNowChart == GpuChart ? 1 : 0;
        ShowPage(DashboardPage.Apps);
    });

    private void RefreshNowChart()
    {
        string[] charts = new[]
        {
            ShowBatteryWattsTile ? WattsChart : null,
            ShowCpuGpuUsageTile ? CpuChart : null,
            ShowCpuGpuUsageTile && GpuGraphValues.Any(value => value.HasValue) ? GpuChart : null,
            ShowCpuGpuUsageTile && TemperatureGraphValues.Any(value => value.HasValue) ? TemperatureChart : null
        }.OfType<string>().ToArray();
        if (!charts.SequenceEqual(NowCharts))
        {
            NowCharts = charts;
            OnPropertyChanged(nameof(NowCharts));
        }

        foreach (string property in new[] { nameof(SelectedNowChart), nameof(NowChartMinimum), nameof(NowChartValues), nameof(NowChartText) })
        {
            OnPropertyChanged(property);
        }
    }

    public ObservableCollection<RowItem<AppUsageRow>> NowApps { get; } = [];
    public string NowAppsTitle { get; private set; } = string.Empty;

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
            : costs.Count == 0 ? $"Busiest apps now{(Battery.IsPluggedIn && RemainingWattHours > 0 ? $" (battery cost: {history.DrainModel.LearningText})" : "")}"
            : Battery.IsPluggedIn ? "What the apps of the last 10 minutes would cost on battery"
            : "Most battery use in the last 10 minutes, and the time you gain by closing it";
        OnPropertyChanged(nameof(NowAppsTitle));
        OnPropertyChanged(nameof(IsLessonVisible));
        OnPropertyChanged(nameof(LessonButtonText));
    }

    // First the apps whose closing gains the most battery time, then the busiest. Parts of Windows cannot be closed, so they get no time.
    public static IReadOnlyList<AppUsageRow> SelectNowApps(IEnumerable<AppUsageRow> rows, IReadOnlyDictionary<string, AppCost> costs)
    {
        AppUsageRow[] top = rows.Where(row => row.IsApp)
            .Select(row => row with { ExtraTime = row.CanSlow ? costs.GetValueOrDefault(row.Name).Time : TimeSpan.Zero })
            .Where(row => row.ExtraTime >= MinExtraTime || row.AveragePercent >= 1)
            .OrderByDescending(row => row.ExtraTime)
            .ThenByDescending(row => row.AveragePercent)
            .Take(ShownNowApps)
            .ToArray();
        double highest = top.Select(row => row.AveragePercent).DefaultIfEmpty().Max();
        return top.Select(row => row with { BarPercent = highest > 0 ? row.AveragePercent / highest * 100 : 0 }).ToArray();
    }
}

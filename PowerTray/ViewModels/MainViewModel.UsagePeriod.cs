using System.Collections.ObjectModel;
using System.Windows.Input;
using PowerTray.Models;
using PowerTray.Services;

namespace PowerTray.ViewModels;

public sealed record UsagePeriod(string Name, TimeSpan Length, TimeSpan Slot);

// One place in the app list. It stays while its content changes, so a click never lands on a row that was just rebuilt.
public sealed class AppUsageItem(AppUsageRow row) : ObservableObject
{
    private AppUsageRow _row = row;

    public AppUsageRow Row
    {
        get => _row;
        set => SetProperty(ref _row, value);
    }
}

// The CPU / GPU details page: the chosen period, the part of it selected on the graph, and the apps that ran in it.
public sealed partial class MainViewModel
{
    private static readonly TimeSpan LongPeriodRefreshInterval = TimeSpan.FromSeconds(10);
    private static readonly TimeSpan MinLastWeek = TimeSpan.FromHours(1);
    private UsagePeriod _selectedUsagePeriod = UsagePeriods[0];
    private bool _usageOnBatteryOnly;
    private DateTimeOffset _usageStart;
    private DateTimeOffset _lastUsagePeriodRefresh;
    private (DateTimeOffset Start, DateTimeOffset End)? _usageSelectionTime;
    private ICommand? _selectUsageRangeCommand;
    private ICommand? _selectUsageAppCommand;
    private ICommand? _toggleEfficiencyModeCommand;
    private string? _selectedUsageApp;
    private static readonly TimeSpan AppDrainAlertCooldown = TimeSpan.FromHours(2);
    private readonly Dictionary<string, DateTimeOffset> _lastAppDrainAlerts = new(StringComparer.OrdinalIgnoreCase);
    private readonly EfficiencyModeService _efficiencyMode = new();

    public static IReadOnlyList<UsagePeriod> UsagePeriods { get; } =
    [
        new("10 min", AppUsageHistoryService.RecentPeriod, TimeSpan.FromSeconds(2)),
        new("1 h", TimeSpan.FromHours(1), TimeSpan.FromMinutes(1)),
        new("6 h", TimeSpan.FromHours(6), TimeSpan.FromMinutes(2)),
        new("24 h", AppUsageHistoryService.MinutesPeriod, TimeSpan.FromMinutes(5)),
        new("7 d", TimeSpan.FromDays(7), TimeSpan.FromHours(1))
    ];

    public UsagePeriod SelectedUsagePeriod
    {
        get => _selectedUsagePeriod;
        set
        {
            if (value is not null && SetProperty(ref _selectedUsagePeriod, value))
            {
                _usageSelectionTime = null;
                RefreshUsagePeriod();
            }
        }
    }

    public bool UsageOnBatteryOnly
    {
        get => _usageOnBatteryOnly;
        set
        {
            if (SetProperty(ref _usageOnBatteryOnly, value))
            {
                RefreshUsagePeriod();
            }
        }
    }

    public ICommand SelectUsageRangeCommand => _selectUsageRangeCommand ??= new RelayCommand(parameter =>
    {
        TimeSpan slot = SelectedUsagePeriod.Slot;
        _usageSelectionTime = parameter is GraphSelection selection
            ? (_usageStart + slot * selection.First, _usageStart + slot * (selection.Last + 1))
            : null;
        RefreshUsagePeriod();
    });

    // Shows the clicked app on the graph; a second click hides it.
    public ICommand SelectUsageAppCommand => _selectUsageAppCommand ??= new RelayCommand(parameter =>
    {
        if (parameter is AppUsageRow { IsApp: true } app)
        {
            _selectedUsageApp = IsSelectedApp(app.Name) ? null : app.Name;
            RefreshUsagePeriod();
        }
    });

    public ICommand ToggleEfficiencyModeCommand => _toggleEfficiencyModeCommand ??= new RelayCommand(parameter =>
    {
        if (parameter is AppUsageRow { IsApp: true } app)
        {
            CommandResult result = ProcessUsageInfo.IsSystemName(app.Name)
                ? new CommandResult { Message = $"{app.Name} is part of Windows and stays as it is." }
                : _efficiencyMode.Toggle(app.Name, _processStatsService.FindProcesses(app.Name));
            Notify(result.Message);
            RefreshUsagePeriod();
        }
    });

    public ObservableCollection<AppUsageItem> UsageApps { get; } = [];
    public ObservableCollection<AppUsageItem> UsageGpuApps { get; } = [];
    public IReadOnlyList<double?>? UsageAppValues { get; private set; }
    public IReadOnlyList<double?> UsageCpuValues { get; private set; } = [];
    public IReadOnlyList<double?> UsageGpuValues { get; private set; } = [];
    public IReadOnlyList<UsagePeakInfo> UsageCpuPeaks { get; private set; } = [];
    public IReadOnlyList<UsagePeakInfo> UsageGpuPeaks { get; private set; } = [];
    public IReadOnlyList<string> UsageTimeLabels { get; private set; } = [];
    public GraphSelection? UsageSelection { get; private set; }
    public int UsageSlotCount => (int)(SelectedUsagePeriod.Length / SelectedUsagePeriod.Slot);
    public string UsageListTitle => UsageOnBatteryOnly ? "Battery Use (estimate)" : "CPU Drivers";
    public string UsageGpuEmptyText => UsageGpuApps.Count == 0 ? "No GPU use by apps recorded here." : string.Empty;
    public string UsageRangeText { get; private set; } = string.Empty;
    public string UsageSummaryText { get; private set; } = string.Empty;

    private void RefreshUsagePeriod(bool force = true)
    {
        DateTimeOffset now = DateTimeOffset.Now;
        if (!IsUsageDetailsVisible ||
            (!force && SelectedUsagePeriod.Length > AppUsageHistoryService.RecentPeriod && (now - _lastUsagePeriodRefresh).Duration() < LongPeriodRefreshInterval))
        {
            return;
        }

        _lastUsagePeriodRefresh = now;
        TimeSpan slot = SelectedUsagePeriod.Slot;
        // Whole slots, so the graph moves one point at a time instead of changing shape on every refresh.
        DateTimeOffset end = new DateTimeOffset((now.UtcTicks / slot.Ticks + 1) * slot.Ticks, TimeSpan.Zero).ToLocalTime();
        _usageStart = end - SelectedUsagePeriod.Length;
        AppUsageHistoryService history = _processStatsService.UsageHistory;
        bool isWeek = SelectedUsagePeriod.Length > AppUsageHistoryService.MinutesPeriod;
        IReadOnlyList<UsageSlice> slices = history.GetSlices(isWeek ? _usageStart - SelectedUsagePeriod.Length : _usageStart);

        SensorSample?[] slots = AppUsageHistoryService.BuildSlots(slices, _usageStart, slot, UsageSlotCount);
        UsageCpuValues = slots.Select(sample => sample?.CpuUsagePercent).ToArray();
        UsageGpuValues = slots.Select(sample => sample?.GpuUsagePercent).ToArray();
        UsageCpuPeaks = BuildUsagePeaks(slots, sample => sample.CpuUsagePercent, sample => sample.TopCpuProcessName, includeProcessName: true);
        UsageGpuPeaks = BuildUsagePeaks(slots, sample => sample.GpuUsagePercent, sample => sample.TopGpuProcessName, includeProcessName: true);
        UsageTimeLabels = SelectedUsagePeriod.Length <= AppUsageHistoryService.RecentPeriod
            ? ["10m", "8m", "6m", "4m", "2m", "Now"]
            : SelectedUsagePeriod.Length > AppUsageHistoryService.MinutesPeriod
                ? [.. Enumerable.Range(0, 7).Select(i => _usageStart.AddDays(i).ToString("ddd")), "Now"]
                : [.. Enumerable.Range(0, 5).Select(i => (_usageStart + SelectedUsagePeriod.Length * (i / 5d)).ToString("HH:mm")), "Now"];

        if (_usageSelectionTime is { } time && time.End <= _usageStart)
        {
            _usageSelectionTime = null; // It moved out of the graph on the left.
        }

        UsageSelection = _usageSelectionTime is { } selected
            ? new GraphSelection(
                Math.Max(0, (int)Math.Round((selected.Start - _usageStart) / slot)),
                Math.Max(0, (int)Math.Round((selected.End - _usageStart) / slot) - 1))
            : null;

        (DateTimeOffset from, DateTimeOffset to) = _usageSelectionTime ?? (_usageStart, end);
        AppUsageReport report = AppUsageHistoryService.BuildReport(slices, from, to, UsageOnBatteryOnly, history.DrainModel);
        AppUsageReport? lastWeek = isWeek && _usageSelectionTime is null
            ? AppUsageHistoryService.BuildReport(slices, from - SelectedUsagePeriod.Length, from, UsageOnBatteryOnly, history.DrainModel, allApps: true)
            : null;
        if (!report.Rows.Any(row => IsSelectedApp(row.Name)))
        {
            _selectedUsageApp = null; // Without its row there is nothing to click to hide the line again.
        }

        UpdateItems(UsageApps, report.Rows.Select(row => row with
        {
            IsSelected = IsSelectedApp(row.Name),
            IsEfficient = row.IsApp && _efficiencyMode.IsOn(_processStatsService.FindProcesses(row.Name)),
            LastWeek = row.IsApp && lastWeek?.Duration >= MinLastWeek
                ? lastWeek.Rows.FirstOrDefault(old => old.Name.Equals(row.Name, StringComparison.OrdinalIgnoreCase)) ?? new AppUsageRow(row.Name, 0, 0, TimeSpan.Zero, 0, 0, 0, true)
                : null
        }));
        UpdateItems(UsageGpuApps, AppUsageHistoryService.BuildGpuRows(slices, from, to, UsageOnBatteryOnly));
        UsageAppValues = _selectedUsageApp is { } app ? AppUsageHistoryService.BuildAppSlots(slices, _usageStart, slot, UsageSlotCount, app) : null;
        string timeFormat = slot < TimeSpan.FromMinutes(1) ? "HH:mm:ss" : isWeek ? "ddd HH:mm" : "HH:mm";
        UsageRangeText = _usageSelectionTime is null
            ? $"Last {SelectedUsagePeriod.Name}"
            : $"{from.ToString(timeFormat)} - {to.ToString(timeFormat)} ({AppUsageRow.FormatDuration(to - from)})";
        UsageSummaryText = FormatUsageSummary(report, lastWeek);

        foreach (string property in new[]
        {
            nameof(UsageSlotCount), nameof(UsageCpuValues), nameof(UsageGpuValues), nameof(UsageCpuPeaks), nameof(UsageGpuPeaks),
            nameof(UsageTimeLabels), nameof(UsageSelection), nameof(UsageListTitle), nameof(UsageRangeText), nameof(UsageSummaryText),
            nameof(UsageAppValues), nameof(UsageGpuEmptyText)
        })
        {
            OnPropertyChanged(property);
        }

        NotifyUsageDetailMetricsChanged();
    }

    private string FormatUsageSummary(AppUsageReport report, AppUsageReport? lastWeek)
    {
        if (report.Duration == TimeSpan.Zero)
        {
            return UsageOnBatteryOnly ? "No time on battery recorded here." : "Nothing recorded here yet.";
        }

        if (UsageOnBatteryOnly)
        {
            return report.DrainWattHours > 0
                ? $"{AppUsageRow.FormatDuration(report.BatteryDuration)} on battery used {report.DrainWattHours:N1} Wh{(lastWeek?.DrainWattHours > 0 ? $" (week before: {lastWeek.DrainWattHours:N1} Wh)" : "")}. {_processStatsService.UsageHistory.DrainModel.Describe()}"
                : "Windows reported no battery drain here.";
        }

        if (_usageSelectionTime is not null)
        {
            return "Click the graph to show the whole period.";
        }

        return IsBackgroundRecordingEnabled || SelectedUsagePeriod == UsagePeriods[0]
            ? "Drag over the graph to pick a time."
            : "Background readings are off: only time with the dashboard open is recorded.";
    }

    // The two names on the dashboard card.
    private void RefreshRecentCpuDrivers(DateTimeOffset now)
    {
        DateTimeOffset start = now - CpuDriverRecentWindow;
        _recentCpuDrivers = AppUsageHistoryService.BuildReport(_processStatsService.UsageHistory.GetSlices(start), start, now, batteryOnly: false, _processStatsService.UsageHistory.DrainModel)
            .Rows.Where(row => row.IsApp).Take(2).ToArray();
        OnPropertyChanged(nameof(PrimaryCpuDriverText));
        OnPropertyChanged(nameof(SecondaryCpuDriverText));
        OnPropertyChanged(nameof(PrimaryCpuDriverToolTip));
        OnPropertyChanged(nameof(SecondaryCpuDriverToolTip));
    }

    private bool IsSelectedApp(string name) => name.Equals(_selectedUsageApp, StringComparison.OrdinalIgnoreCase);

    private static void UpdateItems(ObservableCollection<AppUsageItem> items, IEnumerable<AppUsageRow> rows)
    {
        int count = 0;
        foreach (AppUsageRow row in rows)
        {
            if (count < items.Count)
            {
                items[count].Row = row;
            }
            else
            {
                items.Add(new AppUsageItem(row));
            }

            count++;
        }

        while (items.Count > count)
        {
            items.RemoveAt(items.Count - 1);
        }
    }

    // Names the app when one keeps the CPU busy on battery, at most every two hours per app.
    private void CheckAppDrainAlert(bool pluggedIn, DateTimeOffset now)
    {
        int threshold = _settingsService.Current.AppDrainAlertPercent;
        if (threshold <= 0 || pluggedIn)
        {
            return;
        }

        AppUsageHistoryService history = _processStatsService.UsageHistory;
        if (AppDrainAlertRules.Check(history.GetSlices(now - AppDrainAlertRules.Window), now, threshold, history.DrainModel) is { } app &&
            now - _lastAppDrainAlerts.GetValueOrDefault(app.Name) >= AppDrainAlertCooldown)
        {
            _lastAppDrainAlerts[app.Name] = now;
            Notify(AppDrainAlertRules.Describe(app));
        }
    }
}

using System.Collections.ObjectModel;
using System.Windows.Input;
using PowerTray.Models;
using PowerTray.Services;

namespace PowerTray.ViewModels;

public sealed record UsagePeriod(string Name, TimeSpan Length, TimeSpan Slot);

// The CPU / GPU details page: the chosen period, the part of it selected on the graph, and the apps that ran in it.
public sealed partial class MainViewModel
{
    private static readonly TimeSpan LongPeriodRefreshInterval = TimeSpan.FromSeconds(10);
    private UsagePeriod _selectedUsagePeriod = UsagePeriods[0];
    private bool _usageOnBatteryOnly;
    private DateTimeOffset _usageStart;
    private DateTimeOffset _lastUsagePeriodRefresh;
    private (DateTimeOffset Start, DateTimeOffset End)? _usageSelectionTime;
    private ICommand? _selectUsageRangeCommand;

    public static IReadOnlyList<UsagePeriod> UsagePeriods { get; } =
    [
        new("10 min", AppUsageHistoryService.RecentPeriod, TimeSpan.FromSeconds(2)),
        new("1 h", TimeSpan.FromHours(1), TimeSpan.FromMinutes(1)),
        new("6 h", TimeSpan.FromHours(6), TimeSpan.FromMinutes(2)),
        new("24 h", AppUsageHistoryService.LongestPeriod, TimeSpan.FromMinutes(5))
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

    public ObservableCollection<AppUsageRow> UsageApps { get; } = [];
    public IReadOnlyList<double?> UsageCpuValues { get; private set; } = [];
    public IReadOnlyList<double?> UsageGpuValues { get; private set; } = [];
    public IReadOnlyList<UsagePeakInfo> UsageCpuPeaks { get; private set; } = [];
    public IReadOnlyList<UsagePeakInfo> UsageGpuPeaks { get; private set; } = [];
    public IReadOnlyList<string> UsageTimeLabels { get; private set; } = [];
    public GraphSelection? UsageSelection { get; private set; }
    public int UsageSlotCount => (int)(SelectedUsagePeriod.Length / SelectedUsagePeriod.Slot);
    public string UsageListTitle => UsageOnBatteryOnly ? "Battery Use (estimate)" : "CPU Drivers";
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
        IReadOnlyList<UsageSlice> slices = _processStatsService.UsageHistory.GetSlices(_usageStart);

        SensorSample?[] slots = AppUsageHistoryService.BuildSlots(slices, _usageStart, slot, UsageSlotCount);
        UsageCpuValues = slots.Select(sample => sample?.CpuUsagePercent).ToArray();
        UsageGpuValues = slots.Select(sample => sample?.GpuUsagePercent).ToArray();
        UsageCpuPeaks = BuildUsagePeaks(slots, sample => sample.CpuUsagePercent, sample => sample.TopCpuProcessName, includeProcessName: true);
        UsageGpuPeaks = BuildUsagePeaks(slots, sample => sample.GpuUsagePercent, sample => sample.TopGpuProcessName, includeProcessName: true);
        UsageTimeLabels = SelectedUsagePeriod.Length <= AppUsageHistoryService.RecentPeriod
            ? ["10m", "8m", "6m", "4m", "2m", "Now"]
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
        AppUsageReport report = AppUsageHistoryService.BuildReport(slices, from, to, UsageOnBatteryOnly);
        ReplaceIfChanged(UsageApps, report.Rows, AreAppUsageRowsEquivalent);
        string timeFormat = slot < TimeSpan.FromMinutes(1) ? "HH:mm:ss" : "HH:mm";
        UsageRangeText = _usageSelectionTime is null
            ? $"Last {SelectedUsagePeriod.Name}"
            : $"{from.ToString(timeFormat)} - {to.ToString(timeFormat)} ({AppUsageRow.FormatDuration(to - from)})";
        UsageSummaryText = FormatUsageSummary(report);

        foreach (string property in new[]
        {
            nameof(UsageSlotCount), nameof(UsageCpuValues), nameof(UsageGpuValues), nameof(UsageCpuPeaks), nameof(UsageGpuPeaks),
            nameof(UsageTimeLabels), nameof(UsageSelection), nameof(UsageListTitle), nameof(UsageRangeText), nameof(UsageSummaryText)
        })
        {
            OnPropertyChanged(property);
        }

        NotifyUsageDetailMetricsChanged();
    }

    private string FormatUsageSummary(AppUsageReport report)
    {
        if (report.Duration == TimeSpan.Zero)
        {
            return UsageOnBatteryOnly ? "No time on battery recorded here." : "Nothing recorded here yet.";
        }

        if (UsageOnBatteryOnly)
        {
            return report.DrainWattHours > 0
                ? $"{AppUsageRow.FormatDuration(report.BatteryDuration)} on battery used {report.DrainWattHours:N1} Wh."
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
        _recentCpuDrivers = AppUsageHistoryService.BuildReport(_processStatsService.UsageHistory.GetSlices(start), start, now, batteryOnly: false)
            .Rows.Where(row => row.IsApp).Take(2).ToArray();
        OnPropertyChanged(nameof(PrimaryCpuDriverText));
        OnPropertyChanged(nameof(SecondaryCpuDriverText));
        OnPropertyChanged(nameof(PrimaryCpuDriverToolTip));
        OnPropertyChanged(nameof(SecondaryCpuDriverToolTip));
    }

    private static bool AreAppUsageRowsEquivalent(AppUsageRow left, AppUsageRow right) =>
        left.ToolTipText == right.ToolTipText && left.ShareText == right.ShareText && Math.Round(left.BarPercent) == Math.Round(right.BarPercent);
}

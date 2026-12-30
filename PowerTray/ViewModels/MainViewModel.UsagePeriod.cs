using System.Collections.ObjectModel;
using System.Windows.Input;
using PowerTray.Models;
using PowerTray.Services;

namespace PowerTray.ViewModels;

public sealed record UsagePeriod(string Name, TimeSpan Length, TimeSpan Slot)
{
    public override string ToString() => Name;
}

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

public enum DashboardPage
{
    Now,
    Watts,
    Apps,
    History
}

// The Apps tab: the chosen period, the part of it selected on the graph, and the apps that ran in it.
public sealed partial class MainViewModel
{
    private static readonly TimeSpan LongPeriodRefreshInterval = TimeSpan.FromSeconds(10);
    private static readonly TimeSpan MinExtraTime = TimeSpan.FromMinutes(5);
    private static readonly TimeSpan MinLastWeek = TimeSpan.FromHours(1);
    private UsagePeriod _selectedUsagePeriod = UsagePeriods[0];
    private bool _usageOnBatteryOnly;
    private DateTimeOffset _usageStart;
    private DateTimeOffset _lastUsagePeriodRefresh;
    private (DateTimeOffset Start, DateTimeOffset End)? _usageSelectionTime;
    private ICommand? _selectUsageRangeCommand;
    private ICommand? _selectUsageAppCommand;
    private ICommand? _toggleEfficiencyModeCommand;
    private ICommand? _toggleSlowCommand;
    private ICommand? _showTopDrainCommand;
    private ICommand? _toggleEfficiencyOnBatteryCommand;
    // Slowed by hand, until the app or PowerTray closes. The remembered ones are in the settings.
    private readonly HashSet<string> _slowedByHand = new(StringComparer.OrdinalIgnoreCase);
    // Slowed because the battery is low, until plugged in, used again or playing sound.
    private readonly HashSet<string> _slowedWhileLow = new(StringComparer.OrdinalIgnoreCase);
    // The user turned those off by hand: left alone until plugged in.
    private readonly HashSet<string> _keptFast = new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<string> _toldSlowedWhileLow = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, DateTimeOffset> _slowedAt = new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<string> _effectsReported = new(StringComparer.OrdinalIgnoreCase);
    private ForegroundWatch? _foreground;
    private bool _usageAwayOnly;
    private string? _selectedUsageApp;
    private DateTimeOffset _nextWeeklyReportCheck;
    private static readonly TimeSpan AppDrainAlertCooldown = TimeSpan.FromHours(2);
    private readonly Dictionary<string, DateTimeOffset> _lastAppDrainAlerts = new(StringComparer.OrdinalIgnoreCase);
    private readonly EfficiencyModeService _efficiencyMode = new();

    public event EventHandler<string>? WeeklyReportRequested;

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

    public bool UsageAwayOnly
    {
        get => _usageAwayOnly;
        set
        {
            if (SetProperty(ref _usageAwayOnly, value))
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
        if (parameter is not AppUsageRow { IsApp: true } app)
        {
            return;
        }

        if (_efficiencyMode.IsOn(app.Name))
        {
            _slowedByHand.Remove(app.Name);
            if (_slowedWhileLow.Remove(app.Name))
            {
                _keptFast.Add(app.Name);
            }

            _efficiencyMode.Restore(app.Name);
            _slowedAt.Remove(app.Name);
            Notify($"Efficiency mode off for {app.Name}.");
            RefreshUsagePeriod();
        }
        else
        {
            SlowDownApp(app.Name);
        }
    });

    public ICommand ToggleEfficiencyOnBatteryCommand => _toggleEfficiencyOnBatteryCommand ??= new RelayCommand(parameter =>
    {
        if (parameter is not AppUsageRow { IsApp: true } app)
        {
            return;
        }

        List<string> remembered = _settingsService.Current.EfficiencyModeAppsOnBattery;
        if (remembered.RemoveAll(name => name.Equals(app.Name, StringComparison.OrdinalIgnoreCase)) > 0)
        {
            Notify($"{app.Name} keeps its normal speed on battery.");
        }
        else if (WhyNotSlowDown(app.Name) is { } reason)
        {
            Notify(reason);
            return;
        }
        else
        {
            remembered.Add(app.Name);
            _slowedByHand.Remove(app.Name);
            Notify($"{app.Name} runs in Efficiency mode whenever the laptop is on battery.");
        }

        _settingsService.Save(_settingsService.Current);
        UpdateEfficiencyMode(Battery.IsPluggedIn);
        RefreshUsagePeriod();
    });

    // The button of a row. For a remembered app it ends that; the right-click menu sets it.
    public ICommand ToggleSlowCommand => _toggleSlowCommand ??= new RelayCommand(parameter =>
    {
        ICommand command = parameter is AppUsageRow { IsRemembered: true } ? ToggleEfficiencyOnBatteryCommand : ToggleEfficiencyModeCommand;
        command.Execute(parameter);
        RefreshTopDrain(DateTimeOffset.Now);
    });

    public ICommand ShowTopDrainCommand => _showTopDrainCommand ??= new RelayCommand(() =>
    {
        if (TopDrain is { } app)
        {
            ShowAppUsage(app.Name);
        }
    });

    public bool IsSlowedOnBattery(string app) => _settingsService.Current.EfficiencyModeAppsOnBattery.Contains(app, StringComparer.OrdinalIgnoreCase);

    public bool CanSlowDown(string app) => !_efficiencyMode.IsOn(app) && WhyNotSlowDown(app) is null;

    public void SlowDownApp(string app)
    {
        string? reason = WhyNotSlowDown(app);
        if (reason is null)
        {
            _slowedByHand.Add(app);
            SlowDown(app);
        }

        Notify(reason ?? $"Efficiency mode on for {app}.");
        RefreshUsagePeriod();
    }

    // Opens the Apps tab with the last 10 minutes and this app's line.
    public void ShowAppUsage(string app) => ShowUsage(UsagePeriods[0], app);

    // The numbers behind the weekly report.
    public void ShowWeek()
    {
        UsageOnBatteryOnly = true;
        UsageAwayOnly = false;
        ShowUsage(UsagePeriods[^1]);
    }

    private void ShowUsage(UsagePeriod period, string? app = null, (DateTimeOffset, DateTimeOffset)? selection = null)
    {
        ShowPage(DashboardPage.Apps);
        SelectedUsageView = 0;
        SelectedUsagePeriod = period;
        _usageSelectionTime = selection;
        _selectedUsageApp = app;
        RefreshUsagePeriod();
    }

    // Once a week, on the first reading of the week with the user at the PC.
    private void CheckWeeklyReport(DateTimeOffset now)
    {
        if (!_settingsService.Current.EnableWeeklyReport || now < _nextWeeklyReportCheck || !WeeklyReport.IsDue(_settingsService.Current.LastWeeklyReport, now))
        {
            return;
        }

        AppUsageHistoryService history = _processStatsService.UsageHistory;
        if (history.GetSlices(now - TimeSpan.FromMinutes(1)).LastOrDefault() is not { Away: false })
        {
            return;
        }

        _nextWeeklyReportCheck = now.AddHours(1); // Too little time on battery so far: it can still come later this week.
        if (WeeklyReport.Describe(history.GetSlices(now - WeeklyReport.Period * 2), now, history.DrainModel) is { } report)
        {
            _settingsService.Current.LastWeeklyReport = now;
            _settingsService.Save(_settingsService.Current);
            LogService.Info(report);
            WeeklyReportRequested?.Invoke(this, report);
        }
    }

    private string? WhyNotSlowDown(string app)
    {
        IReadOnlyList<(int, long)> processes = _processStatsService.FindProcesses(app);
        return ProcessUsageInfo.IsSystemName(app) ? $"{app} is part of Windows and stays as it is."
            : processes.Count == 0 ? $"{app} is not running now."
            : !EfficiencyModeService.CanChange(processes) ? $"Windows does not allow PowerTray to change {app}."
            : null;
    }

    // Runs after every process reading, so processes that an app starts later are slowed too.
    private void UpdateEfficiencyMode(bool pluggedIn)
    {
        UpdateSlowedWhileLow(pluggedIn);
        string[] wanted = _slowedByHand.Concat(_slowedWhileLow).Concat(pluggedIn ? [] : _settingsService.Current.EfficiencyModeAppsOnBattery).ToArray();
        foreach (string app in _efficiencyMode.Apps.Except(wanted, StringComparer.OrdinalIgnoreCase))
        {
            _efficiencyMode.Restore(app);
            _slowedAt.Remove(app);
        }

        if (!IsMonitoringPaused) // While paused there is no process list to go by.
        {
            foreach (string app in wanted)
            {
                SlowDown(app);
            }

            _slowedByHand.RemoveWhere(app => !_efficiencyMode.IsOn(app));
            ReportEffects(DateTimeOffset.Now);
        }
    }

    private void SlowDown(string app)
    {
        _efficiencyMode.SlowDown(app, _processStatsService.FindProcesses(app));
        if (!_efficiencyMode.IsOn(app))
        {
            _slowedAt.Remove(app);
        }
        else if (_slowedAt.TryAdd(app, DateTimeOffset.Now))
        {
            _effectsReported.Remove(app);
        }
    }

    // Below the chosen battery level: busy apps that nobody uses at the moment.
    private void UpdateSlowedWhileLow(bool pluggedIn)
    {
        int limit = _settingsService.Current.SlowBackgroundAppsBelowPercent;
        if (pluggedIn || limit <= 0)
        {
            _slowedWhileLow.Clear();
            _keptFast.Clear();
            _toldSlowedWhileLow.Clear();
            return;
        }

        if (IsMonitoringPaused || Battery.Percentage <= 0 || Battery.Percentage >= limit)
        {
            return;
        }

        DateTimeOffset now = DateTimeOffset.Now;
        AppUsageHistoryService history = _processStatsService.UsageHistory;
        HashSet<string> inUse = NamesOf(_foreground?.UsedWithin(BatteryTimeRules.BusyWindow) ?? []);
        string[] busy = BatteryTimeRules.FindIdleDrainers(history.GetSlices(now - BatteryTimeRules.BusyWindow), now, inUse)
            .Where(app => !_slowedWhileLow.Contains(app) && !_keptFast.Contains(app) && CanSlowDown(app))
            .ToArray();
        if (busy.Length == 0 && _slowedWhileLow.Count == 0)
        {
            return;
        }

        // Not knowing who plays sound, leave everything as it is.
        HashSet<string>? playing = AudioSessions.GetActiveProcessIds() is { } ids ? NamesOf(ids) : null;
        _slowedWhileLow.RemoveWhere(app => inUse.Contains(app) || playing?.Contains(app) == true);
        string[] added = playing is null ? [] : busy.Where(app => !playing.Contains(app)).ToArray();
        _slowedWhileLow.UnionWith(added);
        added = added.Where(_toldSlowedWhileLow.Add).ToArray(); // Once per app and time on battery.
        if (added.Length > 0)
        {
            Notify($"Battery below {limit}%: {string.Join(", ", added)} now {(added.Length == 1 ? "runs" : "run")} in Efficiency mode while you are not using {(added.Length == 1 ? "it" : "them")}.");
        }
    }

    private HashSet<string> NamesOf(IEnumerable<int> processIds) =>
        processIds.Select(_processStatsService.FindName).OfType<string>().ToHashSet(StringComparer.OrdinalIgnoreCase);

    // At once, not at the next reading: the user is waiting for this app now.
    private void OnForegroundChanged(object? sender, int processId)
    {
        if (_slowedWhileLow.Count > 0 && _processStatsService.FindName(processId) is { } app && _slowedWhileLow.Remove(app) &&
            !_slowedByHand.Contains(app) && !IsSlowedOnBattery(app))
        {
            _efficiencyMode.Restore(app);
            _slowedAt.Remove(app);
        }
    }

    private SlowdownEffect? GetEffect(string app, DateTimeOffset now)
    {
        AppUsageHistoryService history = _processStatsService.UsageHistory;
        return _slowedAt.TryGetValue(app, out DateTimeOffset slowedAt)
            ? BatteryTimeRules.CompareSlowdown(history.GetSlices(slowedAt - BatteryTimeRules.ComparedTime), app, slowedAt, now, history.DrainModel)
            : null;
    }

    // Tells once, after 10 minutes, what slowing an app down by hand did.
    private void ReportEffects(DateTimeOffset now)
    {
        foreach (string app in _slowedByHand.Where(app => _slowedAt.TryGetValue(app, out DateTimeOffset at) && now - at >= BatteryTimeRules.ComparedTime && _effectsReported.Add(app)).ToArray())
        {
            if (GetEffect(app, now) is { } effect)
            {
                Notify($"{app} since Efficiency mode: {effect.Text}.");
            }
        }
    }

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
    public string UsageStatsText => IsGpuView
        ? $"Now {GpuNowDetailText}  |  Average {GpuAverageDetailText}  |  Highest {GpuMaxDetailText}  |  Above 50%: {GpuTimeAbove50Text}  |  Recorded: {GpuRecordedDetailText}"
        : $"Now {CpuNowDetailText}  |  Average {CpuAverageDetailText}  |  Highest {CpuMaxDetailText}  |  Above 50%: {CpuTimeAbove50Text}  |  Recorded: {CpuRecordedDetailText}";
    public AppUsageRow? TopDrain { get; private set; }
    public bool HasTopDrain => TopDrain is not null;
    public bool TopDrainGainsTime => TopDrain?.ExtraTime >= MinExtraTime;
    public string TopDrainText => TopDrain is not { } app ? "No busy apps now"
        : TopDrainGainsTime ? $"{app.ExtraTimeText} without {app.Name}"
        : $"Busiest app: {app.Name}";
    public string TopDrainDetailText => TopDrain is not { } app ? string.Empty
        : TopDrainGainsTime ? "If you close it, going by the last 10 minutes"
        : $"{app.AveragePercent:N1}% CPU over the last 2 minutes";
    public string UsageGpuEmptyText => UsageGpuApps.Count == 0 ? "No GPU use by apps recorded here." : string.Empty;
    public string UsageExtraTimeText { get; private set; } = string.Empty;
    public string UsageRangeText { get; private set; } = string.Empty;
    public string UsageSummaryText { get; private set; } = string.Empty;
    // Only where the list shows battery use.
    public string? UsageSummaryToolTip => UsageOnBatteryOnly ? _processStatsService.UsageHistory.DrainModel.Describe() : null;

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
        IReadOnlyList<UsageSlice> allSlices = history.GetSlices(isWeek ? _usageStart - SelectedUsagePeriod.Length : _usageStart);
        IReadOnlyList<UsageSlice> slices = allSlices;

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
        if (UsageAwayOnly)
        {
            slices = slices.Where(slice => slice.Away).ToArray(); // For the lists only: the graph above keeps all of the time.
        }

        AppUsageReport report = AppUsageHistoryService.BuildReport(slices, from, to, UsageOnBatteryOnly, history.DrainModel);
        AppUsageReport? lastWeek = isWeek && _usageSelectionTime is null
            ? AppUsageHistoryService.BuildReport(slices, from - SelectedUsagePeriod.Length, from, UsageOnBatteryOnly, history.DrainModel, allApps: true)
            : null;
        if (!report.Rows.Any(row => IsSelectedApp(row.Name)))
        {
            _selectedUsageApp = null; // Without its row there is nothing to click to hide the line again.
        }

        IReadOnlyDictionary<string, TimeSpan> extraTimes = GetExtraTimes(now);
        KeyValuePair<string, TimeSpan> best = BestToClose(extraTimes);
        UsageExtraTimeText = best.Value >= MinExtraTime ? $"Close {best.Key}: about +{AppUsageRow.FormatMinutes(best.Value)}" : string.Empty;
        UpdateItems(UsageApps, report.Rows.Select(row => row with
        {
            IsSelected = IsSelectedApp(row.Name),
            IsEfficient = row.IsApp && _efficiencyMode.IsOn(row.Name),
            IsRemembered = row.IsApp && IsSlowedOnBattery(row.Name),
            Effect = row.IsApp ? GetEffect(row.Name, now) : null,
            ExtraTime = row.IsApp ? extraTimes.GetValueOrDefault(row.Name) : TimeSpan.Zero,
            LastWeek = row.IsApp && lastWeek?.Duration >= MinLastWeek
                ? lastWeek.Rows.FirstOrDefault(old => old.Name.Equals(row.Name, StringComparison.OrdinalIgnoreCase)) ?? new AppUsageRow(row.Name, 0, 0, TimeSpan.Zero, 0, 0, 0, true)
                : null
        }));
        UpdateItems(UsageGpuApps, AppUsageHistoryService.BuildGpuRows(slices, from, to, UsageOnBatteryOnly));
        UsageAppValues = _selectedUsageApp is { } app ? AppUsageHistoryService.BuildAppSlots(allSlices, _usageStart, slot, UsageSlotCount, app) : null;
        string timeFormat = slot < TimeSpan.FromMinutes(1) ? "HH:mm:ss" : isWeek ? "ddd HH:mm" : "HH:mm";
        UsageRangeText = _usageSelectionTime is null
            ? $"Last {SelectedUsagePeriod.Name}"
            : $"{from.ToString(timeFormat)} - {to.ToString(timeFormat)} ({AppUsageRow.FormatDuration(to - from)})";
        UsageSummaryText = FormatUsageSummary(report, lastWeek);

        foreach (string property in new[]
        {
            nameof(UsageSlotCount), nameof(UsageCpuValues), nameof(UsageGpuValues), nameof(UsageCpuPeaks), nameof(UsageGpuPeaks),
            nameof(UsageTimeLabels), nameof(UsageSelection), nameof(UsageRangeText), nameof(UsageSummaryText),
            nameof(UsageAppValues), nameof(UsageGpuEmptyText), nameof(UsageExtraTimeText), nameof(UsageSummaryToolTip), nameof(UsageStatsText)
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
            return UsageAwayOnly ? $"No time away{(UsageOnBatteryOnly ? " on battery" : "")} recorded here (screen off or Windows locked)." : UsageOnBatteryOnly ? "No time on battery recorded here." : "Nothing recorded here yet.";
        }

        if (UsageOnBatteryOnly)
        {
            return report.DrainWattHours > 0
                ? $"{AppUsageRow.FormatDuration(report.BatteryDuration)}{(UsageAwayOnly ? " away" : "")} on battery used {report.DrainWattHours:N1} Wh{(lastWeek?.DrainWattHours > 0 ? $" (week before: {lastWeek.DrainWattHours:N1} Wh)" : "")}.{(_processStatsService.UsageHistory.DrainModel.Learned() is null ? $" {_processStatsService.UsageHistory.DrainModel.Describe()}" : "")}"
                : "Windows reported no battery drain here.";
        }

        if (UsageAwayOnly)
        {
            return $"{AppUsageRow.FormatDuration(report.Duration)} with the screen off or Windows locked.";
        }

        if (_usageSelectionTime is not null)
        {
            return "Click the graph to show the whole period.";
        }

        return IsBackgroundRecordingEnabled || SelectedUsagePeriod == UsagePeriods[0]
            ? "Drag over the graph to pick a time."
            : "Background readings are off: only time with the dashboard open is recorded.";
    }

    private static KeyValuePair<string, TimeSpan> BestToClose(IReadOnlyDictionary<string, TimeSpan> extraTimes) =>
        extraTimes.Where(app => !ProcessUsageInfo.IsSystemName(app.Key)).DefaultIfEmpty().MaxBy(app => app.Value);

    // The line on the Now tab: what to close for more battery time, else the busiest app.
    private void RefreshTopDrain(DateTimeOffset now)
    {
        if (!IsNowPageVisible || !IsDashboardVisible || !ShowTopDrain)
        {
            return;
        }

        AppUsageHistoryService history = _processStatsService.UsageHistory;
        DateTimeOffset start = now - CpuDriverRecentWindow;
        AppUsageRow[] apps = AppUsageHistoryService.BuildReport(history.GetSlices(start), start, now, batteryOnly: false, history.DrainModel).Rows.Where(row => row.IsApp).ToArray();
        KeyValuePair<string, TimeSpan> best = BestToClose(GetExtraTimes(now));
        AppUsageRow? top = best.Value >= MinExtraTime
            ? apps.FirstOrDefault(row => row.Name.Equals(best.Key, StringComparison.OrdinalIgnoreCase)) ?? new AppUsageRow(best.Key, 0, 0, TimeSpan.Zero, 0, 0, 0, true)
            : apps.FirstOrDefault(row => row.AveragePercent >= 1);
        TopDrain = top is null ? null : top with
        {
            ExtraTime = best.Value >= MinExtraTime ? best.Value : TimeSpan.Zero,
            IsEfficient = _efficiencyMode.IsOn(top.Name),
            IsRemembered = IsSlowedOnBattery(top.Name)
        };
        foreach (string property in new[] { nameof(TopDrain), nameof(HasTopDrain), nameof(TopDrainGainsTime), nameof(TopDrainText), nameof(TopDrainDetailText) })
        {
            OnPropertyChanged(property);
        }
    }

    private IReadOnlyDictionary<string, TimeSpan> GetExtraTimes(DateTimeOffset now)
    {
        if (Battery.IsPluggedIn)
        {
            return new Dictionary<string, TimeSpan>();
        }

        AppUsageHistoryService history = _processStatsService.UsageHistory;
        double fullWattHours = (Battery.BatteryHealth.FullChargeCapacityMilliWattHours ?? Battery.BatteryHealth.DesignCapacityMilliWattHours ?? 0) / 1000d;
        return BatteryTimeRules.ExtraTimes(history.GetSlices(now - AppUsageHistoryService.RecentPeriod), now, fullWattHours * Battery.Percentage / 100, history.DrainModel);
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
            string message = AppDrainAlertRules.Describe(app, GetExtraTimes(now).GetValueOrDefault(app.Name));
            LogService.Info(message);
            StatusMessage = message;
            AppAlertRequested?.Invoke(this, (message, app.Name));
        }
    }
}

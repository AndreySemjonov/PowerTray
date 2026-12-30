using System.Collections.ObjectModel;
using System.Windows.Input;
using PowerTray.Models;
using PowerTray.Services;

namespace PowerTray.ViewModels;

public sealed record PastAlertRow(PastAlert Alert)
{
    public string TimeText => Alert.At.LocalDateTime.Date == DateTime.Today ? $"Today {Alert.At.LocalDateTime:HH:mm}" : $"{Alert.At.LocalDateTime:ddd d MMM HH:mm}";
    public string Title => Alert.Title;
    public string Text => Alert.Text;
}

// The History tab: a day or a week as cards and one large graph, one bar per day, battery health, or past alerts.
public sealed partial class MainViewModel
{
    private const int DaysInWeek = 7;
    private static readonly TimeSpan HistoryRefreshInterval = TimeSpan.FromMinutes(1);
    private int _historyView;
    private int _historyList;
    private DateTime _historyDate = DateTime.Today;
    private string _historyCard = BatteryCard;
    private (DateTimeOffset Start, DateTimeOffset End)? _historySelection;
    private DateTimeOffset _lastHistoryRefresh;
    private object? _historyRequest;
    private (int List, DateTimeOffset From, DateTimeOffset To)? _historyListOf;
    private ICommand? _openHistoryDayCommand;
    private ICommand? _moveHistoryCommand;
    private ICommand? _selectHistoryRangeCommand;
    private ICommand? _showHistoryAppCommand;

    // 0 one day, 1 a week, 2 three months, 3 battery health, 4 past alerts.
    public int HistoryView
    {
        get => _historyView;
        set
        {
            if (value >= 0 && SetProperty(ref _historyView, value))
            {
                _historySelection = null;
                foreach (string property in new[] { nameof(IsHistoryRange), nameof(IsHistoryMonths), nameof(IsHistoryHealth), nameof(IsHistoryAlerts) })
                {
                    OnPropertyChanged(property);
                }

                NotifyHistoryTitle();
                _ = RefreshHistoryAsync();
            }
        }
    }

    private bool IsHistoryWeek => HistoryView == 1;
    public bool IsHistoryRange => HistoryView is 0 or 1;
    public bool IsHistoryMonths => HistoryView == 2;
    public bool IsHistoryHealth => HistoryView == 3;
    public bool IsHistoryAlerts => HistoryView == 4;
    public IReadOnlyList<PastAlertRow> PastAlerts => _alertLog.NewestFirst.Select(alert => new PastAlertRow(alert)).ToArray();
    public string PastAlertsText => PastAlerts.Count == 0 ? "PowerTray has not told you anything yet. Settings > Alerts says what it looks for." : string.Empty;

    // The list below the graph: 0 apps, 1 Windows data, 2 sleep.
    public int HistoryList
    {
        get => _historyList;
        set
        {
            if (value >= 0 && SetProperty(ref _historyList, value))
            {
                OnPropertyChanged(nameof(IsHistoryApps));
                OnPropertyChanged(nameof(IsHistoryWindows));
                OnPropertyChanged(nameof(IsHistorySleep));
                OnPropertyChanged(nameof(HistoryListText));
                _ = LoadHistoryListAsync();
            }
        }
    }

    public bool IsHistoryApps => HistoryList == 0;
    public bool IsHistoryWindows => HistoryList == 1;
    public bool IsHistorySleep => HistoryList == 2;

    private int HistoryDays => IsHistoryWeek ? DaysInWeek : 1;
    private DateTimeOffset HistoryStart => new(_historyDate.AddDays(1 - HistoryDays));
    private DateTimeOffset HistoryEnd => new(_historyDate.AddDays(1));
    private TimeSpan HistorySlot => IsHistoryWeek ? TimeSpan.FromHours(1) : TimeSpan.FromMinutes(15);
    private bool IsHistoryToday => _historyDate == DateTime.Today;
    private (DateTimeOffset From, DateTimeOffset To) HistoryRange => _historySelection ?? (HistoryStart, HistoryEnd);

    public string HistoryDateText => IsHistoryWeek ? IsHistoryToday ? "Last 7 days" : $"{HistoryStart:d MMM} - {_historyDate:d MMM}"
        : IsHistoryToday ? "Today" : _historyDate.ToString("ddd d MMM");
    public bool CanShowNextHistory => !IsHistoryToday;

    public string HistoryTitle => HistoryView switch
    {
        0 => IsHistoryToday ? "Today" : _historyDate.ToString("dddd d MMMM"),
        1 => HistoryDateText,
        2 => "Battery used per day",
        3 => "Battery health",
        _ => "Past alerts"
    };

    public string HistorySummary => HistoryView switch
    {
        2 => "The last three months, sleep included. Click a day to open it.",
        3 => BatteryHealthTrendText,
        4 => "What PowerTray told you by itself, newest first. The last 100 are kept.",
        _ => DescribeHistoryRange()
    };

    public BatteryUsageSnapshot BatteryUsage { get; private set; } = new();
    public IReadOnlyList<BatteryDay> BatteryDays => BatteryUsage.Days;
    public ObservableCollection<RowItem<LiveCard>> HistoryCards { get; } = [];
    public TimeGraph? HistoryGraph { get; private set; }
    public IReadOnlyList<LiveFact> HistoryFacts { get; private set; } = [];
    // The colors on the bottom line of the graph that need a word.
    public IReadOnlyList<GraphBand> HistoryLegend { get; private set; } = [];
    public AppTable HistoryTable => field ??= new AppTable(ShowHistoryAppCommand, () => _ = RefreshHistoryAsync()) { Sort = AppColumn.Battery };
    public string HistoryListText => HistoryList switch
    {
        1 => "Share of the battery use Windows recorded in this time",
        2 => "Every sleep of a minute or more in this time",
        _ => _historyAppsText
    };

    private string _historyAppsText = string.Empty;

    public RowItem<LiveCard>? SelectedHistoryCard
    {
        get => HistoryCards.FirstOrDefault(item => item.Row.Kind == _historyCard) ?? HistoryCards.FirstOrDefault();
        set
        {
            if (value is not null && value.Row.Kind != _historyCard)
            {
                _historyCard = value.Row.Kind;
                HistoryTable.Sort = ColumnOf(_historyCard);
                _ = RefreshHistoryAsync();
            }
        }
    }

    public ICommand OpenHistoryDayCommand => _openHistoryDayCommand ??= new RelayCommand(parameter =>
    {
        if (parameter is DateOnly date)
        {
            HistoryView = 0;
            ShowHistoryDate(date.ToDateTime(TimeOnly.MinValue));
        }
    });

    // -1 back, 1 forward, 0 today. A week moves by whole weeks.
    public ICommand MoveHistoryCommand => _moveHistoryCommand ??= new RelayCommand(parameter =>
        ShowHistoryDate(int.Parse((string)parameter!) is var step and not 0 ? _historyDate.AddDays(step * HistoryDays) : DateTime.Today));

    public ICommand SelectHistoryRangeCommand => _selectHistoryRangeCommand ??= new RelayCommand(parameter =>
    {
        _historySelection = parameter is GraphSelection selection ? (HistoryStart + HistorySlot * selection.First, HistoryStart + HistorySlot * (selection.Last + 1)) : null;
        NotifyHistoryTitle();
        _ = RefreshHistoryAsync();
    });

    // The page of the app, with the time chosen here as far as the Apps tab goes back.
    private ICommand ShowHistoryAppCommand => _showHistoryAppCommand ??= new RelayCommand(parameter =>
    {
        if (parameter is AppUsageRow { IsApp: true } app)
        {
            DateTimeOffset now = DateTimeOffset.Now;
            (DateTimeOffset from, DateTimeOffset to) = HistoryRange;
            (UsagePeriod period, DateTimeOffset start, DateTimeOffset end) = FindOnGraph(from, (to < now ? to : now).AddTicks(-1), now);
            ShowUsage(period, app.Name, now - from < UsagePeriods[^1].Length ? (start, end) : null);
        }
    });

    public ObservableCollection<WindowsBatteryUsageInfo> HistoryWindowsApps { get; } = [];
    public string HistoryWindowsText { get; private set; } = string.Empty;
    public IReadOnlyList<SleepSession> Sleeps { get; private set; } = [];
    public string SleepsEmptyText { get; private set; } = string.Empty;
    public string SleepTip { get; private set; } = string.Empty;

    private void ShowHistoryDate(DateTime date)
    {
        _historyDate = date > DateTime.Today ? DateTime.Today : date;
        _historySelection = null;
        NotifyHistoryTitle();
        _ = RefreshHistoryAsync();
    }

    private void NotifyHistoryTitle()
    {
        foreach (string property in new[] { nameof(HistoryTitle), nameof(HistorySummary), nameof(HistoryDateText), nameof(CanShowNextHistory) })
        {
            OnPropertyChanged(property);
        }
    }

    private string DescribeHistoryRange()
    {
        if (_historySelection is { } part)
        {
            string format = IsHistoryWeek ? "ddd HH:mm" : "HH:mm";
            return $"Only {part.Start.ToString(format)} - {part.End.ToString(format)} ({AppUsageRow.FormatMinutes(part.End - part.Start)}). Click the graph to show all of it.";
        }

        if (_historyDate >= DateTime.Today.AddDays(1 - BatteryUsageService.RetentionDays))
        {
            return IsBackgroundRecordingEnabled ? "Drag over the graph to see only a part of it." : "Drag over the graph to see only a part of it. Background readings are off: only time with the dashboard open is recorded.";
        }

        BatteryDay? day = IsHistoryWeek ? null : BatteryDays.FirstOrDefault(day => day.Date == DateOnly.FromDateTime(_historyDate));
        return $"The battery level is kept for {BatteryUsageService.RetentionDays} days, the use by apps for 14.{(day is null ? "" : $" Used that day: {day.WattHours:N1} Wh in {AppUsageRow.FormatMinutes(TimeSpan.FromMinutes(day.Minutes))} on battery.")}";
    }

    private async Task RefreshHistoryAsync(bool force = true)
    {
        DateTimeOffset now = DateTimeOffset.Now;
        if (!IsBatteryUsageDetailsVisible || !IsDashboardVisible || (!force && (!IsHistoryToday || (now - _lastHistoryRefresh).Duration() < HistoryRefreshInterval)))
        {
            return;
        }

        _lastHistoryRefresh = now;
        object request = _historyRequest = new object();
        (DateTimeOffset start, DateTimeOffset end, TimeSpan slot, int days) = (HistoryStart, HistoryEnd, HistorySlot, HistoryDays);
        (DateTimeOffset from, DateTimeOffset to) = HistoryRange;
        bool isRange = IsHistoryRange, isGrouped = GroupsScripts;
        // Those two are about time on battery.
        bool batteryOnly = SelectedHistoryCard?.Row.Kind is null or BatteryCard or WattsCard;
        AppColumn sort = HistoryTable.Sort;
        AppUsageHistoryService history = _processStatsService.UsageHistory;
        try
        {
            (BatteryUsageSnapshot battery, IReadOnlyList<UsageSlice> slices, SensorSample?[] slots, AppUsageReport? report) = await Task.Run(() =>
            {
                BatteryUsageSnapshot read = _batteryUsageService.GetSnapshot(start.DateTime, days);
                if (!isRange)
                {
                    return (read, Array.Empty<UsageSlice>(), Array.Empty<SensorSample?>(), (AppUsageReport?)null);
                }

                UsageSlice[] all = history.GetSlices(start).Where(slice => slice.Start < end).ToArray();
                int count = (int)(TimeSpan.FromDays(days) / slot);
                double?[] levels = BatteryHistory.Levels(read.Buckets, start, slot, count);
                SensorSample?[] built = AppUsageHistoryService.BuildSlots(all, start, slot, count)
                    .Select((sample, i) => levels[i] is not { } level ? sample : (sample ?? new SensorSample { Timestamp = start + slot * (i + 0.5) }) with { BatteryPercent = level }).ToArray();
                return (read, all, built, AppUsageHistoryService.BuildTable(isGrouped ? AppUsageHistoryService.GroupScripts(all) : all, from, to, batteryOnly, history.DrainModel, sort));
            });
            if (request != _historyRequest) // Something else was chosen meanwhile.
            {
                return;
            }

            BatteryUsage = battery;
            OnPropertyChanged(nameof(BatteryDays));
            if (report is not null)
            {
                ShowHistoryRange(slices, slots, report, start, slot, from, to);
                _ = LoadHistoryListAsync();
            }

            NotifyHistoryTitle();
        }
        catch (Exception ex)
        {
            LogService.FeatureError(LogFeature.BatteryUsage, ex, "Failed to refresh the history.");
            StatusMessage = ex.Message;
        }
    }

    private void ShowHistoryRange(IReadOnlyList<UsageSlice> slices, SensorSample?[] slots, AppUsageReport report, DateTimeOffset start, TimeSpan slot, DateTimeOffset from, DateTimeOffset to)
    {
        GraphSelection? selection = _historySelection is null ? null : new((int)Math.Round((from - start) / slot), (int)Math.Round((to - start) / slot) - 1);
        BatteryUse use = BatteryHistory.Sum(BatteryUsage.Buckets, from, to);
        bool isWeek = slot >= TimeSpan.FromHours(1);
        UpdateItems(HistoryCards, new[] { BatteryCard, WattsCard, CpuCard, TemperatureCard, MemoryCard }.Where(IsCardShown).Select(kind =>
        {
            LiveCard card = PastCard(kind, slots, start, slot, selection);
            return kind != BatteryCard || ValuesOf(kind, slots, selection) is not { Length: > 0 } levels ? card
                : card with { ValueText = $"{levels[^1]:N0}%", DetailText = use.UsedPercent > 0 ? $"Used {use.UsedPercent:N0}%" : "Nothing used" };
        }));
        LiveCard shown = SelectedHistoryCard!.Row;
        IReadOnlyList<GraphBand> bands = BatteryHistory.Bands(BatteryUsage.Buckets);
        HistoryGraph = PastGraph(shown, slots, start, slot, isWeek
            ? [.. Enumerable.Range(0, DaysInWeek).Select(day => start.AddDays(day).ToString("ddd d")), ""]
            : [.. Enumerable.Range(0, 9).Select(part => $"{part * 3:00}:00")]) with { Selection = selection, Bands = bands };
        HistoryLegend = bands.Where(band => band.Kind is not (GraphBandKind.Plan or GraphBandKind.Sleep)).DistinctBy(band => band.Kind).ToArray();
        HistoryFacts = (shown.Kind == BatteryCard ? DescribeBattery(use) : DescribePast(shown.Kind, slots, slot, selection, report.Apps, AppUsageHistoryService.SlowedTime(slices, from, to)).Concat(
            shown.Kind == WattsCard ? DescribeCostliest(slices, from, to, isWeek) : [])).Where(fact => fact.Text.Length > 0).ToArray();
        HistoryTable.Show(Describe(report.Rows), IsBackgroundRecordingEnabled ? "No use by apps recorded in this time." : "No use by apps recorded in this time. Background readings are off, so PowerTray only records while its window is open.");
        bool batteryOnly = shown.Kind is BatteryCard or WattsCard;
        _historyAppsText = report.Duration == TimeSpan.Zero ? string.Empty
            : batteryOnly ? $"{AppUsageRow.FormatMinutes(report.BatteryDuration)} on battery used {report.DrainWattHours:N1} Wh"
            : $"{AppUsageRow.FormatMinutes(report.Duration)} recorded, on battery and on the charger";
        foreach (string property in new[] { nameof(SelectedHistoryCard), nameof(HistoryGraph), nameof(HistoryLegend), nameof(HistoryFacts), nameof(HistoryListText) })
        {
            OnPropertyChanged(property);
        }
    }

    private IEnumerable<LiveFact> DescribeBattery(BatteryUse use)
    {
        if (use.OnBattery + use.Charging + use.Held + use.Asleep == TimeSpan.Zero)
        {
            yield break; // Nothing recorded is not the same as nothing used.
        }

        string Percent(double percent) => $"{percent:N0}%{(BatteryUsage.FullWattHours is > 0 and { } full ? $", {percent / 100 * full:N1} Wh" : "")}";
        yield return new("Used", Percent(use.UsedPercent));
        yield return new("On battery", Time(use.OnBattery));
        yield return new("Charging", Time(use.Charging));
        yield return new("Plugged in, not charging", use.Held > TimeSpan.Zero ? Time(use.Held) : "");
        yield return new("Asleep", use.Asleep > TimeSpan.Zero ? $"{Time(use.Asleep)}, lost {use.SleepPercent:N0}%" : "no");
        yield return new("Since full", IsHistoryToday && _historySelection is null ? BatteryUsage.SinceFullChargeText : "");

        static string Time(TimeSpan time) => time > TimeSpan.Zero ? AppUsageRow.FormatMinutes(time) : "no";
    }

    private static IEnumerable<LiveFact> DescribeCostliest(IReadOnlyList<UsageSlice> slices, DateTimeOffset from, DateTimeOffset to, bool isWeek)
    {
        if (AppUsageHistoryService.Costliest(slices, from, to, isWeek ? TimeSpan.FromDays(1) : TimeSpan.FromHours(1)) is { } most)
        {
            yield return isWeek ? new("Costliest day", $"{most.Start:dddd}, {most.WattHours:N1} Wh") : new("Costliest hour", $"{most.Start:HH:mm} - {most.Start.AddHours(1):HH:mm}, {most.WattHours:N1} Wh");
        }
    }

    // Both take a while, so only when they are looked at.
    private async Task LoadHistoryListAsync()
    {
        var wanted = (HistoryList, HistoryRange.From, HistoryRange.To);
        if (IsHistoryApps || !IsHistoryRange || wanted == _historyListOf)
        {
            return;
        }

        _historyListOf = wanted;
        (DateTimeOffset from, DateTimeOffset to) = HistoryRange;
        if (IsHistoryWindows)
        {
            HistoryWindowsApps.Clear();
            ShowWindowsText("Asking Windows...");
            try
            {
                WindowsBatteryUsageSnapshot snapshot = await Task.Run(() => _windowsBatteryUsageService.GetSnapshot(from, to < DateTimeOffset.Now ? to : DateTimeOffset.Now));
                if (wanted == _historyListOf)
                {
                    ReplaceIfChanged(HistoryWindowsApps, snapshot.Apps, AreWindowsBatteryUsageRowsEquivalent);
                    ShowWindowsText(snapshot.Apps.Count > 0 ? string.Empty
                        : snapshot.StatusText.Contains("administrator", StringComparison.OrdinalIgnoreCase) ? "Windows only tells this to the PowerTray helper service. Install or restart it, or run PowerTray as administrator."
                        : "Windows recorded no battery use by apps in this time.");
                }
            }
            catch (Exception ex)
            {
                LogService.FeatureError(LogFeature.BatteryUsage, ex, "Failed to load the battery use Windows recorded.");
                ShowWindowsText(ex.Message);
            }

            return;
        }

        ShowSleeps([], "", "Reading the sleep records of Windows...");
        IReadOnlyList<SleepSession> sleeps = await Task.Run(() => SleepReport.Read(to.AddDays(-SleepReport.TipDays), to));
        if (wanted == _historyListOf)
        {
            IReadOnlyList<SleepSession> shown = SleepReport.LongerThanAMoment(sleeps, from, to);
            ShowSleeps(shown, SleepReport.Tip(sleeps), shown.Count == 0 ? "Windows has no sleep of a minute or more in this time." : "");
        }

        void ShowWindowsText(string text)
        {
            HistoryWindowsText = text;
            OnPropertyChanged(nameof(HistoryWindowsText));
        }

        void ShowSleeps(IReadOnlyList<SleepSession> sessions, string tip, string emptyText)
        {
            (Sleeps, SleepTip, SleepsEmptyText) = (sessions, tip, emptyText);
            OnPropertyChanged(nameof(Sleeps));
            OnPropertyChanged(nameof(SleepTip));
            OnPropertyChanged(nameof(SleepsEmptyText));
        }
    }
}

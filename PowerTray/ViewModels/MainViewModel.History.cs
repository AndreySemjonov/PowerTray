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
    private const int ShownWeeks = 8;
    private static readonly TimeSpan HistoryRefreshInterval = TimeSpan.FromMinutes(1);
    private int _historyView;
    private int _historyList;
    private DateTime _historyDate = DateTime.Today;
    private string _historyCard = BatteryCard;
    private (DateTimeOffset Start, DateTimeOffset End)? _historySelection;
    private DateTimeOffset _lastHistoryRefresh;
    private object? _historyRequest;
    private (int List, DateTimeOffset From, DateTimeOffset To)? _historyListOf;
    private DateTimeOffset _historyListAt;
    private static readonly TimeSpan HistoryListInterval = TimeSpan.FromMinutes(5);
    private ICommand? _openHistoryDayCommand;
    private ICommand? _moveHistoryCommand;
    private ICommand? _selectHistoryRangeCommand;
    private ICommand? _showHistoryAppCommand;
    private (DateTimeOffset From, DateTimeOffset To)? _compareFirst;
    private ICommand? _startCompareCommand;
    private ICommand? _compareEarlierCommand;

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

    // The list below the graph: 0 apps, 1 Windows data, 2 sleep, 3 two times compared, 4 charges.
    public int HistoryList
    {
        get => _historyList;
        set
        {
            bool wasCompare = IsHistoryCompare;
            if (value >= 0 && SetProperty(ref _historyList, value))
            {
                OnPropertyChanged(nameof(IsHistoryApps));
                OnPropertyChanged(nameof(IsHistoryWindows));
                OnPropertyChanged(nameof(IsHistorySessions));
                OnPropertyChanged(nameof(IsHistoryCompare));
                OnPropertyChanged(nameof(HistoryListText));
                if (IsHistoryCompare)
                {
                    _compareFirst ??= (Earlier(HistoryRange.From), Earlier(HistoryRange.To));
                }

                _ = wasCompare || IsHistoryCompare ? RefreshHistoryAsync() : LoadHistoryListAsync(); // The graph has its line only while comparing.
            }
        }
    }

    public bool IsHistoryApps => HistoryList == 0;
    public bool IsHistoryWindows => HistoryList == 1;
    public bool IsHistorySessions => HistoryList is 2 or 4;
    public bool IsHistoryCompare => HistoryList == 3;

    private int HistoryDays => IsHistoryWeek ? DaysInWeek : 1;
    private DateTimeOffset HistoryStart => new(_historyDate.AddDays(1 - HistoryDays));
    private DateTimeOffset HistoryEnd => new(_historyDate.AddDays(1));
    private TimeSpan HistorySlot => IsHistoryWeek ? TimeSpan.FromHours(1) : TimeSpan.FromMinutes(15);
    private bool IsHistoryToday => _historyDate == DateTime.Today;
    private DateTime _historyToday = DateTime.Today;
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
    public IReadOnlyList<LiveFact> FullBatteryWeeks => BatteryHistory.FullBatteryPerWeek(BatteryDays, ShownWeeks).Reverse().Select(week => new LiveFact(
        week.Monday.AddDays(DaysInWeek) > DateOnly.FromDateTime(DateTime.Today) ? "This week" : $"{week.Monday:d MMM} - {week.Monday.AddDays(DaysInWeek - 1):d MMM}", AppUsageRow.FormatMinutes(week.Lasts))).ToArray();
    public bool HasFullBatteryWeeks => FullBatteryWeeks.Count > 0;
    public IReadOnlyList<ModeUse> ModeUses { get; private set; } = [];
    public bool HasModeUses => ModeUses.Count > 0;
    public string ModeUsesText => HasModeUses ? "The last 14 days, while you used the PC. CPU and screen show whether you did alike things." : "Here comes which mode or power plan makes the battery last longest, after 30 minutes on battery with it.";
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
        3 => "On average, as far as PowerTray recorded",
        4 => $"Every charge of 2% or more in this time, kept for {BatteryUsageService.RetentionDays} days",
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

    public IReadOnlyList<ComparedApp> ComparedApps { get; private set; } = [];
    public string CompareTimesText { get; private set; } = string.Empty;
    public string CompareText { get; private set; } = string.Empty;
    public bool HasComparedWatts { get; private set; }
    public bool HasComparedApps => ComparedApps.Count > 0;

    // The time shown now becomes the one to compare with.
    public ICommand StartCompareCommand => _startCompareCommand ??= new RelayCommand(() => CompareWith(HistoryRange));

    // The same hours one more day or week back.
    public ICommand CompareEarlierCommand => _compareEarlierCommand ??= new RelayCommand(() =>
    {
        (DateTimeOffset from, DateTimeOffset to) = _compareFirst ?? HistoryRange;
        CompareWith((Earlier(from), Earlier(to)));
    });

    private void CompareWith((DateTimeOffset, DateTimeOffset) first)
    {
        _compareFirst = first;
        _historyListOf = null;
        _ = RefreshHistoryAsync();
    }

    // By the clock on the wall: a day can have 23 hours.
    private DateTimeOffset Earlier(DateTimeOffset time) => new(time.LocalDateTime.AddDays(-HistoryDays));

    // Where the day or week with the other time starts, for its line in the graph. Null: it is the one that is shown.
    public static DateTimeOffset? OtherStart(DateTimeOffset start, int days, DateTimeOffset first) =>
        (int)Math.Ceiling((start - first).TotalDays / days) is var back and not 0 ? new DateTimeOffset(start.LocalDateTime.AddDays(-back * days)) : null;

    public ObservableCollection<WindowsBatteryUsageInfo> HistoryWindowsApps { get; } = [];
    public string HistoryWindowsText { get; private set; } = string.Empty;
    // Sleeps or charges: both have the same lines.
    public IReadOnlyList<object> HistorySessions { get; private set; } = [];
    public string HistorySessionsEmptyText { get; private set; } = string.Empty;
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

    // What the page shows now, for a file: every app of the chosen time, or the readings of the graph.
    private IReadOnlyList<AppUsageRow> _historyApps = [];
    private SensorSample?[] _historySlots = [];

    public string HistoryFileName => $"PowerTray {HistoryRange.From.LocalDateTime:yyyy-MM-dd HHmm}";

    public IEnumerable<IReadOnlyList<object?>> HistoryAppsTable() => _historyApps
        .Select(app => (IReadOnlyList<object?>)[app.Name, app.WattHours, app.AveragePercent, app.MaxPercent, app.GpuPercent, app.Memory.Average, app.DiskMegabytes, app.ActiveTime.TotalMinutes])
        .Prepend(["App", "Battery (Wh)", "CPU average (%)", "CPU highest (%)", "GPU average (%)", "Memory average (MB)", "Disk (MB)", "Busy (minutes)"]);

    // The shown day, week or marked time as a page. The future is left out.
    public string HistoryReport()
    {
        DateTimeOffset now = DateTimeOffset.Now;
        (DateTimeOffset from, DateTimeOffset to) = HistoryRange;
        to = to > now && from < now ? now : to;
        return HtmlReport.Build(IsHistoryWeek ? $"{from.LocalDateTime:d MMMM} - {to.AddTicks(-1).LocalDateTime:d MMMM yyyy}" : from.LocalDateTime.ToString("dddd d MMMM yyyy"), from, to,
            DescribeBattery(BatteryHistory.Sum(BatteryUsage.Buckets, from, to)).Where(fact => fact.Text.Length > 0).ToArray(), HistoryCards.Select(card => card.Row).ToArray(),
            _historyApps.OrderByDescending(app => app.WattHours).ThenByDescending(app => app.AveragePercent).ToArray(), EventsBetween(from, to));
    }

    public IEnumerable<IReadOnlyList<object?>> HistoryReadingsTable()
    {
        (DateTimeOffset from, DateTimeOffset to) = HistoryRange;
        return _historySlots.OfType<SensorSample>().Where(sample => sample.Timestamp >= from && sample.Timestamp < to)
            .Select(sample => (IReadOnlyList<object?>)[sample.Timestamp - HistorySlot / 2, sample.BatteryPercent, sample.BatteryPowerWatts, sample.CpuUsagePercent, sample.GpuUsagePercent, sample.CpuTemperatureCelsius, sample.MemoryPercent, sample.DiskSpeed, sample.NetworkSpeed])
            .Prepend(["Time", "Battery (%)", "Power use (W)", "CPU (%)", "GPU (%)", "Temperature (°C)", "Memory (%)", "Disk (MB/s)", "Network (MB/s)"]);
    }

    private async Task RefreshHistoryAsync(bool force = true)
    {
        DateTimeOffset now = DateTimeOffset.Now;
        if (_historyToday != DateTime.Today)
        {
            // Midnight: who looked at today still does.
            bool wasToday = _historyDate == _historyToday;
            _historyToday = DateTime.Today;
            if (wasToday)
            {
                (_historyDate, _historySelection) = (DateTime.Today, null);
            }

            NotifyHistoryTitle();
            force = true;
        }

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
        // Charging depends on the user, so there is nothing to foresee.
        DateTimeOffset? otherStart = IsHistoryCompare && _compareFirst is { } first ? OtherStart(start, days, first.From) : null;
        double? levelNow = HistoryView == 0 && IsHistoryToday && !Battery.IsPluggedIn && _settingsService.Current.ShowBatteryForecast ? Battery.Percentage : null;
        try
        {
            (BatteryUsageSnapshot battery, IReadOnlyList<UsageSlice> slices, SensorSample?[] slots, AppUsageReport? report, double?[] forecast, SensorSample?[] other) = await Task.Run(() =>
            {
                BatteryUsageSnapshot read = _batteryUsageService.GetSnapshot(start.DateTime, days);
                if (!isRange)
                {
                    return (read, Array.Empty<UsageSlice>(), Array.Empty<SensorSample?>(), (AppUsageReport?)null, Array.Empty<double?>(), Array.Empty<SensorSample?>());
                }

                UsageSlice[] all = history.GetSlices(start).Where(slice => slice.Start < end).ToArray();
                int count = (int)Math.Round((end - start) / slot); // Two days a year have 23 or 25 hours.
                SensorSample?[] Slots(IReadOnlyList<UsageSlice> used, BatteryUsageSnapshot charge, DateTimeOffset first)
                {
                    double?[] levels = BatteryHistory.Levels(charge.Buckets, first, slot, count);
                    return AppUsageHistoryService.BuildSlots(used, first, slot, count)
                        .Select((sample, i) => levels[i] is not { } level ? sample : (sample ?? new SensorSample { Timestamp = first + slot * (i + 0.5) }) with { BatteryPercent = level }).ToArray();
                }

                return (read, all, Slots(all, read, start), AppUsageHistoryService.BuildTable(isGrouped ? AppUsageHistoryService.GroupScripts(all) : all, from, to, batteryOnly, history.DrainModel, sort),
                    levelNow is not { } level ? [] : BatteryHistory.Forecast(_batteryUsageService.GetSnapshot(start.DateTime.AddDays(-BatteryUsageService.RetentionDays), BatteryUsageService.RetentionDays).Buckets, start, slot, count, now, level),
                    otherStart is not { } before ? [] : Slots(history.GetSlices(before).Where(slice => slice.Start < before + slot * count).ToArray(), _batteryUsageService.GetSnapshot(before.DateTime, days), before));
            });
            IReadOnlyList<ModeUse> modes = IsHistoryMonths ? await Task.Run(() => BatteryHistory.PerMode(history.GetSlices(now - BatteryChange.Period), battery.FullWattHours)) : [];
            if (request != _historyRequest) // Something else was chosen meanwhile.
            {
                return;
            }

            BatteryUsage = battery;
            OnPropertyChanged(nameof(BatteryDays));
            OnPropertyChanged(nameof(FullBatteryWeeks));
            OnPropertyChanged(nameof(HasFullBatteryWeeks));
            if (IsHistoryMonths)
            {
                ModeUses = modes;
                foreach (string property in new[] { nameof(ModeUses), nameof(HasModeUses), nameof(ModeUsesText) })
                {
                    OnPropertyChanged(property);
                }
            }

            if (report is not null)
            {
                ShowHistoryRange(slices, slots, report, start, slot, from, to, forecast, other);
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

    private void ShowHistoryRange(IReadOnlyList<UsageSlice> slices, SensorSample?[] slots, AppUsageReport report, DateTimeOffset start, TimeSpan slot, DateTimeOffset from, DateTimeOffset to, double?[] forecast, SensorSample?[] other)
    {
        (_historyApps, _historySlots) = (report.Apps, slots);
        GraphSelection? selection = _historySelection is null ? null : new((int)Math.Round((from - start) / slot), (int)Math.Round((to - start) / slot) - 1);
        BatteryUse use = BatteryHistory.Sum(BatteryUsage.Buckets, from, to);
        bool isWeek = slot >= TimeSpan.FromHours(1);
        UpdateItems(HistoryCards, InOrder(new[] { BatteryCard, WattsCard, CpuCard, TemperatureCard, MemoryCard }.Where(IsCardShown).Select(kind =>
        {
            LiveCard card = PastCard(kind, slots, start, slot, selection);
            return kind != BatteryCard || ValuesOf(kind, slots, selection) is not { Length: > 0 } levels ? card
                : card with { ValueText = $"{levels[^1]:N0}%", DetailText = use.UsedPercent > 0 ? $"Used {use.UsedPercent:N0}%" : "Nothing used" };
        })));
        LiveCard shown = SelectedHistoryCard!.Row;
        double?[] line = other.Select(sample => sample is null ? null : Readings[shown.Kind].ValueOf(sample)).ToArray();
        if (line.Any(value => value is not null))
        {
            shown = shown with { Maximum = ScaleFor(shown.Points.Select(point => point.Value).Concat(line), Readings[shown.Kind].Scales) };
        }

        IReadOnlyList<GraphBand> bands = BatteryHistory.Bands(BatteryUsage.Buckets);
        HistoryGraph = PastGraph(shown, slots, start, slot, isWeek
            ? [.. Enumerable.Range(0, DaysInWeek).Select(day => start.DateTime.AddDays(day).ToString("ddd d")), ""]
            : [.. Enumerable.Range(0, 8).Select(part => $"{(start + slot * slots.Length * (part / 8d)).LocalDateTime:HH:mm}"), "24:00"]) with { Selection = selection, Bands = bands, Events = EventsBetween(start, start + slot * slots.Length), Forecast = shown.Kind == BatteryCard ? forecast : [], Overlay = line };
        HistoryLegend = bands.Where(band => band.Kind is not (GraphBandKind.Plan or GraphBandKind.Sleep)).DistinctBy(band => band.Kind).ToArray();
        HistoryFacts = (shown.Kind == BatteryCard ? DescribeBattery(use).Append(new("If used as usual", _historySelection is null ? DescribeForecast(forecast, start, slot) : "")) : DescribePast(shown.Kind, slots, slot, selection, report.Apps, AppUsageHistoryService.SlowedTime(slices, from, to)).Concat(
            shown.Kind == WattsCard ? DescribeCostliest(slices, from, to, isWeek) : [])).Prepend(new("Grey line", DescribeOther(line, shown.Kind, start, slot))).Where(fact => fact.Text.Length > 0).ToArray();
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

    private string DescribeOther(double?[] line, string kind, DateTimeOffset start, TimeSpan slot)
    {
        if (_compareFirst is not { } first || line.Length == 0 || OtherStart(start, HistoryDays, first.From) is not { } from)
        {
            return string.Empty;
        }

        double[] known = line.OfType<double>().ToArray();
        return $"{NameOf((from, new(from.LocalDateTime.AddDays(HistoryDays))))}, {(known.Length == 0 ? "nothing recorded" : $"average {Readings[kind].Show(known.Average())}")}";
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

    // The dashed line in words.
    public static string DescribeForecast(double?[] forecast, DateTimeOffset start, TimeSpan slot) => Array.FindLastIndex(forecast, level => level is not null) is var last and >= 0
        ? forecast[last] > 0 ? $"{forecast[last]:N0}% at midnight" : $"empty at about {(start + slot * last).LocalDateTime:HH:mm}"
        : string.Empty;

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
        (DateTimeOffset from, DateTimeOffset to) = HistoryRange;
        // Today goes on, but both take too long to ask every time. A charge is quick.
        bool isUpdate = wanted == _historyListOf;
        if (IsHistoryApps || !IsHistoryRange || (isUpdate && HistoryList != 4 &&
            (IsHistoryCompare || to < DateTimeOffset.Now || (DateTimeOffset.Now - _historyListAt).Duration() < HistoryListInterval)))
        {
            return;
        }

        (_historyListOf, _historyListAt) = (wanted, DateTimeOffset.Now);
        if (IsHistoryCompare)
        {
            await CompareAsync(_compareFirst ??= HistoryRange, (from, to), () => wanted == _historyListOf);
            return;
        }

        if (IsHistoryWindows)
        {
            if (!isUpdate)
            {
                HistoryWindowsApps.Clear();
                ShowWindowsText("Asking Windows...");
            }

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

        if (HistoryList == 4)
        {
            IReadOnlyList<ChargeSession> charges = _batteryUsageService.GetCharges(from, to);
            ShowSessions(charges, "", charges.Count == 0 ? "No charge recorded in this time." : "");
            return;
        }

        if (!isUpdate)
        {
            ShowSessions([], "", "Reading the sleep records of Windows...");
        }

        IReadOnlyList<SleepSession> sleeps = await Task.Run(() => SleepReport.Read(to.AddDays(-SleepReport.TipDays), to));
        if (wanted == _historyListOf)
        {
            IReadOnlyList<SleepSession> shown = SleepReport.LongerThanAMoment(sleeps, from, to);
            if (isUpdate && HistorySessions.SequenceEqual(shown))
            {
                return; // A new list would scroll back to the top.
            }

            ShowSessions(shown, SleepReport.Tip(sleeps), shown.Count == 0 ? "Windows has no sleep of a minute or more in this time." : "");
        }

        void ShowWindowsText(string text)
        {
            HistoryWindowsText = text;
            OnPropertyChanged(nameof(HistoryWindowsText));
        }

        void ShowSessions(IReadOnlyList<object> sessions, string tip, string emptyText)
        {
            (HistorySessions, SleepTip, HistorySessionsEmptyText) = (sessions, tip, emptyText);
            OnPropertyChanged(nameof(HistorySessions));
            OnPropertyChanged(nameof(SleepTip));
            OnPropertyChanged(nameof(HistorySessionsEmptyText));
        }
    }

    private async Task CompareAsync((DateTimeOffset From, DateTimeOffset To) first, (DateTimeOffset From, DateTimeOffset To) second, Func<bool> isWanted)
    {
        if (first == second)
        {
            Show($"First time: {NameOf(first)}", "Now choose the second one: drag over the graph, or go to another day with < and >.", [], false);
            return;
        }

        try
        {
            AppUsageHistoryService history = _processStatsService.UsageHistory;
            bool isGrouped = GroupsScripts;
            UsageComparison comparison = await Task.Run(() =>
            {
                IReadOnlyList<UsageSlice> slices = history.GetSlices(first.From < second.From ? first.From : second.From);
                return UsageComparison.Build(isGrouped ? AppUsageHistoryService.GroupScripts(slices) : slices, first, second, history.DrainModel);
            });
            if (isWanted())
            {
                bool hasBoth = comparison.FirstTime > TimeSpan.Zero && comparison.SecondTime > TimeSpan.Zero;
                Show($"{NameOf(first)}  →  {NameOf(second)}", !hasBoth ? $"Nothing was recorded in the {(comparison.FirstTime > TimeSpan.Zero ? "second" : "first")} time."
                    : comparison.Rows.Count == 0 ? $"{comparison.Describe(BatteryUsage.FullWattHours)} No app changed much." : comparison.Describe(BatteryUsage.FullWattHours),
                    hasBoth ? comparison.Rows.Select(app => app with { Icon = _icons.Find(app.Name) }).ToArray() : [], comparison.FirstWatts is not null);
            }
        }
        catch (Exception ex)
        {
            LogService.FeatureError(LogFeature.BatteryUsage, ex, "Failed to compare two times.");
            Show(NameOf(first), ex.Message, [], false);
        }

        void Show(string times, string text, IReadOnlyList<ComparedApp> rows, bool hasWatts)
        {
            (CompareTimesText, CompareText, ComparedApps, HasComparedWatts) = (times, text, rows, hasWatts);
            foreach (string property in new[] { nameof(CompareTimesText), nameof(CompareText), nameof(ComparedApps), nameof(HasComparedApps), nameof(HasComparedWatts) })
            {
                OnPropertyChanged(property);
            }
        }
    }

    // "Today 08:00 - 10:00", "Mon 4 May", or "28 Apr - 4 May"
    private static string NameOf((DateTimeOffset From, DateTimeOffset To) time)
    {
        DateTime from = time.From.LocalDateTime, to = time.To.LocalDateTime, last = to.AddTicks(-1);
        string day = from.Date == DateTime.Today ? "Today" : $"{from:ddd d MMM}";
        return from.TimeOfDay == TimeSpan.Zero && to.TimeOfDay == TimeSpan.Zero ? from.Date == last.Date ? day : $"{from:d MMM} - {last:d MMM}"
            : $"{day} {from:HH:mm} - {(from.Date == last.Date ? "" : $"{to:ddd d MMM} ")}{to:HH:mm}";
    }
}

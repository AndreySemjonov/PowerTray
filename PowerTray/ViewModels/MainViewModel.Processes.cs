using System.Collections.ObjectModel;
using System.Windows.Input;
using PowerTray.Controls;
using PowerTray.Models;
using PowerTray.Services;

namespace PowerTray.ViewModels;

// The process list on the Live tab: every app, what it costs right now, and its processes.
public sealed partial class MainViewModel
{
    private readonly AppIcons _icons = new();
    private readonly HashSet<string> _expandedApps = new(StringComparer.OrdinalIgnoreCase);
    private ProcessColumn _processSort = ProcessColumn.Watts;
    private bool _isProcessSortAscending;
    private string _processFilter = string.Empty;
    private bool _isDashboardWide = true;
    private RowItem<ProcessRow>? _selectedProcess;
    private ICommand? _sortProcessesCommand;
    private ICommand? _expandProcessCommand;
    private ICommand? _showAppCommand;
    private ICommand? _slowProcessCommand;

    public ObservableCollection<RowItem<ProcessRow>> Processes { get; } = [];
    public IReadOnlyDictionary<string, string> ProcessHeaders { get; private set; } = Enum.GetNames<ProcessColumn>().ToDictionary(name => name, _ => string.Empty);
    public string ProcessListText { get => _targetText ?? field; private set; } = string.Empty;
    public string ProcessWattsToolTip { get; private set; } = string.Empty;
    // Only while closing apps gains time, so not on the charger.
    public bool IsTimeColumnVisible { get; private set; }
    public bool ShowWattsColumn => _settingsService.Current.ShowWattsColumn;
    public bool ShowTrendColumn => _settingsService.Current.ShowTrendColumn;
    public bool ShowGpuColumn => _settingsService.Current.ShowGpuColumn && !IsProcessDetailsOpen;
    public bool ShowMemoryColumn => _settingsService.Current.ShowMemoryColumn;
    public bool ShowDiskColumn => _settingsService.Current.ShowDiskColumn && !IsProcessDetailsOpen;
    public bool ShowWakesColumn => _settingsService.Current.ShowWakesColumn && !IsProcessDetailsOpen && IsDashboardWide;
    // Not without the helper service.
    public bool IsNetworkColumnVisible { get; private set; }

    // Set by the window: a narrow one has no room for every column.
    public bool IsDashboardWide
    {
        get => _isDashboardWide;
        set
        {
            if (SetProperty(ref _isDashboardWide, value))
            {
                OnPropertyChanged(nameof(ShowWakesColumn));
                OnPropertyChanged(nameof(HasRoomForThermal));
                OnPropertyChanged(nameof(CardColumns));
            }
        }
    }

    private bool GroupsScripts => _settingsService.Current.GroupScripts;

    public string ProcessFilter
    {
        get => _processFilter;
        set
        {
            if (SetProperty(ref _processFilter, value))
            {
                RefreshProcesses();
            }
        }
    }

    public RowItem<ProcessRow>? SelectedProcess
    {
        get => _selectedProcess;
        set
        {
            if (SetProperty(ref _selectedProcess, value))
            {
                NotifySelectedProcessChanged();
                RefreshProcessDetails();
            }
        }
    }

    public bool CanEndSelected => SelectedProcess?.Row is { CanEnd: true };
    public bool CanSlowSelected => SelectedProcess?.Row.ToApp() is { CanSlow: true };
    public bool CanShowSelected => SelectedProcess?.Row is { IsGroup: false };
    public string SlowSelectedText => SelectedProcess?.Row is { IsRemembered: true } or { IsEfficient: true } ? "Normal speed" : "Slow down";

    // The same column again turns the order around.
    public ICommand SortProcessesCommand => _sortProcessesCommand ??= new RelayCommand(parameter =>
    {
        if (!Enum.TryParse(parameter as string, out ProcessColumn column))
        {
            return;
        }

        _isProcessSortAscending = column == _processSort ? !_isProcessSortAscending : column == ProcessColumn.Name;
        _processSort = column;
        RefreshProcesses();
    });

    public ICommand ExpandProcessCommand => _expandProcessCommand ??= new RelayCommand(parameter =>
    {
        if (parameter is ProcessRow { CanExpand: true } app)
        {
            if (!_expandedApps.Remove(app.Key))
            {
                _expandedApps.Add(app.Key);
            }

            RefreshProcesses();
        }
    });

    // The app with this name, or else the chosen one.
    public ICommand ShowAppCommand => _showAppCommand ??= new RelayCommand(parameter =>
    {
        if ((parameter as string ?? (CanShowSelected ? SelectedProcess?.Row.Name : null)) is { } name)
        {
            ShowAppUsage(name);
        }
    });

    public ICommand SlowProcessCommand => _slowProcessCommand ??= new RelayCommand(() =>
    {
        if (SelectedProcess?.Row.ToApp() is { CanSlow: true } app)
        {
            ToggleSlowCommand.Execute(app);
        }
    });

    // Ends one process, or every process of an app. The window asks first.
    public void EndProcesses(ProcessRow row)
    {
        if (!row.CanEnd)
        {
            return;
        }

        EndProcesses(row.Name, ProcessesOf(row));
    }

    private void EndProcesses(string name, IReadOnlyList<(int Id, long StartFileTime)> processes)
    {
        int ended = processes.Count(process => process.Id != Environment.ProcessId && ProcessReader.End(process.Id, process.StartFileTime));
        LogService.Info($"Ended {ended} of {processes.Count} processes of {name}.");
        // The last ones often end with the first, so only "none" is a problem.
        Notify(ended > 0 ? $"{name} was ended." : $"{name} could not be ended: Windows needs an administrator for that.");
        _lastProcessRefresh = DateTimeOffset.MinValue;
        _ = RefreshAsync();
    }

    // What the CPU and GPU work of an app costs right now.
    private Func<double, double, double> WattsOfApp()
    {
        LearnedDrain? learned = _processStatsService.UsageHistory.DrainModel.Learned();
        return CpuWatts.OfApp(learned, learned is null ? CpuWatts.PerPercent(_samples) : null, Battery.IsPluggedIn ? CpuPackagePowerWatts : -BatteryPowerWatts);
    }

    private void RefreshProcesses()
    {
        if (!IsLivePageVisible || !IsDashboardVisible || !ShowTopDrain)
        {
            return;
        }

        DateTimeOffset now = DateTimeOffset.Now;
        AppUsageHistoryService history = _processStatsService.UsageHistory;
        LearnedDrain? learned = history.DrainModel.Learned();
        double? perPercent = learned is null ? CpuWatts.PerPercent(_samples) : null;
        IReadOnlyDictionary<string, TimeSpan> extraTimes = Battery.IsPluggedIn ? new Dictionary<string, TimeSpan>()
            : GetAppCosts(now).Where(cost => !ProcessUsageInfo.IsSystemName(cost.Key)).ToDictionary(cost => cost.Key, cost => cost.Value.Time, StringComparer.OrdinalIgnoreCase);
        IReadOnlyList<ProcessUsageInfo> usage = _processStatsService.Usage;
        IsTimeColumnVisible = extraTimes.Count > 0;
        IsNetworkColumnVisible = _settingsService.Current.ShowNetworkColumn && !IsProcessDetailsOpen && usage.Any(process => process.NetworkSpeed.HasValue);
        bool isSortVisible = _processSort switch
        {
            ProcessColumn.Watts => ShowWattsColumn,
            ProcessColumn.Time => IsTimeColumnVisible,
            ProcessColumn.Gpu => ShowGpuColumn,
            ProcessColumn.Memory => ShowMemoryColumn,
            ProcessColumn.Disk => ShowDiskColumn,
            ProcessColumn.Network => IsNetworkColumnVisible,
            ProcessColumn.Wakes => ShowWakesColumn,
            _ => true
        };
        ProcessColumn sort = isSortVisible ? _processSort : ProcessColumn.Cpu;
        IReadOnlyList<ProcessRow> rows = ProcessRows.Build(usage, WattsOfApp(), extraTimes, sort, _isProcessSortAscending, ProcessFilter, _expandedApps, _processesCpuPercent, GroupsScripts,
            _settingsService.Current.SeparateBackground ? AppWindows.ReadProcessIds() : null, ShowTrendColumn ? _processStatsService.GetTrends(TrendControl.Readings) : null);
        if (_pausedApps.Count > 0)
        {
            _pausedApps.Keep(usage.Where(process => process.Started != default).Select(process => (process.ProcessId, process.Started.ToFileTime())).ToHashSet());
        }

        SyncItems(Processes, rows.Select(row => row.IsGroup ? row : row with
        {
            IsPaused = _pausedApps.Count > 0 && ProcessesOf(row).Any(process => _pausedApps.IsPaused(process.Id, process.StartFileTime)),
            BusiestDriver = row.IsHardware ? BusiestDriver : string.Empty,
            Icon = _icons.Find(row.Name),
            IsEfficient = _efficiencyMode.IsOn(row.Name),
            IsRemembered = IsSlowedOnBattery(row.Name),
            FileName = _processStatsService.FindFileNames(row.Name)
        }).ToArray(), row => row.Key);
        ProcessTotals totals = rows.Count > 0 ? rows[0].Totals : new ProcessTotals(0, 0, 0, 0, 0);
        ProcessHeaders = Enum.GetValues<ProcessColumn>().ToDictionary(column => column.ToString(), column => Header(column, sort, totals));
        int running = usage.Count(process => process.Started != default);
        ProcessListText = _lesson is { } lesson ? $"Learning this PC: {AppUsageRow.FormatMinutes(lesson.Left(now) + TimeSpan.FromMinutes(1))} left. Leave it alone."
            : _cpuTest is { } test ? $"Testing the CPU: {AppUsageRow.FormatMinutes(test.Left(now) + TimeSpan.FromMinutes(1))} left. Leave the PC alone."
            : usage.Count == 0 ? "Reading the processes..." : $"{running:N0} processes";
        ProcessWattsToolTip = learned is not null ? "What the CPU and GPU work of the app costs on battery right now, by what PowerTray learned about this PC."
            : $"What the CPU work of the app costs right now, {(perPercent is null ? "by a rule of thumb" : "by the power reading of the CPU")}. It gets better on battery: {history.DrainModel.LearningText}.";
        foreach (string property in new[] { nameof(ProcessHeaders), nameof(ProcessListText), nameof(ProcessWattsToolTip), nameof(IsTimeColumnVisible), nameof(IsNetworkColumnVisible), nameof(IsLessonVisible), nameof(LessonButtonText) })
        {
            OnPropertyChanged(property);
        }

        NotifySelectedProcessChanged();
        RefreshProcessDetails();
        _ = LoadIconsAsync(usage);
    }

    private async Task LoadIconsAsync(IReadOnlyList<ProcessUsageInfo> usage)
    {
        if (await _icons.LoadAsync(usage.Where(process => process.Started != default).DistinctBy(process => process.Name).Select(process => (process.Name, process.ProcessId))))
        {
            foreach (RowItem<ProcessRow> item in Processes)
            {
                item.Row = item.Row with { Icon = _icons.Find(item.Row.Name) };
            }
        }
    }

    private string Header(ProcessColumn column, ProcessColumn sort, ProcessTotals totals)
    {
        string name = column switch
        {
            ProcessColumn.Watts => "Battery",
            ProcessColumn.Time => "You gain",
            ProcessColumn.Cpu => "CPU",
            ProcessColumn.Gpu => "GPU",
            ProcessColumn.Wakes => "Wake-ups",
            _ => column.ToString()
        };
        string total = column switch
        {
            ProcessColumn.Watts => $"{totals.Watts:N1} W",
            ProcessColumn.Cpu => $"{totals.Cpu:N0}%",
            ProcessColumn.Gpu => GpuUsageText,
            ProcessColumn.Memory => $"{Memory.UsedPercent:N0}%",
            ProcessColumn.Disk => $"{totals.Disk:N1} MB/s",
            ProcessColumn.Network => $"{totals.Network ?? 0:#,0.0#} MB/s",
            ProcessColumn.Wakes => $"{totals.Wakes:N0}/s",
            ProcessColumn.Time => "if closed",
            _ => string.Empty
        };
        return $"{name}{(column == sort ? _isProcessSortAscending ? " ↑" : " ↓" : "")}{(total.Length > 0 ? Environment.NewLine + total : "")}";
    }

    private void NotifySelectedProcessChanged()
    {
        foreach (string property in new[] { nameof(CanEndSelected), nameof(CanSlowSelected), nameof(CanShowSelected), nameof(SlowSelectedText), nameof(CanPauseSelected), nameof(PauseSelectedText) })
        {
            OnPropertyChanged(property);
        }
    }

    // Unlike UpdateItems the lines keep their item when they change places, so the chosen app stays chosen.
    public static void SyncItems<T>(ObservableCollection<RowItem<T>> items, IReadOnlyList<T> rows, Func<T, string> keyOf)
    {
        Dictionary<string, int> wanted = rows.Select((row, i) => (Key: keyOf(row), Index: i)).ToDictionary(row => row.Key, row => row.Index, StringComparer.OrdinalIgnoreCase);
        for (int i = items.Count - 1; i >= 0; i--)
        {
            if (!wanted.ContainsKey(keyOf(items[i].Row)))
            {
                items.RemoveAt(i);
            }
        }

        var known = items.ToDictionary(item => keyOf(item.Row), StringComparer.OrdinalIgnoreCase);
        for (int i = 0; i < rows.Count; i++)
        {
            if (!known.TryGetValue(keyOf(rows[i]), out RowItem<T>? item))
            {
                items.Insert(i, new RowItem<T>(rows[i]));
                continue;
            }

            // One that dropped goes down itself, instead of all below it going up.
            if (!ReferenceEquals(items[i], item) && ReferenceEquals(items[i + 1], item))
            {
                items.Move(i, Math.Min(wanted[keyOf(items[i].Row)], items.Count - 1));
            }

            if (!ReferenceEquals(items[i], item))
            {
                items.Move(items.IndexOf(item), i);
            }

            item.Row = rows[i];
        }
    }
}

using System.Collections.ObjectModel;
using System.Runtime.InteropServices;
using System.Windows.Input;
using PowerTray.Models;
using PowerTray.Services;

namespace PowerTray.ViewModels;

public sealed record AppRunRow(string TimeText, string DetailText, string EnergyText, string EnergyToolTip, AppRun Run, bool CanShow)
{
    // With the name of the run when it is a script on the page of its terminal.
    public static AppRunRow Create(AppRun run, DateTimeOffset now, LearnedDrain? learned, string page)
    {
        DateTime start = run.Start.LocalDateTime, end = run.End.LocalDateTime;
        bool goesOn = now - run.End < TimeSpan.FromMinutes(2);
        string day = start.Date == now.LocalDateTime.Date ? "Today" : start.ToString("ddd d MMM");
        // Under 90% on battery the measured part would look like the whole.
        bool isMeasured = run.WattHours > 0 && run.BatterySeconds >= run.Seconds * 0.9;
        double? wattHours = isMeasured ? run.WattHours : learned?.WattsPerCpuPercent * run.CpuSeconds / 3600;
        return new AppRunRow(
            $"{day} {start:HH:mm} - {(goesOn ? "now" : end.ToString("HH:mm"))}",
            $"{(run.App.Equals(page, StringComparison.OrdinalIgnoreCase) ? "" : $"{run.App}: ")}{AppUsageRow.FormatMinutes(TimeSpan.FromSeconds(run.Seconds))}, avg {run.AveragePercent:N0}% CPU, max {run.MaxPercent:N0}%{(run.BatterySeconds > 0 ? ", on battery" : "")}",
            wattHours is >= 0.05 and { } value ? $"~{value:N1} Wh" : string.Empty,
            isMeasured ? "Estimated battery use of this run" : "What this run would use on battery",
            run,
            now - run.Start < MainViewModel.UsagePeriods[^1].Length);
    }
}

// One app on the Apps tab: its last two weeks and the test of what it really costs. Also the line on Now about the time since unplugged.
public sealed partial class MainViewModel
{
    private static readonly TimeSpan AppTestInterval = TimeSpan.FromSeconds(2);
    private static readonly TimeSpan SlowTextInterval = TimeSpan.FromSeconds(30);
    private const uint KeepUntilChanged = 0x80000000, SystemRequired = 1, DisplayRequired = 2;
    private const int KeptMeasurements = 100;
    private const int ShownProcesses = 40;
    private const int ShownRuns = 100;
    private int _appPageView;
    private readonly AppCloseWatch _closeWatch = new();
    private AppTest? _appTest;
    private ICommand? _toggleAppTestCommand;
    private ICommand? _showRunCommand;
    private string? _appHistoryApp;
    private DateTimeOffset _lastAppHistory;
    private DateTimeOffset _lastSinceUnplugged;

    // A window that hides itself would do so in the second part only and spoil the comparison.
    public event EventHandler? AppTestStarted;

    public bool IsAppDetailsVisible => IsAppsView && _selectedUsageApp is not null;
    public bool IsUsageListVisible => !IsAppDetailsVisible;
    public bool IsUsageTableVisible => IsAppsView && !IsAppDetailsVisible;
    public string AppDetailsName => _selectedUsageApp ?? string.Empty;
    public AppHistory? AppDetails { get; private set; }
    // For the Slow down button.
    public AppUsageRow? AppDetailsRow { get; private set; }

    public bool IsAppTestRunning => _appTest?.IsRunning == true;
    public bool CanTestApp => IsAppTestRunning || AppDetailsRow?.CanSlow == true;
    public string AppTestButtonText => IsAppTestRunning ? "Stop test" : "Test this app";
    public string AppTestText => _appTest is { } test && (test.IsRunning || test.App.Equals(_selectedUsageApp, StringComparison.OrdinalIgnoreCase))
        ? test.Describe(DateTimeOffset.Now)
        : _settingsService.Current.AppTestResults.FirstOrDefault(IsForSelectedApp) is { } saved ? $"{saved.WhenText}: {saved.Text}"
        : "The watts here are estimates. A test measures them: about 4 minutes with the app, then you close it, then about 4 minutes without. On battery only.";
    public string SinceUnpluggedText { get; private set; } = string.Empty;

    public ICommand ToggleAppTestCommand => _toggleAppTestCommand ??= new RelayCommand(() =>
    {
        if (IsAppTestRunning)
        {
            _appTest = null;
            OnAppTestChanged();
        }
        else if (_selectedUsageApp is { } app)
        {
            if (IsLessonRunning || Battery.IsPluggedIn || _processStatsService.FindProcesses(app).Count == 0)
            {
                Notify(IsLessonRunning ? "Wait until PowerTray has learned this PC." : Battery.IsPluggedIn ? "Unplug the charger first: the test needs the PC on battery." : $"{app} is not running now.");
                return;
            }

            _appTest = new AppTest(app, DateTimeOffset.Now);
            OnAppTestChanged();
            Notify($"Test of {app}: leave the PC alone for about 4 minutes. PowerTray tells you when to close it.");
            AppTestStarted?.Invoke(this, EventArgs.Empty);
        }
    });

    private bool IsForSelectedApp(AppTestResult result) => result.App.Equals(_selectedUsageApp, StringComparison.OrdinalIgnoreCase);

    private void ObserveAppTest(bool pluggedIn, DateTimeOffset now)
    {
        if (!IsAppTestRunning)
        {
            if (pluggedIn || IsLessonRunning || !IsOn(Feature.CloseMeasuring))
            {
                _closeWatch.Reset();
            }
            else if (_closeWatch.Observe(now, _processStatsService.RunningNames, _processStatsService.UsageHistory.GetSlices) is { } result)
            {
                KeepMeasurement(result);
            }

            return;
        }

        _closeWatch.Reset(); // The test measures the closing itself.
        if (_appTest!.Observe(now, _processStatsService.FindProcesses(_appTest.App).Count > 0, pluggedIn, RemainingWattHours, _processStatsService.UsageHistory.GetSlices) is { } message)
        {
            Notify(message);
        }

        if (!IsAppTestRunning)
        {
            if (_appTest.Measured is { } measured)
            {
                KeepMeasurement(measured);
            }

            OnAppTestChanged();
        }

        OnPropertyChanged(nameof(AppTestText));
    }

    // The last one of each app. A real test is worth more than a comparison made by itself.
    private void KeepMeasurement(AppTestResult measured)
    {
        List<AppTestResult> results = _settingsService.Current.AppTestResults;
        int old = results.FindIndex(result => result.App.Equals(measured.App, StringComparison.OrdinalIgnoreCase));
        if (old >= 0 && measured.ByItself && !results[old].ByItself)
        {
            return;
        }

        if (old >= 0 || results.Count >= KeptMeasurements)
        {
            results.RemoveAt(Math.Max(0, old));
        }

        results.Add(measured);
        _settingsService.Save(_settingsService.Current);
        OnPropertyChanged(nameof(MeasuredApps));
        OnPropertyChanged(nameof(MeasuredAppsText));
        OnPropertyChanged(nameof(AppTestText));
    }

    public IReadOnlyList<AppTestResult> MeasuredApps => _settingsService.Current.AppTestResults.OrderByDescending(result => result.Watts).ToArray();
    public string MeasuredAppsText => MeasuredApps.Count == 0
        ? "Nothing measured yet. Close a busy app, change the power plan or dim the screen on battery, and PowerTray compares the watts by itself, or use Test this app on the page of an app."
        : "Watts saved: without an app, from tests and from busy apps you closed on battery, and by what you changed, such as the power plan or the brightness.";

    private void OnAppTestChanged()
    {
        OnMeasuringChanged();
        foreach (string property in new[] { nameof(IsAppTestRunning), nameof(CanTestApp), nameof(AppTestButtonText), nameof(AppTestText) })
        {
            OnPropertyChanged(property);
        }
    }

    private void OnMeasuringChanged()
    {
        // The user leaves the PC alone, so Windows would turn the screen off and with it the largest part of the watts.
        SetThreadExecutionState(IsMeasuring ? KeepUntilChanged | SystemRequired | DisplayRequired : KeepUntilChanged);
        ConfigureTimer();
        _clearSamplesOnNextDashboardOpen |= IsMonitoringPaused;
        OnPropertyChanged(nameof(IsMonitoringPaused));
    }

    public ObservableCollection<RowItem<AppProcess>> AppProcesses { get; } = [];
    public string AppProcessesText { get; private set; } = string.Empty;
    public IReadOnlyList<AppRunRow> AppRuns { get; private set; } = [];
    public string AppRunsText { get; private set; } = string.Empty;

    // On the page of an app: 0 its processes, 1 its runs, 2 its history.
    public int AppPageView
    {
        get => _appPageView;
        set
        {
            if (value >= 0 && SetProperty(ref _appPageView, value))
            {
                OnPropertyChanged(nameof(IsAppProcessesView));
                OnPropertyChanged(nameof(IsAppRunsView));
                OnPropertyChanged(nameof(IsAppHistoryView));
            }
        }
    }

    public bool IsAppProcessesView => AppPageView == 0;
    public bool IsAppRunsView => AppPageView == 1;
    public bool IsAppHistoryView => AppPageView == 2;

    // Of a browser: what its processes were for, in the time of the graph.
    public IReadOnlyList<LiveFact> AppParts { get; private set; } = [];
    public string AppPartsText { get; private set; } = string.Empty;
    // Of a browser with the extension: the sites, since PowerTray started. They are kept only in memory.
    public IReadOnlyList<LiveFact> AppSites { get; private set; } = [];
    public string AppSitesText { get; private set; } = string.Empty;

    private void RefreshAppParts(string? app, IReadOnlyList<UsageSlice> slices, DateTimeOffset from, DateTimeOffset to)
    {
        IReadOnlyList<BrowserPart> parts = app is null ? [] : BrowserParts.Use(slices, app, from, to, _processStatsService.UsageHistory.DrainModel);
        double whole = parts.Sum(BrowserParts.Amount);
        AppParts = whole <= 0 ? [] : parts.Select((part, i) => new LiveFact(part.Name, $"{(part.Watts >= 0.05 ? $"{part.Watts:N1} W, " : "")}{BrowserParts.Amount(part) / whole * 100:N0}%")
        {
            Share = BrowserParts.Amount(part),
            Shade = 1 - 0.85 * i / parts.Count
        }).ToArray();
        BrowserSites sites = _processStatsService.Sites;
        AppSites = app is null ? [] : sites.Largest(app, 6).Select(site => new LiveFact(site.Site, $"{site.Share * 100:N0}%")).ToArray();
        AppSitesText = AppSites.Count > 0 ? $"SITES SINCE {sites.Since:HH:mm}" : string.Empty;
        AppPartsText = AppParts.Count == 0 || AppSites.Count > 0 ? string.Empty : BrowserParts.Describe(parts);
        OnPropertyChanged(nameof(AppParts));
        OnPropertyChanged(nameof(AppPartsText));
        OnPropertyChanged(nameof(AppSites));
        OnPropertyChanged(nameof(AppSitesText));
    }

    private void RefreshAppProcesses(string app)
    {
        AppProcess[] all = _processStatsService.Processes[app].Concat(ScriptsOf(app).SelectMany(script => _processStatsService.Processes[script].Select(process => process with { Script = script }))).OrderByDescending(process => process.CpuPercent).ThenByDescending(process => process.MemoryBytes).ToArray();
        UpdateItems(AppProcesses, all.Take(ShownProcesses));
        AppProcessesText = app == ProcessUsageInfo.InterruptsName ? DriversText
            : all.Length == 0 ? "Not running now."
            : $"{all.Length} running, {all.Sum(process => process.CpuPercent):N1}% CPU and {AppProcess.FormatMemory(all.Sum(process => process.MemoryBytes))} together{(all.Length > ShownProcesses ? $". The {ShownProcesses} busiest:" : "")}";
        OnPropertyChanged(nameof(AppProcessesText));
    }

    private void RefreshAppRuns(string app, DateTimeOffset now)
    {
        LearnedDrain? learned = _processStatsService.UsageHistory.DrainModel.Learned();
        IReadOnlyList<AppRun> runs = _processStatsService.UsageHistory.GetRuns(app, GroupsScripts);
        AppRuns = runs.Take(ShownRuns).Select(run => AppRunRow.Create(run, now, learned, app)).ToArray();
        AppRunsText = runs.Count == 0 ? "No longer work recorded yet. A run starts when the app uses 1% CPU or more, and ends after 5 quiet minutes."
            : $"{runs.Count} {(runs.Count == 1 ? "run" : "runs")} in the last 14 days, {AppUsageRow.FormatMinutes(TimeSpan.FromSeconds(runs.Sum(run => run.Seconds)))} together. Pauses under 5 minutes count as one run. Click one to see it on the graph.";
        OnPropertyChanged(nameof(AppRuns));
        OnPropertyChanged(nameof(AppRunsText));
    }

    // Whole points of the graph, in the shortest period that still holds the run.
    public static (UsagePeriod Period, DateTimeOffset Start, DateTimeOffset End) FindOnGraph(AppRun run, DateTimeOffset now) => FindOnGraph(run.Start, run.End, now);

    private static (UsagePeriod Period, DateTimeOffset Start, DateTimeOffset End) FindOnGraph(DateTimeOffset start, DateTimeOffset end, DateTimeOffset now)
    {
        UsagePeriod period = UsagePeriods.FirstOrDefault(period => now - start < period.Length - period.Slot, UsagePeriods[^1]);
        long slot = period.Slot.Ticks;
        return (period, new DateTimeOffset(start.UtcTicks / slot * slot, TimeSpan.Zero).ToLocalTime(), new DateTimeOffset((end.UtcTicks / slot + 1) * slot, TimeSpan.Zero).ToLocalTime());
    }

    public ICommand ShowRunCommand => _showRunCommand ??= new RelayCommand(parameter =>
    {
        if (parameter is AppRunRow { CanShow: true } row && _selectedUsageApp is { } app)
        {
            (UsagePeriod period, DateTimeOffset start, DateTimeOffset end) = FindOnGraph(row.Run, DateTimeOffset.Now);
            ShowUsage(period, app, (start, end));
        }
    });

    // After every refresh of the list. The two weeks change slowly and are read once a minute.
    private void RefreshAppDetails(DateTimeOffset now)
    {
        AppDetailsRow = _selectedUsageApp is not { } app ? null
            : UsageTable.Rows.FirstOrDefault(item => item.Row.IsApp && item.Row.Name.Equals(app, StringComparison.OrdinalIgnoreCase))?.Row
                ?? new AppUsageRow(app, 0, 0, TimeSpan.Zero, 0, 0, true) { IsEfficient = _efficiencyMode.IsOn(app), IsRemembered = IsSlowedOnBattery(app) };
        if (_selectedUsageApp is { } running)
        {
            RefreshAppProcesses(running);
        }

        if (_selectedUsageApp is { } name && (name != _appHistoryApp || (now - _lastAppHistory).Duration() >= TimeSpan.FromMinutes(1)))
        {
            AppUsageHistoryService history = _processStatsService.UsageHistory;
            AppDetails = AppHistory.Build(GroupedFor(name, history.GetSlices(now.AddDays(-AppHistory.ShownDays))), name, now, history.DrainModel);
            RefreshAppRuns(name, now);
            (_appHistoryApp, _lastAppHistory) = (name, now);
            OnPropertyChanged(nameof(AppDetails));
        }

        foreach (string property in new[] { nameof(IsAppDetailsVisible), nameof(IsUsageListVisible), nameof(IsUsageTableVisible), nameof(AppDetailsName), nameof(AppDetailsRow), nameof(CanTestApp), nameof(AppTestText) })
        {
            OnPropertyChanged(property);
        }
    }

    // It adds up as many as 24 hours of minutes, so not at every reading.
    private void RefreshSinceUnplugged(DateTimeOffset now)
    {
        if (!Battery.IsPluggedIn && (!IsLivePageVisible || (now - _lastSinceUnplugged).Duration() < SlowTextInterval))
        {
            return;
        }

        string text = string.Empty;
        int? unpluggedAt = null;
        if (!Battery.IsPluggedIn)
        {
            unpluggedAt = _batteryUsageService.GetUnpluggedAtPercent();
            _lastSinceUnplugged = now;
            AppUsageHistoryService history = _processStatsService.UsageHistory;
            string used = BatteryTimeRules.DescribeSinceUnplugged(Grouped(history.GetSlices(now - AppUsageHistoryService.MinutesPeriod)), now, history.DrainModel);
            text = used.Length == 0 ? used : $"{(IsBackgroundRecordingEnabled ? "Since unplugged" : "Recorded since unplugged")}: {used}";
        }

        if (text != SinceUnpluggedText || unpluggedAt != _unpluggedAtPercent)
        {
            (SinceUnpluggedText, _unpluggedAtPercent) = (text, unpluggedAt);
            NotifyTopCardsChanged();
        }
    }

    [DllImport("kernel32.dll")]
    private static extern uint SetThreadExecutionState(uint flags);
}

using System.Collections.ObjectModel;
using System.Diagnostics;
using System.Windows.Input;
using PowerTray.Models;
using PowerTray.Services;

namespace PowerTray.ViewModels;

public sealed record UsagePeriod(string Name, TimeSpan Length, TimeSpan Slot)
{
    public override string ToString() => Name;
}

// One place in the app list. It stays while its content changes, so a click never lands on a row that was just rebuilt.
public sealed class RowItem<T>(T row) : ObservableObject
{
    private T _row = row;

    public T Row
    {
        get => _row;
        set => SetProperty(ref _row, value);
    }
}

public enum DashboardPage
{
    Live,
    Watts,
    Apps,
    History,
    System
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
    private DateTimeOffset _lastForgottenCheck;
    private IReadOnlyDictionary<string, double>? _networkUse;
    private (UsagePeriod, (DateTimeOffset, DateTimeOffset)?)? _networkUseOf;
    private DateTimeOffset _networkUseAsked;
    private bool _usageAwayOnly;
    private string? _selectedUsageApp;
    private int _usageRequest;
    private DateTimeOffset _nextWeeklyReportCheck;
    private DateTimeOffset _nextBatteryChangeCheck;
    private DateTimeOffset _nextAppVersionCheck;
    private readonly AppVersions _appVersions = new(System.IO.Path.Combine(LogService.AppDataRoot, "app-versions.json"));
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

    // Ranks the apps by battery use as well.
    public bool UsageOnBatteryOnly
    {
        get => _usageOnBatteryOnly;
        set
        {
            if (SetProperty(ref _usageOnBatteryOnly, value))
            {
                UsageTable.Sort = value ? AppColumn.Battery : ColumnOf(SelectedUsageGraph);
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

    // Shows the clicked app on the graph, and its history instead of the list. Without an app it goes back to the list.
    public ICommand SelectUsageAppCommand => _selectUsageAppCommand ??= new RelayCommand(parameter =>
    {
        if (parameter is null or AppUsageRow { IsApp: true })
        {
            _selectedUsageApp = (parameter as AppUsageRow)?.Name;
            RefreshUsagePeriod();
        }
        else if (parameter is AppUsageRow { Name: AppUsageHistoryService.OtherName } && IsListOn(SystemView.Programs))
        {
            ShowShortLivedPrograms();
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
            bool byHand = _slowedByHand.Remove(app.Name);
            _fastInMode.Add(app.Name);
            if (_slowedWhileLow.Remove(app.Name) || !byHand)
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
        // An app that is closed now can still be slowed the next time.
        else if (WhyNotSlowDown(app.Name) is { } reason && (ProcessUsageInfo.IsSystemName(app.Name) || _processStatsService.FindProcesses(app.Name).Count > 0))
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

    // For buttons in messages and tips: by the time of the click it can be on already.
    private void SlowOnBattery(string app)
    {
        if (!IsSlowedOnBattery(app))
        {
            ToggleEfficiencyOnBatteryCommand.Execute(new AppUsageRow(app, 0, 0, TimeSpan.Zero, 0, 0, true));
        }
    }

    // The button of a row. For a remembered app it ends that; the right-click menu sets it.
    public ICommand ToggleSlowCommand => _toggleSlowCommand ??= new RelayCommand(parameter =>
    {
        ICommand command = parameter is AppUsageRow { IsRemembered: true } ? ToggleEfficiencyOnBatteryCommand : ToggleEfficiencyModeCommand;
        command.Execute(parameter);
        if (parameter is AppUsageRow app)
        {
            SlowScriptsLike(app.Name);
        }

        RefreshProcesses();
    });

    // The scripts started in an app do the same as the app.
    private void SlowScriptsLike(string app)
    {
        bool isOn = _efficiencyMode.IsOn(app);
        foreach (string script in ScriptsOf(app).Where(name => !ProcessUsageInfo.IsSystemName(name) && _efficiencyMode.IsOn(name) != isOn && !IsSlowedOnBattery(name)))
        {
            if (isOn && WhyNotSlowDown(script) is null)
            {
                _slowedByHand.Add(script);
                SlowDown(script);
            }
            else if (!isOn && _slowedByHand.Remove(script))
            {
                _efficiencyMode.Restore(script);
                _slowedAt.Remove(script);
            }
        }
    }

    // The scripts running in an app now. None when Settings show them by themselves.
    private IEnumerable<string> ScriptsOf(string app) => !GroupsScripts ? [] : ProcessRows.Group(_processStatsService.Usage, isGrouped: true)
        .Where(group => group.Key.Equals(app, StringComparison.OrdinalIgnoreCase)).SelectMany(group => group)
        .Where(process => process.Started != default && !process.Name.Equals(app, StringComparison.OrdinalIgnoreCase)).Select(process => process.Name).Distinct(StringComparer.OrdinalIgnoreCase);

    private IReadOnlyList<UsageSlice> Grouped(IReadOnlyList<UsageSlice> slices) => GroupsScripts ? AppUsageHistoryService.GroupScripts(slices) : slices;

    // The page of a script that counts for its terminal in the lists still shows the script itself.
    private IReadOnlyList<UsageSlice> GroupedFor(string app, IReadOnlyList<UsageSlice> slices) => slices.Any(slice => slice.Starters?.ContainsKey(app) == true) ? slices : Grouped(slices);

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
    private void ShowWeek()
    {
        UsageOnBatteryOnly = true;
        UsageAwayOnly = false;
        ShowUsage(UsagePeriods[^1]);
    }

    private void ShowUsage(UsagePeriod period, string? app = null, (DateTimeOffset, DateTimeOffset)? selection = null, string graph = CpuCard)
    {
        ShowPage(DashboardPage.Apps);
        SelectedUsageView = 0;
        SelectedUsageGraph = graph;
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
            ShowAlert(new Alert("Battery use of the last 7 days", report, TimeSpan.FromMinutes(1),
            [
                new("What to do", "Up to five changes that would save the most", ShowTips, OpensDashboard: true),
                new("Show", "Open the Apps tab", ShowWeek, OpensDashboard: true)
            ]));
        }
    }

    // Also at most once a week. The hour in between keeps it cheap: it adds up two weeks.
    private void CheckBatteryChange(DateTimeOffset now)
    {
        AppUsageHistoryService history = _processStatsService.UsageHistory;
        // Two cards at once would hide each other.
        if (!_settingsService.Current.EnableBatteryChangeAlert || now < _nextBatteryChangeCheck || now - _settingsService.Current.LastBatteryChange < WeeklyReport.Period ||
            now - _lastAlert < TimeSpan.FromMinutes(2) || history.GetSlices(now - TimeSpan.FromMinutes(1)).LastOrDefault() is not { Away: false })
        {
            return;
        }

        _nextBatteryChangeCheck = now.AddHours(1);
        if (BatteryChange.Describe(history.GetSlices(now - BatteryChange.Period), now, history.DrainModel) is { } change)
        {
            _settingsService.Current.LastBatteryChange = now;
            _settingsService.Save(_settingsService.Current);
            ShowAlert(new Alert("The battery lasts shorter than before", change, TimeSpan.FromMinutes(1), [new("Show", "Open the Apps tab with the last 7 days on battery", ShowWeek, OpensDashboard: true)]));
        }
    }

    // Once an hour, with the user at the PC and no other card in the way.
    private async Task CheckAppVersionsAsync(DateTimeOffset now)
    {
        AppUsageHistoryService history = _processStatsService.UsageHistory;
        if (!_settingsService.Current.EnableAppUpdateAlert || now < _nextAppVersionCheck || now - _lastAlert < TimeSpan.FromMinutes(2) || history.GetSlices(now - TimeSpan.FromMinutes(1)).LastOrDefault() is not { Away: false })
        {
            return;
        }

        _nextAppVersionCheck = now.AddHours(1);
        HashSet<string> quiet = QuietApps;
        string[] updated = [];
        ILookup<string, int> processes = _processStatsService.Usage.Where(process => process.Started != default && !process.IsSystemProcess).ToLookup(process => process.Name, process => process.ProcessId, StringComparer.OrdinalIgnoreCase);
        try
        {
            (string App, string Text)? worse = await Task.Run<(string, string)?>(() =>
            {
                // The ones that did some work today: the others do not matter.
                var files = AppUsageHistoryService.BuildReport(history.GetSlices(now - AppUsageHistoryService.MinutesPeriod), now - AppUsageHistoryService.MinutesPeriod, now, batteryOnly: false, history.DrainModel).Rows
                    .Where(row => row.IsApp && processes.Contains(row.Name))
                    .ToDictionary(row => row.Name, row => (IReadOnlyList<string>)processes[row.Name].Select(ProcessReader.ReadImagePath).OfType<string>().ToArray(), StringComparer.OrdinalIgnoreCase);
                IReadOnlyDictionary<string, AppVersion> versions = _appVersions.Update(files, now);
                updated = versions.Where(app => app.Value.Since == now && app.Value.Before is not null).Select(app => $"{app.Key} updated to {app.Value.Version}").ToArray();
                foreach (string app in files.Keys.Where(app => !quiet.Contains(app) && versions.TryGetValue(app, out AppVersion? version) && version is { Before: not null, IsTold: false }))
                {
                    if (AppVersions.Describe(app, versions[app], history.GetSlices(versions[app].Since - AppVersions.Compared), history.DrainModel.Learned()) is { } text)
                    {
                        _appVersions.SetTold(app);
                        return (app, text);
                    }
                }

                return null;
            });
            Array.ForEach(updated, MarkOnGraphs);
            if (worse is { } found)
            {
                ShowAlert(AlertAbout(found.App, "Busier since its update", found.Text, TimeSpan.FromMinutes(1)));
            }
        }
        catch (Exception ex)
        {
            LogService.Error(ex, "Could not compare the versions of the apps.");
        }
    }

    private async Task InstallUpdateAsync(NewVersion version)
    {
        try
        {
            StatusMessage = $"Downloading {version.Name}...";
            await UpdateCheck.InstallAsync(version);
            System.Windows.Application.Current.Shutdown();
        }
        catch (Exception ex) // Also when Windows' question is answered with No.
        {
            LogService.Error(ex, "Could not install the new version.");
            Notify($"{version.Name} was not installed: {ex.Message}");
        }
    }

    // At most once a week, and only when the user turned it on.
    private async Task CheckForUpdateAsync(DateTimeOffset now)
    {
        if (!_settingsService.Current.EnableUpdateCheck || (now - (_settingsService.Current.LastUpdateCheck ?? DateTimeOffset.MinValue)).Duration() < UpdateCheck.Interval)
        {
            return;
        }

        _settingsService.Current.LastUpdateCheck = now;
        _settingsService.Save(_settingsService.Current);
        try
        {
            if (await UpdateCheck.FindNewerAsync() is { } version)
            {
                var page = new AlertButton("What is new", "Opens the page of the new version", () => Process.Start(new ProcessStartInfo(UpdateCheck.ReleasesPage) { UseShellExecute = true })?.Dispose());
                ShowAlert(new Alert("New version", $"{version.Name} is out, you have {UpdateCheck.CurrentVersion.ToString(3)}.", TimeSpan.FromMinutes(1),
                    version.Setup is null ? [page] : [new("Install", "Downloads it from GitHub, checks it and installs it. PowerTray closes and starts again.", () => _ = InstallUpdateAsync(version)), page]));
            }
        }
        catch (Exception ex)
        {
            _settingsService.Current.LastUpdateCheck = now - UpdateCheck.Interval + TimeSpan.FromHours(1); // Perhaps there was no network yet.
            _settingsService.Save(_settingsService.Current);
            LogService.Info($"No answer about new versions: {ex.Message}");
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
        string[] onBattery = pluggedIn ? [] : [.. _settingsService.Current.EfficiencyModeAppsOnBattery, .. SlowedOverBudget];
        string[] inMode = [.. (CurrentMode?.Slowed ?? []).Where(app => !_fastInMode.Contains(app) && !ProcessUsageInfo.IsSystemName(app))];
        string[] wanted = [.. _slowedByHand, .. _slowedWhileLow, .. inMode, .. onBattery, .. onBattery.SelectMany(ScriptsOf).Where(script => !_keptFast.Contains(script) && !ProcessUsageInfo.IsSystemName(script))];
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
        bool saving = IsSavingBattery && _settingsService.Current.SaveBatterySlowsApps;
        int limit = saving ? 101 : _settingsService.Current.SlowBackgroundAppsBelowPercent;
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
        string[] busy = BatteryTimeRules.FindIdleDrainers(history.GetSlices(now - BatteryTimeRules.BusyWindow), now, BatteryTimeRules.BusyWindow, inUse, DrainModel.Empty)
            .Select(row => row.Name)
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
            Warn("Background apps slowed", $"{(saving ? "Saving battery" : $"Battery below {limit}%")}: {string.Join(", ", added)} now {(added.Length == 1 ? "runs" : "run")} in Efficiency mode while you are not using {(added.Length == 1 ? "it" : "them")}.", isUrgent: true);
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

        PauseDimmerForApp();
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

    public AppTable UsageTable => field ??= new AppTable(SelectUsageAppCommand, () => RefreshUsagePeriod());
    public ObservableCollection<RowItem<LiveCard>> UsageCards { get; } = [];
    public TimeGraph? UsageGraph { get; private set; }
    // The app of the second line in the graph.
    public string UsageLineText { get; private set; } = string.Empty;
    public IReadOnlyList<LiveFact> UsageFacts { get; private set; } = [];

    public RowItem<LiveCard>? SelectedUsageCard
    {
        get => UsageCards.FirstOrDefault(item => item.Row.Kind == SelectedUsageGraph) ?? UsageCards.FirstOrDefault();
        set => SelectedUsageGraph = value?.Row.Kind ?? SelectedUsageGraph;
    }

    // What the large graph shows, by the names of the cards.
    public string SelectedUsageGraph
    {
        get => _selectedUsageGraph;
        set
        {
            if (value != _selectedUsageGraph)
            {
                _selectedUsageGraph = value;
                UsageTable.Sort = UsageOnBatteryOnly ? AppColumn.Battery : ColumnOf(value);
                RefreshUsagePeriod();
            }
        }
    }

    // The column of the apps that belongs to a card. CPU work is what heats the CPU.
    private static AppColumn ColumnOf(string kind) => kind switch
    {
        BatteryCard or WattsCard => AppColumn.Battery,
        MemoryCard => AppColumn.Memory,
        GpuCard => AppColumn.Gpu,
        DiskCard => AppColumn.Disk,
        NetworkCard => AppColumn.Network,
        _ => AppColumn.Cpu
    };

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
        UsagePeriod period = SelectedUsagePeriod;
        TimeSpan slot = period.Slot;
        // Whole slots, so the graph moves one point at a time instead of changing shape on every refresh.
        DateTimeOffset end = new DateTimeOffset((now.UtcTicks / slot.Ticks + 1) * slot.Ticks, TimeSpan.Zero).ToLocalTime();
        DateTimeOffset start = end - period.Length;
        if (_usageSelectionTime is { } time && time.End <= start)
        {
            _usageSelectionTime = null; // It moved out of the graph on the left.
        }

        int request = ++_usageRequest;
        Func<UsageData> read = PrepareUsageData(start, end);
        if (force)
        {
            ShowUsagePeriod(now, start, end, read());
        }
        else
        {
            _ = ShowLaterAsync();
        }

        // By itself, while the user may be scrolling or typing. A click gets its answer at once.
        async Task ShowLaterAsync()
        {
            try
            {
                UsageData data = await Task.Run(read);
                if (request == _usageRequest && IsUsageDetailsVisible)
                {
                    ShowUsagePeriod(now, start, end, data);
                }
            }
            catch (Exception ex)
            {
                LogService.FeatureError(LogFeature.CpuGpuUsage, ex, "Failed to refresh the Apps tab.");
            }
        }
    }

    // What takes long on the Apps tab. AllSlices: with the scripts by themselves, for the peaks of the graph.
    private sealed record UsageData(IReadOnlyList<UsageSlice> AllSlices, SensorSample?[] Slots, AppUsageReport Report, AppUsageReport? LastWeek, double?[]? AppLine);

    // Takes what was chosen now; the rest can run on any thread.
    private Func<UsageData> PrepareUsageData(DateTimeOffset start, DateTimeOffset end)
    {
        AppUsageHistoryService history = _processStatsService.UsageHistory;
        UsagePeriod period = SelectedUsagePeriod;
        bool isWeek = period.Length > AppUsageHistoryService.MinutesPeriod, isWholePeriod = _usageSelectionTime is null;
        bool onBatteryOnly = UsageOnBatteryOnly, awayOnly = UsageAwayOnly;
        (DateTimeOffset from, DateTimeOffset to) = _usageSelectionTime ?? (start, end);
        string graph = ShownUsageGraph;
        AppColumn sort = UsageTable.Sort;
        string? app = _selectedUsageApp;
        IReadOnlyDictionary<string, double>? network = ReadsNetworkUse ? _networkUse ?? new Dictionary<string, double>() : null;
        int count = (int)(period.Length / period.Slot);
        return () =>
        {
            IReadOnlyList<UsageSlice> allSlices = history.GetSlices(isWeek ? start - period.Length : start);
            // The peaks of the graph name the script, the lists the terminal it was started in.
            IReadOnlyList<UsageSlice> slices = Grouped(allSlices);
            if (awayOnly)
            {
                slices = slices.Where(slice => slice.Away).ToArray(); // For the list only: the graph above keeps all of the time.
            }

            DrainModel model = history.DrainModel;
            return new UsageData(
                allSlices,
                AppUsageHistoryService.BuildSlots(allSlices, start, period.Slot, count),
                AppUsageHistoryService.BuildTable(slices, from, to, onBatteryOnly, model, sort, network),
                isWeek && isWholePeriod ? AppUsageHistoryService.BuildReport(slices, from - period.Length, from, onBatteryOnly, model, allApps: true) : null,
                app is null ? null : AppLine(graph, app, GroupedFor(app, allSlices), start, period.Slot, count));
        };
    }

    private IEnumerable<string> ShownUsageGraphs => new[] { CpuCard, TemperatureCard, MemoryCard, GpuCard, DiskCard, NetworkCard }.Where(IsCardShown).DefaultIfEmpty(CpuCard);
    private string ShownUsageGraph => ShownUsageGraphs.Contains(SelectedUsageGraph) ? SelectedUsageGraph : ShownUsageGraphs.MinBy(kind => Array.IndexOf(CardOrder, kind))!;
    // Windows counts the network without telling whether the charger was in or the screen on.
    private bool ReadsNetworkUse => ShownUsageGraph == NetworkCard && !UsageOnBatteryOnly && !UsageAwayOnly;

    private void ShowUsagePeriod(DateTimeOffset now, DateTimeOffset start, DateTimeOffset end, UsageData data)
    {
        TimeSpan slot = SelectedUsagePeriod.Slot;
        _usageStart = start;
        bool isWeek = SelectedUsagePeriod.Length > AppUsageHistoryService.MinutesPeriod;
        (IReadOnlyList<UsageSlice> allSlices, SensorSample?[] slots, AppUsageReport report, AppUsageReport? lastWeek, double?[]? appLine) = data;
        IReadOnlyList<string> timeLabels = SelectedUsagePeriod.Length <= AppUsageHistoryService.RecentPeriod
            ? ["10m", "8m", "6m", "4m", "2m", "Now"]
            : isWeek ? [.. Enumerable.Range(0, 7).Select(i => _usageStart.AddDays(i).ToString("ddd")), "Now"]
            : [.. Enumerable.Range(0, 5).Select(i => (_usageStart + SelectedUsagePeriod.Length * (i / 5d)).ToString("HH:mm")), "Now"];

        GraphSelection? selection = _usageSelectionTime is { } selected
            ? new GraphSelection(
                Math.Max(0, (int)Math.Round((selected.Start - _usageStart) / slot)),
                Math.Max(0, (int)Math.Round((selected.End - _usageStart) / slot) - 1))
            : null;

        (DateTimeOffset from, DateTimeOffset to) = _usageSelectionTime ?? (_usageStart, end);
        UpdateItems(UsageCards, InOrder(ShownUsageGraphs.Select(kind => PastCard(kind, slots, _usageStart, slot, selection))));
        LiveCard card = SelectedUsageCard!.Row;
        IReadOnlyDictionary<string, AppCost> costs = GetAppCosts(now, GroupsScripts);
        KeyValuePair<string, AppCost> best = costs.Where(app => !ProcessUsageInfo.IsSystemName(app.Key)).DefaultIfEmpty().MaxBy(app => app.Value.Time);
        UsageExtraTimeText = best.Value.Time < MinExtraTime ? string.Empty
            : Battery.IsPluggedIn ? $"On battery {best.Key} would use about {best.Value.Watts:N1} W"
            : $"Close {best.Key}: about +{AppUsageRow.FormatMinutes(best.Value.Time)}";
        UsageTable.Show(Describe(report.Rows).Select(row => !row.IsApp ? row : row with
        {
            IsMeasured = costs.GetValueOrDefault(row.Name).IsMeasured,
            Effect = GetEffect(row.Name, now),
            ExtraTime = costs.GetValueOrDefault(row.Name).Time,
            WattsOnBattery = Battery.IsPluggedIn ? costs.GetValueOrDefault(row.Name).Watts : 0,
            LastWeek = lastWeek?.Duration >= MinLastWeek
                ? lastWeek.Rows.FirstOrDefault(old => old.Name.Equals(row.Name, StringComparison.OrdinalIgnoreCase)) ?? new AppUsageRow(row.Name, 0, 0, TimeSpan.Zero, 0, 0, true)
                : null
        }).ToArray());
        if (ReadsNetworkUse)
        {
            _ = ReadNetworkUseAsync(from, to < now ? to : now);
        }

        UsageGraph = PastGraph(card, slots, _usageStart, slot, timeLabels) with
        {
            Selection = selection,
            Events = EventsBetween(_usageStart, end),
            Overlay = appLine
        };
        UsageLineText = UsageGraph.Overlay is null ? string.Empty : _selectedUsageApp!;
        UsageFacts = DescribePast(card.Kind, slots, slot, selection, report.Apps, AppUsageHistoryService.SlowedTime(allSlices, from, to)).Where(fact => fact.Text.Length > 0).ToArray();
        string timeFormat = slot < TimeSpan.FromMinutes(1) ? "HH:mm:ss" : isWeek ? "ddd HH:mm" : "HH:mm";
        UsageRangeText = _usageSelectionTime is null
            ? $"Last {SelectedUsagePeriod.Name}"
            : $"{from.ToString(timeFormat)} - {to.ToString(timeFormat)} ({AppUsageRow.FormatDuration(to - from)})";
        UsageSummaryText = FormatUsageSummary(report, lastWeek);

        foreach (string property in new[]
        {
            nameof(SelectedUsageCard), nameof(UsageGraph), nameof(UsageLineText), nameof(UsageFacts), nameof(UsageRangeText), nameof(UsageSummaryText), nameof(UsageExtraTimeText), nameof(UsageSummaryToolTip)
        })
        {
            OnPropertyChanged(property);
        }

        RefreshAppParts(_selectedUsageApp, allSlices, from, to);
        RefreshAppDetails(now);
    }

    // The part of one app in a graph. Its heat is not known, and its network use only as a sum.
    private double?[]? AppLine(string kind, string app, IReadOnlyList<UsageSlice> slices, DateTimeOffset start, TimeSpan slot, int count)
    {
        double?[] Line(Func<UsageSlice, Dictionary<string, double>?> amounts) => AppUsageHistoryService.BuildAppSlots(slices, start, slot, count, app, amounts);
        return kind switch
        {
            CpuCard => Line(slice => slice.AppCpuSeconds),
            GpuCard => Line(slice => slice.AppGpuSeconds),
            DiskCard => Line(slice => slice.AppDiskMegabytes),
            MemoryCard when Memory.TotalBytes > 0 => Line(slice => slice.AppMemory).Select(megabytes => megabytes * DiskAndNetwork.Megabyte / Memory.TotalBytes * 100).ToArray(),
            _ => null
        };
    }

    // Asked again once a minute, and at once for another time.
    private async Task ReadNetworkUseAsync(DateTimeOffset from, DateTimeOffset to)
    {
        var wanted = (SelectedUsagePeriod, _usageSelectionTime);
        if (wanted != _networkUseOf)
        {
            _networkUse = null;
        }
        else if ((DateTimeOffset.Now - _networkUseAsked).Duration() < TimeSpan.FromMinutes(1))
        {
            return;
        }

        (_networkUseOf, _networkUseAsked) = (wanted, DateTimeOffset.Now);
        IReadOnlyDictionary<string, double> use;
        try
        {
            use = await Task.Run(() => AppNetworkUse.ReadAsync(from, to, _processStatsService.FindName));
        }
        catch (Exception ex) // Without the Windows service that counts.
        {
            LogService.Info($"No network use per app from Windows: {ex.Message}");
            use = new Dictionary<string, double>();
        }

        if (wanted == _networkUseOf) // Not when the user chose another time meanwhile.
        {
            _networkUse = use;
            RefreshUsagePeriod();
        }
    }

    private string FormatUsageSummary(AppUsageReport report, AppUsageReport? lastWeek)
    {
        if (SelectedUsageGraph == NetworkCard)
        {
            return UsageOnBatteryOnly || UsageAwayOnly ? "Windows counts the network for all of the time: turn off \"On battery\" and \"Away\" to see it per app."
                : _networkUse is null ? "Asking Windows for the network use per app, this takes a few seconds..."
                : "Network use per app is counted by Windows, also while PowerTray was closed. What goes through a VPN counts twice: for the app and for the VPN.";
        }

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

        return SelectedUsageGraph == TemperatureCard ? "Drag over the hot time in the graph to see who was busy then. The red line below it: the CPU slowed itself down."
            : IsBackgroundRecordingEnabled || SelectedUsagePeriod == UsagePeriods[0]
            ? "Drag over the graph to pick a time."
            : "Background readings are off: only time with the dashboard open is recorded.";
    }

    // While plugged in it is what they would use on battery, once the watts of this PC are known.
    private IReadOnlyDictionary<string, AppCost> GetAppCosts(DateTimeOffset now, bool isGrouped = false)
    {
        AppUsageHistoryService history = _processStatsService.UsageHistory;
        LearnedDrain? learned = Battery.IsPluggedIn ? history.DrainModel.Learned() : null;
        if (Battery.IsPluggedIn && learned is null)
        {
            return new Dictionary<string, AppCost>();
        }

        IReadOnlyList<UsageSlice> slices = history.GetSlices(now - AppUsageHistoryService.RecentPeriod);
        slices = isGrouped ? AppUsageHistoryService.GroupScripts(slices) : slices;
        return BatteryTimeRules.Costs(learned is { } watts ? slices.Select(watts.AsOnBattery).ToArray() : slices, now, RemainingWattHours, history.DrainModel, _settingsService.Current.AppTestResults);
    }

    private double RemainingWattHours =>
        (Battery.BatteryHealth.FullChargeCapacityMilliWattHours ?? Battery.BatteryHealth.DesignCapacityMilliWattHours ?? 0) / 1000d * Battery.Percentage / 100;

    internal static void UpdateItems<T>(ObservableCollection<RowItem<T>> items, IEnumerable<T> rows)
    {
        int count = 0;
        foreach (T row in rows)
        {
            if (count < items.Count)
            {
                items[count].Row = row;
            }
            else
            {
                items.Add(new RowItem<T>(row));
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
        if (threshold <= 0 || pluggedIn || IsPcTestRunning)
        {
            return;
        }

        AppUsageHistoryService history = _processStatsService.UsageHistory;
        if (AppDrainAlertRules.Check(history.GetSlices(now - AppDrainAlertRules.Window), now, threshold, history.DrainModel, QuietApps) is { } app &&
            now - _lastAppDrainAlerts.GetValueOrDefault(app.Name) >= AppDrainAlertCooldown)
        {
            _lastAppDrainAlerts[app.Name] = now;
            ShowAlert(AlertAbout(app.Name, "High CPU use on battery", AppDrainAlertRules.Describe(app, GetAppCosts(now).GetValueOrDefault(app.Name).Time), TimeSpan.FromSeconds(20)));
        }
    }

    // A job that goes on by itself: a script, a build or a page left open. It shares the pause with the alert above, so nothing is told twice.
    private void CheckForgottenApps(bool pluggedIn, DateTimeOffset now)
    {
        TimeSpan window = TimeSpan.FromMinutes(_settingsService.Current.ForgottenAppMinutes);
        if (window <= TimeSpan.Zero || pluggedIn || IsMeasuring || _foreground is null || now - _foreground.Started < window || (now - _lastForgottenCheck).Duration() < TimeSpan.FromMinutes(1))
        {
            return;
        }

        _lastForgottenCheck = now;
        AppUsageHistoryService history = _processStatsService.UsageHistory;
        IReadOnlyList<UsageSlice> slices = history.GetSlices(now - window);
        // Nobody would see it while the screen is off or Windows is locked.
        if (slices.LastOrDefault() is not { Away: false } || AudioSessions.GetActiveProcessIds() is not { } playing)
        {
            return;
        }

        HashSet<string> leftAlone = NamesOf(_foreground.UsedWithin(window).Concat(playing));
        leftAlone.UnionWith(_efficiencyMode.Apps);
        leftAlone.UnionWith(QuietApps);
        leftAlone.UnionWith(_lastAppDrainAlerts.Where(told => now - told.Value < AppDrainAlertCooldown).Select(told => told.Key));
        if (BatteryTimeRules.FindForgotten(slices, now, window, leftAlone, history.DrainModel) is { } app)
        {
            _lastAppDrainAlerts[app.Name] = now;
            ShowAlert(AlertAbout(app.Name, "Still running?", BatteryTimeRules.DescribeForgotten(app, window, GetAppCosts(now).GetValueOrDefault(app.Name).Time), TimeSpan.FromMinutes(1)));
        }
    }

    private AlertButton EndButton(string app) => new("End", "Ends it at once, without saving its work", () => EndProcesses(app, _processStatsService.FindProcesses(app)), Question: $"End {app}?\n\nWork that is not saved will be lost.");

    private Alert AlertAbout(string app, string title, string message, TimeSpan shownFor)
    {
        var buttons = new List<AlertButton>();
        if (CanSlowDown(app))
        {
            buttons.Add(new("Slow down", "Windows' Efficiency mode: the app runs slower and uses less power until it closes", () => SlowDownApp(app)));
        }

        if (PausedApps.IsSupported && !ProcessUsageInfo.IsSystemName(app))
        {
            buttons.Add(new("Pause", "Stops it where it is, without losing work, until you continue it on the Live tab or PowerTray closes", () => PauseProcesses(app, _processStatsService.FindProcesses(app))));
        }

        if (!ProcessUsageInfo.IsSystemName(app))
        {
            buttons.Add(EndButton(app));
        }

        buttons.Add(new("Show", "Open the Apps tab", () => ShowAppUsage(app), OpensDashboard: true));
        buttons.Add(QuietButton(app));
        return new Alert(title, message, shownFor, buttons);
    }
}

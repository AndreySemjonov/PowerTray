using PowerTray.Models;
using PowerTray.Services;

namespace PowerTray.ViewModels;

// What happens until an app closes and then.
public enum DoneAction
{
    Tell,
    StayAwake,
    ThenSleep
}

// What the user set for single apps: how many processors they get, the power plan while they run, a battery budget, their priority, no warnings, no dimmer, and what to do when they are done.
public sealed partial class MainViewModel
{
    private const string NeedsReadings = "Needs background readings while this window is closed.";
    private static readonly TimeSpan DoneShownFor = TimeSpan.FromMinutes(10);
    private static readonly TimeSpan TimeToStayAwake = TimeSpan.FromMinutes(1);
    private readonly ProcessorLimits _processorLimits = new();
    private readonly AppPriorities _appPriorities = new();
    private readonly AppPowerPlan _appPowerPlan;
    // shortcut: forgotten when PowerTray restarts, save them if that bothers anyone.
    private readonly List<DoneWatch> _doneWatches = [];
    private readonly KeepAwake _awakeUntilDone = new("A program is not done yet, and you asked PowerTray to wait for it");
    private CancellationTokenSource? _goingToSleep;
    // The day on which each app used up its budget.
    // shortcut: forgotten when PowerTray restarts, so it tells once more that day.
    private readonly Dictionary<string, DateTime> _overBudget = new(StringComparer.OrdinalIgnoreCase);
    private DateTimeOffset _lastBudgetCheck;

    // All of them, three quarters, five eighths, half and a quarter.
    public static IReadOnlyList<int> ProcessorChoices { get; } = new[] { 8, 6, 5, 4, 2 }.Select(part => Math.Max(1, Environment.ProcessorCount * part / 8)).Distinct().ToArray();
    public static string ProcessorsToolTip => $"{(CpuCores.AreFast.Contains(true) ? "The slower, cooler processors first, so the fast ones stay free for you. " : "")}The app works longer, but the PC stays quick and cooler. {NeedsReadings}";
    public static string AppPlanToolTip => $"Your own power plan comes back when the app closes. A plan that you click meanwhile stays, and Save battery goes first. {NeedsReadings}";

    public AppRule RuleOf(string app) => _settingsService.Current.AppRules.FirstOrDefault(rule => rule.App.Equals(app, StringComparison.OrdinalIgnoreCase)) ?? new AppRule(app);

    public void LimitProcessors(string app, int count)
    {
        bool isLimit = count < Environment.ProcessorCount;
        IReadOnlyList<(int, long)> processes = _processStatsService.FindProcesses(app);
        if (isLimit && processes.Count > 0 && !EfficiencyModeService.CanChange(processes))
        {
            Notify($"Windows does not allow PowerTray to change {app}.");
            return;
        }

        SaveRule(RuleOf(app) with { Processors = isLimit ? count : 0 });
        Notify(isLimit ? $"{app} gets {count} of {Environment.ProcessorCount} processors whenever it runs.{ReadingsHint}" : $"{app} gets all processors again.");
        UpdateProcessorLimits();
    }

    public void SetPlanWhileRunning(string app, WindowsPowerMode? plan)
    {
        SaveRule(RuleOf(app) with { Plan = plan });
        Notify(plan is { } mode ? $"{WindowsPowerModeService.ToDisplayName(mode)} while {app} runs, then your own power plan again.{ReadingsHint}" : $"{app} no longer changes the power plan.");
        _ = UpdateAppPlanAsync();
    }

    public static string PriorityToolTipOfRule => $"Who gets the CPU first when many programs want it. Efficiency mode goes before it. {NeedsReadings}";

    public static string PriorityName(uint priority) => Priorities.FirstOrDefault(choice => choice.Value == priority)?.Name ?? "Unknown";

    // 0: the app decides again.
    public void KeepPriority(string app, uint priority)
    {
        IReadOnlyList<(int, long)> processes = _processStatsService.FindProcesses(app);
        if (priority > 0 && processes.Count > 0 && !EfficiencyModeService.CanChange(processes))
        {
            Notify($"Windows does not allow PowerTray to change {app}.");
            return;
        }

        SaveRule(RuleOf(app) with { Priority = priority });
        Notify(priority > 0 ? $"{app} gets the priority \"{PriorityName(priority)}\" whenever it runs.{ReadingsHint}" : $"{app} has its own priority again.");
        UpdateAppPriorities();
        RefreshProcessDetails();
    }

    // Runs after every process reading. A slowed app has the lowest one until it is at normal speed again.
    private void UpdateAppPriorities()
    {
        AppRule[] rules = _settingsService.Current.AppRules.Where(rule => rule.Priority > 0).ToArray();
        foreach (string app in _appPriorities.Apps.Except(rules.Select(rule => rule.App), StringComparer.OrdinalIgnoreCase).Where(app => !_efficiencyMode.IsOn(app)))
        {
            _appPriorities.Restore(app);
        }

        foreach (AppRule rule in IsMonitoringPaused ? [] : rules.Where(rule => !_efficiencyMode.IsOn(rule.App)))
        {
            _appPriorities.Set(rule.App, rule.Priority, _processStatsService.FindProcesses(rule.App));
        }
    }

    private HashSet<string> QuietApps => _settingsService.Current.AppRules.Where(rule => rule.IsQuiet).Select(rule => rule.App).ToHashSet(StringComparer.OrdinalIgnoreCase);

    public void SetQuiet(string app, bool isQuiet)
    {
        SaveRule(RuleOf(app) with { IsQuiet = isQuiet });
        Notify(isQuiet ? $"No more warnings about {app}. Right-click it in a list, or open Settings > Apps, to get them back." : $"PowerTray warns you about {app} again.");
    }

    // In watt-hours of the battery per day.
    public static IReadOnlyList<int> BudgetChoices { get; } = [2, 5, 10, 20, 40];

    public string BudgetText(double wattHours) => $"{wattHours:N0} Wh{(FullWattHours > 0 ? $" ({wattHours / FullWattHours * 100:N0}% of a full battery)" : "")}";

    public string BudgetToolTip(string app) => $"Tells you when {app} has used this much of the battery in one day. Today so far: {WattHoursToday(app, DateTimeOffset.Now):N1} Wh. {NeedsReadings}";

    private double? FullWattHours => (Battery.BatteryHealth.FullChargeCapacityMilliWattHours ?? Battery.BatteryHealth.DesignCapacityMilliWattHours) / 1000d;

    public void SetBudget(string app, double wattHours, bool slows)
    {
        SaveRule(RuleOf(app) with { Budget = wattHours, SlowsOverBudget = slows && wattHours > 0 });
        _overBudget.Remove(app);
        _lastBudgetCheck = default;
        Notify(wattHours <= 0 ? $"{app} has no battery budget any more." : $"PowerTray tells you when {app} has used {wattHours:N0} Wh of the battery in a day{(slows ? ", and slows it down from then on" : "")}.{ReadingsHint}");
        UpdateEfficiencyMode(Battery.IsPluggedIn);
    }

    private double WattHoursToday(string app, DateTimeOffset now)
    {
        AppUsageHistoryService history = _processStatsService.UsageHistory;
        var midnight = new DateTimeOffset(now.LocalDateTime.Date);
        return AppUsageHistoryService.BuildReport(GroupedFor(app, history.GetSlices(midnight)), midnight, now, batteryOnly: true, history.DrainModel, allApps: true).Rows
            .FirstOrDefault(row => row.IsApp && row.Name.Equals(app, StringComparison.OrdinalIgnoreCase))?.WattHours ?? 0;
    }

    private IEnumerable<string> SlowedOverBudget => _settingsService.Current.AppRules
        .Where(rule => rule.SlowsOverBudget && !_keptFast.Contains(rule.App) && _overBudget.GetValueOrDefault(rule.App) == DateTime.Today).Select(rule => rule.App);

    private void CheckBudgets(bool pluggedIn, DateTimeOffset now)
    {
        if (pluggedIn || (now - _lastBudgetCheck).Duration() < TimeSpan.FromMinutes(1))
        {
            return;
        }

        _lastBudgetCheck = now;
        // One at a time: two cards would hide each other.
        if (_settingsService.Current.AppRules.FirstOrDefault(rule => rule.Budget > 0 && _overBudget.GetValueOrDefault(rule.App) != DateTime.Today && WattHoursToday(rule.App, now) >= rule.Budget) is not { } over)
        {
            return;
        }

        _overBudget[over.App] = DateTime.Today;
        UpdateEfficiencyMode(pluggedIn);
        if (!over.IsQuiet)
        {
            ShowAlert(AlertAbout(over.App, "Battery budget used up", $"{over.App} has used {BudgetText(over.Budget)} today.{(over.SlowsOverBudget && _efficiencyMode.IsOn(over.App) ? " From now on it runs in Efficiency mode on battery, until tomorrow." : "")}", TimeSpan.FromMinutes(1)));
        }
    }

    public void SetNoDimmer(string app, bool hasNoDimmer)
    {
        SaveRule(RuleOf(app) with { HasNoDimmer = hasNoDimmer });
        Notify(hasNoDimmer ? $"The screen dimmer stays off while {app} is in front." : $"The screen dimmer works with {app} too.");
        PauseDimmerForApp();
    }

    private void PauseDimmerForApp()
    {
        string[] apps = _settingsService.Current.AppRules.Where(rule => rule.HasNoDimmer).Select(rule => rule.App).ToArray();
        _screenDimmerService.PausedFor = apps.Length == 0 ? null
            : _foreground?.InFront.Select(_processStatsService.ReadName).FirstOrDefault(name => apps.Contains(name, StringComparer.OrdinalIgnoreCase));
    }

    private AlertButton QuietButton(string app) => new("Don't warn again", $"No more warnings about {app}", () => SetQuiet(app, true));

    // Otherwise the rule would seem broken as soon as the window is closed.
    private string ReadingsHint => IsBackgroundRecordingEnabled ? "" : " Turn on background readings in Settings, so it also works while this window is closed.";

    private void SaveRule(AppRule rule)
    {
        List<AppRule> rules = _settingsService.Current.AppRules;
        rules.RemoveAll(old => old.App.Equals(rule.App, StringComparison.OrdinalIgnoreCase));
        if (rule.IsNeeded)
        {
            rules.Add(rule);
        }

        _settingsService.Save(_settingsService.Current);
    }

    // Runs after every process reading, so processes that an app starts later are limited too.
    private void UpdateProcessorLimits()
    {
        AppRule[] limits = _settingsService.Current.AppRules.Where(rule => rule.Processors > 0).ToArray();
        foreach (string app in _processorLimits.Apps.Except(limits.Select(rule => rule.App), StringComparer.OrdinalIgnoreCase))
        {
            _processorLimits.Restore(app);
        }

        if (!IsMonitoringPaused) // While paused there is no process list to go by.
        {
            foreach (AppRule rule in limits)
            {
                _processorLimits.Limit(rule.App, rule.Processors, _processStatsService.FindProcesses(rule.App));
            }
        }
    }

    private async Task UpdateAppPlanAsync()
    {
        // During a test another plan would spoil the comparison.
        if (IsMeasuring || (_appPowerPlan.Current is null && _settingsService.Current.AppRules.All(rule => rule.Plan is null)))
        {
            return;
        }

        try
        {
            await _appPowerPlan.UpdateAsync(_processStatsService.RunningNames, Battery.IsPluggedIn, !IsSavingBattery && !_isSwitchingSaveBattery && CurrentMode?.Plan is null);
        }
        catch (Exception ex)
        {
            LogService.Error(ex, "Could not change the power plan for an app.");
        }

        OnPropertyChanged(nameof(PowerModeButtonToolTip));
    }

    // The program files of an app that runs, for the choice of the graphics chip. Store apps have it only in the Windows settings.
    public IReadOnlyList<string> GraphicsFilesOf(string app) => !GraphicsChoice.IsOffered || ProcessUsageInfo.IsSystemName(app) ? []
        : _processStatsService.FindProcesses(app).Select(process => ProcessReader.ReadImagePath(process.Id)).OfType<string>()
            .Where(file => !file.Contains(@"\WindowsApps\", StringComparison.OrdinalIgnoreCase)).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();

    public void ChooseGraphics(string app, IReadOnlyList<string> files, int choice)
    {
        foreach (string file in files)
        {
            GraphicsChoice.Set(file, choice);
        }

        Notify($"{app}: {GraphicsText(choice).ToLowerInvariant()}. It takes effect when the app starts again.");
    }

    public static string GraphicsText(int choice) => choice switch { GraphicsChoice.PowerSaving => "Power-saving chip", GraphicsChoice.Fast => "Fast chip", _ => "Windows decides" };

    private Task SetPlanAsync(bool pluggedIn, WindowsPowerMode mode)
    {
        if (_started && pluggedIn == Battery.IsPluggedIn)
        {
            return ApplyWindowsPowerModeAsync(mode, saveWifiRule: false);
        }

        _windowsPowerModeService.SetConfiguredMode(pluggedIn, mode);
        return Task.CompletedTask;
    }

    // Without readings nobody would notice that the app closed.
    private async void PutAppPlanBack()
    {
        try
        {
            await _appPowerPlan.PutBackAsync();
        }
        catch (Exception ex)
        {
            LogService.Error(ex, "Could not put the power plan back.");
        }
    }

    // A line of an opened app is one process, all others stand for every process with that name.
    public DoneAction? WhenDone(string app, ProcessRow? row) => _doneWatches.FirstOrDefault(watch => watch.Is(app, ProcessOf(row)))?.Action;

    // Null: nothing any more.
    public void SetWhenDone(string app, ProcessRow? row, DoneAction? action)
    {
        (int Id, long StartFileTime)? process = ProcessOf(row);
        _doneWatches.RemoveAll(watch => watch.Is(app, process));
        if (action is not { } chosen)
        {
            StatusMessage = $"PowerTray does not wait for {app} any more.";
        }
        else
        {
            ProcessUsageInfo[] running = _processStatsService.Usage.Where(info => info.Started != default && info.Name.Equals(app, StringComparison.OrdinalIgnoreCase) && (process is null || info.ProcessId == process.Value.Id)).ToArray();
            if (running.Length == 0)
            {
                Notify($"{app} is not running now.");
            }
            else
            {
                _doneWatches.Add(new DoneWatch(app, process, running.Min(info => info.Started), chosen));
                Notify(chosen == DoneAction.Tell ? $"PowerTray tells you when {app} is done."
                    : $"The PC stays awake until {app} is done{(chosen == DoneAction.ThenSleep ? ", and then goes to sleep" : "")}. The screen may turn off. Leave the lid open.{(Battery.IsPluggedIn ? "" : " Plug in the charger: on battery Windows allows this only for some minutes.")}");
            }
        }

        KeepsReadingChanged();
    }

    private static (int Id, long StartFileTime)? ProcessOf(ProcessRow? row) => row is { IsProcess: true } ? (row.ProcessId, row.StartFileTime) : null;

    private void CheckDone(DateTimeOffset now)
    {
        foreach (DoneWatch watch in _doneWatches.Where(watch => !_processStatsService.FindProcesses(watch.App).Any(process => watch.Process is null || watch.Process == process)).ToArray())
        {
            _doneWatches.Remove(watch);
            AppUsageHistoryService history = _processStatsService.UsageHistory;
            // What a single process used is not in the history, only its name.
            AppUsageRow? use = watch.Process is not null ? null
                : AppUsageHistoryService.BuildReport(history.GetSlices(watch.Started), watch.Started, now, batteryOnly: false, history.DrainModel, allApps: true).Rows.FirstOrDefault(row => row.Name.Equals(watch.App, StringComparison.OrdinalIgnoreCase));
            // Another job may still need the PC, and so does a full charge at a time.
            bool sleeps = watch.Action == DoneAction.ThenSleep && !IsFullBySet && !IsKeptAwake && _doneWatches.All(other => other.Action == DoneAction.Tell);
            var show = new AlertButton("Show", "Open the Apps tab", () => ShowAppUsage(watch.App), OpensDashboard: true);
            string text = DescribeDone(now - watch.Started, use, FullWattHours);
            ShowAlert(sleeps ? new Alert($"{watch.App} is done", $"{text} The PC goes to sleep in a minute, unless you use it.", TimeToStayAwake, [new("Stay awake", "The PC does not go to sleep now", () => _goingToSleep?.Cancel()), show], IsUrgent: true)
                : new Alert($"{watch.App} is done", text, DoneShownFor, [show]));
            KeepsReadingChanged();
            if (sleeps)
            {
                _ = GoToSleepAsync();
            }
        }
    }

    private async Task GoToSleepAsync()
    {
        _goingToSleep?.Cancel();
        var going = _goingToSleep = new CancellationTokenSource();
        await Task.Delay(TimeToStayAwake);
        // Somebody at the PC, or a new job that needs it.
        if (_started && !going.IsCancellationRequested && !IsKeptAwake && PcSleep.Idle >= TimeToStayAwake && _doneWatches.All(watch => watch.Action == DoneAction.Tell))
        {
            PcSleep.Start();
        }
    }

    public static string DescribeDone(TimeSpan time, AppUsageRow? use, double? fullWattHours) =>
        $"It ran {AppUsageRow.FormatDuration(time)}{(use is { AveragePercent: >= 0.5 } ? $" with {use.AveragePercent:N0}% CPU on average" : "")}{(use is not { WattHours: >= 0.05 } ? "" : $" and used about {use.WattHours:N1} Wh of the battery{(fullWattHours > 0 ? $", {use.WattHours / fullWattHours * 100:N0}% of a full one" : "")}")}.";

    // Readings go on while the small window is open or somebody waits for an app.
    private bool KeepsReading => IsMeasuring || IsSmallWindowOpen || _doneWatches.Count > 0;

    private void KeepsReadingChanged()
    {
        _awakeUntilDone.Set(_doneWatches.Any(watch => watch.Action != DoneAction.Tell));
        ConfigureTimer();
        _clearSamplesOnNextDashboardOpen |= IsMonitoringPaused;
        OnPropertyChanged(nameof(IsMonitoringPaused));
    }

    private sealed record DoneWatch(string App, (int Id, long StartFileTime)? Process, DateTime Started, DoneAction Action)
    {
        public bool Is(string app, (int Id, long StartFileTime)? process) => App.Equals(app, StringComparison.OrdinalIgnoreCase) && Process == process;
    }
}

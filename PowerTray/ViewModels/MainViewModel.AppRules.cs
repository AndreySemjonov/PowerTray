using PowerTray.Models;
using PowerTray.Services;

namespace PowerTray.ViewModels;

// What the user set for single apps: how many processors they get, the power plan while they run, and a message when they are done.
public sealed partial class MainViewModel
{
    private const string NeedsReadings = "Needs background readings while this window is closed.";
    private static readonly TimeSpan DoneShownFor = TimeSpan.FromMinutes(10);
    private readonly ProcessorLimits _processorLimits = new();
    private readonly AppPowerPlan _appPowerPlan;
    // shortcut: forgotten when PowerTray restarts, save them if that bothers anyone.
    private readonly List<DoneWatch> _doneWatches = [];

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
            await _appPowerPlan.UpdateAsync(_processStatsService.RunningNames, Battery.IsPluggedIn, !IsSavingBattery && !_isSwitchingSaveBattery);
        }
        catch (Exception ex)
        {
            LogService.Error(ex, "Could not change the power plan for an app.");
        }

        OnPropertyChanged(nameof(PowerModeButtonToolTip));
    }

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
    public bool IsWatched(string app, ProcessRow? row) => _doneWatches.Any(watch => watch.Is(app, ProcessOf(row)));

    public void ToggleTellWhenDone(string app, ProcessRow? row)
    {
        (int Id, long StartFileTime)? process = ProcessOf(row);
        if (_doneWatches.RemoveAll(watch => watch.Is(app, process)) > 0)
        {
            StatusMessage = $"No message when {app} is done.";
        }
        else
        {
            ProcessUsageInfo[] running = _processStatsService.Usage.Where(info => info.Started != default && info.Name.Equals(app, StringComparison.OrdinalIgnoreCase) && (process is null || info.ProcessId == process.Value.Id)).ToArray();
            if (running.Length == 0)
            {
                Notify($"{app} is not running now.");
                return;
            }

            _doneWatches.Add(new DoneWatch(app, process, running.Min(info => info.Started)));
            Notify($"PowerTray tells you when {app} is done.");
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
            double? full = (Battery.BatteryHealth.FullChargeCapacityMilliWattHours ?? Battery.BatteryHealth.DesignCapacityMilliWattHours) / 1000d;
            ShowAlert(new Alert($"{watch.App} is done", DescribeDone(now - watch.Started, use, full), DoneShownFor, [new("Show", "Open the Apps tab", () => ShowAppUsage(watch.App), OpensDashboard: true)]));
            KeepsReadingChanged();
        }
    }

    public static string DescribeDone(TimeSpan time, AppUsageRow? use, double? fullWattHours) =>
        $"It ran {AppUsageRow.FormatDuration(time)}{(use is { AveragePercent: >= 0.5 } ? $" with {use.AveragePercent:N0}% CPU on average" : "")}{(use is not { WattHours: >= 0.05 } ? "" : $" and used about {use.WattHours:N1} Wh of the battery{(fullWattHours > 0 ? $", {use.WattHours / fullWattHours * 100:N0}% of a full one" : "")}")}.";

    // Readings go on while the small window is open or somebody waits for an app.
    private bool KeepsReading => IsMeasuring || IsSmallWindowOpen || _doneWatches.Count > 0;

    private void KeepsReadingChanged()
    {
        ConfigureTimer();
        _clearSamplesOnNextDashboardOpen |= IsMonitoringPaused;
        OnPropertyChanged(nameof(IsMonitoringPaused));
    }

    private sealed record DoneWatch(string App, (int Id, long StartFileTime)? Process, DateTime Started)
    {
        public bool Is(string app, (int Id, long StartFileTime)? process) => App.Equals(app, StringComparison.OrdinalIgnoreCase) && Process == process;
    }
}

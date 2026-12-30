using System.Runtime.InteropServices;
using System.Windows.Input;
using PowerTray.Models;
using PowerTray.Services;

namespace PowerTray.ViewModels;

// One app on the Apps tab: its last two weeks and the test of what it really costs. Also the line on Now about the time since unplugged.
public sealed partial class MainViewModel
{
    private static readonly TimeSpan AppTestInterval = TimeSpan.FromSeconds(2);
    private static readonly TimeSpan SlowTextInterval = TimeSpan.FromSeconds(30);
    private const uint KeepUntilChanged = 0x80000000, SystemRequired = 1, DisplayRequired = 2;
    private const int KeptMeasurements = 100;
    private readonly AppCloseWatch _closeWatch = new();
    private AppTest? _appTest;
    private ICommand? _toggleAppTestCommand;
    private string? _appHistoryApp;
    private DateTimeOffset _lastAppHistory;
    private DateTimeOffset _lastSinceUnplugged;

    // A window that hides itself would do so in the second part only and spoil the comparison.
    public event EventHandler? AppTestStarted;

    public bool IsAppDetailsVisible => IsAppsView && _selectedUsageApp is not null;
    public bool IsUsageListVisible => !IsAppDetailsVisible;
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
            if (Battery.IsPluggedIn || _processStatsService.FindProcesses(app).Count == 0)
            {
                Notify(Battery.IsPluggedIn ? "Unplug the charger first: the test needs the PC on battery." : $"{app} is not running now.");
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
            if (pluggedIn)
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
        ? "Nothing measured yet. Close a busy app on battery and PowerTray compares the watts by itself, or use Test this app on the page of an app."
        : "Watts saved without the app, from tests and from busy apps you closed on battery. Click one for its page.";

    private void OnAppTestChanged()
    {
        // The user leaves the PC alone, so Windows would turn the screen off and with it the largest part of the watts.
        SetThreadExecutionState(IsAppTestRunning ? KeepUntilChanged | SystemRequired | DisplayRequired : KeepUntilChanged);
        ConfigureTimer();
        _clearSamplesOnNextDashboardOpen |= IsMonitoringPaused;
        foreach (string property in new[] { nameof(IsAppTestRunning), nameof(CanTestApp), nameof(AppTestButtonText), nameof(AppTestText), nameof(IsMonitoringPaused) })
        {
            OnPropertyChanged(property);
        }
    }

    // After every refresh of the list. The two weeks change slowly and are read once a minute.
    private void RefreshAppDetails(DateTimeOffset now)
    {
        AppDetailsRow = _selectedUsageApp is not { } app ? null
            : UsageApps.FirstOrDefault(item => item.Row.IsApp && item.Row.Name.Equals(app, StringComparison.OrdinalIgnoreCase))?.Row
                ?? new AppUsageRow(app, 0, 0, TimeSpan.Zero, 0, 0, 0, true) { IsEfficient = _efficiencyMode.IsOn(app), IsRemembered = IsSlowedOnBattery(app) };
        if (_selectedUsageApp is { } name && (name != _appHistoryApp || (now - _lastAppHistory).Duration() >= TimeSpan.FromMinutes(1)))
        {
            AppUsageHistoryService history = _processStatsService.UsageHistory;
            AppDetails = AppHistory.Build(history.GetSlices(now.AddDays(-AppHistory.ShownDays)), name, now, history.DrainModel);
            (_appHistoryApp, _lastAppHistory) = (name, now);
            OnPropertyChanged(nameof(AppDetails));
        }

        foreach (string property in new[] { nameof(IsAppDetailsVisible), nameof(IsUsageListVisible), nameof(AppDetailsName), nameof(AppDetailsRow), nameof(CanTestApp), nameof(AppTestText) })
        {
            OnPropertyChanged(property);
        }
    }

    // It adds up as many as 24 hours of minutes, so not at every reading.
    private void RefreshSinceUnplugged(DateTimeOffset now)
    {
        if (!Battery.IsPluggedIn && (!IsNowPageVisible || (now - _lastSinceUnplugged).Duration() < SlowTextInterval))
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
            string used = BatteryTimeRules.DescribeSinceUnplugged(history.GetSlices(now - AppUsageHistoryService.MinutesPeriod), now, history.DrainModel);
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

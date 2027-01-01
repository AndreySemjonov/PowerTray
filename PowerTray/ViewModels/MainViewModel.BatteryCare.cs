using System.Windows.Threading;
using PowerTray.Models;
using PowerTray.Services;

namespace PowerTray.ViewModels;

// Battery care: one-time full charge, sustained-drain alerts, and the daily battery wear history.
public sealed partial class MainViewModel
{
    private static readonly TimeSpan DrainAlertWindow = TimeSpan.FromMinutes(5);
    private static readonly TimeSpan DrainAlertCooldown = TimeSpan.FromMinutes(30);
    private readonly DispatcherTimer _chargeTopUpTimer = new() { Interval = TimeSpan.FromMinutes(1) };
    private readonly BatteryHealthHistoryService _batteryHealthHistory = new();
    private bool _chargeTopUpChargerSeen;
    private DateTimeOffset? _chargeTopUpUnpluggedSince;
    private bool _isRestoringChargeTopUp;
    private DateTimeOffset _lastDrainAlert = DateTimeOffset.MinValue;
    private DateTimeOffset _lastHeatAlert;
    private DateTimeOffset _lastMemoryAlert;
    private static readonly TimeSpan NightCheckInterval = TimeSpan.FromMinutes(5);
    private static readonly TimeSpan GrowthCheckInterval = TimeSpan.FromMinutes(10);
    private DateTimeOffset _lastNightCheck, _lastGrowthCheck, _lastDriveCheck;
    // shortcut: forgotten when PowerTray restarts, so it tells once more that day.
    private readonly Dictionary<string, DateTimeOffset> _growthTold = new(StringComparer.OrdinalIgnoreCase);
    private static readonly TimeSpan ChargerAlertCooldown = TimeSpan.FromHours(3);
    private readonly ChargerDropoutCounter _chargerDropouts = new();
    private DateTimeOffset _lastChargerAlert = DateTimeOffset.MinValue;

    private readonly SleepDrainWatch _sleepDrain = new();
    private readonly WindowsBatteryUsagePipeClient _powerRequestsClient = new();
    private DateTimeOffset _lastKeepsAwakeRead;
    private TimeSpan _keepsAwakeWait;
    private string _keepsAwakeText = string.Empty;
    private bool? _refreshRatePluggedIn;
    private bool _wasOnBattery;
    private const int ShownSessionApps = 5;
    private readonly AlertLog _alertLog = new(System.IO.Path.Combine(LogService.AppDataRoot, "alerts.jsonl"));
    private DateTimeOffset _lastAlert;

    public event EventHandler<string>? NotificationRequested;
    // Like NotificationRequested, but with buttons.
    public event EventHandler<Alert>? AlertRequested;

    public bool IsChargeTopUpActive => !string.IsNullOrEmpty(_settingsService.Current.ChargeTopUpRestoreMode);

    public string ChargeToFullOnceMenuText => IsChargeTopUpActive ? "✓ Charge to Full Once (active)" : "Charge to Full Once";

    public async Task<CommandResult> ChargeToFullOnceAsync(bool allowElevation = true)
    {
        if (!IsDellChargeModeAvailable)
        {
            DellChargeSetting = "Unavailable";
            return Report(false, "Dell Command | Configure is not configured.");
        }

        if (IsChargeTopUpActive)
        {
            return Report(true, $"Already charging to full once. {FriendlyChargeMode}.");
        }

        StatusMessage = "Reading current Dell charge mode...";
        CommandResult current = await _cctkService.ShowCurrentAsync(allowElevation);
        if (!current.Success)
        {
            return Report(false, current.Message);
        }

        string readback = CleanCctkOutput(current.StandardOutput);
        DellChargeSetting = readback;
        string? restoreMode = DellChargeRules.RestorableMode(readback);
        if (restoreMode is null)
        {
            return readback.Contains("Standard", StringComparison.OrdinalIgnoreCase)
                ? Report(true, "Dell charge mode is already Standard, which charges to full.")
                : Report(false, "PowerTray can't switch back from this Dell charge mode. Use Charge to Full: Standard instead.");
        }

        _chargeTopUpChargerSeen = false;
        _chargeTopUpUnpluggedSince = null;
        // Saved before the write, so a restart in the middle of the charge still switches back.
        SetChargeTopUpRestoreMode(restoreMode);
        StatusMessage = "Switching to Standard for one full charge...";
        CommandResult result = await _cctkService.ApplyPresetAsync(BatteryPreset.Standard, allowElevation);
        if (!result.Success)
        {
            SetChargeTopUpRestoreMode(string.Empty);
            return Report(false, result.Message);
        }

        DellChargeSetting = "Standard";
        await RefreshChargeReadbackAfterWriteAsync();
        StartChargeTopUpWatch();
        return Report(true, "Charging to full once. PowerTray switches back when the battery is full or the charger is unplugged.");
    }

    private void StartChargeTopUpWatch()
    {
        _chargeTopUpTimer.Tick -= OnChargeTopUpTimerTick;
        _chargeTopUpTimer.Tick += OnChargeTopUpTimerTick;
        _chargeTopUpTimer.Start();
    }

    private void CancelChargeTopUp()
    {
        if (!IsChargeTopUpActive)
        {
            return;
        }

        _chargeTopUpTimer.Stop();
        SetChargeTopUpRestoreMode(string.Empty);
    }

    // Runs even while readings are paused: it only needs the cheap Windows power status.
    private void OnChargeTopUpTimerTick(object? sender, EventArgs e) =>
        RunChargeTopUpCheck(_batteryService.GetStatus(cachedBatteryHealth: Battery.BatteryHealth, includeTelemetry: false));

    private async void RunChargeTopUpCheck(BatteryStatus status)
    {
        try
        {
            await CheckFullByAsync(status);
            await CheckChargeTopUpAsync(status);
        }
        catch (Exception ex)
        {
            LogService.Error(ex, "Failed to check the one-time full charge.");
        }
    }

    private async Task CheckChargeTopUpAsync(BatteryStatus status)
    {
        if (!IsChargeTopUpActive || _isRestoringChargeTopUp || status.HealthStatus is "Unavailable" or "Unknown" or "No battery")
        {
            return;
        }

        DateTimeOffset now = DateTimeOffset.Now;
        _chargeTopUpChargerSeen |= status.IsPluggedIn;
        _chargeTopUpUnpluggedSince = status.IsPluggedIn ? null : _chargeTopUpUnpluggedSince ?? now;
        TimeSpan unpluggedFor = now - (_chargeTopUpUnpluggedSince ?? now);
        if (!DellChargeRules.IsTopUpDone(status.IsPluggedIn, status.Percentage, _chargeTopUpChargerSeen, unpluggedFor))
        {
            return;
        }

        _isRestoringChargeTopUp = true;
        try
        {
            string restoreMode = _settingsService.Current.ChargeTopUpRestoreMode;
            string label = ChargeModeLabel(restoreMode);
            CommandResult result = DellChargeRules.TryParseCustomRange(restoreMode, out int start, out int stop)
                ? await _cctkService.ApplyCustomRangeAsync(start, stop, label)
                : await _cctkService.ApplyPresetAsync(restoreMode == "PrimAcUse" ? BatteryPreset.PrimarilyAcUse : BatteryPreset.Adaptive);

            // One attempt only: without the helper service a retry would raise a UAC prompt every minute.
            CancelChargeTopUp();
            string reason = status.IsPluggedIn ? "Battery is full" : "Charger unplugged";
            if (result.Success)
            {
                DellChargeSetting = restoreMode;
                await RefreshChargeReadbackAfterWriteAsync();
                Warn("One full charge", $"{reason}. Dell charge mode is back to {label}.");
            }
            else
            {
                Warn("One full charge", $"{reason}, but switching back to {label} failed: {result.Message} Pick it again from the battery menu.");
            }
        }
        finally
        {
            _isRestoringChargeTopUp = false;
        }
    }

    private void SetChargeTopUpRestoreMode(string mode)
    {
        _settingsService.Current.ChargeTopUpRestoreMode = mode;
        _settingsService.Save(_settingsService.Current);
        OnPropertyChanged(nameof(IsChargeTopUpActive));
        NotifyTopCardsChanged();
        OnPropertyChanged(nameof(ChargeToFullOnceMenuText));
        OnPropertyChanged(nameof(FriendlyChargeMode));
        OnPropertyChanged(nameof(ModeChipText));
    }

    private async Task RefreshChargeReadbackAfterWriteAsync()
    {
        // No elevation: a second UAC prompt just to read back is not worth it; the written value is already shown.
        CommandResult refresh = await _cctkService.ShowCurrentAsync(allowElevation: false);
        if (refresh.Success)
        {
            DellChargeSetting = CleanCctkOutput(refresh.StandardOutput);
        }
    }

    private void CheckDrainAlert(bool pluggedIn, DateTimeOffset now)
    {
        int thresholdWatts = _settingsService.Current.DrainAlertWatts;
        if (thresholdWatts <= 0 || pluggedIn || now - _lastDrainAlert < DrainAlertCooldown)
        {
            return;
        }

        string? message = BatteryDrainAlertRules.Check(_samples, now, thresholdWatts, DrainAlertWindow);
        if (message is null)
        {
            return;
        }

        _lastDrainAlert = now;
        Warn("High battery drain", message);
    }

    // At most every two hours: a long job stays hot, and the user knows by then.
    private void CheckHeat(DateTimeOffset now)
    {
        if (!_settingsService.Current.EnableHeatAlert || IsMeasuring || now - _lastHeatAlert < AppDrainAlertCooldown)
        {
            return;
        }

        // Looking for the app costs much more than the look at the temperature.
        if (SystemAlertRules.DescribeHeat(_samples, now, null) is null)
        {
            return;
        }

        AppUsageHistoryService history = _processStatsService.UsageHistory;
        DateTimeOffset start = now - SystemAlertRules.HotTime;
        AppUsageRow? busiest = AppUsageHistoryService.BuildReport(Grouped(history.GetSlices(start)), start, now, batteryOnly: false, history.DrainModel).Rows.FirstOrDefault(row => row is { IsApp: true, SharePercent: >= 20 });
        if ((busiest is not null && RuleOf(busiest.Name).IsQuiet) || SystemAlertRules.DescribeHeat(_samples, now, busiest) is not { } message)
        {
            return;
        }

        _lastHeatAlert = now;
        var buttons = new List<AlertButton>();
        if (busiest is not null && CanSlowDown(busiest.Name))
        {
            buttons.Add(new("Slow it down", "Windows' Efficiency mode: the app runs slower and cooler until it closes", () => SlowDownApp(busiest.Name)));
        }

        if (CurrentWindowsPowerMode == WindowsPowerMode.BestPerformance)
        {
            buttons.Add(new("Use Balanced", "Changes the Windows power plan", async () =>
            {
                _appPowerPlan.UserChose();
                await ApplyWindowsPowerModeAsync(WindowsPowerMode.Balanced, saveWifiRule: false);
            }));
        }

        if (busiest is not null)
        {
            buttons.Add(QuietButton(busiest.Name));
        }

        buttons.Add(new("Show", "Open the Apps tab with the temperature of the last 10 minutes", () => ShowUsage(UsagePeriods[0], graph: TemperatureCard), OpensDashboard: true));
        ShowAlert(new Alert("The CPU is too hot", message, TimeSpan.FromMinutes(1), buttons));
    }

    private void CheckMemory(DateTimeOffset now)
    {
        if (now - _lastMemoryAlert < AppDrainAlertCooldown || !SystemAlertRules.IsMemoryFull(_samples, now, _settingsService.Current.MemoryAlertPercent))
        {
            return;
        }

        _lastMemoryAlert = now;
        var largest = _processStatsService.Usage.Where(process => !process.IsSystemProcess).GroupBy(process => process.Name).Select(app => (Name: app.Key, Memory: app.Sum(process => process.MemoryBytes))).MaxBy(app => app.Memory);
        var buttons = new List<AlertButton> { new("Show", "Open the Apps tab with the memory of the last 24 hours", () => ShowUsage(UsagePeriods[^2], graph: MemoryCard), OpensDashboard: true) };
        if (largest.Name is not null)
        {
            buttons.Insert(0, EndButton(largest.Name));
        }

        ShowAlert(new Alert("The memory is almost full", $"{Memory.UsedText} of {Memory.TotalText} are in use.{(largest.Name is null ? "" : $" {largest.Name} has the most: {AppProcess.FormatMemory(largest.Memory)}.")}", TimeSpan.FromMinutes(1), buttons));
    }

    // Sums up the time on battery when the charger comes back.
    private void CheckBatterySession(bool pluggedIn, DateTimeOffset now)
    {
        bool ended = _wasOnBattery && pluggedIn, began = !_wasOnBattery && !pluggedIn;
        _wasOnBattery = !pluggedIn;
        AppUsageHistoryService history = _processStatsService.UsageHistory;
        if (ended && _settingsService.Current.EnableBatterySummary &&
            BatteryTimeRules.SummarizeSession(Grouped(history.GetSlices(now - AppUsageHistoryService.MinutesPeriod)), now, history.DrainModel) is { } session)
        {
            ShowAlert(DescribeSession(session));
        }

        if (began)
        {
            RemindToLearn();
        }
    }

    private Alert DescribeSession(AppUsageReport session)
    {
        string part = FullWattHours > 0 ? $", {session.DrainWattHours / FullWattHours * 100:N0}% of a full battery" : string.Empty;
        return new Alert(
            "What used your battery",
            $"{AppUsageRow.FormatMinutes(session.BatteryDuration)} on battery used {session.DrainWattHours:N1} Wh{part}.",
            TimeSpan.FromMinutes(1),
            [
                new("Show all", "Open the Apps tab with the last 24 hours on battery", () =>
                {
                    UsageOnBatteryOnly = true;
                    UsageAwayOnly = false;
                    ShowUsage(UsagePeriods[^2]);
                }, OpensDashboard: true)
            ],
            BatteryTimeRules.TopApps(session, ShownSessionApps).Select(app => new AlertApp(
                app.Name,
                $"{app.WattHours:N1} Wh, about {AppUsageRow.FormatMinutes(session.BatteryDuration * (app.SharePercent / 100))} of battery time",
                !app.CanSlow || IsSlowedOnBattery(app.Name) || !CanSlowDown(app.Name) ? null
                    : new AlertButton("Slow on battery", "Next time on battery it runs in Efficiency mode: slower, and with less power", () => SlowOnBattery(app.Name)),
                !app.CanSlow ? "Part of Windows" : IsSlowedOnBattery(app.Name) ? "Already slowed on battery" : _processStatsService.FindProcesses(app.Name).Count == 0 ? "Closed by now" : "")).ToArray());
    }

    private void CheckSleepDrain(BatteryStatus battery, DateTimeOffset now)
    {
        if (_sleepDrain.Observe(now, battery.Percentage, battery.IsPluggedIn) is { } loss && _settingsService.Current.EnableSleepDrainAlert &&
            // The report of the night tells it too.
            !(IsNightReportDue(now) && SleepReport.IsMorning(loss.Woke) && loss.Woke - loss.Asleep >= SleepReport.ShortestNight))
        {
            _ = NotifySleepLossAsync(loss);
        }
    }

    private async Task NotifySleepLossAsync(SleepLoss loss) =>
        Warn("Battery loss during sleep", loss.Text + await Task.Run(() => SleepReport.Describe(SleepReport.Read(loss.Asleep, loss.Woke))));

    private bool IsNightReportDue(DateTimeOffset now) =>
        _settingsService.Current.EnableNightReport && SleepReport.IsMorning(now) && _settingsService.Current.LastNightReport?.LocalDateTime.Date != now.LocalDateTime.Date;

    // Once in the morning, with somebody at the PC.
    private async Task CheckNightAsync(DateTimeOffset now)
    {
        if (!IsNightReportDue(now) || (now - _lastNightCheck).Duration() < NightCheckInterval ||
            _processStatsService.UsageHistory.GetSlices(now - TimeSpan.FromMinutes(1)).LastOrDefault() is not { Away: false })
        {
            return;
        }

        _lastNightCheck = now;
        DateTime today = now.LocalDateTime.Date;
        IReadOnlyList<SleepSession> sessions = await Task.Run(() => SleepReport.Read(now.AddDays(-2), now)), night = SleepReport.NightBefore(today, sessions);
        if (night.Count == 0)
        {
            return;
        }

        _settingsService.Current.LastNightReport = now;
        _settingsService.Save(_settingsService.Current);
        WindowsBatteryUsageInfo? top = null;
        if (night.Sum(session => session.LostPercent ?? 0) >= 1)
        {
            top = (await Task.Run(() => _windowsBatteryUsageService.GetSnapshot(night[0].Woke - night[0].Length, night[^1].Woke))).Apps.FirstOrDefault(app => !app.IsOther);
        }

        const double milliJoulesPerWattHour = 3_600_000;
        ShowAlert(new Alert("Last night", SleepReport.DescribeNight(night, SleepReport.NightBefore(today.AddDays(-1), sessions), top is null ? null : (top.Name, top.EnergyMilliJoules / milliJoulesPerWattHour)), TimeSpan.FromMinutes(1),
        [
            new("Show", "Open the sleeps on the History tab", ShowSleeps, OpensDashboard: true)
        ]));
    }

    // Once a day per app. In the last hours, or since this morning when it grows slowly.
    private void CheckMemoryGrowth(DateTimeOffset now)
    {
        if (!_settingsService.Current.EnableMemoryGrowthAlert || (now - _lastGrowthCheck).Duration() < GrowthCheckInterval)
        {
            return;
        }

        _lastGrowthCheck = now;
        HashSet<string> leftAlone = QuietApps;
        leftAlone.UnionWith(_growthTold.Where(told => (now - told.Value).Duration() < TimeSpan.FromDays(1)).Select(told => told.Key));
        if (SystemAlertRules.FindGrowing(Grouped(_processStatsService.UsageHistory.GetSlices(now - SystemAlertRules.LongestGrowth)), now, leftAlone) is not { } app)
        {
            return;
        }

        _growthTold[app.Name] = now;
        var row = new ProcessRow(app.Name, app.Name, 0, 0, _processStatsService.FindProcesses(app.Name).Count, 0, TimeSpan.Zero, 0, 0, 0, 0, new ProcessTotals(0, 0, 0, 0, 0)) { FileName = _processStatsService.FindFileNames(app.Name) };
        var buttons = new List<AlertButton>();
        if (CanRestart(row))
        {
            buttons.Add(new("Restart", "It is asked to close first, so it can offer to save your work. Then it starts again.", () => _ = RestartAppAsync(row, () => false)));
        }
        else if (row.CanEnd)
        {
            buttons.Add(EndButton(app.Name));
        }

        buttons.Add(new("Show", "Open the Apps tab with the memory of the last 24 hours", () => ShowUsage(UsagePeriods[^2], app.Name, graph: MemoryCard), OpensDashboard: true));
        buttons.Add(QuietButton(app.Name));
        ShowAlert(new Alert("Memory keeps growing", app.Text, TimeSpan.FromMinutes(1), buttons));
    }

    private async Task CheckDrivesAsync(DateTimeOffset now)
    {
        if (!_settingsService.Current.EnableDriveAlert || (now - _lastDriveCheck).Duration() < TimeSpan.FromHours(6))
        {
            return;
        }

        _lastDriveCheck = now;
        DriveHealth? bad = (await Task.Run(DriveHealth.ReadAll)).FirstOrDefault(drive => drive.Problem.Length > 0);
        string problem = bad is null ? string.Empty : $"{bad.Name}: {bad.Problem}";
        if (problem == _settingsService.Current.DriveProblem)
        {
            return;
        }

        _settingsService.Current.DriveProblem = problem;
        _settingsService.Save(_settingsService.Current);
        if (bad is not null)
        {
            Warn("SSD", $"{problem} Make a backup of your files.", isUrgent: true);
        }
    }

    // Lowers the screen's refresh rate when unplugged. Only on a change, so a rate the user picks meanwhile stays.
    private Task _refreshRateChange = Task.CompletedTask;

    private void UpdateRefreshRate(bool pluggedIn, bool force = false, bool wasLowered = false)
    {
        int rate = _settingsService.Current.BatteryRefreshRate;
        bool lowerAnyway = rate <= 0 && IsSavingBattery && !pluggedIn && _settingsService.Current.SaveBatteryLowersRefreshRate;
        if (!force && _refreshRatePluggedIn == pluggedIn)
        {
            return;
        }

        _refreshRatePluggedIn = pluggedIn;
        if (CurrentMode is { RefreshRate: > 0 } mode) // On the charger too. The lower one of both.
        {
            Apply(() => _applyRefreshRate(false, pluggedIn || rate <= 0 ? mode.RefreshRate : Math.Min(rate, mode.RefreshRate), wasLowered));
            return;
        }

        Apply(() => _applyRefreshRate(pluggedIn, lowerAnyway ? ScreenRefreshRate.LowerRates().FirstOrDefault(lower => lower >= SavingRefreshRate) : rate, wasLowered));

        // One after the other: "off" right after "on" must not be overtaken by it.
        void Apply(Action change) => _refreshRateChange = _refreshRateChange.ContinueWith(_ => change(), TaskScheduler.Default);
    }

    public string KeepsAwakeText
    {
        get => _keepsAwakeText;
        private set => SetProperty(ref _keepsAwakeText, value);
    }

    // Asked again every 30 seconds while the battery details page is open.
    private async Task RefreshKeepsAwakeAsync()
    {
        DateTimeOffset now = DateTimeOffset.Now;
        if (!IsBatteryUsageDetailsVisible || !IsDashboardVisible || (now - _lastKeepsAwakeRead).Duration() < _keepsAwakeWait)
        {
            return;
        }

        _lastKeepsAwakeRead = now;
        CommandResult? result = await _powerRequestsClient.TryGetPowerRequestsAsync();
        if (result is null && IsAdministrator)
        {
            result = await Task.Run(PowerRequests.Run);
        }

        // An older helper answers with something else, but a new one can fail once too: ask less often, not never.
        _keepsAwakeWait = result is { Success: false } ? TimeSpan.FromMinutes(10) : TimeSpan.FromSeconds(30);
        IReadOnlyList<PowerRequest> requests = PowerRequests.Parse(result?.StandardOutput ?? string.Empty);
        KeepsAwakeText = result is not { Success: true } ? "To see what keeps the PC awake, install the current PowerTray helper."
            : requests.Count == 0 ? "Nothing keeps the PC awake now."
            : $"Keeps the PC awake now: {string.Join(", ", requests)}";
    }

    private void NotifyChargerProblem(string? message)
    {
        DateTimeOffset now = DateTimeOffset.Now;
        if (message is null || !_settingsService.Current.EnableChargerAlert || now - _lastChargerAlert < ChargerAlertCooldown)
        {
            return;
        }

        _lastChargerAlert = now;
        Warn("Charger", message);
    }

    public bool HoldsAlertsInFullScreen => _settingsService.Current.HoldAlertsInFullScreen;

    public AlertButton ShowPastAlertsButton => new("Show", "Open the alerts on the History tab", () =>
    {
        ShowPage(DashboardPage.History);
        HistoryView = 4;
    }, OpensDashboard: true);

    private void ShowAlert(Alert alert)
    {
        LogService.Info(alert.PlainText);
        StatusMessage = alert.PlainText;
        Remember(alert.Title, alert.Apps is not { Count: > 0 } apps ? alert.Message : $"{alert.Message} {string.Join(", ", apps.Select(app => $"{app.Name}: {app.Detail}"))}.");
        AlertRequested?.Invoke(this, alert);
    }

    // A message that comes by itself, not as the answer to a click: it can be read again on the History tab.
    private void Warn(string title, string message, bool isUrgent = false) => ShowAlert(new Alert(title, message, TimeSpan.FromSeconds(20), [], IsUrgent: isUrgent));

    private void Remember(string title, string message)
    {
        _lastAlert = DateTimeOffset.Now;
        _alertLog.Add(new PastAlert(_lastAlert, title, message));
        OnPropertyChanged(nameof(PastAlerts));
        OnPropertyChanged(nameof(PastAlertsText));
    }

    private void Notify(string message)
    {
        LogService.Info(message);
        StatusMessage = message;
        NotificationRequested?.Invoke(this, message);
    }
}

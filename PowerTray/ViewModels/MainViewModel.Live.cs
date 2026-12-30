using System.Collections.ObjectModel;
using System.Windows.Input;
using PowerTray.Controls;
using PowerTray.Models;
using PowerTray.Services;

namespace PowerTray.ViewModels;

// The Live tab: the battery and why it does or does not charge, and what the PC does right now as gliding graphs.
public sealed partial class MainViewModel
{
    private const string WattsCard = "Watts", CpuCard = "CPU", GpuCard = "GPU", TemperatureCard = "Temperature", MemoryCard = "Memory", DiskCard = "Disk", NetworkCard = "Network";
    // shortcut: about where Intel laptop CPUs slow themselves down, read the limit of the CPU if others need it.
    private const double HotCelsius = 95;
    // A little more than the graph shows: the newest reading waits outside.
    private static readonly TimeSpan GraphMargin = TimeSpan.FromSeconds(15);
    private static readonly double[] PercentScales = [25, 50, 100];
    private static readonly double[] WattScales = [10, 20, 30, 50, 75, 100, 150, 250];
    private static readonly double[] SpeedScales = [0.1, 0.5, 1, 5, 10, 25, 50, 100, 250, 500, 1000, 2500, 5000, 10000, 20000];
    private static readonly TimeSpan[] LivePeriods = [TimeSpan.FromMinutes(1), TimeSpan.FromMinutes(10)];
    private readonly CpuCores _cpuCores = new();
    private readonly DiskAndNetwork _diskAndNetwork = new();
    private string _selectedCardKind = CpuCard;
    private string _selectedUsageGraph = CpuCard;
    private bool _isOverallCpu;
    private int _livePeriodIndex;
    private int? _unpluggedAtPercent;
    private (DateTimeOffset At, string? App)? _slowedByHeat;
    private ICommand? _showCardDetailsCommand;

    private TimeSpan? BatteryTimeLeft => _averageBatteryTimeRemaining ?? Battery.EstimatedTimeRemaining;

    public string NowTitleText => !Battery.IsPluggedIn && BatteryTimeLeft is { } left ? $"{(int)left.TotalHours}h {left.Minutes}m left" : BatteryPercentText;

    public string NowDetailText => Battery.IsPluggedIn
        ? DellChargeRules.DescribeCharging(BatteryPowerWatts, Battery.Percentage)
        : string.Join(", ", new[]
        {
            BatteryTimeLeft is null ? "On battery" : BatteryPercentText,
            BatteryPowerWatts is < -0.5 and { } watts ? $"using {(Battery.IsWattsEstimated ? "about " : "")}{-watts:N1} W" : null,
            BatteryTimeLeft is { TotalHours: < 24 } left ? $"empty at about {DateTime.Now + left:t}" : null
        }.Where(text => text is not null));

    public string NowHintText => !Battery.IsPluggedIn ? SinceUnpluggedText
        : IsChargeTopUpActive ? ChargeModeLabel(DellChargeSetting)
        : DellChargeRules.DescribeLimits(DellChargeSetting, ChargeModeLabel(DellChargeSetting), BatteryPowerWatts > DellChargeRules.ChargingWatts);

    // For the tray icon.
    public string TrayText => string.Join(Environment.NewLine, new[]
    {
        $"PowerTray: {NowTitleText}",
        IsMonitoringPaused ? "Readings paused until you open it" : NowDetailText,
        Battery.IsPluggedIn ? NowHintText : null,
        string.Join(", ", new[]
        {
            CurrentWindowsPowerMode is null ? null : PowerModeText,
            IsSavingBattery ? "saving battery" : null,
            !IsMonitoringPaused && CpuTemperatureCelsius is { } degrees ? $"CPU {degrees:N0} °C" : null
        }.Where(text => text is not null))
    }.Where(line => !string.IsNullOrEmpty(line)));

    private (int Start, int Stop)? ChargeLimits =>
        !IsChargeTopUpActive && DellChargeRules.TryParseCustomRange(DellChargeSetting, out int start, out int stop) ? (start, stop) : null;

    // Where it was unplugged, or the charge limits.
    public IReadOnlyList<int> NowBatteryMarks =>
        !Battery.IsPluggedIn ? _unpluggedAtPercent is { } percent ? [percent] : []
        : ChargeLimits is { } limits ? [limits.Start, limits.Stop]
        : [];

    public string NowBatteryText => !Battery.IsPluggedIn || ChargeLimits is not { } limits ? NowDetailText
        : BatteryPowerWatts > DellChargeRules.ChargingWatts ? $"{NowDetailText}, stops at {limits.Stop}%"
        : $"{NowDetailText}, limits {limits.Start}-{limits.Stop}%";

    // The button is small, so the limits stand for the name of the mode.
    public string ChargeButtonText => ChargeLimits is { } limits ? $"Charge {limits.Start}-{limits.Stop}%" : $"Charging: {ModeChipText}";

    public string ChargeButtonToolTip => $"Dell charge mode: {ModeChipText}";

    private void NotifyTopCardsChanged()
    {
        foreach (string property in new[] { nameof(NowTitleText), nameof(NowDetailText), nameof(NowHintText), nameof(NowBatteryMarks), nameof(NowBatteryText), nameof(ChargeButtonText), nameof(ChargeButtonToolTip), nameof(TrayText) })
        {
            OnPropertyChanged(property);
        }
    }

    public ObservableCollection<RowItem<LiveCard>> LiveCards { get; } = [];
    public ObservableCollection<RowItem<LiveCore>> LiveCores { get; } = [];
    public IReadOnlyList<LiveFact> LiveFacts { get; private set; } = [];
    public string CoreScaleText { get; private set; } = string.Empty;
    // Four of 16 in a row, like Task Manager.
    public int CoreColumns => Math.Max(Math.Min(4, LiveCores.Count), (int)Math.Ceiling(Math.Sqrt(LiveCores.Count)));
    public TimeSpan LivePeriod => LivePeriods[LivePeriodIndex];
    // The graphs then glide in larger steps.
    public bool SavesPower => !Battery.IsPluggedIn;

    public RowItem<LiveCard>? SelectedLiveCard
    {
        get => LiveCards.FirstOrDefault(item => item.Row.Kind == _selectedCardKind) ?? LiveCards.FirstOrDefault();
        set
        {
            if (value is not null && value.Row.Kind != _selectedCardKind)
            {
                _selectedCardKind = value.Row.Kind;
                RefreshSelectedCard();
            }
        }
    }

    public bool IsBatteryCardSelected => SelectedLiveCard?.Row.Kind == WattsCard;
    public bool IsCpuCardSelected => SelectedLiveCard?.Row.Kind == CpuCard;
    public bool AreCoresVisible => IsCpuCardSelected && !IsOverallCpu && LiveCores.Count > 1;

    public bool IsOverallCpu
    {
        get => _isOverallCpu;
        set
        {
            if (SetProperty(ref _isOverallCpu, value))
            {
                RefreshSelectedCard();
            }
        }
    }

    public int LivePeriodIndex
    {
        get => _livePeriodIndex;
        set
        {
            if (value >= 0 && SetProperty(ref _livePeriodIndex, value))
            {
                OnPropertyChanged(nameof(LivePeriod));
                RefreshLive();
            }
        }
    }

    // The older, longer view of the chosen reading.
    public ICommand ShowCardDetailsCommand => _showCardDetailsCommand ??= new RelayCommand(() =>
    {
        if (IsBatteryCardSelected)
        {
            ShowPage(DashboardPage.Watts);
            return;
        }

        SelectedUsageView = 0;
        SelectedUsageGraph = SelectedLiveCard?.Row.Kind is { } kind && UsageGraphs.Contains(kind) ? kind : CpuCard;
        ShowPage(DashboardPage.Apps);
    });

    private bool IsWattsCardOfBattery => !Battery.IsPluggedIn || BatteryPowerWatts > DellChargeRules.ChargingWatts;

    // The smallest scale that fits.
    public static double ScaleFor(IEnumerable<double?> values, IReadOnlyList<double> scales)
    {
        double highest = values.Max() ?? 0;
        return scales.FirstOrDefault(scale => scale >= highest, scales[^1]);
    }

    private void RefreshLive()
    {
        if (!IsLivePageVisible || !IsDashboardVisible)
        {
            return;
        }

        AppSettings settings = _settingsService.Current;
        DateTimeOffset from = DateTimeOffset.Now - LivePeriod - GraphMargin;
        SensorSample[] shown = _samples.Where(sample => sample.Timestamp >= from).ToArray();
        SystemMemoryInfo memory = Memory;
        // On battery the watts it uses point up, on the charger the watts it gets.
        Func<SensorSample, double?> watts = !IsWattsCardOfBattery ? sample => sample.CpuPackagePowerWatts
            : Battery.IsPluggedIn ? sample => sample.BatteryPowerWatts : sample => 0 - sample.BatteryPowerWatts;
        UpdateItems(LiveCards, new[]
        {
            Card(settings.ShowBatteryWattsTile, WattsCard, !IsWattsCardOfBattery ? "CPU power" : Battery.IsPluggedIn ? "Charging" : "Battery", watts, " W", "N1", WattScales, NowTitleText.Contains('%') ? NowTitleText : $"{BatteryPercentText}, {NowTitleText}"),
            Card(settings.ShowCpuGpuUsageTile, CpuCard, "CPU", sample => sample.CpuUsagePercent, "%", "N0", PercentScales, _cpuCores.Gigahertz is { } speed ? $"{speed:N1} GHz" : $"{Environment.ProcessorCount} processors"),
            Card(settings.ShowTemperatureLane, TemperatureCard, "Temperature", sample => sample.CpuTemperatureCelsius, " °C", "N0", [100, 120], CpuPackagePowerWatts is { } power ? $"CPU {power:N1} W" : string.Empty, HotCelsius),
            Card(settings.ShowMemoryCard, MemoryCard, "Memory", sample => sample.MemoryPercent, "%", "N0", [100], $"{memory.UsedText} of {memory.TotalText}"),
            Card(settings.ShowGpuLane, GpuCard, "GPU", sample => sample.GpuUsagePercent, "%", "N0", PercentScales, TopGpuProcesses.FirstOrDefault(process => process.GpuPercent >= 0.5)?.Name ?? "Idle"),
            Card(settings.ShowDiskCard, DiskCard, "Disk", sample => sample.DiskSpeed, " MB/s", "N1", SpeedScales, _diskAndNetwork.Disk is { } disk ? $"{disk.BusyPercent:N0}% busy" : string.Empty),
            Card(settings.ShowNetworkCard, NetworkCard, "Network", sample => sample.NetworkSpeed, " MB/s", "#,0.0#", SpeedScales, _diskAndNetwork.Network is { } network ? $"↓ {network.Down:#,0.0#}  ↑ {network.Up:#,0.0#}" : string.Empty)
        }.OfType<LiveCard>());
        RefreshCores(shown);
        RefreshSelectedCard();

        // Without any reading a card is left out, but not while the first ones are still coming.
        LiveCard? Card(bool isShown, string kind, string name, Func<SensorSample, double?> valueOf, string unit, string format, IReadOnlyList<double> scales, string detail, double? limit = null)
        {
            if (!isShown || (_samples.Count > 0 && !_samples.Any(sample => valueOf(sample).HasValue)))
            {
                return null;
            }

            GraphPoint[] points = Points(shown, valueOf);
            double? now = shown.LastOrDefault(sample => valueOf(sample).HasValue) is { } last ? valueOf(last) : null;
            bool isOverLimit = now >= limit;
            return new LiveCard(kind, isOverLimit ? "Too hot" : name, now is { } number ? number.ToString(format) + unit : "--", detail, points,
                kind == TemperatureCard ? 30 : 0, ScaleFor(points.Select(point => point.Value), scales), unit, format, limit, isOverLimit);
        }
    }

    private static GraphPoint[] Points(IEnumerable<SensorSample> samples, Func<SensorSample, double?> valueOf) =>
        samples.Select(sample => new GraphPoint(sample.Timestamp, valueOf(sample))).ToArray();

    private void RefreshCores(IReadOnlyList<SensorSample> shown)
    {
        if (!IsCpuCardSelected || IsOverallCpu)
        {
            return;
        }

        int count = shown.LastOrDefault()?.CorePercents.Count ?? 0, before = LiveCores.Count;
        // One scale for all, or a quiet processor would look like a busy one.
        double scale = ScaleFor(shown.SelectMany(sample => sample.CorePercents).Select(value => (double?)value), PercentScales);
        UpdateItems(LiveCores, Enumerable.Range(0, count).Select(core => new LiveCore($"CPU {core}", CpuCores.AreFast.ElementAtOrDefault(core), $"{shown[^1].CorePercents[core]:N0}%",
            Points(shown, sample => core < sample.CorePercents.Count ? sample.CorePercents[core] : null), scale)));
        CoreScaleText = $"every graph goes up to {scale:N0}%";
        OnPropertyChanged(nameof(CoreScaleText));
        if (count != before)
        {
            OnPropertyChanged(nameof(CoreColumns));
        }
    }

    private void RefreshSelectedCard()
    {
        if (IsCpuCardSelected && !IsOverallCpu && LiveCores.Count == 0)
        {
            DateTimeOffset from = DateTimeOffset.Now - LivePeriod - GraphMargin;
            RefreshCores(_samples.Where(sample => sample.Timestamp >= from).ToArray());
        }

        LiveFacts = SelectedLiveCard is { } card ? DescribeCard(card.Row).Where(fact => fact.Text.Length > 0).ToArray() : [];
        foreach (string property in new[] { nameof(SelectedLiveCard), nameof(IsBatteryCardSelected), nameof(IsCpuCardSelected), nameof(AreCoresVisible), nameof(LiveFacts), nameof(SavesPower), nameof(IsLastUntilVisible) })
        {
            OnPropertyChanged(property);
        }
    }

    private IEnumerable<LiveFact> DescribeCard(LiveCard card)
    {
        if (card.Kind == MemoryCard)
        {
            yield return new("In use", Memory.UsedText);
            yield return new("Free", FormatGigabytes(Memory.AvailableBytes));
            yield return new("Installed", Memory.TotalText);
            yield return new("Promised to programs", $"{FormatGigabytes(Memory.PromisedBytes)} of {FormatGigabytes(Memory.PromisedLimitBytes)}");
            yield break;
        }

        double?[] known = _samples.Select(sample => card.Kind switch
        {
            CpuCard => sample.CpuUsagePercent,
            TemperatureCard => sample.CpuTemperatureCelsius,
            GpuCard => sample.GpuUsagePercent,
            DiskCard => sample.DiskSpeed,
            NetworkCard => sample.NetworkSpeed,
            _ => IsWattsCardOfBattery ? Math.Abs(sample.BatteryPowerWatts ?? 0) : sample.CpuPackagePowerWatts
        }).ToArray();
        yield return new("10 min average", AverageOverTime(known, _sampleSeconds) is { } average ? average.ToString(card.Format) + card.Unit : "");
        yield return new("10 min highest", known.Max() is { } highest ? highest.ToString(card.Format) + card.Unit : "");
        switch (card.Kind)
        {
            case CpuCard:
                yield return new("Speed", _cpuCores.Gigahertz is { } speed ? $"{speed:N1} GHz" : "");
                yield return new("Power", CpuPackagePowerWatts is { } watts ? $"{watts:N1} W" : "");
                yield return new("Processes", $"{_processStatsService.Usage.Count(process => process.Started != default):N0}");
                yield return new("Threads", $"{_processStatsService.ThreadCount:N0}");
                yield return new("Up time", AppUsageRow.FormatUpTime(TimeSpan.FromMilliseconds(Environment.TickCount64)));
                break;
            case TemperatureCard:
                yield return new("Behind the heat", DescribeHeat());
                yield return new("Slowed itself down", DescribeSlowedByHeat());
                break;
            case GpuCard:
                yield return new("Busiest app", TopGpuProcesses.FirstOrDefault(process => process.GpuPercent >= 0.05) is { } busiest ? $"{busiest.Name}, {busiest.GpuDetailText}" : "none");
                break;
            case DiskCard when _diskAndNetwork.Disk is { } disk:
                yield return new("Reading", $"{disk.Read:N1} MB/s");
                yield return new("Writing", $"{disk.Written:N1} MB/s");
                yield return new("Busiest app", _processStatsService.Usage.GroupBy(process => process.Name).Select(app => (app.Key, Speed: app.Sum(process => process.DiskSpeed))).OrderByDescending(app => app.Speed).FirstOrDefault() is { Speed: >= 0.05 } writer ? $"{writer.Key}, {writer.Speed:N1} MB/s" : "none");
                break;
            case NetworkCard when _diskAndNetwork.Network is { } network:
                yield return new("Download", $"{network.Down:#,0.0#} MB/s");
                yield return new("Upload", $"{network.Up:#,0.0#} MB/s");
                yield return new("Mostly through", network.Adapter);
                yield return new("Busiest app", _processStatsService.Usage.GroupBy(process => process.Name).Select(app => (app.Key, Speed: app.Sum(process => process.NetworkSpeed) ?? 0)).MaxBy(app => app.Speed) is { Speed: >= 0.001 } talker ? talker.Key : "");
                break;
            case WattsCard:
                yield return new("Health", Battery.BatteryHealth.HealthPercent is { } health ? $"{health:N0}%" : "");
                yield return new("Charge cycles", Battery.BatteryHealth.CycleCount is { } cycles ? $"{cycles:N0}" : "");
                break;
        }
    }

    // The CPU work of the last 10 minutes, which is what warms the CPU.
    private string DescribeHeat()
    {
        DateTimeOffset now = DateTimeOffset.Now;
        AppUsageHistoryService history = _processStatsService.UsageHistory;
        AppUsageReport report = AppUsageHistoryService.BuildReport(history.GetSlices(now - AppUsageHistoryService.RecentPeriod), now - AppUsageHistoryService.RecentPeriod, now, batteryOnly: false, history.DrainModel);
        return string.Join(", ", report.Rows.Where(row => row.IsApp && row.SharePercent >= 5).Take(3).Select(row => $"{row.Name} {row.ShareText}"));
    }

    // Empty when the sensor does not tell. The time is that of the last reading, also from longer ago.
    private string DescribeSlowedByHeat() => _slowedByHeat is { } last ? $"{last.At:HH:mm}{(last.App is null ? "" : $", {last.App}")}"
        : _samples.Any(sample => sample.IsCpuSlowedByHeat is not null) ? "no" : string.Empty;

    private static string FormatGigabytes(ulong bytes) => $"{bytes / (double)(1UL << 30):N1} GB";
}

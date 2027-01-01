using System.Collections.ObjectModel;
using System.Windows.Input;
using PowerTray.Controls;
using PowerTray.Models;
using PowerTray.Services;

namespace PowerTray.ViewModels;

// The Live tab: the battery and why it does or does not charge, and what the PC does right now as gliding graphs.
public sealed partial class MainViewModel
{
    private readonly InternetCheck _internetCheck = new();
    // A little more than the graph shows: the newest reading waits outside.
    private static readonly TimeSpan GraphMargin = TimeSpan.FromSeconds(15);
    private static readonly TimeSpan LimitWindow = TimeSpan.FromSeconds(10);
    private static readonly TimeSpan[] LivePeriods = [TimeSpan.FromMinutes(1), TimeSpan.FromMinutes(10)];
    private readonly CpuCores _cpuCores = new();
    private readonly DiskAndNetwork _diskAndNetwork = new();
    private string _selectedCardKind = CpuCard;
    private string _selectedCardPart = string.Empty;
    private (string Kind, string Part)? _secondCard;
    // Only read while their card is chosen.
    private MemoryParts? _memoryParts;
    private GpuMemory? _gpuMemory;
    private string _selectedUsageGraph = CpuCard;
    private bool _isOverallCpu;
    private int _livePeriodIndex;
    private int? _unpluggedAtPercent;
    private (DateTimeOffset At, string? App)? _slowedByHeat;
    private ICommand? _showCardDetailsCommand;
    private ICommand? _showLiveTimeCommand;
    private ICommand? _closeSecondCardCommand;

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

    // The tile is small, so the limits stand for the name of the mode.
    public string ChargeButtonText => ChargeLimits is { } limits ? $"{limits.Start}-{limits.Stop}%" : ModeChipText;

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
    private string _coreScaleText = string.Empty;
    public string LiveHintText => SelectedLiveCard?.Row.Kind == InternetCard && _internetCheck.Latest is { } internet ? internet.Judge() : $"{(AreCoresVisible ? $"{_coreScaleText}. " : "")}Drag over a peak to see its apps{(HasSecondCard ? "" : ". Ctrl+click a card for a second graph")}";
    // Four of 16 in a row, like Task Manager.
    public int CoreColumns => Math.Max(Math.Min(4, LiveCores.Count), (int)Math.Ceiling(Math.Sqrt(LiveCores.Count)));
    public TimeSpan LivePeriod => LivePeriods[LivePeriodIndex];
    // The graphs then glide in larger steps.
    public bool SavesPower => !Battery.IsPluggedIn;

    public RowItem<LiveCard>? SelectedLiveCard
    {
        // A drive that was pulled out leaves the choice to the others.
        get => LiveCards.FirstOrDefault(item => item.Row.Kind == _selectedCardKind && item.Row.Part == _selectedCardPart)
            ?? LiveCards.FirstOrDefault(item => item.Row.Kind == _selectedCardKind) ?? LiveCards.FirstOrDefault();
        set
        {
            if (value is not null && (value.Row.Kind != _selectedCardKind || value.Row.Part != _selectedCardPart))
            {
                (_selectedCardKind, _selectedCardPart) = (value.Row.Kind, value.Row.Part);
                RefreshSelectedCard();
            }
        }
    }

    // Null while its card is the chosen one, or not there.
    public RowItem<LiveCard>? SecondLiveCard => _secondCard is not { } second ? null
        : LiveCards.FirstOrDefault(item => item.Row.Kind == second.Kind && item.Row.Part == second.Part) is { } item && item != SelectedLiveCard ? item : null;
    public bool HasSecondCard => SecondLiveCard is not null;

    // Shows the graph of this card below the chosen one, or takes it away again.
    public void ToggleSecondCard(LiveCard card)
    {
        if (card.Kind == SelectedLiveCard?.Row.Kind && card.Part == SelectedLiveCard.Row.Part)
        {
            return;
        }

        _secondCard = _secondCard == (card.Kind, card.Part) ? null : (card.Kind, card.Part);
        RefreshLive();
    }

    public ICommand CloseSecondCardCommand => _closeSecondCardCommand ??= new RelayCommand(() =>
    {
        _secondCard = null;
        RefreshLive();
    });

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
        SelectedUsageGraph = SelectedLiveCard?.Row.Kind is { } kind and not (NpuCard or InternetCard) ? kind : CpuCard;
        ShowPage(DashboardPage.Apps);
    });

    // Who was behind a peak: the Apps tab with the time chosen on a live graph.
    public ICommand ShowLiveTimeCommand => _showLiveTimeCommand ??= new RelayCommand(parameter =>
    {
        if (parameter is not (DateTimeOffset from, DateTimeOffset to))
        {
            return;
        }

        bool isBattery = IsBatteryCardSelected && !Battery.IsPluggedIn;
        UsageAwayOnly = false;
        UsageOnBatteryOnly = isBattery;
        // The battery and the NPU have no card there; the watts mostly follow the CPU.
        ShowUsage(UsagePeriods[0], selection: (from, to), graph: SelectedLiveCard?.Row.Kind is { } kind and not (WattsCard or NpuCard or InternetCard) ? kind : CpuCard);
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

        DateTimeOffset from = DateTimeOffset.Now - LivePeriod - GraphMargin;
        SensorSample[] shown = _samples.Where(sample => sample.Timestamp >= from).ToArray();
        SystemMemoryInfo memory = Memory;
        // On battery the watts it uses point up, on the charger the watts it gets.
        Func<SensorSample, double?> watts = !IsWattsCardOfBattery ? sample => sample.CpuPackagePowerWatts
            : Battery.IsPluggedIn ? sample => sample.BatteryPowerWatts : sample => 0 - sample.BatteryPowerWatts;
        int count = LiveCards.Count;
        UpdateItems(LiveCards, InOrder(new[]
        {
            Card(WattsCard, NowTitleText.Contains('%') ? NowTitleText : $"{BatteryPercentText}, {NowTitleText}", watts, !IsWattsCardOfBattery ? "CPU power" : Battery.IsPluggedIn ? "Charging" : "Battery"),
            Card(CpuCard, _cpuCores.Gigahertz is { } speed ? $"{speed:N1} GHz" : $"{Environment.ProcessorCount} processors"),
            Card(TemperatureCard, CpuPackagePowerWatts is { } power ? $"CPU {power:N1} W" : string.Empty, limit: SystemAlertRules.HotCelsius),
            Card(MemoryCard, $"{memory.UsedText} of {memory.TotalText}"),
            Card(GpuCard, TopGpuProcesses.FirstOrDefault(process => process.GpuPercent >= 0.5)?.Name ?? "Idle"),
            Card(NpuCard, BusiestOnNpu()?.Name ?? "Idle"),
        }.Concat(_diskAndNetwork.Drives.Count > 1
            ? _diskAndNetwork.Drives.Select(drive => PartCard(DiskCard, drive.Name, DriveName(drive.Name), DescribeBusy(drive.Speed)))
            : [Card(DiskCard, _diskAndNetwork.Disk is { } disk ? DescribeBusy(disk) : string.Empty)]).Concat(_diskAndNetwork.Adapters.Count > 1
            // By name: the busiest one changes.
            ? _diskAndNetwork.Adapters.OrderBy(adapter => adapter.Adapter, StringComparer.Ordinal).Select(adapter => PartCard(NetworkCard, adapter.Adapter, adapter.Adapter, DescribeSpeed(adapter)))
            : [Card(NetworkCard, _diskAndNetwork.Network is { } network ? DescribeSpeed(network) : string.Empty)])
            .Append(Card(InternetCard, _internetCheck.Latest is not { } internet ? string.Empty : internet.InternetMs is null ? "No answer now" : internet.SignalPercent is { } signal ? $"Wi-Fi signal {signal}%" : internet.Adapter)).OfType<LiveCard>()));
        if (LiveCards.Count != count)
        {
            OnPropertyChanged(nameof(CardColumns));
        }

        RefreshCores(shown);
        RefreshSelectedCard();

        static string DescribeBusy(DiskSpeed speed) => $"{speed.BusyPercent:N0}% busy";
        static string DescribeSpeed(NetworkSpeed speed) => $"↓ {speed.Down:#,0.0#}  ↑ {speed.Up:#,0.0#}";
        LiveCard? PartCard(string kind, string part, string name, string detail) => Card(kind, detail, PartOf(kind, part), name) is { } card ? card with { Part = part, IsSecond = _secondCard == (kind, part) } : null;

        // Without any reading a card is left out, but not while the first ones are still coming.
        LiveCard? Card(string kind, string detail, Func<SensorSample, double?>? value = null, string? name = null, double? limit = null)
        {
            Reading reading = Readings[kind];
            Func<SensorSample, double?> valueOf = value ?? reading.ValueOf;
            if (!IsCardShown(kind) || (_samples.Count > 0 && !_samples.Any(sample => valueOf(sample).HasValue)))
            {
                return null;
            }

            GraphPoint[] points = Points(shown, valueOf);
            double? now = shown.LastOrDefault(sample => valueOf(sample).HasValue) is { } last ? valueOf(last) : null;
            bool isOverLimit = now >= limit;
            return new LiveCard(kind, isOverLimit ? "Too hot" : name ?? reading.Name, now is { } number ? reading.Show(number) : "--", detail, points,
                reading.Minimum, ScaleFor(points.Select(point => point.Value), reading.Scales), reading.Unit, reading.Format, limit, isOverLimit) { Period = LivePeriod, IsSecond = _secondCard == (kind, string.Empty) };
        }
    }

    private (string Name, double Percent)? BusiestOnNpu() => _processStatsService.Usage.Where(process => process.NpuPercent > 0).GroupBy(process => process.Name)
        .Select(app => (app.Key, Percent: app.Sum(process => process.NpuPercent))).OrderByDescending(app => app.Percent).Where(app => app.Percent >= 0.05).Select(app => ((string, double)?)app).FirstOrDefault();

    // The drives and adapters by themselves, as a reading keeps them. One alone is the same as all together.
    private static Dictionary<string, double>? PartsOf(DiskAndNetwork speeds)
    {
        var parts = new Dictionary<string, double>();
        foreach (DrivePart drive in speeds.Drives.Count > 1 ? speeds.Drives : [])
        {
            parts[DiskCard + drive.Name] = drive.Speed.Total;
        }

        foreach (NetworkSpeed adapter in speeds.Adapters.Count > 1 ? speeds.Adapters : [])
        {
            // Two of the same make can have the same name.
            parts[NetworkCard + adapter.Adapter] = parts.GetValueOrDefault(NetworkCard + adapter.Adapter) + adapter.Total;
        }

        return parts.Count > 0 ? parts : null;
    }

    private static Func<SensorSample, double?> PartOf(string kind, string part) => sample => sample.Parts?.TryGetValue(kind + part, out double value) == true ? value : null;

    // "0 C: D:" is the first disk with two drives on it.
    private static string DriveName(string part) => part.Split(' ', 2) is [_, var letters] ? $"Disk {letters}" : $"Disk {part}";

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
        _coreScaleText = $"Every graph goes up to {scale:N0}%";
        OnPropertyChanged(nameof(LiveHintText));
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
        foreach (string property in new[] { nameof(IsFullByVisible), nameof(SelectedLiveCard), nameof(SecondLiveCard), nameof(HasSecondCard), nameof(IsBatteryCardSelected), nameof(IsCpuCardSelected), nameof(AreCoresVisible), nameof(LiveHintText), nameof(LiveFacts), nameof(SavesPower), nameof(IsLastUntilVisible) })
        {
            OnPropertyChanged(property);
        }
    }

    private IEnumerable<LiveFact> DescribeCard(LiveCard card)
    {
        if (card.Kind == MemoryCard)
        {
            double whole = Memory.TotalBytes;
            if (_memoryParts is { } parts && whole > 0)
            {
                double programs = _processStatsService.Usage.Sum(process => (double)process.MemoryBytes);
                yield return Part("Programs", programs, 1);
                yield return Part("Windows and drivers", parts.Windows, 0.7);
                yield return Part("Shared and other", Math.Max(0, whole - parts.Free - parts.KeptFiles - parts.Windows - programs), 0.45);
                yield return Part("Files kept ready", parts.KeptFiles, 0.25);
                yield return Part("Empty", parts.Free, 0.1);
                yield return new("Promised to programs", $"{FormatGigabytes(Memory.PromisedBytes)} of {FormatGigabytes(Memory.PromisedLimitBytes)}");
                yield break;
            }

            yield return new("In use", Memory.UsedText);
            yield return new("Free", FormatGigabytes(Memory.AvailableBytes));
            yield return new("Installed", Memory.TotalText);
            yield return new("Promised to programs", $"{FormatGigabytes(Memory.PromisedBytes)} of {FormatGigabytes(Memory.PromisedLimitBytes)}");
            yield break;

            LiveFact Part(string name, double bytes, double shade) => new(name, FormatGigabytes((ulong)bytes)) { Share = bytes / whole, Shade = shade };
        }

        double?[] known = _samples.Select(sample => card.Part.Length > 0 ? PartOf(card.Kind, card.Part)(sample) : card.Kind != WattsCard ? Readings[card.Kind].ValueOf(sample)
            : IsWattsCardOfBattery ? Math.Abs(sample.BatteryPowerWatts ?? 0) : sample.CpuPackagePowerWatts).ToArray();
        yield return new("10 min average", AverageOverTime(known, _sampleSeconds) is { } average ? average.ToString(card.Format) + card.Unit : "");
        yield return new("10 min highest", known.Max() is { } highest ? highest.ToString(card.Format) + card.Unit : "");
        switch (card.Kind)
        {
            case CpuCard:
                yield return new("Speed", _cpuCores.Gigahertz is { } speed ? $"{speed:N1} GHz" : "");
                yield return new("Power", CpuPackagePowerWatts is { } watts ? $"{watts:N1} W" : "");
                yield return new("Held back by", DescribeCpuLimit());
                yield return new("Processes", $"{_processStatsService.Usage.Count(process => process.Started != default):N0} with {_processStatsService.ThreadCount:N0} threads");
                yield return new("Wakes it most", _processStatsService.Usage.Where(process => !process.IsSystemProcess).GroupBy(process => process.Name).Select(app => (app.Key, Wakes: app.Sum(process => process.Wakes))).MaxBy(app => app.Wakes) is { Wakes: >= 1 } waker ? waker.Key : "");
                yield return new("Up time", AppUsageRow.FormatUpTime(TimeSpan.FromMilliseconds(Environment.TickCount64)));
                break;
            case TemperatureCard:
                yield return new("Behind the heat", DescribeHeat());
                yield return new("Slowed itself down", DescribeSlowedByHeat());
                break;
            case GpuCard:
                yield return new("Memory used", _gpuMemory is null ? "" : _gpuMemory.Own >= 1 << 20 ? $"{FormatGigabytes((ulong)_gpuMemory.Own)} own, {FormatGigabytes((ulong)_gpuMemory.Shared)} of the PC" : $"{FormatGigabytes((ulong)_gpuMemory.Shared)} of the PC");
                yield return new("Busiest app", TopGpuProcesses.FirstOrDefault(process => process.GpuPercent >= 0.05) is { } busiest ? $"{busiest.Name}, {busiest.GpuDetailText}" : "none");
                break;
            case NpuCard:
                yield return new("Busiest app", BusiestOnNpu() is { } user ? $"{user.Name}, {user.Percent:N1}%" : "none");
                yield return new("Name", Npu.Name ?? "");
                break;
            case DiskCard when (_diskAndNetwork.Drives.FirstOrDefault(drive => drive.Name == card.Part)?.Speed ?? _diskAndNetwork.Disk) is { } disk:
                yield return new("Reading", $"{disk.Read:N1} MB/s");
                yield return new("Writing", $"{disk.Written:N1} MB/s");
                // Which disk an app uses, Windows does not tell.
                yield return new("Busiest app", card.Part.Length > 0 ? "" : _processStatsService.Usage.GroupBy(process => process.Name).Select(app => (app.Key, Speed: app.Sum(process => process.DiskSpeed))).OrderByDescending(app => app.Speed).FirstOrDefault() is { Speed: >= 0.05 } writer ? $"{writer.Key}, {writer.Speed:N1} MB/s" : "none");
                break;
            case NetworkCard when (_diskAndNetwork.Adapters.FirstOrDefault(adapter => adapter.Adapter == card.Part) ?? _diskAndNetwork.Network) is { } network:
                yield return new("Download", $"{network.Down:#,0.0#} MB/s");
                yield return new("Upload", $"{network.Up:#,0.0#} MB/s");
                yield return new("Mostly through", card.Part.Length > 0 ? "" : network.Adapter);
                yield return new("Busiest app", card.Part.Length > 0 ? "" : _processStatsService.Usage.GroupBy(process => process.Name).Select(app => (app.Key, Speed: app.Sum(process => process.NetworkSpeed) ?? 0)).MaxBy(app => app.Speed) is { Speed: >= 0.001 } talker ? talker.Key : "");
                break;
            case InternetCard when _internetCheck.Latest is { } internet:
                yield return new("Internet", internet.InternetMs is { } far ? $"{far:N0} ms" : "no answer");
                yield return new("Router", internet.RouterMs is { } near ? $"{Math.Max(1, near):N0} ms" : "no answer");
                yield return new("Lost answers", internet.LostPercent > 0 ? $"{internet.LostPercent:N0}%" : "none");
                yield return new("Wi-Fi signal", internet.Signal is { } dbm ? $"{internet.SignalPercent}% ({dbm} dBm)" : "");
                yield return new("Link", internet.LinkMegabits is { } link ? $"up to {link:N0} Mbit/s" : "");
                break;
            case WattsCard:
                yield return new("Health", string.Join(", ", new[] { Battery.BatteryHealth.HealthPercent is { } health ? $"{health:N0}%" : "", Battery.BatteryHealth.CycleCount is { } cycles ? $"{cycles:N0} cycles" : "" }.Where(text => text.Length > 0)));
                yield return new("Last change", Battery.IsPluggedIn ? "" : _changeWatch.Describe(DateTimeOffset.Now));
                foreach (LiveFact part in DescribeWattParts())
                {
                    yield return part;
                }

                break;
        }
    }

    // The last minute: one reading alone jumps too much.
    private IReadOnlyList<LiveFact> DescribeWattParts()
    {
        SensorSample[] last = _samples.Where(sample => sample.IsPluggedIn == Battery.IsPluggedIn && DateTimeOffset.Now - sample.Timestamp < LivePeriods[0]).ToArray();
        return WattParts.Of(_processStatsService.UsageHistory.DrainModel.Learned(), last.Average(sample => sample.CpuUsagePercent) ?? 0, ScreenBrightness.Percent, last.Average(sample => sample.GpuUsagePercent),
            Battery.IsPluggedIn ? null : -last.Average(sample => sample.BatteryPowerWatts), last.Average(sample => sample.CpuPackagePowerWatts));
    }

    // The limits come and go within a second, so any of the last readings counts.
    private string DescribeCpuLimit()
    {
        SensorSample[] last = _samples.Where(sample => DateTimeOffset.Now - sample.Timestamp < LimitWindow).ToArray();
        return last.Length == 0 ? string.Empty : CpuLimits.Describe(last.Average(sample => sample.CpuUsagePercent), last[^1].CorePercents, last.Any(sample => sample.IsCpuSlowedByHeat == true),
            last.Max(sample => sample.CpuBrake), CpuPackagePowerWatts, _cpuCores.LimitPercent, CurrentWindowsPowerMode == WindowsPowerMode.BestPowerEfficiency, IsCpuBoostOff);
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

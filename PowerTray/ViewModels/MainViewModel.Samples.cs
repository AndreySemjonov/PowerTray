using System.Windows.Input;
using PowerTray.Models;
using PowerTray.Services;

namespace PowerTray.ViewModels;

// Rolling samples behind the graphs and detail panels: averages, peaks and drain periods.
public sealed partial class MainViewModel
{
    private static readonly TimeSpan DrainSlot = TimeSpan.FromSeconds(2);
    private DateTimeOffset _drainGraphStart;
    private IReadOnlyList<double> _graphPositions = [];
    private double[] _sampleSeconds = [];
    private ICommand? _showDrainAppsCommand;

    private static string? GetFreshTopCpuProcessName(ProcessStatsSnapshot? processStats) =>
        processStats?.TopCpu.FirstOrDefault(process => process.CpuPercent > 0.05)?.Name;

    private static string? GetFreshTopGpuProcessName(ProcessStatsSnapshot? processStats) =>
        processStats?.TopGpu.FirstOrDefault(process => process.GpuPercent >= 0.05)?.Name;

    // Where each reading lies in the last 10 minutes, 0 to 1. Readings come at different speeds, so counting them would not match the time labels.
    public IReadOnlyList<double> GraphPositions
    {
        get => _graphPositions;
        private set => SetProperty(ref _graphPositions, value);
    }

    // The seconds each reading stands for: until the next one. A pause in the readings does not count.
    public static double[] SampleSeconds(IReadOnlyList<SensorSample> samples, int intervalSeconds)
    {
        double longest = Math.Max(5, intervalSeconds * 2);
        return samples.Select((sample, i) => i + 1 < samples.Count ? Math.Clamp((samples[i + 1].Timestamp - sample.Timestamp).TotalSeconds, 0, longest) : 0).ToArray();
    }

    private void AddSample(SensorSample sample, bool updateVisibleGraphs)
    {
        _clearSamplesOnNextDashboardOpen = false;
        _samples.Add(sample);
        DateTimeOffset cutoff = DateTimeOffset.Now.AddMinutes(-10);
        _samples.RemoveAll(s => s.Timestamp < cutoff);

        AddBatteryAverageSample(sample.Timestamp, sample.BatteryPowerWatts);

        if (!updateVisibleGraphs)
        {
            _deferredGraphRefresh = true;
            return;
        }

        RefreshGraphBindingsFromSamples();
    }

    private void AddBatteryAverageSample(DateTimeOffset timestamp, double? batteryPowerWatts)
    {
        _batteryAverageSamples.Add(new BatteryAverageSample(timestamp, batteryPowerWatts));
        DateTimeOffset cutoff = DateTimeOffset.Now.AddMinutes(-10);
        _batteryAverageSamples.RemoveAll(s => s.Timestamp < cutoff);

        RefreshBatteryAverageFromSamples();
    }

    private void RefreshBatteryAverageFromSamples()
    {
        _averageBatteryDischargeWatts = CalculateAverageBatteryDischargeWatts(_batteryAverageSamples);
        _averageBatteryTimeRemaining = CalculateAverageBatteryTimeRemaining(Battery, _averageBatteryDischargeWatts);
        NotifyTopCardsChanged();
        OnPropertyChanged(nameof(BatteryDrainSummaryText));
        OnPropertyChanged(nameof(BatteryDrainSummaryTopText));
        OnPropertyChanged(nameof(BatteryDrainSummaryBottomText));
        OnPropertyChanged(nameof(BatteryTimeText));
        OnPropertyChanged(nameof(BatteryUsageRemainingText));
        OnPropertyChanged(nameof(BatteryUsageRuntimeSummaryText));
    }

    private void ClearSampleHistory()
    {
        _clearSamplesOnNextDashboardOpen = false;
        _deferredGraphRefresh = false;
        _samples.Clear();
        RefreshBatteryAverageFromSamples();
        CpuGraphValues = [];
        GpuGraphValues = [];
        TemperatureGraphValues = [];
        BatteryWattsGraphValues = [];
        BatteryDrainGraphValues = [];
        CpuPowerGraphValues = [];
        FanGraphValues = [];
        BatteryDrainPeaks = [];
        _sampleSeconds = [];
        ReplaceIfChanged(BatteryDrainEvents, [], AreBatteryDrainEventsEquivalent);
        CpuGraphSummary = "Cur -- | Avg -- | Min -- | Max --";
        SystemUsageGraphSummary = "CPU cur -- | GPU cur -- | CPU avg -- | GPU avg --";
        BatteryWattsGraphSummary = "Cur -- | Avg -- | Min -- | Max --";
        CpuPowerGraphSummary = "Cur -- | Avg -- | Min -- | Max --";
        TemperatureGraphSummary = "Cur -- | Avg -- | Min -- | Max --";
        OnPropertyChanged(nameof(BatteryDrainEventsEmptyText));
        NotifyBatteryWattsDetailMetricsChanged();
    }

    private void RefreshGraphBindingsFromSamples()
    {
        if (_samples.Count == 0)
        {
            return;
        }

        _deferredGraphRefresh = false;
        DateTimeOffset graphStart = DateTimeOffset.Now - AppUsageHistoryService.RecentPeriod;
        GraphPositions = _samples.Select(s => (s.Timestamp - graphStart) / AppUsageHistoryService.RecentPeriod).ToArray();
        _sampleSeconds = SampleSeconds(_samples, _settingsService.Current.SensorSampleIntervalSeconds);
        CpuGraphValues = _samples.Select(s => (double?)s.CpuUsagePercent).ToArray();
        GpuGraphValues = _samples.Select(s => s.GpuUsagePercent).ToArray();
        TemperatureGraphValues = _samples.Select(s => s.CpuTemperatureCelsius).ToArray();
        BatteryWattsGraphValues = _samples.Select(s => s.BatteryPowerWatts).ToArray();
        SensorSample?[] drainSlots = BuildDrainSlots(_samples, DateTimeOffset.Now, out _drainGraphStart);
        BatteryDrainGraphValues = drainSlots.Select(sample => sample?.BatteryPowerWatts).ToArray();
        CpuPowerGraphValues = _samples.Select(s => s.CpuPackagePowerWatts).ToArray();
        FanGraphValues = _samples.Select(s => s.FanRpm).ToArray();
        IReadOnlyList<UsagePeakInfo> batteryDrainPeaks = BuildBatteryDrainPeaks(drainSlots);
        if (!AreUsagePeakListsEquivalent(BatteryDrainPeaks, batteryDrainPeaks))
        {
            BatteryDrainPeaks = batteryDrainPeaks;
        }

        ReplaceIfChanged(BatteryDrainEvents, BuildBatteryDrainEvents(_samples), AreBatteryDrainEventsEquivalent);
        OnPropertyChanged(nameof(BatteryDrainEventsEmptyText));

        CpuGraphSummary = FormatGraphSummary(CpuGraphValues, "N1", "%");
        SystemUsageGraphSummary = FormatUsageGraphSummary(CpuGraphValues, GpuGraphValues, _sampleSeconds);
        BatteryWattsGraphSummary = FormatGraphSummary(BatteryWattsGraphValues, "N1", " W");
        CpuPowerGraphSummary = FormatGraphSummary(CpuPowerGraphValues, "N1", " W");
        TemperatureGraphSummary = FormatGraphSummary(TemperatureGraphValues, "N0", " C");
        if (IsBatteryWattsDetailsVisible)
        {
            NotifyBatteryWattsDetailMetricsChanged();
        }
    }

    // The watts graph by time: readings come every second or slower, so counting them would not match the time labels. The highest watts in a slot count, or a spike could get lost.
    public static SensorSample?[] BuildDrainSlots(IEnumerable<SensorSample> samples, DateTimeOffset now, out DateTimeOffset start)
    {
        var slots = new SensorSample?[(int)(AppUsageHistoryService.RecentPeriod / DrainSlot)];
        start = new DateTimeOffset((now.UtcTicks / DrainSlot.Ticks + 1) * DrainSlot.Ticks, TimeSpan.Zero).ToLocalTime() - AppUsageHistoryService.RecentPeriod;
        foreach (SensorSample sample in samples)
        {
            int slot = (int)Math.Floor((sample.Timestamp - start) / DrainSlot);
            if (slot >= 0 && slot < slots.Length && Math.Abs(sample.BatteryPowerWatts ?? 0) >= Math.Abs(slots[slot]?.BatteryPowerWatts ?? 0))
            {
                slots[slot] = sample;
            }
        }

        return slots;
    }

    // Opens the Apps tab for the chosen part of the watts graph. Around a single click it takes half a minute: apps are measured every few seconds.
    public ICommand ShowDrainAppsCommand => _showDrainAppsCommand ??= new RelayCommand(parameter =>
    {
        if (parameter is GraphSelection selection)
        {
            TimeSpan margin = selection.First == selection.Last ? TimeSpan.FromSeconds(14) : TimeSpan.Zero;
            ShowUsage(UsagePeriods[0], selection: (_drainGraphStart + DrainSlot * selection.First - margin, _drainGraphStart + DrainSlot * (selection.Last + 1) + margin));
        }
    });

    // Every reading counts for the time it stands for.
    private static double? AverageOverTime(IReadOnlyList<double?> values, double[] seconds, Func<double, bool>? counts = null)
    {
        var used = values.Zip(seconds, (value, time) => (Value: value, Time: time)).Where(item => item.Value is { } value && counts?.Invoke(value) != false).ToArray();
        double total = used.Sum(item => item.Time);
        return used.Length == 0 ? null : total > 0 ? used.Sum(item => item.Value!.Value * item.Time) / total : used.Average(item => item.Value);
    }

    private string FormatGraphSummary(IReadOnlyList<double?> values, string format, string unit)
    {
        double[] visible = values.Where(v => v.HasValue).Select(v => v!.Value).ToArray();
        if (visible.Length == 0)
        {
            return "Cur -- | Avg -- | Min -- | Max --";
        }

        string current = visible[^1].ToString(format);
        string avg = AverageOverTime(values, _sampleSeconds)!.Value.ToString(format);
        string min = visible.Min().ToString(format);
        string max = visible.Max().ToString(format);
        return $"Cur {current}{unit} | Avg {avg}{unit} | Min {min}{unit} | Max {max}{unit}";
    }

    private static string FormatUsageGraphSummary(IReadOnlyList<double?> cpu, IReadOnlyList<double?> gpu, double[] seconds)
    {
        return $"CPU cur {Percent(cpu.LastOrDefault(v => v.HasValue))} | GPU cur {Percent(gpu.LastOrDefault(v => v.HasValue))} | CPU avg {Percent(AverageOverTime(cpu, seconds))} | GPU avg {Percent(AverageOverTime(gpu, seconds))}";

        static string Percent(double? value) => value is { } percent ? $"{percent:N0}%" : "--";
    }

    private static TimeSpan? CalculateAverageBatteryTimeRemaining(BatteryStatus battery, double? averageDrainWatts)
    {
        if (battery.IsPluggedIn || battery.Percentage <= 0)
        {
            return null;
        }

        double? fullChargeCapacityMilliWattHours = battery.BatteryHealth.FullChargeCapacityMilliWattHours
            ?? battery.BatteryHealth.DesignCapacityMilliWattHours;
        if (fullChargeCapacityMilliWattHours is not > 0)
        {
            return null;
        }

        if (averageDrainWatts is not > 0.1)
        {
            return null;
        }

        double remainingWattHours = fullChargeCapacityMilliWattHours.Value / 1000d * battery.Percentage / 100d;
        double remainingHours = remainingWattHours / averageDrainWatts.Value;
        if (remainingHours is <= 0 or > 100)
        {
            return null;
        }

        return TimeSpan.FromHours(remainingHours);
    }

    private static double? CalculateAverageBatteryDischargeWatts(IReadOnlyList<SensorSample> samples)
    {
        return CalculateAverageBatteryDischargeWatts(samples.Select(s => s.BatteryPowerWatts));
    }

    private static double? CalculateAverageBatteryDischargeWatts(IReadOnlyList<BatteryAverageSample> samples)
    {
        return CalculateAverageBatteryDischargeWatts(samples.Select(s => s.BatteryPowerWatts));
    }

    private static double? CalculateAverageBatteryDischargeWatts(IEnumerable<double?> batteryPowerWatts)
    {
        double[] dischargeWatts = batteryPowerWatts
            .Where(watts => watts is < -0.5)
            .Select(watts => Math.Abs(watts!.Value))
            .ToArray();
        if (dischargeWatts.Length < 5)
        {
            return null;
        }

        return CalculateTrimmedAverage(dischargeWatts);
    }

    private static string CalculateBatteryPercentRateText(BatteryStatus battery, double? averageDrainWatts)
    {
        if (battery.IsPluggedIn)
        {
            return "--%/h";
        }

        double? fullChargeCapacityMilliWattHours = battery.BatteryHealth.FullChargeCapacityMilliWattHours
            ?? battery.BatteryHealth.DesignCapacityMilliWattHours;
        if (fullChargeCapacityMilliWattHours is not > 0 || averageDrainWatts is not > 0.1)
        {
            return "--%/h";
        }

        double fullChargeWattHours = fullChargeCapacityMilliWattHours.Value / 1000d;
        double percentPerHour = averageDrainWatts.Value / fullChargeWattHours * 100d;
        return $"-{percentPerHour:N1}%/h";
    }

    private static double CalculateTrimmedAverage(double[] values)
    {
        if (values.Length < 10)
        {
            return values.Average();
        }

        double[] ordered = values.Order().ToArray();
        int trimCount = Math.Max(1, ordered.Length / 10);
        return ordered.Skip(trimCount).Take(ordered.Length - trimCount * 2).Average();
    }

    private static IReadOnlyList<UsagePeakInfo> BuildUsagePeaks(
        IReadOnlyList<SensorSample?> samples,
        Func<SensorSample, double?> valueSelector,
        Func<SensorSample, string?> processSelector,
        bool includeProcessName)
    {
        DateTimeOffset now = DateTimeOffset.Now;
        var values = samples
            .Select((sample, index) => new
            {
                Sample = sample!,
                Index = index,
                Value = sample is null ? null : valueSelector(sample)
            })
            .Where(item => item.Value.HasValue)
            .Select(item => new
            {
                item.Sample,
                item.Index,
                Value = Math.Clamp(item.Value!.Value, 0, 100)
            })
            .ToArray();

        if (values.Length == 0)
        {
            return [];
        }

        var candidates = new List<(SensorSample Sample, int Index, double Value)>();
        for (int i = 0; i < values.Length; i++)
        {
            double previous = i == 0 ? double.MinValue : values[i - 1].Value;
            double next = i == values.Length - 1 ? double.MinValue : values[i + 1].Value;
            if (values[i].Value >= previous && values[i].Value >= next)
            {
                candidates.Add((values[i].Sample, values[i].Index, values[i].Value));
            }
        }

        if (candidates.Count < 3)
        {
            candidates = values.Select(item => (item.Sample, item.Index, item.Value)).ToList();
        }

        int minimumSeparation = Math.Max(2, values.Length / 18);
        var selected = new List<(SensorSample Sample, int Index, double Value)>();
        foreach ((SensorSample sample, int index, double value) in candidates.OrderByDescending(item => item.Value))
        {
            if (selected.Any(existing => Math.Abs(existing.Index - index) < minimumSeparation))
            {
                continue;
            }

            selected.Add((sample, index, value));
            if (selected.Count == 3)
            {
                break;
            }
        }

        if (selected.Count < 3)
        {
            foreach ((SensorSample sample, int index, double value) in values.Select(item => (item.Sample, item.Index, item.Value)).OrderByDescending(item => item.Value))
            {
                if (selected.Any(existing => existing.Index == index))
                {
                    continue;
                }

                selected.Add((sample, index, value));
                if (selected.Count == 3)
                {
                    break;
                }
            }
        }

        return selected
            .OrderByDescending(item => item.Value)
            .Select((item, rank) => new UsagePeakInfo
            {
                Rank = rank + 1,
                Index = item.Index,
                Timestamp = item.Sample.Timestamp,
                Value = item.Value,
                ProcessName = includeProcessName ? processSelector(item.Sample) : null,
                TimeAgoText = FormatTimeAgo(now - item.Sample.Timestamp)
            })
            .ToArray();
    }

    private static IReadOnlyList<UsagePeakInfo> BuildBatteryDrainPeaks(IReadOnlyList<SensorSample?> samples)
    {
        IReadOnlyList<UsagePeakInfo> peaks = BuildUsagePeaks(
            samples,
            sample => sample.BatteryPowerWatts is < -0.1 ? Math.Abs(sample.BatteryPowerWatts.Value) : 0,
            sample => sample.TopCpuProcessName,
            includeProcessName: true);

        return peaks
            .Where(peak => peak.Value > 0.1)
            .Select(peak => new UsagePeakInfo
            {
                Rank = peak.Rank,
                Index = peak.Index,
                Timestamp = peak.Timestamp,
                Value = peak.Value,
                ProcessName = peak.ProcessName,
                TimeAgoText = peak.TimeAgoText,
                ValueFormat = "N1",
                ValuePrefix = "-",
                ValueUnit = " W"
            })
            .ToArray();
    }

    private static IReadOnlyList<BatteryDrainEventInfo> BuildBatteryDrainEvents(IReadOnlyList<SensorSample> samples)
    {
        SensorSample[] visible = samples.Where(sample => sample.BatteryPowerWatts.HasValue).ToArray();
        if (visible.Length == 0)
        {
            return [];
        }

        double maxDrain = visible
            .Select(sample => sample.BatteryPowerWatts!.Value)
            .Where(watts => watts < -0.1)
            .Select(Math.Abs)
            .DefaultIfEmpty(0)
            .Max();
        if (maxDrain <= 0.1)
        {
            return [];
        }

        DateTimeOffset now = DateTimeOffset.Now;
        var events = BuildBatteryDrainPeaks(samples)
            .Select(peak => new BatteryDrainEventInfo
            {
                Title = "Drain spike",
                ValueText = peak.ValueText,
                DetailText = $"{peak.TimeAgoText}{FormatOptionalProcessSuffix(peak.ProcessName)}",
                ContextText = FormatSampleContext(samples.ElementAtOrDefault(peak.Index)),
                BarPercent = Math.Clamp(peak.Value / maxDrain * 100d, 0, 100)
            })
            .ToList();

        BatteryDrainPeriod? longestHighDrain = FindLongestHighDrainPeriod(visible, thresholdWatts: Math.Max(12, maxDrain * 0.65));
        if (longestHighDrain is { } period)
        {
            events.Add(new BatteryDrainEventInfo
            {
                Title = "High drain period",
                ValueText = FormatDuration(period.Duration),
                DetailText = $"Avg -{period.AverageDrainWatts:N1} W | Peak -{period.PeakDrainWatts:N1} W",
                ContextText = $"{period.Start:HH:mm:ss} - {period.End:HH:mm:ss}{FormatOptionalProcessSuffix(period.ProcessName)}",
                BarPercent = Math.Clamp(period.PeakDrainWatts / maxDrain * 100d, 0, 100)
            });
        }

        BatteryDrainPeriod? bestLowDrain = FindBestLowDrainPeriod(visible, maxDrainWatts: Math.Min(6, maxDrain * 0.45));
        if (bestLowDrain is { } lowPeriod)
        {
            events.Add(new BatteryDrainEventInfo
            {
                Title = "Best low-drain stretch",
                ValueText = FormatDuration(lowPeriod.Duration),
                DetailText = $"Avg -{lowPeriod.AverageDrainWatts:N1} W",
                ContextText = $"{lowPeriod.Start:HH:mm:ss} - {lowPeriod.End:HH:mm:ss}",
                BarPercent = Math.Clamp(lowPeriod.AverageDrainWatts / maxDrain * 100d, 0, 100)
            });
        }

        return events.Take(6).ToArray();

        static string FormatOptionalProcessSuffix(string? processName) =>
            string.IsNullOrWhiteSpace(processName) ? string.Empty : $" | {processName}";

        static string FormatSampleContext(SensorSample? sample)
        {
            if (sample is null)
            {
                return string.Empty;
            }

            string cpu = $"CPU {sample.CpuUsagePercent:N0}%";
            string gpu = sample.GpuUsagePercent is { } gpuValue ? $"GPU {gpuValue:N0}%" : "GPU --";
            return $"{sample.Timestamp:HH:mm:ss} | {cpu} | {gpu}";
        }

        static string FormatDuration(TimeSpan duration) =>
            duration.TotalMinutes >= 1
                ? $"{(int)duration.TotalMinutes}m {duration.Seconds}s"
                : $"{Math.Max(0, (int)duration.TotalSeconds)}s";
    }

    private static BatteryDrainPeriod? FindLongestHighDrainPeriod(IReadOnlyList<SensorSample> samples, double thresholdWatts) =>
        FindDrainPeriod(samples, watts => watts >= thresholdWatts, preferLongest: true);

    private static BatteryDrainPeriod? FindBestLowDrainPeriod(IReadOnlyList<SensorSample> samples, double maxDrainWatts) =>
        FindDrainPeriod(samples, watts => watts > 0.1 && watts <= maxDrainWatts, preferLongest: true);

    private static BatteryDrainPeriod? FindDrainPeriod(IReadOnlyList<SensorSample> samples, Func<double, bool> predicate, bool preferLongest)
    {
        var best = new List<SensorSample>();
        var current = new List<SensorSample>();
        foreach (SensorSample sample in samples)
        {
            double drainWatts = sample.BatteryPowerWatts is < -0.1 ? Math.Abs(sample.BatteryPowerWatts.Value) : 0;
            if (predicate(drainWatts))
            {
                current.Add(sample);
                continue;
            }

            Commit();
        }

        Commit();
        if (best.Count < 3)
        {
            return null;
        }

        double[] drains = best.Select(sample => Math.Abs(sample.BatteryPowerWatts!.Value)).ToArray();
        string? processName = best
            .Where(sample => !string.IsNullOrWhiteSpace(sample.TopCpuProcessName))
            .GroupBy(sample => sample.TopCpuProcessName!)
            .OrderByDescending(group => group.Count())
            .FirstOrDefault()
            ?.Key;

        return new BatteryDrainPeriod(
            best[0].Timestamp,
            best[^1].Timestamp,
            best[^1].Timestamp - best[0].Timestamp,
            drains.Average(),
            drains.Max(),
            processName);

        void Commit()
        {
            if (current.Count == 0)
            {
                return;
            }

            if (best.Count == 0 ||
                (preferLongest && current.Count > best.Count) ||
                (!preferLongest && current.Select(sample => Math.Abs(sample.BatteryPowerWatts!.Value)).Average() > best.Select(sample => Math.Abs(sample.BatteryPowerWatts!.Value)).Average()))
            {
                best = current.ToList();
            }

            current.Clear();
        }
    }

    private static string FormatMaxPercent(IEnumerable<double?> values)
    {
        double[] visible = values.Where(v => v.HasValue).Select(v => v!.Value).ToArray();
        return visible.Length == 0 ? "--" : $"{visible.Max():N0}%";
    }

    private static string FormatAveragePercent(IEnumerable<double?> values)
    {
        double[] visible = values.Where(v => v.HasValue).Select(v => v!.Value).ToArray();
        return visible.Length == 0 ? "--" : $"{visible.Average():N0}%";
    }

    private static string FormatAverageWatts(double? watts) => watts is { } value ? $"{value:N1} W" : "--";

    private static string FormatMinDrainWatts(IEnumerable<double?> values)
    {
        double[] visible = values.Where(v => v is < -0.1).Select(v => v!.Value).ToArray();
        return visible.Length == 0 ? "--" : $"{visible.Min():N1} W";
    }

    private static string FormatMaxChargeWatts(IEnumerable<double?> values)
    {
        double[] visible = values.Where(v => v is > 0.1).Select(v => v!.Value).ToArray();
        return visible.Length == 0 ? "--" : $"+{visible.Max():N1} W";
    }

    private static string FormatTimeAboveDrainWatts(IReadOnlyList<double?> values, double[] seconds, double thresholdWatts) =>
        AppUsageRow.FormatDuration(TimeSpan.FromSeconds(values.Zip(seconds, (value, time) => value <= -thresholdWatts ? time : 0).Sum()));

    private static string FormatTimeAbove(IEnumerable<double?> values, double threshold, TimeSpan slot) =>
        AppUsageRow.FormatDuration(values.Count(value => value > threshold) * slot);

    private static string FormatSampleCount(IEnumerable<double?> values) =>
        values.Count(v => v.HasValue).ToString("N0");

    private static string FormatTimeAgo(TimeSpan age)
    {
        if (age.TotalMinutes >= 1)
        {
            return $"{(int)age.TotalMinutes}m {Math.Max(0, age.Seconds)}s ago";
        }

        return $"{Math.Max(0, (int)age.TotalSeconds)}s ago";
    }

    private sealed record BatteryAverageSample(DateTimeOffset Timestamp, double? BatteryPowerWatts);

    private sealed record BatteryDrainPeriod(
        DateTimeOffset Start,
        DateTimeOffset End,
        TimeSpan Duration,
        double AverageDrainWatts,
        double PeakDrainWatts,
        string? ProcessName);
}

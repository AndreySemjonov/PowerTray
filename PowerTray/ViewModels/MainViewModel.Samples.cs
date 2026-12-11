using PowerTray.Models;

namespace PowerTray.ViewModels;

// Rolling samples behind the graphs and detail panels: CPU driver ranking, averages, peaks and drain periods.
public sealed partial class MainViewModel
{
    private static string? GetFreshTopCpuProcessName(ProcessStatsSnapshot? processStats) =>
        processStats?.TopCpu.FirstOrDefault(process => process.CpuPercent > 0.05)?.Name;

    private static string? GetFreshTopGpuProcessName(ProcessStatsSnapshot? processStats) =>
        processStats?.TopGpu.FirstOrDefault(process => process.GpuPercent >= 0.05)?.Name;

    private void RecordCpuDriverSamples(IReadOnlyList<ProcessUsageInfo> processes, DateTimeOffset timestamp)
    {
        if (_cpuDriverSampleTimes.Count == 0 || _cpuDriverSampleTimes[^1] != timestamp)
        {
            _cpuDriverSampleTimes.Add(timestamp);
        }

        foreach (IGrouping<string, ProcessUsageInfo> group in processes
            .Where(process => process.CpuPercent > 0.05)
            .GroupBy(process => process.Name, StringComparer.OrdinalIgnoreCase))
        {
            _cpuDriverSamples.Add(new CpuDriverSample(timestamp, group.Key, group.Sum(process => process.CpuPercent)));
        }

        DateTimeOffset cutoff = timestamp - CpuDriverHistoryWindow;
        _cpuDriverSamples.RemoveAll(sample => sample.Timestamp < cutoff);
        _cpuDriverSampleTimes.RemoveAll(sampleTime => sampleTime < cutoff);
    }

    private IReadOnlyList<CpuDriverInfo> BuildCpuDriverList(DateTimeOffset now)
    {
        DateTimeOffset recentStart = now - CpuDriverRecentWindow;
        DateTimeOffset shortStart = now - CpuDriverShortWindow;
        DateTimeOffset previousStart = shortStart - CpuDriverShortWindow;

        DateTimeOffset[] recentTicks = _cpuDriverSampleTimes.Where(timestamp => timestamp >= recentStart).ToArray();
        DateTimeOffset[] shortTicks = _cpuDriverSampleTimes.Where(timestamp => timestamp >= shortStart).ToArray();
        DateTimeOffset[] previousTicks = _cpuDriverSampleTimes.Where(timestamp => timestamp >= previousStart && timestamp < shortStart).ToArray();
        if (recentTicks.Length == 0)
        {
            return [];
        }

        CpuDriverTick[] ticks = _cpuDriverSamples
            .Where(sample => sample.Timestamp >= now - CpuDriverHistoryWindow)
            .GroupBy(sample => new CpuDriverTickKey(sample.Timestamp, sample.Name))
            .Select(group => new CpuDriverTick(group.Key.Timestamp, group.Key.Name, group.Sum(sample => sample.CpuPercent)))
            .ToArray();

        DateTimeOffset latestTick = _cpuDriverSampleTimes.Count == 0 ? now : _cpuDriverSampleTimes[^1];
        Dictionary<string, double> latestByName = ticks
            .Where(tick => tick.Timestamp == latestTick)
            .GroupBy(tick => tick.Name, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(group => group.Key, group => group.Sum(tick => tick.CpuPercent), StringComparer.OrdinalIgnoreCase);

        CpuDriverCandidate[] candidates = ticks
            .GroupBy(tick => tick.Name, StringComparer.OrdinalIgnoreCase)
            .Select(group => BuildCpuDriverCandidate(group.Key, group.ToArray(), shortTicks.Length, recentTicks.Length, previousTicks.Length, shortStart, recentStart, previousStart, latestByName, EstimateCpuDriverSampleSeconds()))
            .Where(candidate => candidate.Score > 0.05 || candidate.NowPercent > 0.05)
            .OrderByDescending(candidate => candidate.Score)
            .Take(10)
            .ToArray();

        double maxScore = Math.Max(1, candidates.Length == 0 ? 1 : candidates.Max(candidate => candidate.Score));
        return candidates.Select(candidate => new CpuDriverInfo
        {
            Name = candidate.Name,
            NowPercent = candidate.NowPercent,
            AveragePercent = candidate.AveragePercent,
            MaxPercent = candidate.MaxPercent,
            ActiveTime = candidate.ActiveTime,
            Trend = candidate.Trend,
            BarPercent = Math.Clamp(candidate.Score / maxScore * 100d, 0, 100)
        }).ToArray();
    }

    private static CpuDriverCandidate BuildCpuDriverCandidate(
        string name,
        IReadOnlyList<CpuDriverTick> ticks,
        int shortTickCount,
        int recentTickCount,
        int previousTickCount,
        DateTimeOffset shortStart,
        DateTimeOffset recentStart,
        DateTimeOffset previousStart,
        IReadOnlyDictionary<string, double> latestByName,
        double sampleSeconds)
    {
        double shortAverage = AverageAcrossSampleTicks(ticks, tick => tick.Timestamp >= shortStart, shortTickCount);
        double recentAverage = AverageAcrossSampleTicks(ticks, tick => tick.Timestamp >= recentStart, recentTickCount);
        double previousAverage = AverageAcrossSampleTicks(ticks, tick => tick.Timestamp >= previousStart && tick.Timestamp < shortStart, previousTickCount);
        double maxRecent = ticks.Where(tick => tick.Timestamp >= recentStart).Select(tick => tick.CpuPercent).DefaultIfEmpty(0).Max();
        int activeTicks = ticks.Count(tick => tick.CpuPercent >= CpuDriverActiveThreshold);
        double nowPercent = latestByName.TryGetValue(name, out double latest) ? latest : 0;
        string trend = shortAverage > previousAverage + 0.7
            ? "rising"
            : shortAverage < previousAverage - 0.7
                ? "falling"
                : "steady";

        return new CpuDriverCandidate(
            name,
            nowPercent,
            recentAverage,
            maxRecent,
            TimeSpan.FromSeconds(activeTicks * sampleSeconds),
            trend,
            shortAverage * 0.6 + recentAverage * 0.35 + maxRecent * 0.1);
    }

    private double EstimateCpuDriverSampleSeconds()
    {
        DateTimeOffset[] recent = _cpuDriverSampleTimes.TakeLast(20).ToArray();
        if (recent.Length < 2)
        {
            return GetProcessRefreshInterval().TotalSeconds;
        }

        double[] deltas = recent
            .Zip(recent.Skip(1), (previous, next) => (next - previous).TotalSeconds)
            .Where(delta => delta is > 0.1 and < 30)
            .ToArray();
        return deltas.Length == 0 ? GetProcessRefreshInterval().TotalSeconds : deltas.Average();
    }

    private static double AverageAcrossSampleTicks(IReadOnlyList<CpuDriverTick> ticks, Func<CpuDriverTick, bool> predicate, int sampleTickCount)
    {
        if (sampleTickCount <= 0)
        {
            return 0;
        }

        return ticks.Where(predicate).Sum(tick => tick.CpuPercent) / sampleTickCount;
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
        CpuUsagePeaks = [];
        GpuUsagePeaks = [];
        BatteryDrainPeaks = [];
        ReplaceIfChanged(BatteryDrainEvents, [], AreBatteryDrainEventsEquivalent);
        CpuGraphSummary = "Cur -- | Avg -- | Min -- | Max --";
        SystemUsageGraphSummary = "CPU cur -- | GPU cur -- | CPU avg -- | GPU avg --";
        BatteryWattsGraphSummary = "Cur -- | Avg -- | Min -- | Max --";
        CpuPowerGraphSummary = "Cur -- | Avg -- | Min -- | Max --";
        TemperatureGraphSummary = "Cur -- | Avg -- | Min -- | Max --";
        OnPropertyChanged(nameof(BatteryDrainEventsEmptyText));
        NotifyUsageDetailMetricsChanged();
        NotifyBatteryWattsDetailMetricsChanged();
    }

    private void RefreshGraphBindingsFromSamples()
    {
        if (_samples.Count == 0)
        {
            return;
        }

        _deferredGraphRefresh = false;
        CpuGraphValues = _samples.Select(s => (double?)s.CpuUsagePercent).ToArray();
        GpuGraphValues = _samples.Select(s => s.GpuUsagePercent).ToArray();
        TemperatureGraphValues = _samples.Select(s => s.CpuTemperatureCelsius).ToArray();
        BatteryWattsGraphValues = _samples.Select(s => s.BatteryPowerWatts).ToArray();
        BatteryDrainGraphValues = _samples.Select(s => s.BatteryPowerWatts).ToArray();
        CpuPowerGraphValues = _samples.Select(s => s.CpuPackagePowerWatts).ToArray();
        FanGraphValues = _samples.Select(s => s.FanRpm).ToArray();
        IReadOnlyList<UsagePeakInfo> cpuPeaks = BuildUsagePeaks(_samples, s => s.CpuUsagePercent, s => s.TopCpuProcessName, includeProcessName: true);
        if (!AreUsagePeakListsEquivalent(CpuUsagePeaks, cpuPeaks))
        {
            CpuUsagePeaks = cpuPeaks;
        }

        IReadOnlyList<UsagePeakInfo> gpuPeaks = BuildUsagePeaks(_samples, s => s.GpuUsagePercent, s => s.TopGpuProcessName, includeProcessName: true);
        if (!AreUsagePeakListsEquivalent(GpuUsagePeaks, gpuPeaks))
        {
            GpuUsagePeaks = gpuPeaks;
        }

        IReadOnlyList<UsagePeakInfo> batteryDrainPeaks = BuildBatteryDrainPeaks(_samples);
        if (!AreUsagePeakListsEquivalent(BatteryDrainPeaks, batteryDrainPeaks))
        {
            BatteryDrainPeaks = batteryDrainPeaks;
        }

        ReplaceIfChanged(BatteryDrainEvents, BuildBatteryDrainEvents(_samples), AreBatteryDrainEventsEquivalent);
        OnPropertyChanged(nameof(BatteryDrainEventsEmptyText));

        CpuGraphSummary = FormatGraphSummary(CpuGraphValues, "N1", "%");
        SystemUsageGraphSummary = FormatUsageGraphSummary(CpuGraphValues, GpuGraphValues);
        BatteryWattsGraphSummary = FormatGraphSummary(BatteryWattsGraphValues, "N1", " W");
        CpuPowerGraphSummary = FormatGraphSummary(CpuPowerGraphValues, "N1", " W");
        TemperatureGraphSummary = FormatGraphSummary(TemperatureGraphValues, "N0", " C");
        if (IsUsageDetailsVisible)
        {
            NotifyUsageDetailMetricsChanged();
        }

        if (IsBatteryWattsDetailsVisible)
        {
            NotifyBatteryWattsDetailMetricsChanged();
        }
    }

    private static string FormatGraphSummary(IEnumerable<double?> values, string format, string unit)
    {
        double[] visible = values.Where(v => v.HasValue).Select(v => v!.Value).TakeLast(120).ToArray();
        if (visible.Length == 0)
        {
            return "Cur -- | Avg -- | Min -- | Max --";
        }

        string current = visible[^1].ToString(format);
        string avg = visible.Average().ToString(format);
        string min = visible.Min().ToString(format);
        string max = visible.Max().ToString(format);
        return $"Cur {current}{unit} | Avg {avg}{unit} | Min {min}{unit} | Max {max}{unit}";
    }

    private static string FormatUsageGraphSummary(IEnumerable<double?> cpuValues, IEnumerable<double?> gpuValues)
    {
        double[] cpu = cpuValues.Where(v => v.HasValue).Select(v => v!.Value).TakeLast(120).ToArray();
        double[] gpu = gpuValues.Where(v => v.HasValue).Select(v => v!.Value).TakeLast(120).ToArray();
        string cpuCurrent = cpu.Length > 0 ? $"{cpu[^1]:N0}%" : "--";
        string cpuAverage = cpu.Length > 0 ? $"{cpu.Average():N0}%" : "--";
        string gpuCurrent = gpu.Length > 0 ? $"{gpu[^1]:N0}%" : "--";
        string gpuAverage = gpu.Length > 0 ? $"{gpu.Average():N0}%" : "--";
        return $"CPU cur {cpuCurrent} | GPU cur {gpuCurrent} | CPU avg {cpuAverage} | GPU avg {gpuAverage}";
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
        IReadOnlyList<SensorSample> samples,
        Func<SensorSample, double?> valueSelector,
        Func<SensorSample, string?> processSelector,
        bool includeProcessName)
    {
        DateTimeOffset now = DateTimeOffset.Now;
        var values = samples
            .Select((sample, index) => new
            {
                Sample = sample,
                Index = index,
                Value = valueSelector(sample)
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

    private static IReadOnlyList<UsagePeakInfo> BuildBatteryDrainPeaks(IReadOnlyList<SensorSample> samples)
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

    private static string FormatSignedAverageWatts(IEnumerable<double?> values)
    {
        double[] visible = values.Where(v => v.HasValue).Select(v => v!.Value).ToArray();
        return visible.Length == 0 ? "--" : $"{visible.Average():N1} W";
    }

    private static string FormatAverageDrainWatts(IEnumerable<double?> values)
    {
        double[] visible = values
            .Where(v => v is < -0.1)
            .Select(v => Math.Abs(v!.Value))
            .ToArray();
        return visible.Length == 0 ? "--" : $"-{visible.Average():N1} W";
    }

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

    private static string FormatTimeAboveDrainWatts(IEnumerable<double?> values, double thresholdWatts, int sampleIntervalSeconds)
    {
        int count = values.Count(v => v is { } value && value <= -thresholdWatts);
        TimeSpan duration = TimeSpan.FromSeconds(count * Math.Max(1, sampleIntervalSeconds));
        if (duration.TotalSeconds < 1)
        {
            return "0s";
        }

        return duration.TotalMinutes >= 1
            ? $"{(int)duration.TotalMinutes}m {duration.Seconds}s"
            : $"{duration.Seconds}s";
    }

    private static string FormatTimeAbove(IEnumerable<double?> values, double threshold, int sampleIntervalSeconds)
    {
        int count = values.Count(v => v is { } value && value > threshold);
        TimeSpan duration = TimeSpan.FromSeconds(count * Math.Max(1, sampleIntervalSeconds));
        if (duration.TotalSeconds < 1)
        {
            return "0s";
        }

        return duration.TotalMinutes >= 1
            ? $"{(int)duration.TotalMinutes}m {duration.Seconds}s"
            : $"{duration.Seconds}s";
    }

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

    private sealed record CpuDriverSample(DateTimeOffset Timestamp, string Name, double CpuPercent);

    private sealed record BatteryAverageSample(DateTimeOffset Timestamp, double? BatteryPowerWatts);

    private sealed record CpuDriverTickKey(DateTimeOffset Timestamp, string Name);

    private sealed record CpuDriverTick(DateTimeOffset Timestamp, string Name, double CpuPercent);

    private sealed record CpuDriverCandidate(
        string Name,
        double NowPercent,
        double AveragePercent,
        double MaxPercent,
        TimeSpan ActiveTime,
        string Trend,
        double Score);

    private sealed record BatteryDrainPeriod(
        DateTimeOffset Start,
        DateTimeOffset End,
        TimeSpan Duration,
        double AverageDrainWatts,
        double PeakDrainWatts,
        string? ProcessName);
}

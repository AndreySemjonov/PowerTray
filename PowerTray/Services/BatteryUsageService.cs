using System.IO;
using System.Runtime.InteropServices;
using System.Text.Json;
using PowerTray.Models;

namespace PowerTray.Services;

// Battery used on one day, sleep included, going by the battery percentage. Minutes are only the ones awake.
public sealed record BatteryDay(DateOnly Date, double WattHours, double Percent, double Minutes);

public sealed class BatteryUsageService
{
    public const int RetentionDays = 7;
    private const int BucketCount = 96;
    private const int KeptDays = 365;
    private const int FullChargePercentThreshold = 99;
    private const double ChargeInferenceMinimumPercent = 1;
    private const double SleepDrainMaximumPercent = 3;
    private const double SleepDrainMaximumPercentPerHour = 2;
    private static readonly TimeSpan BucketSize = TimeSpan.FromMinutes(15);
    private static readonly TimeSpan SampleSpacing = TimeSpan.FromMinutes(1);
    private static readonly TimeSpan SaveInterval = TimeSpan.FromMinutes(5);
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);

    // Totals only; versions before 0.9.8 kept the samples in this file too.
    private readonly string _historyPath;
    private readonly JsonLinesFile<BatteryUsageSample> _samplesFile;
    private DateTimeOffset _lastSavedSample = DateTimeOffset.MinValue;
    private BatteryUsageState _state = new();
    private readonly JsonLinesFile<BatteryDay> _daysFile;
    private readonly List<BatteryDay> _days = [];
    private DateOnly _daysFinishedOn;
    private bool _loaded;
    private DateTimeOffset _lastSave = DateTimeOffset.MinValue;
    private DateTimeOffset? _lastRecordTime;
    private bool _recordingPaused;
    private readonly object _sync = new();

    public BatteryUsageService(string? dataFolder = null)
    {
        dataFolder ??= LogService.AppDataRoot;
        _historyPath = Path.Combine(dataFolder, "battery-usage-history.json");
        _samplesFile = new JsonLinesFile<BatteryUsageSample>(Path.Combine(dataFolder, "battery-usage-samples.jsonl"), JsonOptions);
        _daysFile = new JsonLinesFile<BatteryDay>(Path.Combine(dataFolder, "battery-days.jsonl"), JsonOptions);
    }

    public BatteryUsageSnapshot Record(BatteryStatus battery, DateTime selectedDate, WindowsPowerMode? powerMode)
    {
        lock (_sync)
        {
            EnsureLoaded();
            DateTimeOffset now = DateTimeOffset.Now;

            if (_state.SessionStart == default)
            {
                _state.SessionStart = now;
            }

            AddActivityTime(now);
            FinishDays(now);
            AddOrUpdateSample(now, battery, powerMode);
            SaveIfNeeded(now, force: false);
            return BuildSnapshot(selectedDate.Date, now);
        }
    }

    public BatteryUsageSnapshot GetSnapshot(DateTime selectedDate)
    {
        lock (_sync)
        {
            EnsureLoaded();
            return BuildSnapshot(selectedDate.Date, DateTimeOffset.Now);
        }
    }

    public int? GetUnpluggedAtPercent()
    {
        lock (_sync)
        {
            EnsureLoaded();
            return BatteryTimeRules.FindUnpluggedAt(Enumerable.Reverse(_state.Samples).Select(sample => (sample.IsPluggedIn, sample.BatteryPercent)));
        }
    }

    public void PauseRecording()
    {
        lock (_sync)
        {
            _lastRecordTime = null;
            _recordingPaused = true;
        }
    }

    public void Flush()
    {
        lock (_sync)
        {
            if (_loaded)
            {
                SaveIfNeeded(DateTimeOffset.Now, force: true);
            }
        }
    }

    private void EnsureLoaded()
    {
        if (_loaded)
        {
            return;
        }

        _loaded = true;
        try
        {
            _days.AddRange(_daysFile.Load().OrderBy(day => day.Date));
            if (File.Exists(_historyPath))
            {
                _state = JsonSerializer.Deserialize<BatteryUsageState>(File.ReadAllText(_historyPath), JsonOptions) ?? new BatteryUsageState();
            }

            bool fromOldFile = !_samplesFile.Exists;
            DateTimeOffset cutoff = DateTimeOffset.Now.AddDays(-RetentionDays);
            _state.Samples = (fromOldFile ? _state.Samples : _samplesFile.Load())
                .Where(sample => sample.Timestamp >= cutoff)
                .OrderBy(sample => sample.Timestamp)
                .ToList();
            if (fromOldFile)
            {
                // Before the next save drops them from the old file.
                _samplesFile.Rewrite(_state.Samples);
            }

            _lastSavedSample = _state.Samples.Count > 0 ? _state.Samples[^1].Timestamp : DateTimeOffset.MinValue;
        }
        catch (Exception ex)
        {
            LogService.FeatureError(LogFeature.BatteryUsage, ex, "Failed to load battery usage history; starting fresh.");
            _state = new BatteryUsageState();
        }
    }

    // Samples are kept for a week. Before they go, every day that is over leaves one total.
    private void FinishDays(DateTimeOffset now)
    {
        DateOnly today = LocalDate(now);
        if (_daysFinishedOn == today)
        {
            return;
        }

        _daysFinishedOn = today;
        // Part of the oldest day may be gone already.
        DateOnly firstWholeDay = LocalDate(now.AddDays(-RetentionDays)).AddDays(1);
        DateOnly next = _days.Count > 0 ? _days[^1].Date.AddDays(1) : DateOnly.MinValue;
        BatteryDay[] finished = _state.Samples
            .Select(sample => LocalDate(sample.Timestamp))
            .Distinct()
            .Where(date => date >= firstWholeDay && date >= next && date < today)
            .Select(SumDay)
            .ToArray();
        _days.AddRange(finished);
        _days.RemoveAll(day => day.Date < today.AddDays(-KeptDays));
        try
        {
            _daysFile.Append(finished, _days);
        }
        catch (Exception ex)
        {
            LogService.FeatureError(LogFeature.BatteryUsage, ex, "Failed to save daily battery use.");
        }
    }

    private static DateOnly LocalDate(DateTimeOffset time) => DateOnly.FromDateTime(time.LocalDateTime);

    private BatteryDay SumDay(DateOnly date)
    {
        double percent = 0, minutes = 0;
        for (int i = 1; i < _state.Samples.Count; i++)
        {
            BatteryUsageSample before = _state.Samples[i - 1], after = _state.Samples[i];
            int used = before.BatteryPercent - after.BatteryPercent;
            // The reading can wobble by 1%; a bigger rise means it was charged in a gap nobody saw.
            if (before.IsPluggedIn || LocalDate(after.Timestamp) != date || used < -1)
            {
                continue;
            }

            TimeSpan gap = after.Timestamp - before.Timestamp;
            percent += used;
            minutes += gap <= SaveInterval ? gap.TotalMinutes : 0;
        }

        percent = Math.Max(0, percent);
        return new BatteryDay(date, percent / 100 * (_state.LastFullChargeCapacityMilliWattHours ?? 0) / 1000, percent, Math.Round(minutes, 1));
    }

    private void AddActivityTime(DateTimeOffset now)
    {
        if (_lastRecordTime is not { } lastRecordTime)
        {
            _lastRecordTime = now;
            return;
        }

        double elapsedSeconds = Math.Clamp((now - lastRecordTime).TotalSeconds, 0, 300);
        if (elapsedSeconds <= 0)
        {
            return;
        }

        if (GetIdleTime() < TimeSpan.FromMinutes(2))
        {
            _state.ActiveSeconds += elapsedSeconds;
        }
        else
        {
            _state.IdleSeconds += elapsedSeconds;
        }

        _lastRecordTime = now;
    }

    private void AddOrUpdateSample(DateTimeOffset now, BatteryStatus battery, WindowsPowerMode? powerMode)
    {
        _state.LastFullChargeCapacityMilliWattHours = battery.BatteryHealth.FullChargeCapacityMilliWattHours
            ?? battery.BatteryHealth.DesignCapacityMilliWattHours
            ?? _state.LastFullChargeCapacityMilliWattHours;

        var sample = new BatteryUsageSample
        {
            Timestamp = now,
            BatteryPercent = Math.Clamp(battery.Percentage, 0, 100),
            IsPluggedIn = battery.IsPluggedIn,
            BatteryWatts = battery.ChargeRateWatts,
            IsPowerSave = battery.IsPowerSave,
            IsCritical = battery.IsCritical,
            PowerMode = powerMode,
            FollowsMonitoringPause = _recordingPaused
        };

        BatteryUsageSample? last = _state.Samples.LastOrDefault();
        if (last is not null && now - last.Timestamp < SampleSpacing)
        {
            sample.Timestamp = last.Timestamp;
            sample.FollowsMonitoringPause |= last.FollowsMonitoringPause;
            _state.Samples[^1] = sample;
        }
        else
        {
            _state.Samples.Add(sample);
        }

        _recordingPaused = false;
        DateTimeOffset cutoff = now.AddDays(-RetentionDays);
        _state.Samples.RemoveAll(s => s.Timestamp < cutoff);
    }

    private BatteryUsageSnapshot BuildSnapshot(DateTime selectedDate, DateTimeOffset now)
    {
        IReadOnlyList<BatteryUsageBucket> buckets = BuildBuckets(selectedDate, now);
        TimeSpan age = _state.SessionStart == default ? TimeSpan.Zero : now - _state.SessionStart;
        return new BatteryUsageSnapshot
        {
            Title = "Battery usage (24h)",
            Date = selectedDate,
            SessionText = FormatDuration(age),
            ActiveText = FormatDuration(TimeSpan.FromSeconds(_state.ActiveSeconds)),
            IdleText = FormatDuration(TimeSpan.FromSeconds(_state.IdleSeconds)),
            EstimatedDrainText = FormatMilliWattHours(EstimateDrainMilliWattHours()),
            SleepDrainText = BuildSleepDrainText(buckets),
            ChargeBehaviorText = BuildChargeBehaviorText(buckets),
            SinceFullChargeText = BuildSinceFullChargeText(selectedDate, now),
            Buckets = buckets,
            Days = [.. _days, SumDay(LocalDate(now))]
        };
    }

    private IReadOnlyList<BatteryUsageBucket> BuildBuckets(DateTime selectedDate, DateTimeOffset now)
    {
        DateTime day = DateTime.SpecifyKind(selectedDate.Date, DateTimeKind.Unspecified);
        DateTimeOffset dayStart = new(day, TimeZoneInfo.Local.GetUtcOffset(day));
        DateTimeOffset dayEnd = dayStart.AddDays(1);

        BatteryUsageSample[] allSamples = _state.Samples.ToArray();
        BatteryUsageSample[] samples = allSamples
            .Where(s => s.Timestamp >= dayStart && s.Timestamp < dayEnd)
            .ToArray();

        var buckets = new List<BatteryUsageBucket>(BucketCount);
        int sampleIndex = 0;
        for (int i = 0; i < BucketCount; i++)
        {
            DateTimeOffset bucketStart = dayStart + TimeSpan.FromTicks(BucketSize.Ticks * i);
            DateTimeOffset bucketEnd = bucketStart + BucketSize;

            while (sampleIndex < samples.Length && samples[sampleIndex].Timestamp < bucketStart)
            {
                sampleIndex++;
            }

            int bucketStartIndex = sampleIndex;
            while (sampleIndex < samples.Length && samples[sampleIndex].Timestamp < bucketEnd)
            {
                sampleIndex++;
            }

            int bucketEndIndex = sampleIndex;
            int bucketSampleCount = bucketEndIndex - bucketStartIndex;
            BatteryUsageSample? representative = bucketSampleCount > 0 ? samples[bucketEndIndex - 1] : null;
            bool hasData = representative is not null;
            bool isFuture = bucketStart > now;
            BatteryUsageBucketKind kind = BatteryUsageBucketKind.Observed;
            int percent = hasData ? representative!.BatteryPercent : 0;
            if (!hasData && !isFuture)
            {
                (kind, percent) = InferGapBucket(allSamples, bucketStart, bucketEnd);
            }

            int pluggedInCount = 0;
            int wattsCount = 0;
            double wattsSum = 0;
            bool positiveWatts = false;
            bool powerSave = false;
            bool critical = false;
            var powerModeCounts = new Dictionary<WindowsPowerMode, int>();
            for (int sampleOffset = bucketStartIndex; sampleOffset < bucketEndIndex; sampleOffset++)
            {
                BatteryUsageSample sample = samples[sampleOffset];
                if (sample.IsPluggedIn)
                {
                    pluggedInCount++;
                }

                if (sample.BatteryWatts is { } watts)
                {
                    wattsCount++;
                    wattsSum += watts;
                    positiveWatts |= watts > 0.5;
                }

                powerSave |= sample.IsPowerSave;
                critical |= sample.IsCritical || sample.BatteryPercent <= 10;
                if (sample.PowerMode.HasValue)
                {
                    powerModeCounts[sample.PowerMode.Value] = powerModeCounts.GetValueOrDefault(sample.PowerMode.Value) + 1;
                }
            }

            bool pluggedIn = hasData && pluggedInCount >= Math.Max(1, bucketSampleCount / 2);
            bool percentRising = bucketSampleCount >= 2
                ? samples[bucketEndIndex - 1].BatteryPercent > samples[bucketStartIndex].BatteryPercent
                : representative is not null && FindPreviousSample(allSamples, bucketStart) is { } previousSample
                    && representative.BatteryPercent > previousSample.BatteryPercent;
            double averageWatts = wattsCount > 0 ? wattsSum / wattsCount : representative?.BatteryWatts ?? 0;
            if (!hasData)
            {
                averageWatts = EstimateGapAverageWatts(allSamples, bucketStart, bucketEnd, _state.LastFullChargeCapacityMilliWattHours);
            }
            bool charging = kind == BatteryUsageBucketKind.InferredCharge || (pluggedIn && (positiveWatts || percentRising));
            if (hasData && pluggedIn && !charging)
            {
                kind = BatteryUsageBucketKind.ChargeHold;
            }

            WindowsPowerMode? powerMode = hasData
                ? powerModeCounts.OrderByDescending(pair => pair.Value).Select(pair => (WindowsPowerMode?)pair.Key).FirstOrDefault()
                    ?? representative!.PowerMode
                : null;

            buckets.Add(new BatteryUsageBucket
            {
                Start = bucketStart,
                End = bucketEnd,
                Label = BuildBucketLabel(i, bucketStart),
                BatteryPercent = percent,
                AverageWatts = averageWatts,
                IsPluggedIn = pluggedIn || kind is BatteryUsageBucketKind.InferredCharge or BatteryUsageBucketKind.ChargeHold,
                IsCharging = charging,
                IsPowerSave = powerSave,
                IsCritical = critical,
                IsCurrent = now >= bucketStart && now < bucketEnd,
                HasData = hasData,
                Kind = kind,
                PowerMode = powerMode
            });
        }

        return buckets;
    }

    private static (BatteryUsageBucketKind Kind, int Percent) InferGapBucket(IReadOnlyList<BatteryUsageSample> samples, DateTimeOffset bucketStart, DateTimeOffset bucketEnd)
    {
        BatteryUsageSample? before = FindPreviousSample(samples, bucketStart);
        BatteryUsageSample? after = FindNextSample(samples, bucketEnd);
        int fallbackPercent = before?.BatteryPercent ?? after?.BatteryPercent ?? 0;
        if (before is null || after is null || after.Timestamp <= before.Timestamp)
        {
            return (BatteryUsageBucketKind.NoData, fallbackPercent);
        }

        int percent = InterpolateBatteryPercent(before, after, bucketStart + BucketSize / 2);
        if (after.FollowsMonitoringPause)
        {
            return (BatteryUsageBucketKind.Missing, percent);
        }

        double delta = after.BatteryPercent - before.BatteryPercent;
        if (delta >= ChargeInferenceMinimumPercent)
        {
            return (BatteryUsageBucketKind.InferredCharge, percent);
        }

        double drain = Math.Max(0, -delta);
        if (before.IsPluggedIn && after.IsPluggedIn && drain <= SleepDrainMaximumPercent)
        {
            return (BatteryUsageBucketKind.ChargeHold, percent);
        }

        double hours = Math.Max((after.Timestamp - before.Timestamp).TotalHours, BucketSize.TotalHours);
        double sleepDrainLimit = Math.Max(SleepDrainMaximumPercent, hours * SleepDrainMaximumPercentPerHour);
        return drain <= sleepDrainLimit
            ? (BatteryUsageBucketKind.Sleep, percent)
            : (BatteryUsageBucketKind.Missing, percent);
    }

    private static double EstimateGapAverageWatts(IReadOnlyList<BatteryUsageSample> samples, DateTimeOffset bucketStart, DateTimeOffset bucketEnd, double? fullChargeCapacityMilliWattHours)
    {
        if (fullChargeCapacityMilliWattHours is not > 0)
        {
            return 0;
        }

        BatteryUsageSample? before = FindPreviousSample(samples, bucketStart);
        BatteryUsageSample? after = FindNextSample(samples, bucketEnd);
        if (before is null || after is null || after.Timestamp <= before.Timestamp)
        {
            return 0;
        }

        double hours = (after.Timestamp - before.Timestamp).TotalHours;
        if (hours <= 0)
        {
            return 0;
        }

        double deltaPercent = after.BatteryPercent - before.BatteryPercent;
        double wattHours = fullChargeCapacityMilliWattHours.Value / 1000d * deltaPercent / 100d;
        return wattHours / hours;
    }

    private static int InterpolateBatteryPercent(BatteryUsageSample before, BatteryUsageSample after, DateTimeOffset timestamp)
    {
        double totalTicks = (after.Timestamp - before.Timestamp).Ticks;
        if (totalTicks <= 0)
        {
            return Math.Clamp(before.BatteryPercent, 0, 100);
        }

        double progress = Math.Clamp((timestamp - before.Timestamp).Ticks / totalTicks, 0, 1);
        double percent = before.BatteryPercent + (after.BatteryPercent - before.BatteryPercent) * progress;
        return Math.Clamp((int)Math.Round(percent), 0, 100);
    }

    private static BatteryUsageSample? FindPreviousSample(IReadOnlyList<BatteryUsageSample> samples, DateTimeOffset timestamp)
    {
        int low = 0;
        int high = samples.Count - 1;
        int result = -1;
        while (low <= high)
        {
            int mid = low + (high - low) / 2;
            if (samples[mid].Timestamp < timestamp)
            {
                result = mid;
                low = mid + 1;
            }
            else
            {
                high = mid - 1;
            }
        }

        return result >= 0 ? samples[result] : null;
    }

    private static BatteryUsageSample? FindNextSample(IReadOnlyList<BatteryUsageSample> samples, DateTimeOffset timestamp)
    {
        int low = 0;
        int high = samples.Count - 1;
        int result = -1;
        while (low <= high)
        {
            int mid = low + (high - low) / 2;
            if (samples[mid].Timestamp >= timestamp)
            {
                result = mid;
                high = mid - 1;
            }
            else
            {
                low = mid + 1;
            }
        }

        return result >= 0 ? samples[result] : null;
    }

    private void SaveIfNeeded(DateTimeOffset now, bool force)
    {
        if (!force && now - _lastSave < SaveInterval)
        {
            return;
        }

        try
        {
            // The last sample is still being updated until its minute is over.
            BatteryUsageSample[] added = _state.Samples
                .SkipLast(force ? 0 : 1)
                .Where(sample => sample.Timestamp > _lastSavedSample)
                .ToArray();
            _samplesFile.Append(added, _state.Samples);
            if (added.Length > 0)
            {
                _lastSavedSample = added[^1].Timestamp;
            }

            SettingsService.WriteAllTextAtomic(_historyPath, JsonSerializer.Serialize(new BatteryUsageState
            {
                SessionStart = _state.SessionStart,
                ActiveSeconds = _state.ActiveSeconds,
                IdleSeconds = _state.IdleSeconds,
                LastFullChargeCapacityMilliWattHours = _state.LastFullChargeCapacityMilliWattHours
            }, JsonOptions));
            _lastSave = now;
        }
        catch (Exception ex)
        {
            LogService.FeatureError(LogFeature.BatteryUsage, ex, "Failed to save battery usage history.");
        }
    }

    private static string BuildBucketLabel(int bucketIndex, DateTimeOffset bucketStart)
    {
        if (bucketIndex == BucketCount - 1)
        {
            return "24";
        }

        return bucketStart.Hour % 2 == 0 && bucketStart.Minute == 0 ? bucketStart.ToString("HH") : string.Empty;
    }

    private static string FormatDuration(TimeSpan duration)
    {
        if (duration.TotalHours >= 1)
        {
            return $"{(int)duration.TotalHours}h {duration.Minutes}m";
        }

        return $"{Math.Max(0, (int)Math.Round(duration.TotalMinutes))}m";
    }

    private static string BuildSleepDrainText(IReadOnlyList<BatteryUsageBucket> buckets)
    {
        TimeSpan duration = TimeSpan.Zero;
        double drain = 0;
        foreach ((int start, int end) in BucketRanges(buckets, b => b.Kind == BatteryUsageBucketKind.Sleep))
        {
            BatteryUsageBucket first = buckets[start];
            BatteryUsageBucket last = buckets[end - 1];
            duration += SumDuration(buckets, start, end);
            drain += Math.Max(0, first.BatteryPercent - last.BatteryPercent);
        }

        if (duration < TimeSpan.FromMinutes(1))
        {
            return "Sleep: none";
        }

        double rate = duration.TotalHours > 0 ? drain / duration.TotalHours : 0;
        return $"Sleep: {FormatDuration(duration)} · -{drain:N0}% · {rate:N1}%/h";
    }

    private static string BuildChargeBehaviorText(IReadOnlyList<BatteryUsageBucket> buckets)
    {
        TimeSpan onBattery = SumDuration(buckets, b => b.HasData && !b.IsPluggedIn);
        TimeSpan charging = SumDuration(buckets, b => b.IsCharging);
        TimeSpan hold = SumDuration(buckets, b => b.Kind == BatteryUsageBucketKind.ChargeHold);
        TimeSpan sleep = SumDuration(buckets, b => b.Kind == BatteryUsageBucketKind.Sleep);
        TimeSpan missing = SumDuration(buckets, b => b.Kind is BatteryUsageBucketKind.Missing or BatteryUsageBucketKind.NoData);

        var parts = new List<string>();
        AddDurationPart(parts, "Battery", onBattery);
        AddDurationPart(parts, "Charge", charging);
        AddDurationPart(parts, "Hold", hold);
        AddDurationPart(parts, "Sleep", sleep);
        AddDurationPart(parts, "Missing", missing);
        return parts.Count > 0 ? string.Join(" · ", parts) : "Usage: collecting";
    }

    private static void AddDurationPart(List<string> parts, string label, TimeSpan duration)
    {
        if (duration >= TimeSpan.FromMinutes(1))
        {
            parts.Add($"{label} {FormatDuration(duration)}");
        }
    }

    private string BuildSinceFullChargeText(DateTime selectedDate, DateTimeOffset now)
    {
        DateTime day = DateTime.SpecifyKind(selectedDate.Date, DateTimeKind.Unspecified);
        DateTimeOffset dayStart = new(day, TimeZoneInfo.Local.GetUtcOffset(day));
        DateTimeOffset effectiveEnd = selectedDate.Date == DateTime.Today
            ? now
            : dayStart.AddDays(1);

        BatteryUsageSample[] samples = _state.Samples
            .Where(sample => sample.Timestamp <= effectiveEnd)
            .OrderBy(sample => sample.Timestamp)
            .ToArray();
        int fullChargeIndex = Array.FindLastIndex(
            samples,
            sample => sample.BatteryPercent >= FullChargePercentThreshold && sample.IsPluggedIn);
        if (fullChargeIndex < 0)
        {
            fullChargeIndex = Array.FindLastIndex(
                samples,
                sample => sample.BatteryPercent >= FullChargePercentThreshold);
        }

        if (fullChargeIndex < 0)
        {
            return "Since full: not available";
        }

        DateTimeOffset fullChargeTime = samples[fullChargeIndex].Timestamp;
        TimeSpan onBattery = SumOnBatteryDuration(samples, fullChargeIndex, effectiveEnd);
        string suffix = fullChargeTime.Date == effectiveEnd.Date
            ? fullChargeTime.ToString("HH:mm")
            : fullChargeTime.ToString("MMM d HH:mm");
        return $"Since full: {FormatDuration(onBattery)} on battery (from {suffix})";
    }

    private static TimeSpan SumOnBatteryDuration(IReadOnlyList<BatteryUsageSample> samples, int startIndex, DateTimeOffset effectiveEnd)
    {
        long ticks = 0;
        for (int i = startIndex + 1; i < samples.Count; i++)
        {
            DateTimeOffset intervalStart = samples[i - 1].Timestamp;
            DateTimeOffset intervalEnd = samples[i].Timestamp;
            if (intervalEnd <= intervalStart)
            {
                continue;
            }

            if (!samples[i - 1].IsPluggedIn)
            {
                ticks += Math.Min(intervalEnd.Ticks, effectiveEnd.Ticks) - intervalStart.Ticks;
            }
        }

        BatteryUsageSample? last = samples.Count > startIndex ? samples[^1] : null;
        if (last is not null && !last.IsPluggedIn && effectiveEnd > last.Timestamp && effectiveEnd.Date == DateTime.Today)
        {
            ticks += effectiveEnd.Ticks - last.Timestamp.Ticks;
        }

        return TimeSpan.FromTicks(Math.Max(0, ticks));
    }

    private static TimeSpan SumDuration(IReadOnlyList<BatteryUsageBucket> buckets, Func<BatteryUsageBucket, bool> predicate)
    {
        long ticks = buckets
            .Where(predicate)
            .Sum(bucket => Math.Max(0, (bucket.End - bucket.Start).Ticks));
        return TimeSpan.FromTicks(ticks);
    }

    private static TimeSpan SumDuration(IReadOnlyList<BatteryUsageBucket> buckets, int start, int end)
    {
        long ticks = 0;
        for (int i = start; i < end; i++)
        {
            ticks += Math.Max(0, (buckets[i].End - buckets[i].Start).Ticks);
        }

        return TimeSpan.FromTicks(ticks);
    }

    private static IEnumerable<(int Start, int End)> BucketRanges(IReadOnlyList<BatteryUsageBucket> buckets, Func<BatteryUsageBucket, bool> predicate)
    {
        bool inRange = false;
        int start = 0;
        for (int i = 0; i <= buckets.Count; i++)
        {
            bool active = i < buckets.Count && predicate(buckets[i]);
            if (active && !inRange)
            {
                start = i;
                inRange = true;
            }
            else if (!active && inRange)
            {
                inRange = false;
                yield return (start, i);
            }
        }
    }

    private double EstimateDrainMilliWattHours()
    {
        DateTimeOffset cutoff = DateTimeOffset.Now.AddDays(-1);
        BatteryUsageSample[] samples = _state.Samples
            .Where(s => s.Timestamp >= cutoff)
            .OrderBy(s => s.Timestamp)
            .ToArray();
        if (samples.Length < 2)
        {
            return 0;
        }

        double total = 0;
        for (int i = 1; i < samples.Length; i++)
        {
            if (samples[i - 1].BatteryWatts is not { } previousWatts || samples[i].BatteryWatts is not { } currentWatts)
            {
                continue;
            }

            double averageWatts = (previousWatts + currentWatts) / 2d;
            if (averageWatts >= -0.05)
            {
                continue;
            }

            double hours = Math.Clamp((samples[i].Timestamp - samples[i - 1].Timestamp).TotalHours, 0, 5d / 60d);
            total += Math.Abs(averageWatts) * hours * 1000d;
        }

        return total;
    }

    private static string FormatMilliWattHours(double value)
    {
        if (value >= 1000)
        {
            return $"{value / 1000d:N1} Wh";
        }

        return $"{value:N1} mWh";
    }

    private static TimeSpan GetIdleTime()
    {
        var info = new LastInputInfo { CbSize = (uint)Marshal.SizeOf<LastInputInfo>() };
        if (!GetLastInputInfo(ref info))
        {
            return TimeSpan.Zero;
        }

        uint tickCount = GetTickCount();
        uint idleMilliseconds = tickCount - info.DwTime;
        return TimeSpan.FromMilliseconds(idleMilliseconds);
    }

    [DllImport("user32.dll")]
    private static extern bool GetLastInputInfo(ref LastInputInfo plii);

    [DllImport("kernel32.dll")]
    private static extern uint GetTickCount();

    [StructLayout(LayoutKind.Sequential)]
    private struct LastInputInfo
    {
        public uint CbSize;
        public uint DwTime;
    }

    private sealed class BatteryUsageState
    {
        public DateTimeOffset SessionStart { get; set; }
        public double ActiveSeconds { get; set; }
        public double IdleSeconds { get; set; }
        public double? LastFullChargeCapacityMilliWattHours { get; set; }
        public List<BatteryUsageSample> Samples { get; set; } = [];
    }

    private sealed class BatteryUsageSample
    {
        public DateTimeOffset Timestamp { get; set; }
        public int BatteryPercent { get; set; }
        public bool IsPluggedIn { get; set; }
        public double? BatteryWatts { get; set; }
        public bool IsPowerSave { get; set; }
        public bool IsCritical { get; set; }
        public WindowsPowerMode? PowerMode { get; set; }
        public bool FollowsMonitoringPause { get; set; }
    }
}

using System.IO;
using System.Text.Json;
using PowerTray.Models;

namespace PowerTray.Services;

// Battery used on one day, sleep included, going by the battery percentage. Minutes are only the ones awake.
public sealed record BatteryDay(DateOnly Date, double WattHours, double Percent, double Minutes);

public sealed class BatteryUsageService
{
    public const int RetentionDays = 7;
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
    private bool _recordingPaused;
    private readonly object _sync = new();

    public BatteryUsageService(string? dataFolder = null)
    {
        dataFolder ??= LogService.AppDataRoot;
        _historyPath = Path.Combine(dataFolder, "battery-usage-history.json");
        _samplesFile = new JsonLinesFile<BatteryUsageSample>(Path.Combine(dataFolder, "battery-usage-samples.jsonl"), JsonOptions);
        _daysFile = new JsonLinesFile<BatteryDay>(Path.Combine(dataFolder, "battery-days.jsonl"), JsonOptions);
    }

    public void Record(BatteryStatus battery, WindowsPowerMode? powerMode)
    {
        lock (_sync)
        {
            EnsureLoaded();
            DateTimeOffset now = DateTimeOffset.Now;
            FinishDays(now);
            AddOrUpdateSample(now, battery, powerMode);
            SaveIfNeeded(now, force: false);
        }
    }

    public BatteryUsageSnapshot GetSnapshot(DateTime firstDay, int days = 1)
    {
        lock (_sync)
        {
            EnsureLoaded();
            DateTimeOffset now = DateTimeOffset.Now;
            return new BatteryUsageSnapshot
            {
                SinceFullChargeText = BuildSinceFullChargeText(now),
                Buckets = Enumerable.Range(0, days).SelectMany(day => BuildBuckets(firstDay.Date.AddDays(day), now)).ToArray(),
                Days = [.. _days, SumDay(LocalDate(now))],
                FullWattHours = _state.LastFullChargeCapacityMilliWattHours / 1000
            };
        }
    }

    public IReadOnlyList<ChargeSession> GetCharges(DateTimeOffset from, DateTimeOffset to)
    {
        ChargeReading[] readings;
        lock (_sync)
        {
            EnsureLoaded();
            readings = _state.Samples.Select(sample => new ChargeReading(sample.Timestamp, sample.BatteryPercent, sample.IsPluggedIn, sample.BatteryWatts)).ToArray();
        }

        return ChargeLog.Find(readings).Where(charge => charge.To > from && charge.From < to).ToArray();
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

    // After the clock of the PC was set: what is in the files may belong to the present again, and what was recorded with the wrong time does not.
    public void Reload()
    {
        lock (_sync)
        {
            Flush();
            _loaded = false;
            _daysFinishedOn = default;
            _days.Clear();
            _state = new BatteryUsageState();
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
            DateTimeOffset now = DateTimeOffset.Now;
            // Days and samples from the future were recorded while the clock was wrong. They would hide everything until then.
            _days.AddRange(_daysFile.Load().Where(day => day.Date < LocalDate(now))
                .GroupBy(day => day.Date).Select(same => same.Last()).OrderBy(day => day.Date)); // Twice when a wrong clock ended the day too early.
            if (File.Exists(_historyPath))
            {
                _state = JsonSerializer.Deserialize<BatteryUsageState>(File.ReadAllText(_historyPath), JsonOptions) ?? new BatteryUsageState();
            }

            bool fromOldFile = !_samplesFile.Exists;
            _state.Samples = (fromOldFile ? _state.Samples : _samplesFile.Load())
                .Where(sample => sample.Timestamp <= now)
                .OrderBy(sample => sample.Timestamp)
                .ToList();
            _lastSavedSample = _state.Samples.Count > 0 ? _state.Samples[^1].Timestamp : DateTimeOffset.MinValue;
            FinishDays(now); // Before the samples of the last days before a long break go.
            RemoveOldSamples(now);
            if (fromOldFile)
            {
                // Before the next save drops them from the old file.
                _samplesFile.Rewrite(_state.Samples);
            }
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
        // Without a day before it, part of the oldest day may be gone already.
        DateOnly next = _days.Count > 0 ? _days[^1].Date.AddDays(1) : LocalDate(now.AddDays(-RetentionDays)).AddDays(1);
        BatteryDay[] finished = _state.Samples
            .Select(sample => LocalDate(sample.Timestamp))
            .Distinct()
            .Where(date => date >= next && date < today)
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
        RemoveOldSamples(now);
    }

    private void RemoveOldSamples(DateTimeOffset now) => _state.Samples.RemoveAll(sample => sample.Timestamp < now.AddDays(-RetentionDays));

    private IReadOnlyList<BatteryUsageBucket> BuildBuckets(DateTime selectedDate, DateTimeOffset now)
    {
        DateTime day = DateTime.SpecifyKind(selectedDate.Date, DateTimeKind.Unspecified);
        // The day the clock changes has 23 or 25 hours.
        DateTimeOffset dayStart = new(day), dayEnd = new(day.AddDays(1));
        int count = (int)Math.Round((dayEnd - dayStart) / BucketSize);

        BatteryUsageSample[] allSamples = _state.Samples.ToArray();
        BatteryUsageSample[] samples = allSamples
            .Where(s => s.Timestamp >= dayStart && s.Timestamp < dayEnd)
            .ToArray();

        var buckets = new List<BatteryUsageBucket>(count);
        int sampleIndex = 0;
        for (int i = 0; i < count; i++)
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
                End = bucketStart < now && now < bucketEnd ? now : bucketEnd,
                BatteryPercent = percent,
                AverageWatts = averageWatts,
                IsPluggedIn = pluggedIn || kind is BatteryUsageBucketKind.InferredCharge or BatteryUsageBucketKind.ChargeHold,
                IsCharging = charging,
                IsPowerSave = powerSave,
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
                LastFullChargeCapacityMilliWattHours = _state.LastFullChargeCapacityMilliWattHours
            }, JsonOptions));
            _lastSave = now;
        }
        catch (Exception ex)
        {
            LogService.FeatureError(LogFeature.BatteryUsage, ex, "Failed to save battery usage history.");
        }
    }

    private static string FormatDuration(TimeSpan duration)
    {
        if (duration.TotalHours >= 1)
        {
            return $"{(int)duration.TotalHours}h {duration.Minutes}m";
        }

        return $"{Math.Max(0, (int)Math.Round(duration.TotalMinutes))}m";
    }

    private string BuildSinceFullChargeText(DateTimeOffset now)
    {
        BatteryUsageSample[] samples = _state.Samples.OrderBy(sample => sample.Timestamp).ToArray();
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
            return string.Empty;
        }

        DateTimeOffset fullChargeTime = samples[fullChargeIndex].Timestamp;
        TimeSpan onBattery = SumOnBatteryDuration(samples, fullChargeIndex, now);
        string suffix = fullChargeTime.LocalDateTime.Date == now.LocalDateTime.Date
            ? fullChargeTime.LocalDateTime.ToString("HH:mm")
            : fullChargeTime.LocalDateTime.ToString("MMM d HH:mm");
        return $"{FormatDuration(onBattery)} on battery, from {suffix}";
    }

    private static TimeSpan SumOnBatteryDuration(IReadOnlyList<BatteryUsageSample> samples, int startIndex, DateTimeOffset now)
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
                ticks += ((intervalEnd < now ? intervalEnd : now) - intervalStart).Ticks;
            }
        }

        BatteryUsageSample? last = samples.Count > startIndex ? samples[^1] : null;
        if (last is not null && !last.IsPluggedIn && now > last.Timestamp)
        {
            ticks += (now - last.Timestamp).Ticks;
        }

        return TimeSpan.FromTicks(Math.Max(0, ticks));
    }

    private sealed class BatteryUsageState
    {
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

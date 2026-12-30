using System.IO;
using System.Text.Json;
using PowerTray.Models;

namespace PowerTray.Services;

// What ran between two samples, or during one minute or hour. App CPU and GPU use are stored as percent x seconds, so slices can be added up.
public sealed record UsageSlice(
    DateTimeOffset Start,
    double Seconds,
    bool OnBattery,
    double CpuPercent,
    double? GpuPercent,
    double DrainWattHours,
    Dictionary<string, double> AppCpuSeconds,
    Dictionary<string, double>? AppGpuSeconds = null,
    double? Brightness = null,
    bool Away = false, // The screen was off or Windows was locked.
    bool WattsEstimated = false, // Good for totals, too smooth to learn from or to compare.
    double? DiskSpeed = null, // In megabytes per second, both directions together.
    double? NetworkSpeed = null,
    Dictionary<string, double>? AppDiskMegabytes = null, // Read and written.
    Dictionary<string, string>? Starters = null, // Scripts with the terminal or editor they were started in.
    double? Temperature = null, // Of the CPU.
    double SlowedSeconds = 0, // How long the CPU slowed itself down because of the heat.
    double? MemoryPercent = null,
    Dictionary<string, double>? AppMemory = null); // Megabytes x seconds, only of apps with LeastMemory or more.

public sealed class AppUsageHistoryService
{
    public const string OtherName = "Other / short-lived";
    public const string ScreenName = "Screen";
    public const string OtherHardwareName = "Other hardware";
    private const int MaxRows = 15;
    private const double SmallestRowShare = 0.005;
    private const double ActivePercent = 1;
    private const double SmallestShownPercent = 0.05;
    private const double SmallestMegabytes = 0.1;
    // Less is not worth the room in the files.
    public const double LeastMemory = 100;
    private const int GrowthParts = 4;
    private const double GrowthStep = 1.02;
    private static readonly TimeSpan ShortestGrowth = TimeSpan.FromMinutes(30);
    private static readonly TimeSpan SaveInterval = TimeSpan.FromMinutes(5);

    public static readonly TimeSpan RecentPeriod = TimeSpan.FromMinutes(10);
    public static readonly TimeSpan MinutesPeriod = TimeSpan.FromHours(24);
    // Two weeks, to compare this week with the one before.
    private static readonly TimeSpan HoursPeriod = TimeSpan.FromDays(14);

    private readonly JsonLinesFile<UsageSlice> _minutesFile;
    private readonly JsonLinesFile<UsageSlice> _hoursFile;
    private readonly AppRunLog _runs;
    private readonly string _modelPath;
    private readonly object _sync = new();
    private readonly List<UsageSlice> _recent = [];
    private readonly List<UsageSlice> _unsaved = [];
    private readonly List<UsageSlice> _unsavedHours = [];
    private readonly List<UsageSlice> _hours = [];
    private List<UsageSlice>? _minutes;
    private UsageSlice? _currentMinute;
    private DateTimeOffset _lastSave = DateTimeOffset.Now;
    private DrainModel _drainModel = DrainModel.Empty;
    private bool _isModelUnsaved;

    public AppUsageHistoryService(string? folder = null)
    {
        folder ??= LogService.AppDataRoot;
        _minutesFile = new JsonLinesFile<UsageSlice>(Path.Combine(folder, "app-usage-history.jsonl"));
        _hoursFile = new JsonLinesFile<UsageSlice>(Path.Combine(folder, "app-usage-hours.jsonl"));
        _runs = new AppRunLog(Path.Combine(folder, "app-runs.jsonl"));
        _modelPath = Path.Combine(folder, "drain-model.json");
    }

    // With isGrouped also those of the scripts started in it.
    public IReadOnlyList<AppRun> GetRuns(string app, bool isGrouped = false)
    {
        lock (_sync)
        {
            EnsureLoaded();
            return _runs.Of(app, isGrouped);
        }
    }

    public void Teach(DrainModel model)
    {
        lock (_sync)
        {
            EnsureLoaded();
            _drainModel = model;
            _isModelUnsaved = true;
            Save(DateTimeOffset.Now);
        }
    }

    public DrainModel DrainModel
    {
        get
        {
            lock (_sync)
            {
                EnsureLoaded();
                return _drainModel;
            }
        }
    }

    public void Record(UsageSlice slice)
    {
        lock (_sync)
        {
            EnsureLoaded();
            DateTimeOffset end = slice.Start.AddSeconds(slice.Seconds);
            _recent.Add(slice);
            _recent.RemoveAll(old => old.Start < end - RecentPeriod - TimeSpan.FromMinutes(1) || old.Start > end);

            // A minute is split where the charger is plugged in or out or the user comes or goes, so "on battery" and "while away" stay exact.
            if (_currentMinute is { } minute && (Minute(minute.Start) != Minute(slice.Start) || minute.OnBattery != slice.OnBattery || minute.Away != slice.Away))
            {
                CloseMinute();
            }

            _currentMinute = _currentMinute is null ? slice : Merge(_currentMinute, slice);
            if (end - _lastSave >= SaveInterval || end < _lastSave)
            {
                Save(end);
            }
        }
    }

    private static long Minute(DateTimeOffset time) => time.ToUnixTimeSeconds() / 60;
    private static long Hour(DateTimeOffset time) => time.ToUnixTimeSeconds() / 3600;

    // Every sample for the last 10 minutes, one slice per minute for a day, one per hour beyond that.
    public IReadOnlyList<UsageSlice> GetSlices(DateTimeOffset start)
    {
        lock (_sync)
        {
            EnsureLoaded();
            TimeSpan age = DateTimeOffset.Now - start;
            IEnumerable<UsageSlice> minutes = _currentMinute is null ? _minutes! : _minutes!.Append(_currentMinute);
            long lastHour = _hours.Count == 0 ? 0 : Hour(_hours[^1].Start);
            IEnumerable<UsageSlice> slices =
                age <= RecentPeriod + TimeSpan.FromSeconds(30) ? _recent
                : age <= MinutesPeriod ? minutes
                : _hours.Concat(minutes.Where(minute => Hour(minute.Start) > lastHour));
            return slices.Where(slice => slice.Start.AddSeconds(slice.Seconds) > start).ToArray();
        }
    }

    public void Flush()
    {
        lock (_sync)
        {
            if (_minutes is not null)
            {
                CloseMinute();
                Save(DateTimeOffset.Now);
            }
        }
    }

    // One list for one time range: by CPU, or by battery energy with only the time on battery counted. Rows always add up to 100%.
    public static AppUsageReport BuildReport(IEnumerable<UsageSlice> slices, DateTimeOffset start, DateTimeOffset end, bool batteryOnly, DrainModel model, bool allApps = false)
    {
        double seconds = 0, batterySeconds = 0, cpuSeconds = 0, drain = 0, cpuDrain = 0, screenDrain = 0, gpuDrain = 0, brightnessSeconds = 0, brightness = 0;
        var apps = new Dictionary<string, AppTotal>(StringComparer.OrdinalIgnoreCase);
        foreach (UsageSlice slice in slices)
        {
            double overlap = OverlapSeconds(slice, start, end);
            if (overlap <= 0)
            {
                continue;
            }

            batterySeconds += slice.OnBattery ? overlap : 0;
            if (batteryOnly && !slice.OnBattery)
            {
                continue;
            }

            double part = overlap / slice.Seconds;
            double sliceCpuSeconds = slice.AppCpuSeconds.Values.Sum();
            seconds += overlap;
            cpuSeconds += sliceCpuSeconds * part;
            drain += slice.DrainWattHours * part;
            // Without any CPU use there is no app to give the CPU part to.
            (double cpuShare, double screenShare, double gpuShare) = model.Shares(slice.CpuPercent, slice.Brightness, slice.GpuPercent, slice.DrainWattHours * 3600 / slice.Seconds);
            double sliceCpuDrain = sliceCpuSeconds > 0 ? slice.DrainWattHours * part * cpuShare : 0;
            cpuDrain += sliceCpuDrain;
            screenDrain += slice.DrainWattHours * part * screenShare;
            double sliceGpuSeconds = gpuShare > 0 ? slice.AppGpuSeconds?.Values.Sum() ?? 0 : 0;
            double sliceGpuDrain = sliceGpuSeconds > 0 ? slice.DrainWattHours * part * gpuShare : 0;
            gpuDrain += sliceGpuDrain;
            brightnessSeconds += slice.Brightness is null ? 0 : overlap;
            brightness += (slice.Brightness ?? 0) * overlap;
            foreach ((string name, double appSeconds) in slice.AppCpuSeconds)
            {
                double percent = appSeconds / slice.Seconds;
                AppTotal total = apps.GetValueOrDefault(name);
                apps[name] = new AppTotal(
                    total.Seconds + appSeconds * part,
                    Math.Max(total.MaxPercent, percent),
                    total.ActiveSeconds + (percent >= ActivePercent ? overlap : 0),
                    total.WattHours + (sliceCpuSeconds > 0 ? sliceCpuDrain * appSeconds / sliceCpuSeconds : 0));
            }

            foreach ((string name, double appSeconds) in sliceGpuDrain > 0 ? slice.AppGpuSeconds! : [])
            {
                AppTotal total = apps.GetValueOrDefault(name);
                apps[name] = total with { WattHours = total.WattHours + sliceGpuDrain * appSeconds / sliceGpuSeconds };
            }
        }

        double whole = batteryOnly ? drain : cpuSeconds;
        double Amount(AppTotal total) => batteryOnly ? total.WattHours : total.Seconds;
        KeyValuePair<string, AppTotal>[] ranked = apps
            .Where(app => app.Key != OtherName && Amount(app.Value) > 0)
            .OrderByDescending(app => Amount(app.Value))
            .ToArray();

        int shown = allApps ? ranked.Length : ranked.Take(MaxRows).Count(app => Amount(app.Value) >= whole * SmallestRowShare);
        var rows = ranked.Take(shown).Select(app => Row(app.Key, app.Value)).ToList();
        if (ranked.Length > shown)
        {
            // Busiest moments of different apps do not add up, so the rest shows no maximum.
            AppTotal rest = ranked.Skip(shown).Select(app => app.Value).Aggregate((a, b) => new AppTotal(a.Seconds + b.Seconds, 0, 0, a.WattHours + b.WattHours));
            rows.Add(Row($"{ranked.Length - shown} smaller apps", rest with { MaxPercent = 0, ActiveSeconds = 0 }, isApp: false));
        }

        if (apps.TryGetValue(OtherName, out AppTotal other) && Amount(other) > 0)
        {
            rows.Add(Row(OtherName, other, isApp: false));
        }

        if (batteryOnly && screenDrain > 0)
        {
            rows.Add(Row(ScreenName, new AppTotal(0, 0, 0, screenDrain), isApp: false) with { Note = $"Avg brightness {brightness / brightnessSeconds:N0}%" });
        }

        double otherDrain = drain - cpuDrain - screenDrain - gpuDrain;
        if (batteryOnly && otherDrain > 0)
        {
            string note = $"{(screenDrain > 0 ? "" : "Screen, ")}{(gpuDrain > 0 ? "" : "GPU, ")}Wi-Fi, idle";
            rows.Add(Row(OtherHardwareName, new AppTotal(0, 0, 0, otherDrain), isApp: false) with { Note = note });
        }

        double largest = rows.Select(row => row.SharePercent).DefaultIfEmpty(0).Max();
        return new AppUsageReport(
            rows.Select(row => row with { BarPercent = largest > 0 ? row.SharePercent / largest * 100 : 0 }).ToArray(),
            TimeSpan.FromSeconds(seconds),
            TimeSpan.FromSeconds(batterySeconds),
            drain,
            cpuDrain);

        AppUsageRow Row(string name, AppTotal total, bool isApp = true) => new(
            name,
            seconds > 0 ? total.Seconds / seconds : 0,
            total.MaxPercent,
            TimeSpan.FromSeconds(total.ActiveSeconds),
            total.WattHours,
            whole > 0 ? Amount(total) / whole * 100 : 0,
            0,
            isApp);
    }

    // The same time with every script counted for the terminal or editor it was started in, as in the process list.
    public static IReadOnlyList<UsageSlice> GroupScripts(IReadOnlyList<UsageSlice> slices)
    {
        return slices.Select(slice => slice.Starters is not { Count: > 0 } starters ? slice : slice with
        {
            AppCpuSeconds = Group(slice.AppCpuSeconds, starters)!,
            AppGpuSeconds = Group(slice.AppGpuSeconds, starters),
            AppDiskMegabytes = Group(slice.AppDiskMegabytes, starters),
            AppMemory = Group(slice.AppMemory, starters)
        }).ToArray();

        static Dictionary<string, double>? Group(Dictionary<string, double>? apps, Dictionary<string, string> starters) =>
            apps?.GroupBy(app => starters.GetValueOrDefault(app.Key, app.Key), StringComparer.OrdinalIgnoreCase).ToDictionary(app => app.Key, app => app.Sum(part => part.Value), StringComparer.OrdinalIgnoreCase);
    }

    public static Dictionary<string, double> SumDisk(IEnumerable<UsageSlice> slices, DateTimeOffset start, DateTimeOffset end, bool batteryOnly) => slices
        .Where(slice => slice.AppDiskMegabytes is not null && (!batteryOnly || slice.OnBattery))
        .Select(slice => (Apps: slice.AppDiskMegabytes!, Part: OverlapSeconds(slice, start, end) / slice.Seconds))
        .Where(slice => slice.Part > 0)
        .SelectMany(slice => slice.Apps.Select(app => (app.Key, Megabytes: app.Value * slice.Part)))
        .GroupBy(app => app.Key, StringComparer.OrdinalIgnoreCase)
        .ToDictionary(app => app.Key, app => app.Sum(part => part.Megabytes), StringComparer.OrdinalIgnoreCase);

    // The largest first, with what each one moved.
    public static IReadOnlyList<AppUsageRow> BuildTrafficRows(IReadOnlyDictionary<string, double> megabytes)
    {
        double whole = megabytes.Values.Sum(), largest = megabytes.Values.DefaultIfEmpty(0).Max();
        return megabytes
            .Where(app => app.Value >= SmallestMegabytes)
            .OrderByDescending(app => app.Value)
            .Take(MaxRows)
            .Select(app => new AppUsageRow(app.Key, 0, 0, TimeSpan.Zero, 0, app.Value / whole * 100, app.Value / largest * 100, true) { Note = $"{FormatMegabytes(app.Value)}, {app.Value / whole * 100:N0}%" })
            .ToArray();
    }

    public static string FormatMegabytes(double megabytes) => megabytes >= 1000 ? $"{megabytes / 1000:N1} GB" : megabytes >= 10 ? $"{megabytes:N0} MB" : $"{megabytes:N1} MB";

    // Apps by their part of all GPU use. There is no "other" row: Windows gives GPU use per process only.
    public static IReadOnlyList<AppUsageRow> BuildGpuRows(IEnumerable<UsageSlice> slices, DateTimeOffset start, DateTimeOffset end, bool batteryOnly)
    {
        double seconds = 0;
        var apps = new Dictionary<string, AppTotal>(StringComparer.OrdinalIgnoreCase);
        foreach (UsageSlice slice in slices.Where(slice => slice.AppGpuSeconds is not null && (!batteryOnly || slice.OnBattery)))
        {
            double overlap = OverlapSeconds(slice, start, end);
            if (overlap <= 0)
            {
                continue;
            }

            seconds += overlap;
            foreach ((string name, double appSeconds) in slice.AppGpuSeconds!)
            {
                double percent = appSeconds / slice.Seconds;
                AppTotal total = apps.GetValueOrDefault(name);
                apps[name] = new AppTotal(
                    total.Seconds + percent * overlap,
                    Math.Max(total.MaxPercent, percent),
                    total.ActiveSeconds + (percent >= ActivePercent ? overlap : 0),
                    0);
            }
        }

        double whole = apps.Values.Sum(app => app.Seconds);
        double largest = apps.Values.Select(app => app.Seconds).DefaultIfEmpty(0).Max();
        return apps
            .Where(app => app.Value.Seconds >= seconds * SmallestShownPercent)
            .OrderByDescending(app => app.Value.Seconds)
            .Take(MaxRows)
            .Select(app => new AppUsageRow(app.Key, app.Value.Seconds / seconds, app.Value.MaxPercent, TimeSpan.FromSeconds(app.Value.ActiveSeconds), 0, app.Value.Seconds / whole * 100, app.Value.Seconds / largest * 100, true))
            .ToArray();
    }

    // Apps by their average memory while they ran, and whether it only ever went up. A closed app counts as well.
    public static IReadOnlyList<AppUsageRow> BuildMemoryRows(IEnumerable<UsageSlice> slices, DateTimeOffset start, DateTimeOffset end, bool batteryOnly)
    {
        UsageSlice[] known = slices.Where(slice => slice.AppMemory is not null && (!batteryOnly || slice.OnBattery) && OverlapSeconds(slice, start, end) > 0).OrderBy(slice => slice.Start).ToArray();
        var rows = known
            .SelectMany(slice => slice.AppMemory!.Select(app => (app.Key, Slice: slice, Megabytes: app.Value / slice.Seconds)))
            .GroupBy(app => app.Key, app => (app.Slice, app.Megabytes), StringComparer.OrdinalIgnoreCase)
            .Select(app => (Name: app.Key, Average: Average(app), Highest: app.Max(part => part.Megabytes), Growth: GrowthOf([.. app])))
            .OrderByDescending(app => app.Average)
            .Take(MaxRows)
            .ToArray();
        return rows.Select(app => new AppUsageRow(app.Name, 0, 0, TimeSpan.Zero, 0, 0, app.Average / rows[0].Average * 100, true)
        {
            Note = $"{Format(app.Average)} on average, up to {Format(app.Highest)}{(app.Growth > 0 ? $"  |  keeps growing: +{Format(app.Growth)}" : "")}"
        }).ToArray();

        static string Format(double megabytes) => AppProcess.FormatMemory((long)(megabytes * DiskAndNetwork.Megabyte));

        static double Average(IEnumerable<(UsageSlice Slice, double Megabytes)> parts) => parts.Sum(part => part.Megabytes * part.Slice.Seconds) / parts.Sum(part => part.Slice.Seconds);

        // Its time in four parts, each clearly above the one before. 0 for an app that goes up and down, as most do.
        static double GrowthOf((UsageSlice Slice, double Megabytes)[] parts)
        {
            DateTimeOffset first = parts[0].Slice.Start;
            TimeSpan length = parts[^1].Slice.Start.AddSeconds(parts[^1].Slice.Seconds) - first;
            if (length < ShortestGrowth)
            {
                return 0;
            }

            double[] averages = parts.GroupBy(part => (int)((part.Slice.Start - first) / length * GrowthParts)).OrderBy(part => part.Key).Select(part => Average(part)).ToArray();
            double growth = averages[^1] - averages[0];
            return averages.Length == GrowthParts && growth >= LeastMemory && averages.Zip(averages.Skip(1)).All(pair => pair.Second >= pair.First * GrowthStep) ? growth : 0;
        }
    }

    // How long the CPU slowed itself down because of the heat.
    public static TimeSpan SlowedTime(IEnumerable<UsageSlice> slices, DateTimeOffset start, DateTimeOffset end) =>
        TimeSpan.FromSeconds(slices.Sum(slice => slice.SlowedSeconds * Math.Max(0, OverlapSeconds(slice, start, end)) / slice.Seconds));

    // The graph: one averaged point per slot, null where nothing was recorded.
    public static SensorSample?[] BuildSlots(IEnumerable<UsageSlice> slices, DateTimeOffset start, TimeSpan slotLength, int count) =>
        SplitIntoSlots(slices, start, slotLength, count).Select((slot, i) => slot is null ? null : new SensorSample
        {
            Timestamp = start + slotLength * (i + 0.5),
            CpuUsagePercent = slot.Sum(part => part.Slice.CpuPercent * part.Seconds) / slot.Sum(part => part.Seconds),
            GpuUsagePercent = slot.Average(part => part.Slice.GpuPercent),
            DiskSpeed = slot.Average(part => part.Slice.DiskSpeed),
            NetworkSpeed = slot.Average(part => part.Slice.NetworkSpeed),
            CpuTemperatureCelsius = slot.Average(part => part.Slice.Temperature),
            IsCpuSlowedByHeat = slot.Any(part => part.Slice.SlowedSeconds > 0),
            MemoryPercent = slot.Average(part => part.Slice.MemoryPercent),
            TopCpuProcessName = TopApp(slot.MaxBy(part => part.Slice.CpuPercent).Slice.AppCpuSeconds),
            TopGpuProcessName = TopApp(slot.MaxBy(part => part.Slice.GpuPercent ?? 0).Slice.AppGpuSeconds)
        }).ToArray();

    // The reading that covers a moment. Apps are read less often than the sensors, so the newest moments still belong to the last reading.
    public static UsageSlice? FindSlice(IEnumerable<UsageSlice> slices, DateTimeOffset at) => slices
        .Where(slice => slice.Start <= at.AddSeconds(2) && slice.Start.AddSeconds(slice.Seconds) >= at.AddSeconds(-10))
        .MinBy(slice => Math.Abs((slice.Start.AddSeconds(slice.Seconds / 2) - at).TotalSeconds));

    // CPU use of one app in the same slots.
    public static double?[] BuildAppSlots(IEnumerable<UsageSlice> slices, DateTimeOffset start, TimeSpan slotLength, int count, string app) =>
        SplitIntoSlots(slices, start, slotLength, count).Select(slot => slot is null
            ? (double?)null
            : slot.Sum(part => part.Slice.AppCpuSeconds.GetValueOrDefault(app) / part.Slice.Seconds * part.Seconds) / slot.Sum(part => part.Seconds)).ToArray();

    public static string? TopApp(Dictionary<string, double>? apps) =>
        apps?.Where(app => app.Key != OtherName).DefaultIfEmpty().MaxBy(app => app.Value).Key;

    private static List<(UsageSlice Slice, double Seconds)>?[] SplitIntoSlots(IEnumerable<UsageSlice> slices, DateTimeOffset start, TimeSpan slotLength, int count)
    {
        var parts = new List<(UsageSlice Slice, double Seconds)>?[count];
        foreach (UsageSlice slice in slices)
        {
            int first = Math.Max(0, (int)Math.Floor((slice.Start - start) / slotLength));
            for (int i = first; i < count; i++)
            {
                double overlap = OverlapSeconds(slice, start + slotLength * i, start + slotLength * (i + 1));
                if (overlap <= 0)
                {
                    break;
                }

                (parts[i] ??= []).Add((slice, overlap));
            }
        }

        return parts;
    }

    public static double OverlapSeconds(UsageSlice slice, DateTimeOffset start, DateTimeOffset end)
    {
        DateTimeOffset sliceEnd = slice.Start.AddSeconds(slice.Seconds);
        return ((sliceEnd < end ? sliceEnd : end) - (slice.Start > start ? slice.Start : start)).TotalSeconds;
    }

    public static UsageSlice Merge(UsageSlice a, UsageSlice b)
    {
        double seconds = a.Seconds + b.Seconds;
        return new UsageSlice(
            a.Start,
            seconds,
            a.OnBattery,
            (a.CpuPercent * a.Seconds + b.CpuPercent * b.Seconds) / seconds,
            Average(a.GpuPercent, b.GpuPercent),
            a.DrainWattHours + b.DrainWattHours,
            Add(a.AppCpuSeconds, b.AppCpuSeconds),
            a.AppGpuSeconds is null ? b.AppGpuSeconds : b.AppGpuSeconds is null ? a.AppGpuSeconds : Add(a.AppGpuSeconds, b.AppGpuSeconds),
            Average(a.Brightness, b.Brightness),
            a.Away,
            a.WattsEstimated || b.WattsEstimated,
            Average(a.DiskSpeed, b.DiskSpeed),
            Average(a.NetworkSpeed, b.NetworkSpeed),
            a.AppDiskMegabytes is null ? b.AppDiskMegabytes : b.AppDiskMegabytes is null ? a.AppDiskMegabytes : Add(a.AppDiskMegabytes, b.AppDiskMegabytes),
            // shortcut: a script started in two terminals counts for the later one, keep both if that ever matters.
            a.Starters is null ? b.Starters : b.Starters is null ? a.Starters : a.Starters.Concat(b.Starters).GroupBy(pair => pair.Key, StringComparer.OrdinalIgnoreCase).ToDictionary(script => script.Key, script => script.Last().Value, StringComparer.OrdinalIgnoreCase),
            Average(a.Temperature, b.Temperature),
            a.SlowedSeconds + b.SlowedSeconds,
            Average(a.MemoryPercent, b.MemoryPercent),
            a.AppMemory is null ? b.AppMemory : b.AppMemory is null ? a.AppMemory : Add(a.AppMemory, b.AppMemory));

        double? Average(double? first, double? second) =>
            first is { } x && second is { } y ? (x * a.Seconds + y * b.Seconds) / seconds : first ?? second;

        static Dictionary<string, double> Add(Dictionary<string, double> first, Dictionary<string, double> second)
        {
            var sum = new Dictionary<string, double>(first, StringComparer.OrdinalIgnoreCase);
            foreach ((string name, double value) in second)
            {
                sum[name] = sum.GetValueOrDefault(name) + value;
            }

            return sum;
        }
    }

    private void CloseMinute()
    {
        if (_currentMinute is not { } open)
        {
            return;
        }

        UsageSlice minute = FoldSmallApps(open);
        _currentMinute = null;
        Learn(minute);
        _runs.Add(minute, _drainModel);
        FinishHours(_minutes!, Hour(minute.Start));
        _minutes!.Add(minute);
        _minutes.RemoveAll(old => old.Start < minute.Start - MinutesPeriod - TimeSpan.FromMinutes(10));
        _unsaved.Add(minute);
    }

    private void Learn(UsageSlice minute)
    {
        if (minute.OnBattery && !minute.WattsEstimated && minute.DrainWattHours > 0 && minute.Seconds >= 30)
        {
            _drainModel = _drainModel.Add(minute.CpuPercent, minute.DrainWattHours * 3600 / minute.Seconds, minute.Brightness, minute.GpuPercent);
        }
    }

    // Sums up the minutes of every hour that is over. Parts on battery and away stay apart, so an hour can become up to four slices.
    private void FinishHours(IEnumerable<UsageSlice> minutes, long currentHour)
    {
        long lastHour = _hours.Count == 0 ? 0 : Hour(_hours[^1].Start);
        UsageSlice[] finished = minutes
            .Where(minute => Hour(minute.Start) > lastHour && Hour(minute.Start) < currentHour)
            .GroupBy(minute => (Hour(minute.Start), minute.OnBattery, minute.Away))
            .Select(hour => FoldSmallApps(hour.Aggregate(Merge)))
            .OrderBy(hour => hour.Start)
            .ToArray();
        if (finished.Length == 0)
        {
            return;
        }

        _hours.AddRange(finished);
        _hours.RemoveAll(old => old.Start < finished[^1].Start - HoursPeriod - TimeSpan.FromHours(2));
        _unsavedHours.AddRange(finished);
    }

    // Hundreds of processes that barely ran would make the files many times larger: their CPU time goes into the "other" part.
    private static UsageSlice FoldSmallApps(UsageSlice slice)
    {
        double smallest = slice.Seconds * SmallestShownPercent;
        var apps = new Dictionary<string, double>(StringComparer.OrdinalIgnoreCase);
        foreach ((string name, double appSeconds) in slice.AppCpuSeconds)
        {
            string key = appSeconds < smallest ? OtherName : name;
            apps[key] = Math.Round(apps.GetValueOrDefault(key) + appSeconds, 3);
        }

        return slice with
        {
            AppCpuSeconds = apps,
            AppGpuSeconds = slice.AppGpuSeconds?.Where(app => app.Value >= smallest).ToDictionary(app => app.Key, app => Math.Round(app.Value, 3), StringComparer.OrdinalIgnoreCase),
            AppDiskMegabytes = slice.AppDiskMegabytes?.Where(app => app.Value >= SmallestMegabytes).ToDictionary(app => app.Key, app => Math.Round(app.Value, 2), StringComparer.OrdinalIgnoreCase),
            Temperature = slice.Temperature is { } degrees ? Math.Round(degrees, 1) : null,
            SlowedSeconds = Math.Round(slice.SlowedSeconds, 1),
            MemoryPercent = slice.MemoryPercent is { } memory ? Math.Round(memory, 1) : null,
            AppMemory = slice.AppMemory?.ToDictionary(app => app.Key, app => Math.Round(app.Value), StringComparer.OrdinalIgnoreCase)
        };
    }

    private void Save(DateTimeOffset now)
    {
        _lastSave = now;
        try
        {
            // Hours first: the minutes they come from may be dropped from the other file.
            _hoursFile.Append(_unsavedHours, _hours);
            _unsavedHours.Clear();
            if (_isModelUnsaved || _unsaved.Any(minute => minute.OnBattery))
            {
                _isModelUnsaved = false;
                SettingsService.WriteAllTextAtomic(_modelPath, JsonSerializer.Serialize(_drainModel));
            }

            _runs.Save(now);
            _minutesFile.Append(_unsaved, _minutes!);
            _unsaved.Clear();
        }
        catch (Exception ex)
        {
            LogService.FeatureError(LogFeature.CpuGpuUsage, ex, "Failed to save app usage history.");
        }
    }

    private void EnsureLoaded()
    {
        if (_minutes is not null)
        {
            return;
        }

        _minutes = [];
        try
        {
            DateTimeOffset now = DateTimeOffset.Now;
            _hours.AddRange(ValidSince(_hoursFile.Load(), now - HoursPeriod));
            UsageSlice[] saved = ValidSince(_minutesFile.Load(), DateTimeOffset.MinValue);
            // The file can still hold minutes of an hour that was not over when PowerTray last ran.
            FinishHours(saved, Hour(now));
            _minutes.AddRange(ValidSince(saved, now - MinutesPeriod));
            _recent.AddRange(_minutes.Where(minute => minute.Start > now - RecentPeriod));
            if (File.Exists(_modelPath) && JsonSerializer.Deserialize<DrainModel>(File.ReadAllText(_modelPath)) is { IsUsable: true } model)
            {
                _drainModel = model;
            }
            else
            {
                // Minutes from before 0.9.9 have no brightness and would count as a dark screen.
                Array.ForEach(saved.Where(minute => minute.Brightness is not null).ToArray(), Learn);
            }

            _runs.Load(_minutes, _drainModel);

            UsageSlice[] ValidSince(IEnumerable<UsageSlice> slices, DateTimeOffset oldest) => slices
                .Where(slice => slice is { Seconds: > 0, AppCpuSeconds: not null } && slice.Start > oldest && slice.Start <= now)
                .OrderBy(slice => slice.Start)
                .ToArray();
        }
        catch (Exception ex)
        {
            LogService.FeatureError(LogFeature.CpuGpuUsage, ex, "Failed to load app usage history.");
        }
    }

    private readonly record struct AppTotal(double Seconds, double MaxPercent, double ActiveSeconds, double WattHours);
}

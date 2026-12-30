using System.IO;
using System.Text.Json;
using PowerTray.Models;

namespace PowerTray.Services;

// What ran between two samples, or during one minute. App CPU is stored as percent x seconds, so slices can be added up.
public sealed record UsageSlice(
    DateTimeOffset Start,
    double Seconds,
    bool OnBattery,
    double CpuPercent,
    double? GpuPercent,
    string? TopGpuApp,
    double DrainWattHours,
    double CpuDrainWattHours,
    Dictionary<string, double> AppCpuSeconds);

public sealed class AppUsageHistoryService
{
    public const string OtherName = "Other / short-lived";
    private const string NotCpuName = "Not CPU";
    private const int MaxRows = 15;
    private const double SmallestRowShare = 0.005;
    private const double ActiveCpuPercent = 1;
    private static readonly TimeSpan SaveInterval = TimeSpan.FromMinutes(5);

    public static readonly TimeSpan RecentPeriod = TimeSpan.FromMinutes(10);
    public static readonly TimeSpan LongestPeriod = TimeSpan.FromHours(24);

    private readonly string _path;
    private readonly object _sync = new();
    private readonly List<UsageSlice> _recent = [];
    private readonly List<UsageSlice> _unsaved = [];
    private List<UsageSlice>? _minutes;
    private UsageSlice? _currentMinute;
    private DateTimeOffset _lastSave = DateTimeOffset.Now;
    private int _linesInFile;

    public AppUsageHistoryService(string? path = null)
    {
        _path = path ?? Path.Combine(LogService.AppDataRoot, "app-usage-history.jsonl");
    }

    public void Record(UsageSlice slice)
    {
        lock (_sync)
        {
            EnsureLoaded();
            DateTimeOffset end = slice.Start.AddSeconds(slice.Seconds);
            _recent.Add(slice);
            _recent.RemoveAll(old => old.Start < end - RecentPeriod - TimeSpan.FromMinutes(1) || old.Start > end);

            // A minute is split where the charger is plugged in or out, so "on battery only" stays exact.
            if (_currentMinute is { } minute && (Minute(minute.Start) != Minute(slice.Start) || minute.OnBattery != slice.OnBattery))
            {
                CloseMinute();
            }

            _currentMinute = _currentMinute is null ? slice : Merge(_currentMinute, slice);
            if (end - _lastSave >= SaveInterval || end < _lastSave)
            {
                Save(end);
            }
        }

        static long Minute(DateTimeOffset time) => time.ToUnixTimeSeconds() / 60;
    }

    // Every sample for the last 10 minutes; one slice per minute beyond that.
    public IReadOnlyList<UsageSlice> GetSlices(DateTimeOffset start)
    {
        lock (_sync)
        {
            EnsureLoaded();
            IEnumerable<UsageSlice> slices = DateTimeOffset.Now - start <= RecentPeriod + TimeSpan.FromSeconds(30)
                ? _recent
                : _currentMinute is null ? _minutes! : _minutes!.Append(_currentMinute);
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
    public static AppUsageReport BuildReport(IEnumerable<UsageSlice> slices, DateTimeOffset start, DateTimeOffset end, bool batteryOnly)
    {
        double seconds = 0, batterySeconds = 0, cpuSeconds = 0, drain = 0, cpuDrain = 0;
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
            double sliceCpuDrain = sliceCpuSeconds > 0 ? slice.CpuDrainWattHours * part : 0;
            cpuDrain += sliceCpuDrain;
            foreach ((string name, double appSeconds) in slice.AppCpuSeconds)
            {
                double percent = appSeconds / slice.Seconds;
                AppTotal total = apps.GetValueOrDefault(name);
                apps[name] = new AppTotal(
                    total.CpuSeconds + appSeconds * part,
                    Math.Max(total.MaxPercent, percent),
                    total.ActiveSeconds + (percent >= ActiveCpuPercent ? overlap : 0),
                    total.WattHours + (sliceCpuSeconds > 0 ? sliceCpuDrain * appSeconds / sliceCpuSeconds : 0));
            }
        }

        double whole = batteryOnly ? drain : cpuSeconds;
        double Amount(AppTotal total) => batteryOnly ? total.WattHours : total.CpuSeconds;
        KeyValuePair<string, AppTotal>[] ranked = apps
            .Where(app => app.Key != OtherName && Amount(app.Value) > 0)
            .OrderByDescending(app => Amount(app.Value))
            .ToArray();

        int shown = ranked.Take(MaxRows).Count(app => Amount(app.Value) >= whole * SmallestRowShare);
        var rows = ranked.Take(shown).Select(app => Row(app.Key, app.Value)).ToList();
        if (ranked.Length > shown)
        {
            // Busiest moments of different apps do not add up, so the rest shows no maximum.
            AppTotal rest = ranked.Skip(shown).Select(app => app.Value).Aggregate((a, b) => new AppTotal(a.CpuSeconds + b.CpuSeconds, 0, 0, a.WattHours + b.WattHours));
            rows.Add(Row($"{ranked.Length - shown} smaller apps", rest with { MaxPercent = 0, ActiveSeconds = 0 }, isApp: false));
        }

        if (apps.TryGetValue(OtherName, out AppTotal other) && Amount(other) > 0)
        {
            rows.Add(Row(OtherName, other, isApp: false));
        }

        if (batteryOnly && drain - cpuDrain > 0)
        {
            rows.Add(Row(NotCpuName, new AppTotal(0, 0, 0, drain - cpuDrain), isApp: false));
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
            seconds > 0 ? total.CpuSeconds / seconds : 0,
            total.MaxPercent,
            TimeSpan.FromSeconds(total.ActiveSeconds),
            total.WattHours,
            whole > 0 ? Amount(total) / whole * 100 : 0,
            0,
            isApp);
    }

    // The graph: one averaged point per slot, null where nothing was recorded.
    public static SensorSample?[] BuildSlots(IEnumerable<UsageSlice> slices, DateTimeOffset start, TimeSpan slotLength, int count)
    {
        var parts = new List<(UsageSlice Slice, double Seconds)>[count];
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

        return parts.Select((slot, i) => slot is null ? null : new SensorSample
        {
            Timestamp = start + slotLength * (i + 0.5),
            CpuUsagePercent = slot.Sum(part => part.Slice.CpuPercent * part.Seconds) / slot.Sum(part => part.Seconds),
            GpuUsagePercent = slot.Average(part => part.Slice.GpuPercent),
            TopCpuProcessName = slot.MaxBy(part => part.Slice.CpuPercent).Slice.AppCpuSeconds
                .Where(app => app.Key != OtherName)
                .DefaultIfEmpty()
                .MaxBy(app => app.Value).Key,
            TopGpuProcessName = slot.MaxBy(part => part.Slice.GpuPercent ?? 0).Slice.TopGpuApp
        }).ToArray();
    }

    public static double OverlapSeconds(UsageSlice slice, DateTimeOffset start, DateTimeOffset end)
    {
        DateTimeOffset sliceEnd = slice.Start.AddSeconds(slice.Seconds);
        return ((sliceEnd < end ? sliceEnd : end) - (slice.Start > start ? slice.Start : start)).TotalSeconds;
    }

    private static UsageSlice Merge(UsageSlice a, UsageSlice b)
    {
        double seconds = a.Seconds + b.Seconds;
        var apps = new Dictionary<string, double>(a.AppCpuSeconds, StringComparer.OrdinalIgnoreCase);
        foreach ((string name, double appSeconds) in b.AppCpuSeconds)
        {
            apps[name] = apps.GetValueOrDefault(name) + appSeconds;
        }

        return new UsageSlice(
            a.Start,
            seconds,
            a.OnBattery,
            (a.CpuPercent * a.Seconds + b.CpuPercent * b.Seconds) / seconds,
            a.GpuPercent is { } gpuA && b.GpuPercent is { } gpuB ? (gpuA * a.Seconds + gpuB * b.Seconds) / seconds : a.GpuPercent ?? b.GpuPercent,
            (b.GpuPercent ?? 0) > (a.GpuPercent ?? 0) ? b.TopGpuApp ?? a.TopGpuApp : a.TopGpuApp ?? b.TopGpuApp,
            a.DrainWattHours + b.DrainWattHours,
            a.CpuDrainWattHours + b.CpuDrainWattHours,
            apps);
    }

    private void CloseMinute()
    {
        if (_currentMinute is not { } minute)
        {
            return;
        }

        // Hundreds of processes that barely ran would make the file many times larger: they go into the "other" part.
        double smallest = minute.Seconds * 0.05;
        var apps = new Dictionary<string, double>(StringComparer.OrdinalIgnoreCase);
        foreach ((string name, double appSeconds) in minute.AppCpuSeconds)
        {
            string key = appSeconds < smallest ? OtherName : name;
            apps[key] = Math.Round(apps.GetValueOrDefault(key) + appSeconds, 3);
        }

        minute = minute with { AppCpuSeconds = apps };
        _currentMinute = null;
        _minutes!.Add(minute);
        _minutes.RemoveAll(old => old.Start < minute.Start - LongestPeriod - TimeSpan.FromMinutes(10));
        _unsaved.Add(minute);
    }

    private void Save(DateTimeOffset now)
    {
        _lastSave = now;
        if (_unsaved.Count == 0)
        {
            return;
        }

        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(_path)!);
            // New minutes are added to the end of the file; it is rewritten only when half of it is too old to show.
            if (_linesInFile > _minutes!.Count * 2 + 100)
            {
                SettingsService.WriteAllTextAtomic(_path, string.Concat(_minutes.Select(ToLine)));
                _linesInFile = _minutes.Count;
            }
            else
            {
                File.AppendAllText(_path, string.Concat(_unsaved.Select(ToLine)));
                _linesInFile += _unsaved.Count;
            }

            _unsaved.Clear();
        }
        catch (Exception ex)
        {
            LogService.FeatureError(LogFeature.CpuGpuUsage, ex, "Failed to save app usage history.");
        }

        static string ToLine(UsageSlice slice) => JsonSerializer.Serialize(slice) + "\n";
    }

    private void EnsureLoaded()
    {
        if (_minutes is not null)
        {
            return;
        }

        _minutes = [];
        if (!File.Exists(_path))
        {
            return;
        }

        try
        {
            DateTimeOffset now = DateTimeOffset.Now;
            string text = File.ReadAllText(_path);
            foreach (string line in text.Split('\n', StringSplitOptions.RemoveEmptyEntries))
            {
                _linesInFile++;
                try
                {
                    if (JsonSerializer.Deserialize<UsageSlice>(line) is { Seconds: > 0, AppCpuSeconds: not null } slice &&
                        slice.Start > now - LongestPeriod && slice.Start <= now)
                    {
                        _minutes.Add(slice);
                    }
                }
                catch (JsonException)
                {
                    // A power cut can leave one cut-off line; the other minutes are still good.
                }
            }

            _minutes.Sort((left, right) => left.Start.CompareTo(right.Start));
            _recent.AddRange(_minutes.Where(minute => minute.Start > now - RecentPeriod));
            if (text.Length > 0 && text[^1] != '\n')
            {
                File.AppendAllText(_path, "\n");
            }
        }
        catch (Exception ex)
        {
            LogService.FeatureError(LogFeature.CpuGpuUsage, ex, "Failed to load app usage history.");
        }
    }

    private readonly record struct AppTotal(double CpuSeconds, double MaxPercent, double ActiveSeconds, double WattHours);
}

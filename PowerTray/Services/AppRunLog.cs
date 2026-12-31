using System.Text.Json.Serialization;

namespace PowerTray.Services;

// One stretch of time in which an app was busy, short pauses included. CPU is stored as percent x seconds, like in UsageSlice.
public sealed record AppRun(string App, DateTimeOffset Start, double Seconds, double CpuSeconds, double MaxPercent, double BatterySeconds, double WattHours, string? Starter = null)
{
    [JsonIgnore]
    public DateTimeOffset End => Start.AddSeconds(Seconds);
    [JsonIgnore]
    public double AveragePercent => CpuSeconds / Seconds;
}

// When each app was busy in the last two weeks. The hourly history is too coarse to show that.
public sealed class AppRunLog(string path)
{
    private const double BusyPercent = 1;
    private const double SmallestCpuSeconds = 120; // 2% of the CPU for a minute.
    private static readonly TimeSpan LongestPause = TimeSpan.FromMinutes(5);
    private static readonly TimeSpan Kept = TimeSpan.FromDays(14);

    private readonly JsonLinesFile<AppRun> _file = new(path);
    private readonly Dictionary<string, AppRun> _open = new(StringComparer.OrdinalIgnoreCase);
    private readonly List<AppRun> _done = [];
    private readonly List<AppRun> _unsaved = [];

    // Goes through the saved minutes again for the runs that were not over yet.
    public void Load(IEnumerable<UsageSlice> minutes, DrainModel model, DateTimeOffset now)
    {
        _done.Clear();
        _open.Clear();
        _done.AddRange(_file.Load().Where(run => run is { App.Length: > 0, Seconds: > 0 } && run.End > now - Kept && run.Start <= now));
        foreach (UsageSlice minute in minutes)
        {
            Add(minute, model);
        }
    }

    public void Add(UsageSlice minute, DrainModel model)
    {
        DateTimeOffset end = minute.Start.AddSeconds(minute.Seconds);
        foreach (AppRun over in _open.Values.Where(run => minute.Start - run.End > LongestPause).ToArray())
        {
            _open.Remove(over.App);
            if (over.CpuSeconds >= SmallestCpuSeconds && !IsKnown(over))
            {
                _done.Add(over);
                _unsaved.Add(over);
            }
        }

        double allCpuSeconds = minute.AppCpuSeconds.Values.Sum();
        double cpuWattHours = minute.DrainWattHours <= 0 ? 0
            : minute.DrainWattHours * model.Shares(minute.CpuPercent, minute.Brightness, minute.GpuPercent, minute.DrainWattHours * 3600 / minute.Seconds).Cpu;
        foreach ((string app, double cpuSeconds) in minute.AppCpuSeconds)
        {
            double percent = cpuSeconds / minute.Seconds;
            if (percent < BusyPercent || app == AppUsageHistoryService.OtherName)
            {
                continue;
            }

            AppRun run = _open.GetValueOrDefault(app) ?? new AppRun(app, minute.Start, 0, 0, 0, 0, 0);
            _open[app] = run with
            {
                Seconds = (end - run.Start).TotalSeconds,
                CpuSeconds = run.CpuSeconds + cpuSeconds,
                MaxPercent = Math.Max(run.MaxPercent, percent),
                BatterySeconds = run.BatterySeconds + (minute.OnBattery ? minute.Seconds : 0),
                WattHours = run.WattHours + cpuWattHours * cpuSeconds / allCpuSeconds,
                Starter = minute.Starters?.GetValueOrDefault(app) ?? run.Starter
            };
        }
    }

    // Newest first, the one still going on included.
    public IReadOnlyList<AppRun> Of(string app, bool isGrouped = false) => _done
        .Concat(_open.Values.Where(run => run.CpuSeconds >= SmallestCpuSeconds && !IsKnown(run)))
        .Where(run => run.App.Equals(app, StringComparison.OrdinalIgnoreCase) || (isGrouped && app.Equals(run.Starter, StringComparison.OrdinalIgnoreCase)))
        .OrderByDescending(run => run.Start)
        .ToArray();

    public void Save(DateTimeOffset now)
    {
        _done.RemoveAll(run => run.End < now - Kept);
        _file.Append(_unsaved, _done);
        _unsaved.Clear();
    }

    private bool IsKnown(AppRun run) => _done.Any(done => done.App.Equals(run.App, StringComparison.OrdinalIgnoreCase) && done.Start < run.End && run.Start < done.End);
}

using PowerTray.Models;

namespace PowerTray.Services;

// Measures without a test: when a busy app closes on battery, it compares the watts before and after.
public sealed class AppCloseWatch
{
    private const double BusyPercent = 3;
    // Nobody leaves the PC alone for this, so the other apps have to be steadier than in a test.
    private const double MaxOtherCpuChange = 2;
    private static readonly TimeSpan LongestGap = TimeSpan.FromMinutes(2); // More is sleep or paused readings.

    private readonly List<(string App, DateTimeOffset LastSeen, DateTimeOffset Closed)> _closed = [];
    private IReadOnlySet<string>? _running;
    private DateTimeOffset _lastSeen;

    public void Reset()
    {
        _running = null;
        _closed.Clear();
    }

    // Call it after every list of processes on battery. Returns a result only when the difference is clear.
    public AppTestResult? Observe(DateTimeOffset now, IReadOnlySet<string> running, Func<DateTimeOffset, IReadOnlyList<UsageSlice>> getSlices)
    {
        if ((now - _lastSeen).Duration() > LongestGap)
        {
            Reset();
        }

        foreach (string app in _running?.Where(app => !running.Contains(app) && !ProcessUsageInfo.IsSystemName(app)) ?? [])
        {
            DateTimeOffset from = _lastSeen - AppTest.PartLength;
            double cpuSeconds = getSlices(from).Sum(slice => slice.AppCpuSeconds.GetValueOrDefault(app));
            if (cpuSeconds >= BusyPercent * AppTest.PartLength.TotalSeconds)
            {
                _closed.Add((app, _lastSeen, now));
            }
        }

        (_running, _lastSeen) = (running, now);
        _closed.RemoveAll(item => running.Contains(item.App));
        int due = _closed.FindIndex(item => now >= item.Closed + AppTest.SettleTime + AppTest.PartLength);
        if (due < 0)
        {
            return null;
        }

        (string name, DateTimeOffset lastSeen, DateTimeOffset closed) = _closed[due];
        _closed.RemoveAt(due);
        return AppTest.Measure(name, getSlices, lastSeen - AppTest.PartLength) is { } before
            && AppTest.Measure(name, getSlices, closed + AppTest.SettleTime) is { } after
            && AppTest.Compare(name, before, after, MaxOtherCpuChange) is { Watts: > 0 and { } watts } result
                ? new AppTestResult(name, now.LocalDateTime.Date, result.Text, watts, ByItself: true)
                : null;
    }
}

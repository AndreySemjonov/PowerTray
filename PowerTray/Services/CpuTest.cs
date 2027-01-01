using PowerTray.Models;

namespace PowerTray.Services;

// Finds the value of "Speed or saving" that needs the fewest watts for the same work. Each one is measured twice, the second time in the opposite order, so that a slow change meanwhile does not count.
public sealed class CpuTest(IReadOnlyList<int> values, DateTimeOffset start)
{
    private static readonly TimeSpan StepLength = TimeSpan.FromSeconds(80);
    private static readonly TimeSpan SettleTime = TimeSpan.FromSeconds(25); // The battery reports its watts with a delay.
    private const double MinRecorded = 0.7, MaxBrightnessChange = 2, SmallestError = 0.1;
    // So many times the usual spread is hardly ever chance, with this few measurements.
    private const double Certainty = 2.5;

    // Null: without PowerTray, as in Windows.
    private readonly int?[] _steps = [null, .. values, .. values.Reverse(), null];
    private readonly List<Point> _points = [];
    private DateTimeOffset _stepStart = start;
    private int _step;

    private readonly record struct Point(int? Value, double Watts, double Milliseconds, double OtherCpu, double Brightness);

    public bool IsRunning => _step < _steps.Length && Problem is null;
    public int? Value => IsRunning ? _steps[_step] : null;
    public string? Problem { get; private set; }

    public static TimeSpan LengthFor(int values) => StepLength * 2 * (values + 1);
    public TimeSpan Left(DateTimeOffset now) => StepLength * (_steps.Length - _step) - (now - _stepStart);

    // Call it after every reading. True when the next value has to be set, or when the test is over.
    public bool Observe(DateTimeOffset now, bool pluggedIn, string ownName, Func<DateTimeOffset, IReadOnlyList<UsageSlice>> getSlices, Func<DateTimeOffset, double?> millisecondsSince)
    {
        if (!IsRunning)
        {
            return false;
        }

        // A much later reading means the PC slept.
        if (pluggedIn || now - _stepStart > StepLength * 2)
        {
            Problem = "The CPU test stopped: it needs the PC awake and on battery.";
            return true;
        }

        if (now - _stepStart < StepLength)
        {
            return false;
        }

        DateTimeOffset from = _stepStart + SettleTime;
        UsageSlice[] slices = getSlices(from).Where(slice => slice is { OnBattery: true, Away: false, WattsEstimated: false, DrainWattHours: > 0 } && slice.Start >= from).ToArray();
        double seconds = slices.Sum(slice => slice.Seconds);
        if (seconds < (StepLength - SettleTime).TotalSeconds * MinRecorded || millisecondsSince(from) is not { } milliseconds)
        {
            Problem = "The CPU test stopped: the screen went off or Windows reported no watts. Try again.";
            return true;
        }

        _points.Add(new Point(_steps[_step], slices.Sum(slice => slice.DrainWattHours) * 3600 / seconds, milliseconds,
            slices.Sum(slice => slice.AppCpuSeconds.Where(app => !app.Key.Equals(ownName, StringComparison.OrdinalIgnoreCase)).Sum(app => app.Value)) / seconds,
            slices.Average(slice => slice.Brightness ?? 0)));
        _step++;
        _stepStart = now;
        return true;
    }

    // After the last step. Null and a problem when the measurements cannot be compared.
    public CpuTestResult? Judge()
    {
        if (Problem is not null)
        {
            return null;
        }

        if (_points.Max(point => point.OtherCpu) - _points.Min(point => point.OtherCpu) >= AppTest.MaxOtherCpuChange)
        {
            Problem = "No reliable result of the CPU test: other apps were busy meanwhile. Try again when the PC is quiet.";
            return null;
        }

        if (_points.Max(point => point.Brightness) - _points.Min(point => point.Brightness) > MaxBrightnessChange)
        {
            Problem = "No reliable result of the CPU test: the screen brightness changed. Try again.";
            return null;
        }

        Point[][] pairs = _points.GroupBy(point => point.Value ?? int.MinValue).Select(pair => pair.ToArray()).ToArray();
        // Between two averages of two.
        double error = Math.Max(SmallestError, Certainty * Math.Sqrt(pairs.Average(pair => Math.Pow(pair[0].Watts - pair[1].Watts, 2) / 2)));
        CpuTestRow[] rows = pairs.Select(pair => new CpuTestRow(pair[0].Value, pair.Average(point => point.Watts), pair.Average(point => point.Milliseconds))).ToArray();
        CpuTestRow before = rows.First(row => row.Value is null);
        double lowest = rows.Min(row => row.Watts);
        // Of those that are as good as the best one, the fastest. Without a clear difference nothing should change.
        CpuTestRow? best = rows.Where(row => before.Watts - row.Watts > error && row.Watts - lowest <= error).MinBy(row => row.Milliseconds);
        return new CpuTestResult(before, best, rows, error);
    }
}

// Value: null is what Windows has itself.
public sealed record CpuTestRow(int? Value, double Watts, double Milliseconds);

public sealed record CpuTestResult(CpuTestRow Before, CpuTestRow? Best, IReadOnlyList<CpuTestRow> Rows, double Error)
{
    private static readonly PowerControlInfo Info = PowerControlInfo.Of(PowerControl.CpuPreference);

    public static string NameOf(CpuTestRow row) => row.Value is { } value ? Info.NameOf(value) : "As in Windows";

    public string Text => Best is null
        ? $"No choice saves clearly more than Windows itself ({Before.Watts:N1} W, ± {Error:N1} W). Leave it as it is."
        : $"\"{NameOf(Best)}\" needs {Before.Watts - Best.Watts:N1} W less than Windows itself for the same work: {Best.Watts:N1} instead of {Before.Watts:N1} W (± {Error:N1} W). {SpeedText(Best)}.";

    public string Detail(CpuTestRow row) => row.Value is null ? $"{row.Watts:N1} W" : $"{row.Watts:N1} W. {SpeedText(row)}";

    private string SpeedText(CpuTestRow row) => (row.Milliseconds / Before.Milliseconds - 1) * 100 is var longer && Math.Abs(longer) < 3 ? "The work takes as long as before"
        : $"The work takes {Math.Abs(longer):N0}% {(longer > 0 ? "longer" : "less time")}";
}

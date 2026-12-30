using PowerTray.Models;

namespace PowerTray.Services;

// Learns the watts of this PC in about 15 minutes on battery instead of two hours: it sets the brightness and the CPU load itself and measures each combination.
public sealed class DrainLesson(DateTimeOffset start)
{
    public readonly record struct Step(int Brightness, double CpuLoad);

    // Mixed, so that a slow change during the lesson, like a warmer battery, does not look like one of the two.
    public static readonly IReadOnlyList<Step> Steps =
    [
        new(100, 0), new(20, 0.3), new(60, 0.12), new(20, 0), new(100, 0.3), new(60, 0),
        new(20, 0.12), new(100, 0.12), new(60, 0.3), new(20, 0), new(100, 0), new(60, 0.12)
    ];

    private static readonly TimeSpan StepLength = TimeSpan.FromSeconds(75);
    private static readonly TimeSpan SettleTime = TimeSpan.FromSeconds(25); // The battery reports its watts with a delay.
    private const double MinRecorded = 0.7;
    private const int MinPoints = 9;
    // All steps together count a little more than the minutes the model asks for.
    private const double TotalWeight = DrainModel.MinutesNeeded * 1.2;

    private readonly List<UsageSlice> _points = [];
    private int _step;
    private DateTimeOffset _stepStart = start;

    public static TimeSpan Length => StepLength * Steps.Count;
    public Step? Current => _step < Steps.Count && !IsStopped ? Steps[_step] : null;
    public bool IsStopped { get; private set; }

    public TimeSpan Left(DateTimeOffset now) => StepLength * (Steps.Count - _step) - (now - _stepStart);

    // Call it after every reading. True when the next step has to be set, or when the lesson is over.
    public bool Observe(DateTimeOffset now, bool pluggedIn, Func<DateTimeOffset, IReadOnlyList<UsageSlice>> getSlices)
    {
        if (Current is null)
        {
            return false;
        }

        // A much later reading means the PC slept.
        if (pluggedIn || now - _stepStart > StepLength * 2)
        {
            return IsStopped = true;
        }

        if (now - _stepStart < StepLength)
        {
            return false;
        }

        DateTimeOffset from = _stepStart + SettleTime;
        UsageSlice[] slices = getSlices(from).Where(slice => slice is { OnBattery: true, Away: false, WattsEstimated: false, DrainWattHours: > 0 } && slice.Start >= from).ToArray();
        if (slices.Sum(slice => slice.Seconds) >= (StepLength - SettleTime).TotalSeconds * MinRecorded)
        {
            _points.Add(slices.Aggregate(AppUsageHistoryService.Merge));
        }

        _step++;
        _stepStart = now;
        return true;
    }

    // Null when the measured steps do not give a sensible answer.
    public DrainModel? Teach(DrainModel model)
    {
        if (_points.Count < MinPoints)
        {
            return null;
        }

        DrainModel taught = _points.Aggregate(model, (sum, point) => sum.Add(point.CpuPercent, point.DrainWattHours * 3600 / point.Seconds, point.Brightness, point.GpuPercent, TotalWeight / _points.Count));
        return taught.Learned() is null ? null : taught;
    }
}

using PowerTray.Models;

namespace PowerTray.Services;

// Percent per hour. The last part of a charge is always slower.
public readonly record struct ChargeSpeed(double Below, double Above);

// "Have it full by": when the charge to 100% has to start.
public static class ChargePlan
{
    private const int SlowFrom = 80;
    private const int LeastGained = 5;
    private static readonly ChargeSpeed Usual = new(40, 20);
    // shortcut: a fixed reserve, make it follow the PC's own misses if it is ever late or much too early.
    private static readonly TimeSpan Reserve = TimeSpan.FromMinutes(30);

    // How fast this PC charged lately, by the blocks of 15 minutes of the battery history.
    public static ChargeSpeed Learn(IReadOnlyList<BatteryUsageBucket> buckets)
    {
        (int From, double Gained, double Hours)[] steps = buckets.Zip(buckets.Skip(1))
            .Where(pair => pair is { First: { IsKnown: true, IsCharging: true }, Second: { IsKnown: true, IsCharging: true } } && pair.Second.BatteryPercent > pair.First.BatteryPercent)
            .Select(pair => (pair.First.BatteryPercent, (double)(pair.Second.BatteryPercent - pair.First.BatteryPercent), (pair.Second.Start - pair.First.Start).TotalHours)).ToArray();
        double? below = Speed(steps.Where(step => step.From < SlowFrom)), above = Speed(steps.Where(step => step.From >= SlowFrom));
        return new ChargeSpeed(below ?? Usual.Below, above ?? Math.Min(Usual.Above, (below ?? Usual.Below) / 2));

        static double? Speed(IEnumerable<(int From, double Gained, double Hours)> steps) => steps.Sum(step => step.Gained) is >= LeastGained and { } gained ? gained / steps.Sum(step => step.Hours) : null;
    }

    public static DateTimeOffset StartFor(DateTimeOffset fullBy, int percent, ChargeSpeed speed) =>
        fullBy - Reserve - TimeSpan.FromHours(Math.Max(0, SlowFrom - percent) / speed.Below + (100 - Math.Max(SlowFrom, percent)) / speed.Above);
}

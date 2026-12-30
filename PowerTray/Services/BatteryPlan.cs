using PowerTray.Models;

namespace PowerTray.Services;

// Whether the battery lasts until a chosen time, and what would help if not.
public sealed record BatteryPlan(DateTimeOffset RunsOut, bool IsEnough, string Text)
{
    // Windows hibernates at about that level.
    private const double KeptPart = 0.05;
    private const int LowestBrightness = 40;
    private const double SmallestWatts = 0.3;
    private const int ShownApps = 3;

    // Null when the watts or the battery are not known.
    public static BatteryPlan? Create(DateTimeOffset now, DateTimeOffset until, double fullWattHours, double remainingWattHours, double watts, double? brightness, double wattsPerBrightness, IReadOnlyDictionary<string, AppCost> costs)
    {
        if (watts <= 0 || fullWattHours <= 0 || until <= now)
        {
            return null;
        }

        double usable = Math.Max(0, remainingWattHours - fullWattHours * KeptPart);
        DateTimeOffset runsOut = now.AddHours(usable / watts);
        if (runsOut >= until)
        {
            return new BatteryPlan(runsOut, true, $"Yes: at {watts:N1} W it lasts until about {runsOut:t}.");
        }

        double tooMuch = watts - usable / (until - now).TotalHours;
        double left = tooMuch;
        var steps = new List<string>();
        if (brightness > LowestBrightness && wattsPerBrightness > 0)
        {
            double level = Math.Max(LowestBrightness, Math.Floor((brightness.Value - left / wattsPerBrightness) / 5) * 5);
            double saved = (brightness.Value - level) * wattsPerBrightness;
            steps.Add($"dim the screen from {brightness:N0}% to {level:N0}% ({saved:N1} W)");
            left -= saved;
        }

        foreach ((string app, AppCost cost) in costs.Where(cost => cost.Value.Watts >= SmallestWatts && !ProcessUsageInfo.IsSystemName(cost.Key)).OrderByDescending(cost => cost.Value.Watts).Take(ShownApps))
        {
            if (left <= 0)
            {
                break;
            }

            steps.Add($"close {app} ({cost.Watts:N1} W)");
            left -= cost.Watts;
        }

        string text = $"No: at {watts:N1} W it is empty at about {runsOut:t}, {tooMuch:N1} W too much.";
        if (steps.Count > 0)
        {
            text += $" {(left <= 0 ? "Enough would be" : "What helps")}: {string.Join(", ", steps)}.";
        }

        return new BatteryPlan(runsOut, false, left <= 0 ? text : $"{text} {(steps.Count > 0 ? $"Even then only until about {now.AddHours(usable / (watts - tooMuch + left)):t}." : "Nothing large to save was found.")}");
    }
}

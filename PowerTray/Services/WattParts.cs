using PowerTray.Models;

namespace PowerTray.Services;

// Where the watts of the battery go, for the bar on the battery card.
public static class WattParts
{
    // batteryWatts: what the battery gives, null on the charger. Before this PC is learned only the processor chip is known, by its own meter. Empty when nothing can be said.
    public static IReadOnlyList<LiveFact> Of(LearnedDrain? learned, double cpuPercent, double? brightness, double? gpuPercent, double? batteryWatts, double? chipWatts)
    {
        const string chip = "AccentBrush", screen = "BatteryAccentBrush", graphics = "GpuAccentBrush", rest = "MutedTextBrush";
        (string Name, double Watts, string Color)[] parts;
        if (learned is { } known)
        {
            parts = [("Screen", known.WattsPerBrightnessPercent * (brightness ?? 0), screen), ("CPU", known.WattsPerCpuPercent * cpuPercent, chip), ("Graphics", known.WattsPerGpuPercent * (gpuPercent ?? 0), graphics)];
        }
        else if (batteryWatts is not null && chipWatts is not null)
        {
            parts = [("Processor chip", chipWatts.Value, chip)];
        }
        else
        {
            return [];
        }

        double sum = parts.Sum(part => part.Watts);
        // On the charger, what it would be on battery.
        double whole = batteryWatts ?? sum + learned?.IdleWatts ?? 0;
        if (whole < 0.5)
        {
            return [];
        }

        // The model is an average: at one moment its parts can be more than everything.
        double fit = Math.Min(1, whole / Math.Max(sum, 0.001));
        string about = batteryWatts is null ? "about " : "";
        return parts.Where(part => part.Watts > 0).Select(part => part with { Watts = part.Watts * fit }).Append(("Everything else", Math.Max(0, whole - sum), rest))
            .Select(part => new LiveFact(part.Item1, $"{about}{part.Item2:N1} W, {part.Item2 / whole * 100:N0}%") { Share = part.Item2 / whole, Shade = part.Item3 == rest ? 0.5 : 1, Color = part.Item3 }).ToArray();
    }
}

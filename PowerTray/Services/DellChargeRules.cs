namespace PowerTray.Services;

public static class DellChargeRules
{
    // Less is noise of the battery sensor.
    public const double ChargingWatts = 0.5;

    public static string DescribeCharging(double? watts, int percent) =>
        watts > ChargingWatts ? $"Charging with {watts:N1} W"
        : watts < -ChargingWatts ? $"Plugged in, but the battery still gives {-watts:N1} W"
        : percent >= 99 ? "Plugged in, battery is full"
        : watts is null ? "Plugged in"
        : "Plugged in, not charging";

    // Why it is not charging, or when it stops. Empty where Dell simply charges to full, or without Dell's tool.
    public static string DescribeLimits(string readback, string modeName, bool charging) =>
        TryParseCustomRange(readback, out int start, out int stop) ? charging ? $"Charging stops at {stop}%" : $"Charging starts below {start}% and stops at {stop}%"
        : readback.Contains("Adaptive", StringComparison.OrdinalIgnoreCase) || readback.Contains("PrimAcUse", StringComparison.OrdinalIgnoreCase) ? $"The Dell charge mode decides when it charges: {modeName}"
        : string.Empty;

    public static bool TryParseCustomRange(string raw, out int start, out int stop)
    {
        start = 0;
        stop = 0;
        int customIndex = raw.IndexOf("Custom:", StringComparison.OrdinalIgnoreCase);
        if (customIndex < 0)
        {
            return false;
        }

        int rangeStart = customIndex + "Custom:".Length;
        int rangeEnd = rangeStart;
        while (rangeEnd < raw.Length && (char.IsDigit(raw[rangeEnd]) || raw[rangeEnd] == '-'))
        {
            rangeEnd++;
        }

        string[] parts = raw[rangeStart..rangeEnd].Split('-', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        return parts.Length == 2 &&
            int.TryParse(parts[0], out start) &&
            int.TryParse(parts[1], out stop);
    }

    // The mode to switch back to after a one-time full charge, or null when PowerTray cannot write it back:
    // Standard already charges to full, and Express or unknown values have no write path here.
    public static string? RestorableMode(string readback)
    {
        if (TryParseCustomRange(readback, out int start, out int stop))
        {
            return CctkCommand.IsValidCustomRange(start, stop) ? $"Custom:{start}-{stop}" : null;
        }

        if (readback.Contains("PrimAcUse", StringComparison.OrdinalIgnoreCase))
        {
            return "PrimAcUse";
        }

        return readback.Contains("Adaptive", StringComparison.OrdinalIgnoreCase) ? "Adaptive" : null;
    }

    // Charging to full is done at 100% on the charger, or when the charger was seen during the top-up and has stayed
    // unplugged for a minute. Chargers and docks can drop out for a few seconds.
    public static bool IsTopUpDone(bool pluggedIn, int percent, bool chargerSeen, TimeSpan unpluggedFor) =>
        pluggedIn ? percent >= 100 : chargerSeen && unpluggedFor >= TimeSpan.FromMinutes(1);
}

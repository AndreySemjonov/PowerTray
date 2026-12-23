namespace PowerTray.Services;

public static class DellChargeRules
{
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

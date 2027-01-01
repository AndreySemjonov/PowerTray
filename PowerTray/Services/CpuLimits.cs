namespace PowerTray.Services;

// Why the CPU does not run faster. Several can hold at once: the hardest one is told.
public static class CpuLimits
{
    public const double BusyPercent = 70;
    private const double FullPercent = 90;

    // Everything as of the last seconds. Performance limit: how fast Windows and the BIOS let it run, 100 = no limit. Null is what nobody could tell.
    public static string Describe(double? cpuPercent, IReadOnlyList<double> corePercents, bool? isSlowedByHeat, CpuBrake? brake, double? watts, double? performanceLimit, bool isEfficiencyPlan, bool isBoostOff = false)
    {
        if (cpuPercent is not { } used)
        {
            return string.Empty;
        }

        if (isSlowedByHeat == true)
        {
            return "Heat";
        }

        if (used < BusyPercent)
        {
            int full = corePercents.Count(core => core >= FullPercent);
            return full == 0 ? "Nothing, little to do" : $"The app: it fills only {full} of {corePercents.Count} processors";
        }

        return brake == CpuBrake.Power ? $"The power limit{(watts is { } now ? $", at {now:N0} W" : "")}"
            : brake == CpuBrake.Signal ? "The charger or another part of the PC"
            : isBoostOff ? "CPU boost is off"
            : performanceLimit is > 0 and < 99.5 ? $"Windows or the BIOS: {performanceLimit:N0}% speed at most"
            : isEfficiencyPlan ? "The power plan: Efficiency"
            : brake is null ? "Unknown" : "Nothing";
    }
}

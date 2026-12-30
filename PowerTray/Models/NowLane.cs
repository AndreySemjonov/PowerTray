namespace PowerTray.Models;

// One chart on the Now tab. The kind stays when the name changes: the watts of the CPU on the charger, of the battery without it.
public sealed record NowLane(string Kind, string Name, string ValueText, string StatsText, IReadOnlyList<double?> Values, double Minimum, double Maximum, double Height, bool IsLarge, double? Limit, bool IsOverLimit);

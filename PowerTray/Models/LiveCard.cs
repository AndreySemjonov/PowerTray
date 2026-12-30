using PowerTray.Controls;

namespace PowerTray.Models;

// One reading on the left of the Live tab, and the large graph when it is chosen. The kind stays when the name changes: the watts of the CPU on the charger, of the battery without it.
public sealed record LiveCard(string Kind, string Name, string ValueText, string DetailText, IReadOnlyList<GraphPoint> Points, double Minimum, double Maximum, string Unit, string Format, double? Limit = null, bool IsOverLimit = false);

// A name and a value below the large graph.
public sealed record LiveFact(string Name, string Text);

public sealed record LiveCore(string Name, bool IsFast, string ValueText, IReadOnlyList<GraphPoint> Points, double Maximum);

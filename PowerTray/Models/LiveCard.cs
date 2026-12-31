using PowerTray.Controls;

namespace PowerTray.Models;

// One reading on the left of the Live, Apps and History pages, and the large graph when it is chosen. The kind stays when the name changes: the watts of the CPU on the charger, of the battery without it.
public sealed record LiveCard(string Kind, string Name, string ValueText, string DetailText, IReadOnlyList<GraphPoint> Points, double Minimum, double Maximum, string Unit, string Format, double? Limit = null, bool IsOverLimit = false)
{
    // One drive or network adapter when there is more than one, otherwise empty.
    public string Part { get; init; } = string.Empty;
    // Its graph is shown below the one of the chosen card.
    public bool IsSecond { get; init; }
    // How full it is, only on the cards of the hardware.
    public double? Percent { get; init; }
    public TimeSpan Period { get; init; }
    // Set for a time that is over: the graph then stands still.
    public DateTimeOffset? End { get; init; }
}

// A name and a value below the large graph.
public sealed record LiveFact(string Name, string Text)
{
    // For facts that are parts of one whole: how much of it, its color and how strong that is.
    public double Share { get; init; }
    public double Shade { get; init; }
    public string Color { get; init; } = "MemoryAccentBrush";
}

public sealed record LiveCore(string Name, bool IsFast, string ValueText, IReadOnlyList<GraphPoint> Points, double Maximum);

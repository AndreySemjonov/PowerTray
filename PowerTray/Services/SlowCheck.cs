namespace PowerTray.Services;

// The last seconds of the PC. The apps are the ones that use the most of each.
public sealed record SlowReadings
{
    public double CpuPercent { get; init; }
    public string CpuApp { get; init; } = string.Empty;
    // How many processors are full, of how many.
    public int FullProcessors { get; init; }
    public int Processors { get; init; }
    public bool IsSlowedByHeat { get; init; }
    // What holds the processor back while it is busy. Empty for nothing.
    public string HeldBackBy { get; init; } = string.Empty;
    public double MemoryPercent { get; init; }
    public string MemoryApp { get; init; } = string.Empty;
    public double DiskBusyPercent { get; init; }
    public string DiskApp { get; init; } = string.Empty;
    public double GpuPercent { get; init; }
    public string GpuApp { get; init; } = string.Empty;
    public IReadOnlyList<string> NotAnswering { get; init; } = [];
    // Apps with a window that PowerTray itself holds back.
    public IReadOnlyList<string> Slowed { get; init; } = [];
}

// "Why is it slow right now?": every reason, the one that people notice most first.
public static class SlowCheck
{
    private const double FullCpu = 80, FullMemory = 90, BusyDisk = 80, FullGpu = 90;

    public static IReadOnlyList<EnergyAdvice> Find(SlowReadings now)
    {
        var reasons = new List<EnergyAdvice>();
        foreach (string app in now.NotAnswering)
        {
            reasons.Add(new(true, $"{app} does not answer", "It is busy or it hangs. Wait a little. If it does not come back, end it in the list below: what you did not save is then lost."));
        }

        if (now.IsSlowedByHeat)
        {
            reasons.Add(new(true, "The processor is too hot, so it slows itself down", $"{Most(now.CpuApp)}Slow that app down, or let more air to the PC."));
        }

        if (now.MemoryPercent >= FullMemory)
        {
            reasons.Add(new(true, $"The memory is full: {now.MemoryPercent:N0}%", $"Windows then uses the disk instead, which is much slower. {(now.MemoryApp.Length > 0 ? $"The largest app: {now.MemoryApp}. " : "")}Close what you do not need."));
        }

        if (now.CpuPercent >= FullCpu)
        {
            reasons.Add(new(true, $"The processor is busy: {now.CpuPercent:N0}%", $"{Most(now.CpuApp)}Everything else has to wait for it. Slow it down, or give it fewer processors with a right-click."));
        }
        else if (now.FullProcessors > 0)
        {
            reasons.Add(new(false, now.CpuApp.Length > 0 ? $"One app works as fast as it can: {now.CpuApp}" : "One app works as fast as it can", $"It fills {now.FullProcessors} of {now.Processors} processors and cannot use more. The rest of the PC is free."));
        }

        if (now.HeldBackBy.Length > 0 && !now.IsSlowedByHeat)
        {
            reasons.Add(new(false, "The processor could run faster", $"Held back by: {now.HeldBackBy}."));
        }

        if (now.DiskBusyPercent >= BusyDisk)
        {
            reasons.Add(new(true, $"The disk is busy: {now.DiskBusyPercent:N0}%", $"{Most(now.DiskApp)}Opening apps and files takes longer until it is done."));
        }

        if (now.GpuPercent >= FullGpu)
        {
            reasons.Add(new(true, $"The graphics are busy: {now.GpuPercent:N0}%", $"{Most(now.GpuApp)}Windows and videos can stutter meanwhile."));
        }

        if (now.Slowed.Count > 0)
        {
            reasons.Add(new(false, $"Slowed down by PowerTray: {string.Join(", ", now.Slowed)}", "To save battery, or because you chose fewer processors. Right-click it in the list to change that."));
        }

        return reasons.Count > 0 ? [.. reasons.OrderByDescending(reason => reason.IsError)]
            : [new(false, "Nothing holds this PC back right now", $"CPU {now.CpuPercent:N0}%, memory {now.MemoryPercent:N0}%, disk {now.DiskBusyPercent:N0}% busy. Was it slow a moment ago? Drag over that time on the graph to see its apps. The internet can be slow too; PowerTray cannot see that.")];

        static string Most(string app) => app.Length > 0 ? $"Most of it: {app}. " : string.Empty;
    }
}

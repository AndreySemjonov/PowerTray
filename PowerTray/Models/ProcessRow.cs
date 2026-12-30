using System.Windows.Media;
using MediaBrush = System.Windows.Media.Brush;
using MediaColor = System.Windows.Media.Color;

namespace PowerTray.Models;

public enum ProcessColumn
{
    Name,
    Watts,
    Time,
    Cpu,
    Gpu,
    Memory,
    Disk
}

public sealed record ProcessTotals(double Watts, double Cpu, double Gpu, double Memory, double Disk);

// One line of the process list: an app with all its processes, or one process below it.
public sealed record ProcessRow(string Key, string Name, int ProcessId, long StartFileTime, int Count, double Watts, TimeSpan ExtraTime, double Cpu, double Gpu, long Memory, double Disk, ProcessTotals Totals)
{
    private const int HeatSteps = 24;
    // From nothing to strong; the same in both themes.
    private static readonly MediaBrush[] Heat = Enumerable.Range(0, HeatSteps + 1).Select(i =>
    {
        var brush = new SolidColorBrush(MediaColor.FromArgb((byte)(i * 110 / HeatSteps), 216, 90, 48));
        brush.Freeze();
        return (MediaBrush)brush;
    }).ToArray();

    public bool IsProcess => ProcessId > 0;
    public bool CanExpand => !IsProcess && Count > 1;
    public bool IsExpanded { get; init; }
    public bool IsEfficient { get; init; }
    public bool IsRemembered { get; init; }
    public ImageSource? Icon { get; init; }
    public string Origin { get; init; } = string.Empty;
    public string FileName { get; init; } = string.Empty;

    public bool IsHardware => Name == ProcessUsageInfo.InterruptsName;
    // Windows needs its own parts.
    public bool CanEnd => Count > 0 && !ProcessUsageInfo.IsSystemName(Name);
    public string CountText => IsProcess ? $"PID {ProcessId}" : Count > 1 ? $"({Count})" : Count == 0 && !IsHardware ? "ended" : string.Empty;
    public string WattsText => Watts >= 0.05 ? $"{Watts:N1} W" : "0 W";
    public string TimeText => ExtraTime >= TimeSpan.FromMinutes(1) ? $"+{AppUsageRow.FormatMinutes(ExtraTime)}" : string.Empty;
    public string CpuText => Cpu >= 0.05 ? $"{Cpu:N1}%" : "0%";
    public string GpuText => Gpu >= 0.05 ? $"{Gpu:N1}%" : "0%";
    public string MemoryText => Memory > 0 ? AppProcess.FormatMemory(Memory) : string.Empty;
    public string DiskText => Disk >= 0.05 ? $"{Disk:N1} MB/s" : "0 MB/s";
    public MediaBrush WattsHeat => HeatOf(Watts, Totals.Watts);
    public MediaBrush CpuHeat => HeatOf(Cpu, Totals.Cpu);
    public MediaBrush GpuHeat => HeatOf(Gpu, Totals.Gpu);
    public MediaBrush MemoryHeat => HeatOf(Memory, Totals.Memory);
    // A little writing goes on all the time: below 1 MB/s together it is no share worth a color.
    public MediaBrush DiskHeat => HeatOf(Disk, Math.Max(1, Totals.Disk));

    // For screen readers.
    public string Label => $"{Name} {CountText}, {WattsText}, CPU {CpuText}, GPU {GpuText}, {MemoryText}, disk {DiskText}";

    public string ToolTipText => string.Join(Environment.NewLine, new[]
    {
        IsProcess ? $"{Name}, PID {ProcessId}" : Name,
        FileName.Length > 0 ? $"File: {FileName}" : null,
        Origin.Length > 0 ? $"Started by {Origin}" : null,
        TimeText.Length > 0 ? $"Closing it now: about {AppUsageRow.FormatMinutes(ExtraTime)} more on battery" : null,
        IsRemembered ? "Runs in Efficiency mode on battery" : IsEfficient ? "Runs in Efficiency mode" : null,
        IsHardware ? "Drivers answering the network, disk, screen or USB" : IsProcess ? null : "Double-click for its history. Right-click for more."
    }.Where(line => line is not null));

    // For the commands and pages that work with apps.
    public AppUsageRow ToApp() => new(Name, Cpu, 0, TimeSpan.Zero, 0, 0, 0, !IsHardware) { IsEfficient = IsEfficient, IsRemembered = IsRemembered };

    // The square root, so that small shares still show.
    private static MediaBrush HeatOf(double value, double total) => Heat[total <= 0 || value <= 0 ? 0 : (int)Math.Round(Math.Sqrt(Math.Min(1, value / total)) * HeatSteps)];
}

public static class ProcessRows
{
    // Apps by the chosen column, each followed by its processes when it is open. Equal ones go by name, so they do not change places at every reading.
    public static IReadOnlyList<ProcessRow> Build(IReadOnlyList<ProcessUsageInfo> usage, Func<double, double, double> wattsOf, IReadOnlyDictionary<string, TimeSpan> extraTimes, ProcessColumn sort, bool isAscending, string filter, IReadOnlySet<string> expanded, double totalCpu)
    {
        filter = filter.Trim();
        var totals = new ProcessTotals(wattsOf(totalCpu, usage.Sum(process => process.GpuPercent)), totalCpu, usage.Sum(process => process.GpuPercent), usage.Sum(process => (double)process.MemoryBytes), usage.Sum(process => process.DiskSpeed));
        var rows = new List<ProcessRow>();
        foreach ((ProcessRow app, ProcessUsageInfo[] running) in Sort(usage
            .GroupBy(process => process.Name, StringComparer.OrdinalIgnoreCase)
            .Where(app => filter.Length == 0 || app.Key.Contains(filter, StringComparison.OrdinalIgnoreCase) || app.Any(process => process.ProcessId.ToString() == filter))
            .Select(app =>
            {
                // Without a start time it has ended since the last reading: its work counts, but nothing runs any more.
                ProcessUsageInfo[] running = app.Where(process => process.Started != default).ToArray();
                double cpu = app.Sum(process => process.CpuPercent), gpu = Math.Min(100, app.Sum(process => process.GpuPercent));
                return (Row: new ProcessRow(app.Key, app.Key, 0, 0, running.Length, wattsOf(cpu, gpu), extraTimes.GetValueOrDefault(app.Key), cpu, gpu, running.Sum(process => process.MemoryBytes), app.Sum(process => process.DiskSpeed), totals)
                {
                    IsExpanded = running.Length > 1 && expanded.Contains(app.Key),
                    Origin = running.Select(process => process.Origin).FirstOrDefault(origin => origin.Length > 0) ?? string.Empty
                }, Running: running);
            }), item => item.Row, sort, isAscending))
        {
            rows.Add(app);
            if (app.IsExpanded)
            {
                rows.AddRange(Sort(running.Select(process => new ProcessRow($"{app.Key}\0{process.ProcessId}", app.Name, process.ProcessId, process.Started.ToFileTime(), 1, wattsOf(process.CpuPercent, process.GpuPercent), TimeSpan.Zero, process.CpuPercent, process.GpuPercent, process.MemoryBytes, process.DiskSpeed, totals) { Origin = process.Origin }),
                    row => row, sort == ProcessColumn.Time ? ProcessColumn.Watts : sort, isAscending));
            }
        }

        return rows;
    }

    private static IEnumerable<T> Sort<T>(IEnumerable<T> items, Func<T, ProcessRow> rowOf, ProcessColumn column, bool isAscending)
    {
        if (column == ProcessColumn.Name)
        {
            IOrderedEnumerable<T> byName = isAscending ? items.OrderBy(item => rowOf(item).Name, StringComparer.CurrentCultureIgnoreCase) : items.OrderByDescending(item => rowOf(item).Name, StringComparer.CurrentCultureIgnoreCase);
            return byName.ThenBy(item => rowOf(item).ProcessId);
        }

        // Rounded as shown: noise nobody can see must not move rows.
        double Value(T item) => column switch
        {
            ProcessColumn.Watts => Math.Round(rowOf(item).Watts, 1),
            ProcessColumn.Time => Math.Floor(rowOf(item).ExtraTime.TotalMinutes),
            ProcessColumn.Cpu => Math.Round(rowOf(item).Cpu, 1),
            ProcessColumn.Gpu => Math.Round(rowOf(item).Gpu, 1),
            ProcessColumn.Disk => Math.Round(rowOf(item).Disk, 1),
            _ => rowOf(item).Memory >> 20
        };

        return (isAscending ? items.OrderBy(Value) : items.OrderByDescending(Value))
            .ThenByDescending(item => column == ProcessColumn.Cpu ? 0 : Math.Round(rowOf(item).Cpu, 1))
            .ThenBy(item => rowOf(item).Name, StringComparer.CurrentCultureIgnoreCase)
            .ThenBy(item => rowOf(item).ProcessId);
    }
}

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
    Disk,
    Network,
    Wakes
}

public sealed record ProcessTotals(double Watts, double Cpu, double Gpu, double Memory, double Disk, double? Network = null, double Wakes = 0);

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
    // The line above all apps, or above all that work in the background.
    public bool IsGroup { get; init; }
    public bool CanExpand => IsGroup || (!IsProcess && Count > 1);
    public bool IsExpanded { get; init; }
    // Null when nobody could tell.
    public double? Network { get; init; }
    // How often a second it gets the processor to work.
    public double Wakes { get; init; }
    // A processor that wakes up all the time never gets to its deep, cheap sleep, however little there is to do.
    public bool IsRestless => !IsGroup && Wakes >= 100 && Cpu < 0.5;
    // How many of its processes are scripts it started, and the names of all of them.
    public int ScriptCount { get; init; }
    public IReadOnlyList<string> Apps { get; init; } = [];
    public bool IsEfficient { get; init; }
    public bool IsRemembered { get; init; }
    public bool IsPaused { get; init; }
    public ImageSource? Icon { get; init; }
    public string Origin { get; init; } = string.Empty;
    public string FileName { get; init; } = string.Empty;
    // CPU use at the last readings, empty when it did nothing.
    public IReadOnlyList<float> Trend { get; init; } = [];

    // Of a browser: what this process is for.
    public string Part { get; init; } = string.Empty;

    // Of the hardware: the driver that works the most, empty until somebody asked.
    public string BusiestDriver { get; init; } = string.Empty;

    public bool IsHardware => Name == ProcessUsageInfo.InterruptsName;
    // Windows needs its own parts.
    public bool CanEnd => Count > 0 && !IsGroup && !ProcessUsageInfo.IsSystemName(Name);
    public string CountText => IsProcess ? $"{(Part.Length > 0 ? $"{Part}, " : "")}PID {ProcessId}" : IsGroup || Count > 1 ? $"({Count})" : IsHardware ? (BusiestDriver.Length > 0 ? $"mostly {BusiestDriver}" : string.Empty) : Count == 0 ? "ended" : string.Empty;
    public string WattsText => Watts >= 0.05 ? $"{Watts:N1} W" : "0 W";
    public string TimeText => ExtraTime >= TimeSpan.FromMinutes(1) ? $"+{AppUsageRow.FormatMinutes(ExtraTime)}" : string.Empty;
    public string CpuText => Cpu >= 0.05 ? $"{Cpu:N1}%" : "0%";
    public string GpuText => Gpu >= 0.05 ? $"{Gpu:N1}%" : "0%";
    public string MemoryText => Memory > 0 ? AppProcess.FormatMemory(Memory) : string.Empty;
    public string DiskText => Disk >= 0.05 ? $"{Disk:N1} MB/s" : "0 MB/s";
    public string NetworkText => Network switch { null => string.Empty, >= 0.95 => $"{Network:N1} MB/s", >= 0.001 => $"{Network * 1000:N0} KB/s", _ => "0 KB/s" };
    public string WakesText => $"{Wakes:N0}/s";
    public MediaBrush WattsHeat => HeatOf(IsGroup ? 0 : Watts, Totals.Watts);
    public MediaBrush CpuHeat => HeatOf(IsGroup ? 0 : Cpu, Totals.Cpu);
    public MediaBrush GpuHeat => HeatOf(IsGroup ? 0 : Gpu, Totals.Gpu);
    public MediaBrush MemoryHeat => HeatOf(IsGroup ? 0 : Memory, Totals.Memory);
    // A little writing goes on all the time: below 1 MB/s together it is no share worth a color.
    public MediaBrush DiskHeat => HeatOf(IsGroup ? 0 : Disk, Math.Max(1, Totals.Disk));
    public MediaBrush NetworkHeat => HeatOf(IsGroup ? 0 : Network ?? 0, Math.Max(0.1, Totals.Network ?? 0));
    public MediaBrush WakesHeat => HeatOf(IsGroup ? 0 : Wakes, Math.Max(1000, Totals.Wakes));

    // For screen readers.
    public string Label => $"{Name} {CountText}{(IsPaused ? ", paused" : "")}, {WattsText}, CPU {CpuText}, GPU {GpuText}, {MemoryText}, disk {DiskText}{(Network is null ? "" : $", network {NetworkText}")}, {Wakes:N0} wake-ups a second";

    public string ToolTipText => string.Join(Environment.NewLine, new[]
    {
        IsProcess ? $"{Name}, PID {ProcessId}" : IsGroup ? Key == ProcessRows.AppsKey ? "Everything with a window" : "Works without a window, or with an icon near the clock" : Name,
        FileName.Length > 0 ? $"File: {FileName}" : null,
        Origin.Length > 0 ? $"Started by {Origin}" : null,
        ScriptCount > 0 ? $"With {ScriptCount} {(ScriptCount == 1 ? "script" : "scripts")} started in it" : null,
        TimeText.Length > 0 ? $"Closing it now: about {AppUsageRow.FormatMinutes(ExtraTime)} more on battery" : null,
        IsRestless ? $"Does almost nothing, but wakes the processor {Wakes:N0} times a second. That costs battery too." : null,
        IsPaused ? "Paused: it does nothing until you continue it" : null,
        IsRemembered ? "Runs in Efficiency mode on battery" : IsEfficient ? "Runs in Efficiency mode" : null,
        IsHardware ? "Drivers answering the network, disk, screen or USB. Open Details to see which ones." : IsProcess || IsGroup ? null : "Double-click for its history. Right-click for more."
    }.Where(line => line is not null));

    // For the commands and pages that work with apps.
    public AppUsageRow ToApp() => new(Name, Cpu, 0, TimeSpan.Zero, 0, 0, !IsHardware && !IsGroup) { IsEfficient = IsEfficient, IsRemembered = IsRemembered };

    // The square root, so that small shares still show.
    public static MediaBrush HeatOf(double value, double total) => Heat[total <= 0 || value <= 0 ? 0 : (int)Math.Round(Math.Sqrt(Math.Min(1, value / total)) * HeatSteps)];
}

public static class ProcessRows
{
    public const string AppsKey = "\0apps", BackgroundKey = "\0background";

    // Apps by the chosen column, each followed by its processes when it is open. With isGrouped, scripts count for the terminal or editor they were started in. Equal ones go by name, so they do not change places at every reading. With withWindow, the processes that have one, it is two groups with a line above each; there expanded holds the closed ones.
    public static IReadOnlyList<ProcessRow> Build(IReadOnlyList<ProcessUsageInfo> usage, Func<double, double, double> wattsOf, IReadOnlyDictionary<string, TimeSpan> extraTimes, ProcessColumn sort, bool isAscending, string filter, IReadOnlySet<string> expanded, double totalCpu, bool isGrouped = false, IReadOnlySet<int>? withWindow = null, Func<IEnumerable<int>, IReadOnlyList<float>>? trendOf = null)
    {
        filter = filter.Trim();
        var totals = new ProcessTotals(wattsOf(totalCpu, usage.Sum(process => process.GpuPercent)), totalCpu, usage.Sum(process => process.GpuPercent), usage.Sum(process => (double)process.MemoryBytes), usage.Sum(process => process.DiskSpeed), NetworkOf(usage), usage.Sum(process => process.Wakes));
        var rows = new List<ProcessRow>();
        (ProcessRow Row, ProcessUsageInfo[] Running)[] apps = Sort(Group(usage, isGrouped)
            .Where(app => Contains(app.Key) || app.Any(IsFound))
            .Select(app =>
            {
                // Without a start time it has ended since the last reading: its work counts, but nothing runs any more.
                ProcessUsageInfo[] all = app.Where(process => process.Started != default).ToArray();
                // The filter found some of its processes, not the app: only those are shown below it.
                bool isPart = !Contains(app.Key);
                ProcessUsageInfo[] running = isPart ? all.Where(IsFound).ToArray() : all;
                string[] names = app.Select(process => process.Name).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
                double cpu = app.Sum(process => process.CpuPercent), gpu = Math.Min(100, app.Sum(process => process.GpuPercent));
                return (Row: new ProcessRow(app.Key, app.Key, 0, 0, all.Length, wattsOf(cpu, gpu), TimeSpan.FromTicks(names.Sum(name => extraTimes.GetValueOrDefault(name).Ticks)), cpu, gpu, all.Sum(process => process.MemoryBytes), app.Sum(process => process.DiskSpeed), totals)
                {
                    IsExpanded = all.Length > 1 && (isPart || expanded.Contains(app.Key)),
                    Network = NetworkOf(app),
                    Wakes = app.Sum(process => process.Wakes),
                    ScriptCount = all.Count(process => !process.Name.Equals(app.Key, StringComparison.OrdinalIgnoreCase)),
                    Apps = names,
                    Trend = trendOf?.Invoke(all.Select(process => process.ProcessId)) ?? [],
                    Origin = all.Where(process => process.Name.Equals(app.Key, StringComparison.OrdinalIgnoreCase)).Select(process => process.Origin).FirstOrDefault(origin => origin.Length > 0) ?? string.Empty
                }, Running: running);
            }), item => item.Row, sort, isAscending).ToArray();
        if (withWindow is null)
        {
            AddApps(apps);
            return rows;
        }

        ILookup<bool, (ProcessRow Row, ProcessUsageInfo[] Running)> groups = apps.ToLookup(app => app.Running.Any(process => withWindow.Contains(process.ProcessId)));
        AddGroup(AppsKey, "Apps", groups[true].ToArray());
        AddGroup(BackgroundKey, "Background processes", groups[false].ToArray());
        return rows;

        void AddGroup(string key, string name, (ProcessRow Row, ProcessUsageInfo[] Running)[] members)
        {
            if (members.Length == 0)
            {
                return;
            }

            bool isOpen = filter.Length > 0 || !expanded.Contains(key);
            rows.Add(new ProcessRow(key, name, 0, 0, members.Length, members.Sum(app => app.Row.Watts), TimeSpan.Zero, members.Sum(app => app.Row.Cpu), members.Sum(app => app.Row.Gpu), members.Sum(app => app.Row.Memory), members.Sum(app => app.Row.Disk), totals)
            {
                IsGroup = true,
                IsExpanded = isOpen,
                Network = members.Any(app => app.Row.Network.HasValue) ? members.Sum(app => app.Row.Network) : null,
                Wakes = members.Sum(app => app.Row.Wakes),
                Trend = trendOf?.Invoke(members.SelectMany(app => app.Running).Select(process => process.ProcessId)) ?? []
            });
            if (isOpen)
            {
                AddApps(members);
            }
        }

        void AddApps((ProcessRow Row, ProcessUsageInfo[] Running)[] members)
        {
            foreach ((ProcessRow app, ProcessUsageInfo[] running) in members)
            {
                rows.Add(app);
                if (app.IsExpanded)
                {
                    rows.AddRange(Sort(running.Select(process => new ProcessRow($"{app.Key}\0{process.ProcessId}", process.Name, process.ProcessId, process.Started.ToFileTime(), 1, wattsOf(process.CpuPercent, process.GpuPercent), TimeSpan.Zero, process.CpuPercent, process.GpuPercent, process.MemoryBytes, process.DiskSpeed, totals) { Origin = process.Origin, Part = process.Site.Length > 0 ? process.Site : process.Part, Network = process.NetworkSpeed, Wakes = process.Wakes, Trend = trendOf?.Invoke([process.ProcessId]) ?? [] }),
                        row => row, sort == ProcessColumn.Time ? ProcessColumn.Watts : sort, isAscending));
                }
            }
        }

        static double? NetworkOf(IEnumerable<ProcessUsageInfo> processes) => processes.Any(process => process.NetworkSpeed.HasValue) ? processes.Sum(process => process.NetworkSpeed) : null;
        bool Contains(string name) => name.Contains(filter, StringComparison.OrdinalIgnoreCase);
        bool IsFound(ProcessUsageInfo process) => Contains(process.Name) || Contains(process.Part) || Contains(process.Site) || process.ProcessId.ToString() == filter;
    }

    public static IEnumerable<IGrouping<string, ProcessUsageInfo>> Group(IReadOnlyList<ProcessUsageInfo> usage, bool isGrouped)
    {
        // A terminal that is closed by now cannot stand for its scripts.
        HashSet<string> running = isGrouped ? usage.Where(process => process.Started != default).Select(process => process.Name).ToHashSet(StringComparer.OrdinalIgnoreCase) : [];
        return usage.GroupBy(process => running.Contains(process.Starter) ? process.Starter : process.Name, StringComparer.OrdinalIgnoreCase);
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
            ProcessColumn.Network => Math.Round(rowOf(item).Network ?? 0, 3),
            ProcessColumn.Wakes => Math.Round(rowOf(item).Wakes),
            _ => rowOf(item).Memory >> 20
        };

        return (isAscending ? items.OrderBy(Value) : items.OrderByDescending(Value))
            // Whole percents: the many apps that do next to nothing would swap places all the time.
            .ThenByDescending(item => column == ProcessColumn.Cpu ? 0 : Math.Round(rowOf(item).Cpu))
            .ThenBy(item => rowOf(item).Name, StringComparer.CurrentCultureIgnoreCase)
            .ThenBy(item => rowOf(item).ProcessId);
    }
}

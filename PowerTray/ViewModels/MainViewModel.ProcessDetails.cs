using System.Collections.ObjectModel;
using System.IO;
using System.Windows.Input;
using PowerTray.Controls;
using PowerTray.Models;
using PowerTray.Services;

namespace PowerTray.ViewModels;

public sealed record PriorityChoice(uint Value, string Name)
{
    // What the closed box shows.
    public override string ToString() => Name;
}

// The chosen line of the process list in detail, its priority, and pausing it.
public sealed partial class MainViewModel
{
    private const int ShownNames = 4;
    private readonly PausedApps _pausedApps = new();
    private bool _isProcessDetailsOpen;
    private string _detailsKey = string.Empty;
    private uint? _detailsPriority;
    private ICommand? _toggleProcessDetailsCommand;
    private ICommand? _pauseProcessCommand;

    public static IReadOnlyList<PriorityChoice> Priorities { get; } =
    [
        new(0x40, "Low"), new(0x4000, "Below normal"), new(0x20, "Normal"), new(0x8000, "Above normal"), new(0x80, "High")
    ];

    public ICommand ToggleProcessDetailsCommand => _toggleProcessDetailsCommand ??= new RelayCommand(() => IsProcessDetailsOpen = !IsProcessDetailsOpen);

    public bool IsProcessDetailsOpen
    {
        get => _isProcessDetailsOpen;
        set
        {
            if (SetProperty(ref _isProcessDetailsOpen, value))
            {
                // The columns make room for it.
                OnPropertyChanged(nameof(ShowGpuColumn));
                OnPropertyChanged(nameof(ShowDiskColumn));
                OnPropertyChanged(nameof(ShowWakesColumn));
                RefreshProcesses();
            }
        }
    }

    public string ProcessDetailsTitle => (CanShowSelected ? SelectedProcess?.Row.Name : null) ?? "Choose a line in the list";
    public IReadOnlyList<LiveFact> ProcessFacts { get; private set; } = [];
    public IReadOnlyList<GraphPoint> ProcessPoints { get; private set; } = [];
    public double ProcessGraphMaximum { get; private set; } = 25;
    public string ProcessCpuText => (CanShowSelected ? SelectedProcess?.Row.CpuText : null) ?? string.Empty;
    // Its memory, GPU, disk and network use as small graphs.
    public ObservableCollection<RowItem<LiveCard>> ProcessCards { get; } = [];
    public string? ProcessFile { get; private set; }
    public bool HasProcessFile => ProcessFile is not null;
    public bool CanSetPriority { get; private set; }
    public string PriorityToolTip => SelectedProcess?.Row.IsEfficient == true ? "Efficiency mode sets it to low. Choose Normal speed first."
        : "Who gets the CPU first when many programs want it. It lasts until the program closes. To keep it, right-click the line and choose Priority.";

    // Null when its processes have different ones, or Windows does not tell.
    public uint? SelectedPriority
    {
        get => _detailsPriority;
        set
        {
            if (value is not { } priority || priority == _detailsPriority || SelectedProcess?.Row is not { IsGroup: false } row)
            {
                return;
            }

            (int Id, long StartFileTime)[] processes = ProcessesOf(row);
            int changed = processes.Count(process => EfficiencyModeService.SetPriority(process, priority));
            StatusMessage = changed == processes.Length ? $"Priority of {row.Name} changed." : $"Windows allowed the change for {changed} of {processes.Length} processes of {row.Name}.";
            RefreshProcessDetails();
        }
    }

    public bool CanPauseSelected => SelectedProcess?.Row is { } row && (row.IsPaused || CanPause(row));
    public string PauseSelectedText => SelectedProcess?.Row.IsPaused == true ? "Continue" : "Pause";
    public string PauseToolTip => PausedApps.IsSupported
        ? "Stops the chosen app or process where it is, without losing work. Its window does not answer until you continue it. It goes on by itself when PowerTray closes."
        : "Pausing needs Windows 11.";

    // The given line of the list, or the chosen one.
    public ICommand PauseProcessCommand => _pauseProcessCommand ??= new RelayCommand(parameter =>
    {
        if ((parameter as ProcessRow ?? SelectedProcess?.Row) is { } row)
        {
            if (row.IsPaused)
            {
                ContinueProcesses(row.Name, ProcessesOf(row));
            }
            else if (CanPause(row))
            {
                PauseProcesses(row.Name, ProcessesOf(row));
            }
        }
    });

    public static bool CanPause(ProcessRow row) => PausedApps.IsSupported && row.CanEnd;

    private void PauseProcesses(string name, IReadOnlyList<(int Id, long StartFileTime)> processes)
    {
        int paused = _pausedApps.Add(processes);
        LogService.Info($"Paused {paused} of {processes.Count} processes of {name}.");
        Notify(paused == 0 ? $"Windows does not allow PowerTray to pause {name}." : $"{name} is paused. Choose it on the Live tab and click Continue to let it go on.");
        RefreshProcesses();
    }

    private void ContinueProcesses(string name, IReadOnlyList<(int Id, long StartFileTime)> processes)
    {
        _pausedApps.Remove(processes);
        Notify($"{name} goes on.");
        RefreshProcesses();
    }

    // The processes behind a line: one, or all of the app with the scripts started in it.
    private (int Id, long StartFileTime)[] ProcessesOf(ProcessRow row) => InfosOf(row).Select(process => (process.ProcessId, process.Started.ToFileTime())).ToArray();

    private ProcessUsageInfo[] InfosOf(ProcessRow row) => (row.IsProcess
        ? _processStatsService.Usage.Where(process => process.ProcessId == row.ProcessId && process.Started != default && process.Started.ToFileTime() == row.StartFileTime)
        : ProcessRows.Group(_processStatsService.Usage, GroupsScripts).Where(app => app.Key.Equals(row.Name, StringComparison.OrdinalIgnoreCase)).SelectMany(app => app).Where(process => process.Started != default)).ToArray();

    private void RefreshProcessDetails()
    {
        if (!IsProcessDetailsOpen)
        {
            return;
        }

        ProcessRow? row = CanShowSelected ? SelectedProcess?.Row : null;
        ProcessUsageInfo[] processes = row is null ? [] : InfosOf(row).OrderBy(process => process.Started).ToArray();
        if (row is not null && row.Key != _detailsKey)
        {
            ProcessFile = processes.Select(process => ProcessReader.ReadImagePath(process.ProcessId)).FirstOrDefault(File.Exists);
        }

        _detailsKey = row?.Key ?? string.Empty;
        ProcessFile = row is null ? null : ProcessFile;
        HashSet<int> ids = processes.Select(process => process.ProcessId).ToHashSet();
        ProcessPoints = processes.Length == 0 ? [] : _processStatsService.GetRecent(ProcessReading.Cpu, ids, processes[0].Started);
        ProcessGraphMaximum = ScaleFor(ProcessPoints.Select(point => point.Value), ProcessScales);
        UpdateItems(ProcessCards, processes.Length == 0 ? [] : new[]
        {
            Card(MemoryCard, ProcessReading.Memory, row!.MemoryText, MegabyteScales), Card(GpuCard, ProcessReading.Gpu, row.GpuText, ProcessScales),
            Card(DiskCard, ProcessReading.Disk, row.DiskText, SpeedScales), Card(NetworkCard, ProcessReading.Network, row.NetworkText, SpeedScales)
        }.OfType<LiveCard>());
        ProcessFacts = row is null ? [] : DescribeProcesses(row, processes, ids).Where(fact => fact.Text.Length > 0).ToArray();
        uint[] priorities = processes.Select(process => EfficiencyModeService.GetPriority((process.ProcessId, process.Started.ToFileTime()))).Distinct().ToArray();
        _detailsPriority = priorities is [> 0 and var only] ? only : null;
        CanSetPriority = row is { CanEnd: true, IsEfficient: false } && priorities.Any(priority => priority > 0);
        foreach (string property in new[]
        {
            nameof(ProcessDetailsTitle), nameof(ProcessFacts), nameof(ProcessPoints), nameof(ProcessCpuText), nameof(ProcessGraphMaximum), nameof(ProcessFile), nameof(HasProcessFile),
            nameof(SelectedPriority), nameof(CanSetPriority), nameof(PriorityToolTip)
        })
        {
            OnPropertyChanged(property);
        }

        // Without the helper service nothing is known about the network.
        LiveCard? Card(string kind, ProcessReading reading, string text, double[] scales)
        {
            IReadOnlyList<GraphPoint> points = _processStatsService.GetRecent(reading, ids, processes[0].Started);
            return !IsCardShown(kind) || (points.Count > 0 && points.All(point => point.Value is null)) ? null
                : new LiveCard(kind, kind, text.Length > 0 ? text : "0", string.Empty, points, 0, ScaleFor(points.Select(point => point.Value), scales), string.Empty, "N0") { Period = AppUsageHistoryService.RecentPeriod };
        }
    }

    private static readonly double[] ProcessScales = [5, 10, 25, 50, 100];
    private static readonly double[] MegabyteScales = [50, 100, 250, 500, 1000, 2000, 4000, 8000, 16000, 32000, 64000, 128000];

    private IEnumerable<LiveFact> DescribeProcesses(ProcessRow row, ProcessUsageInfo[] processes, HashSet<int> ids)
    {
        if (processes.Length == 0)
        {
            foreach (LiveFact fact in row.IsHardware ? DescribeDrivers() : [new("State", "ended")])
            {
                yield return fact;
            }

            yield break;
        }

        yield return new(processes.Length == 1 ? "PID" : "Processes", processes.Length == 1 ? $"{processes[0].ProcessId}" : $"{processes.Length}");
        yield return new("Running since", processes[0].Started.ToString(processes[0].Started.Date == DateTime.Today ? "HH:mm:ss" : "d MMM HH:mm"));
        yield return new("Started by", processes[0].Origin);
        yield return new("Site", processes.Length == 1 ? processes[0].Site : "");
        yield return new("Busiest sites now", processes.Length == 1 ? "" : string.Join(", ", processes.Where(process => process.Site.Length > 0).GroupBy(process => process.Site).Select(site => (site.Key, Percent: site.Sum(process => process.CpuPercent + process.GpuPercent)))
            .Where(site => site.Percent >= 0.05).OrderByDescending(site => site.Percent).Take(3).Select(site => $"{site.Key} {site.Percent:N1}%")));
        yield return new("Wakes the CPU", $"{row.Wakes:N0} times a second");
        yield return new("NPU", processes.Sum(process => process.NpuPercent) is >= 0.05 and { } npu ? $"{npu:N1}%" : "");
        // A number can belong to a newer process by now, which then did not start this one.
        yield return new("It started", Names(_processStatsService.Usage.Where(child => !ids.Contains(child.ProcessId) && processes.Any(parent => parent.ProcessId == child.ParentId && parent.Started <= child.Started)).Select(child => child.Name)));
        TcpConnection[] connections = TcpConnections.ReadAll().Where(connection => ids.Contains(connection.ProcessId)).ToArray();
        yield return new("Connected to", Names(connections.Where(connection => connection.IsConnected).Select(connection => connection.Remote.ToString()).OrderBy(remote => remote)));
        yield return new("Waiting on port", Names(connections.Where(connection => connection.IsWaiting).Select(connection => connection.Local.Port).Distinct().Order().Select(port => $"{port}")));
        yield return new("File", ProcessFile ?? string.Empty);
    }

    // "chrome (3), node and 2 more"
    private static string Names(IEnumerable<string> names)
    {
        string[] groups = names.GroupBy(name => name).OrderByDescending(group => group.Count()).Select(group => group.Count() > 1 ? $"{group.Key} ({group.Count()})" : group.Key).ToArray();
        return string.Join(", ", groups.Take(ShownNames)) + (groups.Length > ShownNames ? $" and {groups.Length - ShownNames} more" : "");
    }
}

using System.Collections.Concurrent;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Text.Json;
using Microsoft.Win32.SafeHandles;
using PowerTray.Controls;
using PowerTray.Models;

namespace PowerTray.Services;

// What else goes into the history with the processes. SlowedShare: the part of the time in which the CPU slowed itself down because of the heat.
public readonly record struct SystemReadings(double? DiskSpeed = null, double? NetworkSpeed = null, double? Temperature = null, double SlowedShare = 0, double? MemoryPercent = null);

public enum ProcessReading
{
    Cpu,
    Gpu,
    Memory,
    Disk,
    Network
}

public sealed class ProcessStatsService
{
    private const string GpuEngineCategoryName = "GPU Engine";
    // They start most programs, so naming them would say nothing.
    internal static readonly HashSet<string> SilentParents = new(StringComparer.OrdinalIgnoreCase) { "services", "wininit", "winlogon", "userinit", "smss", "csrss", "sihost", "svchost", "explorer" };
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web) { WriteIndented = true };
    private static readonly TimeSpan MaxSampleGap = TimeSpan.FromMinutes(3);
    private readonly ProcessReader _processReader = new();
    private Dictionary<int, ProcessCpuSnapshot> _previousProcesses = [];
    private long _previousBusyTicks;
    private long _previousTotalTicks;
    private long _previousInterruptTicks;
    private InstanceDataCollection? _previousGpuSamples;
    private IReadOnlyDictionary<int, long>? _previousNetworkBytes;
    // File name to shown name. The window reads it while the next reading adds to it.
    // By the whole path: two programs can have the same file name. By the file name alone for the well-known ones.
    private readonly ConcurrentDictionary<string, string> _friendlyNameCache = new(StringComparer.OrdinalIgnoreCase);
    private DateTimeOffset _previousSample = DateTimeOffset.Now;
    private DateTimeOffset _lastEnergySave = DateTimeOffset.MinValue;
    private EnergyHistoryState _energyState = new();
    private bool _energyStateLoaded;
    private readonly object _energySync = new();
    // One value per process for every ProcessReading, only of those that did something. Null where it was not read.
    private readonly List<(DateTimeOffset At, Dictionary<int, float>?[] Values)> _recentReadings = [];
    private bool _gpuCountersUnavailableLogged;
    private bool? _lastPluggedIn;

    private readonly string _dataFolder;

    private string EnergyHistoryPath => Path.Combine(_dataFolder, "energy-history.json");

    public AppUsageHistoryService UsageHistory { get; }

    public ProcessStatsService(string? dataFolder = null)
    {
        _dataFolder = dataFolder ?? LogService.AppDataRoot;
        UsageHistory = new AppUsageHistoryService(_dataFolder);
    }

    // Of the whole GPU, by its busiest engine as in Task Manager. Null until there are two readings.
    public double? GpuPercent { get; private set; }
    // Null without an NPU, and until there are two readings.
    public double? NpuPercent { get; private set; }

    // The running processes by the name in the lists.
    public ILookup<string, AppProcess> Processes { get; private set; } = Array.Empty<AppProcess>().ToLookup(_ => string.Empty);

    // Every line of the last reading: one per process, one for the hardware, and what processes did that ended meanwhile (without a start time).
    public IReadOnlyList<ProcessUsageInfo> Usage { get; private set; } = [];
    public int ThreadCount { get; private set; }

    // What a few processes did together in the last 10 minutes, for the graphs of a chosen one: percent, megabytes, or megabytes per second.
    public IReadOnlyList<GraphPoint> GetRecent(ProcessReading reading, IReadOnlySet<int> processIds, DateTime since)
    {
        lock (_recentReadings)
        {
            // Windows reuses process numbers: before its start it was another one.
            return _recentReadings.Where(read => read.At >= since)
                .Select(read => new GraphPoint(read.At, read.Values[(int)reading] is { } values ? processIds.Sum(id => (double)values.GetValueOrDefault(id)) : null)).ToArray();
        }
    }

    // The last readings of a few processes together, for a tiny graph. Empty when they did nothing.
    public Func<IEnumerable<int>, IReadOnlyList<float>> GetTrends(int readings, ProcessReading reading = ProcessReading.Cpu)
    {
        Dictionary<int, float>?[] last;
        lock (_recentReadings)
        {
            last = _recentReadings.TakeLast(readings).Select(read => read.Values[(int)reading]).ToArray();
        }

        return processIds =>
        {
            var values = new float[last.Length];
            bool isIdle = true;
            foreach (int id in processIds)
            {
                for (int i = 0; i < last.Length; i++)
                {
                    if (last[i]?.TryGetValue(id, out float value) == true)
                    {
                        values[i] += value;
                        isIdle = false;
                    }
                }
            }

            // Always the same empty one, so that the rows of idle apps stay equal and are not drawn again.
            return isIdle ? [] : values;
        };
    }

    // Set by the owner: only a program with a window hears from Windows about locking.
    public bool IsLocked { get; set; }
    public string? Mode { get; set; }
    // The counters of the graphics chip cost more than most other readings.
    public bool ReadsGpu { get; set; } = true;

    private Dictionary<int, GpuProcessUsage> ForgetGpu()
    {
        _previousGpuSamples = null;
        GpuPercent = null;
        NpuPercent = null;
        return [];
    }

    public void Suspend()
    {
        ForgetGpu();
        Dictionary<int, ProcessCpuSnapshot> processes = _previousProcesses;
        _previousProcesses = [];
        foreach (ProcessCpuSnapshot process in processes.Values)
        {
            process.Handle?.Dispose();
        }
    }

    public void Flush()
    {
        UsageHistory.Flush();
        lock (_energySync)
        {
            if (_energyStateLoaded)
            {
                SaveEnergyStateIfNeeded(DateTimeOffset.Now, force: true);
            }
        }
    }

    public (double OverallCpuPercent, IReadOnlyList<ProcessUsageInfo> TopCpu, IReadOnlyList<ProcessUsageInfo> TopGpu, IReadOnlyList<ProcessUsageInfo> EnergyImpact) Sample(BatteryStatus battery, double? gpuPercent, SystemReadings system = default, IReadOnlyDictionary<int, long>? networkBytes = null)
    {
        lock (_energySync)
        {
            EnsureEnergyStateLoaded();
        }

        (long busyTicks, long totalTicks) = ProcessReader.ReadSystemTicks();
        long interruptTicks = ProcessReader.ReadInterruptTicks();
        IReadOnlyList<RawProcess> processes = _processReader.ReadAll();
        DateTimeOffset now = DateTimeOffset.Now;
        DateTimeOffset start = _previousSample;
        double elapsedSeconds = (now - start).TotalSeconds;
        double tickSpan = totalTicks - _previousTotalTicks;
        // After a pause or sleep there is no usable "before": this sample only starts a new measurement.
        bool hasBaseline = _previousProcesses.Count > 0 && tickSpan > 0 && elapsedSeconds > 0 && elapsedSeconds < MaxSampleGap.TotalSeconds;
        Dictionary<int, GpuProcessUsage> gpuUsageByPid = ReadsGpu ? SampleGpuUsageByPid() : ForgetGpu();
        gpuPercent ??= GpuPercent;
        var current = new Dictionary<int, ProcessCpuSnapshot>(processes.Count);
        var usage = new List<ProcessUsageInfo>(processes.Count);
        double processCpu = 0;
        IReadOnlyDictionary<int, long>? previousNetworkBytes = _previousNetworkBytes;
        _previousNetworkBytes = networkBytes;

        foreach (RawProcess process in processes)
        {
            bool known = _previousProcesses.TryGetValue(process.Id, out ProcessCpuSnapshot previous) && previous.StartFileTime == process.StartFileTime;
            // A process that started since the last sample did all of its work in this interval.
            double cpuPercent = hasBaseline
                ? Math.Clamp((process.CpuTicks - (known ? previous.CpuTicks : 0)) / tickSpan * 100d, 0, 100)
                : 0;
            processCpu += cpuPercent;
            ProcessCpuSnapshot snapshot = known ? previous with { CpuTicks = process.CpuTicks, DiskBytes = process.DiskBytes, Wakes = process.Wakes } : Identify(process, current);
            string name = snapshot.Name;
            current[process.Id] = snapshot;
            gpuUsageByPid.TryGetValue(process.Id, out GpuProcessUsage gpuUsage);
            string site = Sites.Find(process.ParentId, snapshot.Page, DateTimeOffset.Now);
            if (site.Length > 0)
            {
                Sites.Count(name, site, (cpuPercent + gpuUsage.Percent) * elapsedSeconds);
            }

            usage.Add(new ProcessUsageInfo
            {
                ProcessId = process.Id,
                ParentId = process.ParentId,
                Name = name,
                CpuPercent = cpuPercent,
                GpuPercent = gpuUsage.Percent,
                GpuEngine = gpuUsage.Engine ?? string.Empty,
                NpuPercent = gpuUsage.NpuPercent,
                MemoryBytes = process.MemoryBytes,
                // shortcut: what a process does between the last reading and its end is not counted, read it from its handle if short jobs matter.
                DiskSpeed = hasBaseline ? Math.Max(0, process.DiskBytes - (known ? previous.DiskBytes : 0)) / DiskAndNetwork.Megabyte / elapsedSeconds : 0,
                // shortcut: a thread that ended takes its count with it, so such a reading is too low. Remember the count of every thread if that ever matters.
                Wakes = hasBaseline ? Math.Max(0, process.Wakes - (known ? previous.Wakes : 0)) / elapsedSeconds : 0,
                NetworkSpeed = hasBaseline && networkBytes is not null && previousNetworkBytes is not null
                    ? Math.Max(0, networkBytes.GetValueOrDefault(process.Id) - previousNetworkBytes.GetValueOrDefault(process.Id)) / DiskAndNetwork.Megabyte / elapsedSeconds
                    : null,
                Started = process.StartFileTime > 0 ? DateTime.FromFileTime(process.StartFileTime) : default,
                Origin = snapshot.Origin,
                Starter = snapshot.Starter,
                Part = snapshot.Part,
                Site = site
            });
        }

        Processes = usage.ToLookup(process => process.Name, process => new AppProcess(process.ProcessId, process.CpuPercent, process.MemoryBytes, process.Started, process.Origin) { Part = process.Site.Length > 0 ? process.Site : process.Part }, StringComparer.OrdinalIgnoreCase);
        // What a process did between the last reading and its end would otherwise have no name. A process that lived only in between still has none.
        foreach ((int id, ProcessCpuSnapshot ended) in _previousProcesses.Where(process => !current.TryGetValue(process.Key, out ProcessCpuSnapshot now) || now.StartFileTime != process.Value.StartFileTime))
        {
            if (hasBaseline && ended.Handle is not null && ProcessReader.ReadCpuTicks(ended.Handle) is { } ticks && ticks > ended.CpuTicks)
            {
                double cpuPercent = Math.Clamp((ticks - ended.CpuTicks) / tickSpan * 100d, 0, 100);
                processCpu += cpuPercent;
                usage.Add(new ProcessUsageInfo { ProcessId = id, Name = ended.Name, CpuPercent = cpuPercent, Starter = ended.Starter, Part = ended.Part });
            }

            ended.Handle?.Dispose();
        }

        double interrupts = hasBaseline ? Math.Clamp((interruptTicks - _previousInterruptTicks) / tickSpan * 100d, 0, 100) : 0;
        _previousInterruptTicks = interruptTicks;
        if (interrupts > 0)
        {
            processCpu += interrupts;
            usage.Add(new ProcessUsageInfo { Name = ProcessUsageInfo.InterruptsName, CpuPercent = interrupts });
        }

        Usage = usage;
        lock (_recentReadings)
        {
            _recentReadings.RemoveAll(reading => reading.At < now - AppUsageHistoryService.RecentPeriod || reading.At > now);
            if (hasBaseline)
            {
                _recentReadings.Add((now,
                [
                    ValuesOf(process => process.CpuPercent, 0.05),
                    ValuesOf(process => process.GpuPercent, 0.05),
                    ValuesOf(process => process.MemoryBytes / DiskAndNetwork.Megabyte, 1),
                    ValuesOf(process => process.DiskSpeed, 0.001),
                    networkBytes is null || previousNetworkBytes is null ? null : ValuesOf(process => process.NetworkSpeed ?? 0, 0.001)
                ]));
            }
        }

        ThreadCount = processes.Sum(process => process.Threads);
        double overallCpu = hasBaseline ? Math.Clamp((busyTicks - _previousBusyTicks) / tickSpan * 100d, 0, 100) : 0;
        _previousProcesses = current;
        _previousBusyTicks = busyTicks;
        _previousTotalTicks = totalTicks;
        _previousSample = now;
        if (hasBaseline)
        {
            UsageHistory.Record(BuildUsageSlice(usage, start, elapsedSeconds, overallCpu, Math.Max(0, overallCpu - processCpu), battery, gpuPercent) with { Mode = Mode, Away = IsLocked || ScreenBrightness.IsOff, DiskSpeed = system.DiskSpeed, NetworkSpeed = system.NetworkSpeed, Temperature = system.Temperature, SlowedSeconds = system.SlowedShare * elapsedSeconds, MemoryPercent = system.MemoryPercent });
            lock (_energySync)
            {
                UpdateEnergyHistory(usage, elapsedSeconds, now, battery, overallCpu, gpuPercent);
            }
        }

        IReadOnlyList<ProcessUsageInfo> topCpu = usage.OrderByDescending(p => p.CpuPercent).Take(10).ToArray();
        IReadOnlyList<ProcessUsageInfo> topGpu = usage
            .Where(p => p.GpuPercent >= 0.05)
            .OrderByDescending(p => p.GpuPercent)
            .Take(10)
            .ToArray();
        IReadOnlyList<ProcessUsageInfo> energy = BuildEnergyImpactList(usage).Take(5).ToArray();
        return (overallCpu, topCpu, topGpu, energy);

        Dictionary<int, float> ValuesOf(Func<ProcessUsageInfo, double> value, double least) => usage
            .Where(process => process.Started != default && value(process) >= least).ToDictionary(process => process.ProcessId, process => (float)value(process));
    }

    private static UsageSlice BuildUsageSlice(IReadOnlyList<ProcessUsageInfo> usage, DateTimeOffset start, double seconds, double overallCpu, double otherCpu, BatteryStatus battery, double? gpuPercent)
    {
        var apps = new Dictionary<string, double>(StringComparer.OrdinalIgnoreCase);
        foreach (ProcessUsageInfo process in usage.Where(process => process.CpuPercent > 0))
        {
            apps[process.Name] = apps.GetValueOrDefault(process.Name) + process.CpuPercent * seconds;
        }

        if (otherCpu > 0)
        {
            // Processes that started and ended between two readings.
            apps[AppUsageHistoryService.OtherName] = otherCpu * seconds;
        }

        double drainWattHours = !battery.IsPluggedIn && battery.ChargeRateWatts is < -0.05
            ? -battery.ChargeRateWatts.Value * seconds / 3600d
            : 0;
        Dictionary<string, double> gpuApps = usage
            .Where(process => process.GpuPercent > 0)
            .GroupBy(process => process.Name, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(app => app.Key, app => Math.Min(100, app.Sum(process => process.GpuPercent)) * seconds, StringComparer.OrdinalIgnoreCase);
        Dictionary<string, double> diskApps = usage
            .Where(process => process.DiskSpeed > 0)
            .GroupBy(process => process.Name, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(app => app.Key, app => app.Sum(process => process.DiskSpeed) * seconds, StringComparer.OrdinalIgnoreCase);
        Dictionary<string, double> memory = usage
            .GroupBy(process => process.Name, StringComparer.OrdinalIgnoreCase)
            .Select(app => (app.Key, Megabytes: app.Sum(process => process.MemoryBytes) / DiskAndNetwork.Megabyte))
            .Where(app => app.Megabytes >= AppUsageHistoryService.LeastMemory)
            .ToDictionary(app => app.Key, app => app.Megabytes * seconds, StringComparer.OrdinalIgnoreCase);
        Dictionary<string, string> starters = ProcessRows.Group(usage.Where(process => process.CpuPercent > 0 || process.Starter.Length == 0).ToArray(), isGrouped: true)
            .SelectMany(app => app.Where(process => process.Name != app.Key).Select(process => (process.Name, app.Key)))
            .DistinctBy(script => script.Name, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(script => script.Name, script => script.Key, StringComparer.OrdinalIgnoreCase);
        ILookup<string, ProcessUsageInfo> parts = usage.Where(process => process.Part.Length > 0).ToLookup(process => BrowserParts.KeyOf(process.Name, process.Part), StringComparer.OrdinalIgnoreCase);
        Dictionary<string, double>? PartsOf(Func<ProcessUsageInfo, double> amount) => parts.Count == 0 ? null : parts
            .Select(part => (part.Key, Used: Math.Min(100, part.Sum(amount)) * seconds)).Where(part => part.Used > 0).ToDictionary(part => part.Key, part => part.Used, StringComparer.OrdinalIgnoreCase);
        return new UsageSlice(start, seconds, !battery.IsPluggedIn, overallCpu, gpuPercent, drainWattHours, apps, gpuApps, ScreenBrightness.Percent, WattsEstimated: battery.IsWattsEstimated, AppDiskMegabytes: diskApps, Starters: starters.Count > 0 ? starters : null, AppMemory: memory,
            PartCpuSeconds: PartsOf(process => process.CpuPercent), PartGpuSeconds: PartsOf(process => process.GpuPercent));
    }

    // The running processes behind one name in the lists, with their start time because Windows reuses process numbers.
    public IReadOnlyList<(int Id, long StartFileTime)> FindProcesses(string name) => _previousProcesses
        .Where(process => process.Value.Name.Equals(name, StringComparison.OrdinalIgnoreCase))
        .Select(process => (process.Key, process.Value.StartFileTime))
        .ToArray();

    public IReadOnlySet<string> RunningNames => _previousProcesses.Values.Select(process => process.Name).ToHashSet(StringComparer.OrdinalIgnoreCase);

    // The name in the lists of a program file, without its ending. Null when it has not run yet.
    public string? FindName(string fileName) => _friendlyNameCache.GetValueOrDefault(fileName) ??
        _friendlyNameCache.FirstOrDefault(pair => FileNameOf(pair.Key).Equals(fileName, StringComparison.OrdinalIgnoreCase)).Value;

    private static string FileNameOf(string cached) => cached.Contains('\\') ? NormalizeProcessName(Path.GetFileName(cached)) : cached;

    // The program files seen so far behind a name in the lists, also when they do not run any more.
    public BrowserSites Sites { get; } = new();

    public string FindFileNames(string name) => string.Join(", ", _friendlyNameCache
        .Where(pair => pair.Value.Equals(name, StringComparison.OrdinalIgnoreCase))
        .Select(pair => $"{FileNameOf(pair.Key)}.exe")
        .Distinct(StringComparer.OrdinalIgnoreCase)
        .Order(StringComparer.OrdinalIgnoreCase));

    public string? FindName(int processId) => _previousProcesses.TryGetValue(processId, out ProcessCpuSnapshot process) ? process.Name : null;

    // Also while nothing is read in the background.
    public string? ReadName(int processId) => FindName(processId) ?? (ProcessReader.ReadImagePath(processId) is { } path ? GetFriendlyProcessName(NormalizeProcessName(Path.GetFileName(path)), processId) : null);

    private Dictionary<int, GpuProcessUsage> SampleGpuUsageByPid()
    {
        var usageByPid = new Dictionary<int, GpuProcessUsage>();
        try
        {
            if (!PerformanceCounterCategory.Exists(GpuEngineCategoryName))
            {
                LogGpuCountersUnavailable("Windows GPU Engine performance counters are not available.");
                return usageByPid;
            }

            // One read returns every instance; a PerformanceCounter per instance re-reads the whole category hundreds of times.
            InstanceDataCollection? samples = new PerformanceCounterCategory(GpuEngineCategoryName).ReadCategory()["Utilization Percentage"];
            InstanceDataCollection? previousSamples = _previousGpuSamples;
            _previousGpuSamples = samples;
            if (samples is null || previousSamples is null)
            {
                return usageByPid;
            }

            var engines = new Dictionary<string, double>();
            var npuEngines = new Dictionary<string, double>();
            IReadOnlySet<string> npus = Npu.Name is null ? new HashSet<string>() : Npu.AdaptersIn(samples.Values.Cast<InstanceData>().Select(instance => instance.InstanceName).ToArray());
            foreach (InstanceData instance in samples.Values)
            {
                if (previousSamples[instance.InstanceName] is not { } previous ||
                    !TryParseGpuEngineInstance(instance.InstanceName, out int processId, out string engine))
                {
                    continue;
                }

                double percent = Math.Clamp(CounterSample.Calculate(previous.Sample, instance.Sample), 0, 100);
                if (percent < 0.01)
                {
                    continue;
                }

                string engineId = instance.InstanceName[Math.Max(0, instance.InstanceName.IndexOf("luid", StringComparison.Ordinal))..];
                usageByPid.TryGetValue(processId, out GpuProcessUsage current);
                if (npus.Contains(Npu.AdapterOf(instance.InstanceName)))
                {
                    npuEngines[engineId] = npuEngines.GetValueOrDefault(engineId) + percent;
                    usageByPid[processId] = current with { NpuPercent = Math.Min(100, current.NpuPercent + percent) };
                    continue;
                }

                engines[engineId] = engines.GetValueOrDefault(engineId) + percent;
                string selectedEngine = percent > current.EnginePercent ? engine : current.Engine;
                double selectedEnginePercent = Math.Max(current.EnginePercent, percent);
                usageByPid[processId] = new GpuProcessUsage(
                    Math.Clamp(current.Percent + percent, 0, 100),
                    selectedEngine,
                    selectedEnginePercent,
                    current.NpuPercent);
            }

            GpuPercent = Math.Min(100, engines.Values.DefaultIfEmpty(0).Max());
            NpuPercent = Npu.Name is null ? null : Math.Min(100, npuEngines.Values.DefaultIfEmpty(0).Max());
        }
        catch (Exception ex)
        {
            bool shouldLogDetails = !_gpuCountersUnavailableLogged;
            LogGpuCountersUnavailable($"Failed to sample per-process GPU usage: {ex.Message}");
            if (shouldLogDetails)
            {
                LogService.FeatureError(LogFeature.CpuGpuUsage, ex, "Failed to sample per-process GPU usage.");
            }
        }

        return usageByPid;
    }

    private void LogGpuCountersUnavailable(string message)
    {
        if (_gpuCountersUnavailableLogged)
        {
            return;
        }

        _gpuCountersUnavailableLogged = true;
        LogService.Info(message);
    }

    private static bool TryParseGpuEngineInstance(string instance, out int processId, out string engine)
    {
        processId = 0;
        engine = string.Empty;

        string[] parts = instance.Split('_', StringSplitOptions.RemoveEmptyEntries);
        for (int i = 0; i < parts.Length - 1; i++)
        {
            if (parts[i].Equals("pid", StringComparison.OrdinalIgnoreCase) &&
                int.TryParse(parts[i + 1], out processId))
            {
                break;
            }
        }

        int engineTypeIndex = Array.FindIndex(parts, part => part.Equals("engtype", StringComparison.OrdinalIgnoreCase));
        if (engineTypeIndex >= 0 && engineTypeIndex + 1 < parts.Length)
        {
            engine = NormalizeGpuEngine(parts[engineTypeIndex + 1]);
        }

        return processId > 0;
    }

    private static string NormalizeGpuEngine(string engine) => engine switch
    {
        "3D" => "3D",
        "Copy" => "Copy",
        "Compute_0" or "Compute" => "Compute",
        "Cuda" => "CUDA",
        "VideoDecode" or "Video Decode" => "Video Decode",
        "VideoEncode" or "Video Encode" => "Video Encode",
        "VideoProcessing" or "Video Processing" => "Video Processing",
        _ => engine.Replace('_', ' ')
    };

    public static SystemMemoryInfo GetMemoryInfo()
    {
        var status = new MemoryStatusEx();
        status.dwLength = (uint)Marshal.SizeOf<MemoryStatusEx>();
        return GlobalMemoryStatusEx(ref status)
            ? new SystemMemoryInfo { TotalBytes = status.ullTotalPhys, AvailableBytes = status.ullAvailPhys, PromisedBytes = status.ullTotalPageFile - status.ullAvailPageFile, PromisedLimitBytes = status.ullTotalPageFile }
            : new SystemMemoryInfo();
    }

    private void UpdateEnergyHistory(IReadOnlyList<ProcessUsageInfo> usage, double elapsedSeconds, DateTimeOffset now, BatteryStatus battery, double totalCpu, double? gpuPercent)
    {
        bool isDischarging = !battery.IsPluggedIn;
        if (isDischarging && (!_energyState.IsActive || _lastPluggedIn == true))
        {
            StartNewEnergySession(now, battery.Percentage);
        }
        else if (!isDischarging && battery.ChargeRateWatts is > 1)
        {
            _energyState.IsActive = false;
        }

        _lastPluggedIn = battery.IsPluggedIn;
        _energyState.LastUpdated = now;
        _energyState.LastBatteryPercent = battery.Percentage;

        if (!isDischarging || !_energyState.IsActive)
        {
            SaveEnergyStateIfNeeded(now, force: false);
            return;
        }

        ProcessUsageInfo[] active = usage.Where(p => p.CpuPercent > 0.05).ToArray();
        if (active.Length == 0)
        {
            SaveEnergyStateIfNeeded(now, force: false);
            return;
        }

        double totalActiveCpu = Math.Max(0.1, active.Sum(p => p.CpuPercent));
        double totalGpu = usage.Sum(p => p.GpuPercent);
        double sampleScore, gpuScore = 0;
        if (battery.ChargeRateWatts is < -0.05)
        {
            double sampleMilliWattHours = Math.Abs(battery.ChargeRateWatts.Value) * elapsedSeconds / 3600d * 1000d;
            (double cpuShare, _, double gpuShare) = UsageHistory.DrainModel.Shares(totalCpu, ScreenBrightness.Percent, gpuPercent, -battery.ChargeRateWatts.Value);
            sampleScore = sampleMilliWattHours * cpuShare;
            gpuScore = totalGpu > 0 ? sampleMilliWattHours * gpuShare : 0;
        }
        else
        {
            sampleScore = totalActiveCpu * elapsedSeconds / 60d;
        }

        foreach (ProcessUsageInfo process in active)
        {
            double share = process.CpuPercent / totalActiveCpu;
            _energyState.ProcessTotals[process.Name] = _energyState.ProcessTotals.GetValueOrDefault(process.Name) + sampleScore * share;
        }

        foreach (ProcessUsageInfo process in gpuScore > 0 ? usage.Where(p => p.GpuPercent > 0) : [])
        {
            _energyState.ProcessTotals[process.Name] = _energyState.ProcessTotals.GetValueOrDefault(process.Name) + gpuScore * process.GpuPercent / totalGpu;
        }

        SaveEnergyStateIfNeeded(now, force: false);
    }

    private IReadOnlyList<ProcessUsageInfo> BuildEnergyImpactList(IReadOnlyList<ProcessUsageInfo> currentUsage)
    {
        Dictionary<string, ProcessUsageInfo> currentByName = currentUsage
            .GroupBy(p => p.Name, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(g => g.Key, g => g.OrderByDescending(p => p.CpuPercent).First(), StringComparer.OrdinalIgnoreCase);

        var allTotals = _energyState.ProcessTotals
            .Select(pair => new
            {
                Name = pair.Key,
                Score = pair.Value,
                Current = currentByName.TryGetValue(pair.Key, out ProcessUsageInfo? current) ? current : null
            })
            .Where(item => item.Score > 0.05)
            .ToArray();

        var totals = allTotals
            .OrderByDescending(item => item.Score)
            .Take(5)
            .ToArray();

        double maxScore = totals.Length == 0 ? 1 : Math.Max(1, totals.Max(item => item.Score));
        double totalScore = Math.Max(0.001, allTotals.Sum(item => item.Score));
        double observedBatteryUsedPercent = Math.Max(0, _energyState.StartBatteryPercent - _energyState.LastBatteryPercent);
        return totals.Select(item => new ProcessUsageInfo
        {
            ProcessId = item.Current?.ProcessId ?? 0,
            Name = item.Name,
            CpuPercent = item.Current?.CpuPercent ?? 0,
            MemoryBytes = item.Current?.MemoryBytes ?? 0,
            GpuPercent = item.Current?.GpuPercent ?? 0,
            GpuEngine = item.Current?.GpuEngine ?? string.Empty,
            EstimatedEnergyImpact = item.Score,
            EstimatedEnergyImpactBarPercent = Math.Clamp(item.Score / maxScore * 100d, 0, 100),
            EstimatedEnergyPercent = Math.Clamp(item.Score / totalScore * observedBatteryUsedPercent, 0, 100)
        }).ToArray();
    }

    private void EnsureEnergyStateLoaded()
    {
        if (_energyStateLoaded)
        {
            return;
        }

        _energyStateLoaded = true;
        try
        {
            if (File.Exists(EnergyHistoryPath))
            {
                _energyState = JsonSerializer.Deserialize<EnergyHistoryState>(File.ReadAllText(EnergyHistoryPath), JsonOptions) ?? new EnergyHistoryState();
                _energyState.ProcessTotals = new Dictionary<string, double>(_energyState.ProcessTotals, StringComparer.OrdinalIgnoreCase);
                NormalizeEnergyHistoryProcessNames();
            }
        }
        catch (Exception ex)
        {
            LogService.FeatureErrorAny([LogFeature.CpuGpuUsage, LogFeature.BatteryUsage], ex, "Failed to load energy history; starting a new session.");
            _energyState = new EnergyHistoryState();
        }
    }

    private void StartNewEnergySession(DateTimeOffset now, int batteryPercent)
    {
        _energyState = new EnergyHistoryState
        {
            SessionStart = now,
            LastUpdated = now,
            StartBatteryPercent = batteryPercent,
            LastBatteryPercent = batteryPercent,
            IsActive = true
        };
        SaveEnergyStateIfNeeded(now, force: true);
    }

    private void SaveEnergyStateIfNeeded(DateTimeOffset now, bool force)
    {
        if (!force && now - _lastEnergySave < TimeSpan.FromMinutes(5))
        {
            return;
        }

        try
        {
            Directory.CreateDirectory(_dataFolder);
            SettingsService.WriteAllTextAtomic(EnergyHistoryPath, JsonSerializer.Serialize(_energyState, JsonOptions));
            _lastEnergySave = now;
        }
        catch (Exception ex)
        {
            LogService.FeatureErrorAny([LogFeature.CpuGpuUsage, LogFeature.BatteryUsage], ex, "Failed to save energy history.");
        }
    }

    // Once per process, while the ones that started it are still known. Windows lists parents before their children.
    private ProcessCpuSnapshot Identify(RawProcess process, Dictionary<int, ProcessCpuSnapshot> current)
    {
        string rawName = string.IsNullOrWhiteSpace(process.ImageName) ? $"PID {process.Id}" : NormalizeProcessName(process.ImageName);
        string? host = ScriptNames.HostName(rawName);
        string? script = host is null ? null : ProcessReader.ReadScriptName(rawName, process.Id);
        string name = host is null ? GetFriendlyProcessName(rawName, process.Id) : script is null ? host : $"{host} ({script})";
        bool hasParent = current.TryGetValue(process.ParentId, out ProcessCpuSnapshot parent) || _previousProcesses.TryGetValue(process.ParentId, out parent);
        string origin = string.Empty, starter = string.Empty;
        if (hasParent && parent.StartFileTime <= process.StartFileTime) // Windows reuses process numbers.
        {
            origin = parent.IsSilent || parent.Name == name ? parent.Origin
                : parent.Origin.Length == 0 ? parent.Name : $"{parent.Origin}{ProcessUsageInfo.OriginSeparator}{parent.Name}";
            starter = parent.App;
        }

        (string part, int page) = BrowserParts.IsBrowser(rawName) ? ProcessReader.ReadBrowserPart(rawName, process.Id) : (string.Empty, 0);
        bool isPlainHost = host is not null && script is null;
        bool isSilent = SilentParents.Contains(rawName) || ProcessUsageInfo.IsSystemName(name);
        return new ProcessCpuSnapshot(
            process.StartFileTime,
            process.CpuTicks,
            process.DiskBytes,
            process.Wakes,
            isPlainHost && origin.Length > 0 ? $"{name} (from {origin.Split(ProcessUsageInfo.OriginSeparator)[0]})" : name,
            origin,
            isPlainHost || isSilent,
            host is null ? string.Empty : starter,
            host is null && !isSilent ? name : starter,
            part,
            page,
            ProcessReader.Open(process.Id));
    }

    private string GetFriendlyProcessName(string rawName, int processId)
    {
        if (_friendlyNameCache.TryGetValue(rawName, out string? cached))
        {
            return cached;
        }

        if (TryGetKnownProcessName(rawName, out string friendlyName))
        {
            return _friendlyNameCache[rawName] = friendlyName;
        }

        // Not remembered: a process that just ended has no name, but the next one with this file name does.
        return ProcessReader.ReadImagePath(processId) is not { } path ? rawName
            : _friendlyNameCache.TryGetValue(path, out cached) ? cached
            : ReadVersionName(path) is { } versionName ? _friendlyNameCache[path] = versionName
            : rawName;
    }

    private static bool TryGetKnownProcessName(string rawName, out string friendlyName)
    {
        string normalized = NormalizeProcessName(rawName);
        return KnownProcessNames.ByName.TryGetValue(normalized, out friendlyName!);
    }

    private static string? ReadVersionName(string path)
    {
        try
        {
            FileVersionInfo versionInfo = FileVersionInfo.GetVersionInfo(path);
            // Every program that comes with Windows has the same product name, so only its description tells them apart.
            string? candidate = versionInfo.ProductName == ProcessUsageInfo.WindowsProductName
                ? FirstUsefulVersionString(versionInfo.FileDescription, Path.GetFileNameWithoutExtension(path))
                : FirstUsefulVersionString(versionInfo.ProductName, versionInfo.FileDescription);
            return candidate is null ? null : NormalizeProcessName(candidate);
        }
        catch
        {
            return null;
        }
    }

    private static string? FirstUsefulVersionString(params string?[] values)
    {
        foreach (string? value in values)
        {
            string normalized = NormalizeProcessName(value);
            if (string.IsNullOrWhiteSpace(normalized))
            {
                continue;
            }

            if (normalized.Equals("Application", StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            return normalized;
        }

        return null;
    }

    private static string NormalizeProcessName(string? value)
    {
        string normalized = value?.Trim() ?? string.Empty;
        return normalized.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)
            ? normalized[..^4]
            : normalized;
    }

    private void NormalizeEnergyHistoryProcessNames()
    {
        if (_energyState.ProcessTotals.Count == 0)
        {
            return;
        }

        var normalizedTotals = new Dictionary<string, double>(StringComparer.OrdinalIgnoreCase);
        foreach ((string name, double score) in _energyState.ProcessTotals)
        {
            string displayName = TryGetKnownProcessName(name, out string friendlyName)
                ? friendlyName
                : NormalizeProcessName(name);
            normalizedTotals[displayName] = normalizedTotals.GetValueOrDefault(displayName) + score;
        }

        _energyState.ProcessTotals = normalizedTotals;
    }

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool GlobalMemoryStatusEx(ref MemoryStatusEx lpBuffer);

    [StructLayout(LayoutKind.Sequential)]
    private struct MemoryStatusEx
    {
        public uint dwLength;
        public uint dwMemoryLoad;
        public ulong ullTotalPhys;
        public ulong ullAvailPhys;
        public ulong ullTotalPageFile;
        public ulong ullAvailPageFile;
        public ulong ullTotalVirtual;
        public ulong ullAvailVirtual;
        public ulong ullAvailExtendedVirtual;
    }

    // App: the nearest one at or above it that is no script and no part of Windows.
    private readonly record struct ProcessCpuSnapshot(long StartFileTime, long CpuTicks, long DiskBytes, long Wakes, string Name, string Origin, bool IsSilent, string Starter, string App, string Part, int Page, SafeProcessHandle? Handle);

    private readonly record struct GpuProcessUsage(double Percent, string Engine, double EnginePercent, double NpuPercent);

    public sealed class EnergyHistoryState
    {
        public DateTimeOffset SessionStart { get; set; }
        public DateTimeOffset LastUpdated { get; set; }
        public int StartBatteryPercent { get; set; }
        public int LastBatteryPercent { get; set; }
        public bool IsActive { get; set; }
        public Dictionary<string, double> ProcessTotals { get; set; } = new(StringComparer.OrdinalIgnoreCase);
    }
}

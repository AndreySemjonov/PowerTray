using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Text.RegularExpressions;
using PowerTray.Models;

namespace PowerTray.Services;

public sealed class ProcessStatsService
{
    private const string GpuEngineCategoryName = "GPU Engine";
    private static readonly Regex PythonExecutable = new(@"^pythonw?[\d.]*$", RegexOptions.IgnoreCase);
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web) { WriteIndented = true };
    private static readonly TimeSpan MaxSampleGap = TimeSpan.FromMinutes(3);
    private readonly ProcessReader _processReader = new();
    private Dictionary<int, ProcessCpuSnapshot> _previousProcesses = [];
    private long _previousBusyTicks;
    private long _previousTotalTicks;
    private InstanceDataCollection? _previousGpuSamples;
    private readonly Dictionary<string, string> _friendlyNameCache = new(StringComparer.OrdinalIgnoreCase);
    private DateTimeOffset _previousSample = DateTimeOffset.Now;
    private DateTimeOffset _lastEnergySave = DateTimeOffset.MinValue;
    private EnergyHistoryState _energyState = new();
    private bool _energyStateLoaded;
    private readonly object _energySync = new();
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

    // Set by the owner: only a program with a window hears from Windows about locking.
    public bool IsLocked { get; set; }

    public void Suspend()
    {
        _previousGpuSamples = null;
        _previousProcesses = [];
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

    public (double OverallCpuPercent, IReadOnlyList<ProcessUsageInfo> TopCpu, IReadOnlyList<ProcessUsageInfo> TopMemory, IReadOnlyList<ProcessUsageInfo> TopGpu, IReadOnlyList<ProcessUsageInfo> EnergyImpact, string EnergyImpactTitle, string EnergyImpactColumnHeader) Sample(BatteryStatus battery, double? gpuPercent)
    {
        lock (_energySync)
        {
            EnsureEnergyStateLoaded();
        }

        (long busyTicks, long totalTicks) = ProcessReader.ReadSystemTicks();
        IReadOnlyList<RawProcess> processes = _processReader.ReadAll();
        DateTimeOffset now = DateTimeOffset.Now;
        DateTimeOffset start = _previousSample;
        double elapsedSeconds = (now - start).TotalSeconds;
        double tickSpan = totalTicks - _previousTotalTicks;
        // After a pause or sleep there is no usable "before": this sample only starts a new measurement.
        bool hasBaseline = _previousProcesses.Count > 0 && tickSpan > 0 && elapsedSeconds > 0 && elapsedSeconds < MaxSampleGap.TotalSeconds;
        Dictionary<int, GpuProcessUsage> gpuUsageByPid = SampleGpuUsageByPid();
        var current = new Dictionary<int, ProcessCpuSnapshot>(processes.Count);
        var usage = new List<ProcessUsageInfo>(processes.Count);
        double processCpu = 0;

        foreach (RawProcess process in processes)
        {
            bool known = _previousProcesses.TryGetValue(process.Id, out ProcessCpuSnapshot previous) && previous.StartFileTime == process.StartFileTime;
            // A process that started since the last sample did all of its work in this interval.
            double cpuPercent = hasBaseline
                ? Math.Clamp((process.CpuTicks - (known ? previous.CpuTicks : 0)) / tickSpan * 100d, 0, 100)
                : 0;
            processCpu += cpuPercent;
            string name = known ? previous.Name : GetFriendlyProcessName(process);
            current[process.Id] = new ProcessCpuSnapshot(process.StartFileTime, process.CpuTicks, name);
            gpuUsageByPid.TryGetValue(process.Id, out GpuProcessUsage gpuUsage);
            usage.Add(new ProcessUsageInfo
            {
                ProcessId = process.Id,
                Name = name,
                CpuPercent = cpuPercent,
                GpuPercent = gpuUsage.Percent,
                GpuEngine = gpuUsage.Engine ?? string.Empty,
                WorkingSetBytes = process.WorkingSetBytes
            });
        }

        double overallCpu = hasBaseline ? Math.Clamp((busyTicks - _previousBusyTicks) / tickSpan * 100d, 0, 100) : 0;
        _previousProcesses = current;
        _previousBusyTicks = busyTicks;
        _previousTotalTicks = totalTicks;
        _previousSample = now;
        if (hasBaseline)
        {
            UsageHistory.Record(BuildUsageSlice(usage, start, elapsedSeconds, overallCpu, Math.Max(0, overallCpu - processCpu), battery, gpuPercent) with { Away = IsLocked || ScreenBrightness.IsOff });
            lock (_energySync)
            {
                UpdateEnergyHistory(usage, elapsedSeconds, now, battery, overallCpu, gpuPercent);
            }
        }

        IReadOnlyList<ProcessUsageInfo> topCpu = usage.OrderByDescending(p => p.CpuPercent).Take(10).ToArray();
        IReadOnlyList<ProcessUsageInfo> topMemory = usage.OrderByDescending(p => p.WorkingSetBytes).Take(5).ToArray();
        IReadOnlyList<ProcessUsageInfo> topGpu = usage
            .Where(p => p.GpuPercent >= 0.05)
            .OrderByDescending(p => p.GpuPercent)
            .Take(10)
            .ToArray();
        IReadOnlyList<ProcessUsageInfo> energy = BuildEnergyImpactList(usage).Take(5).ToArray();
        return (overallCpu, topCpu, topMemory, topGpu, energy, BuildEnergyImpactTitle(now), "Score");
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
            // Processes that ended before the sample, and the hardware interrupts Windows charges to no process.
            apps[AppUsageHistoryService.OtherName] = otherCpu * seconds;
        }

        double drainWattHours = !battery.IsPluggedIn && battery.ChargeRateWatts is < -0.05
            ? -battery.ChargeRateWatts.Value * seconds / 3600d
            : 0;
        Dictionary<string, double> gpuApps = usage
            .Where(process => process.GpuPercent > 0)
            .GroupBy(process => process.Name, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(app => app.Key, app => Math.Min(100, app.Sum(process => process.GpuPercent)) * seconds, StringComparer.OrdinalIgnoreCase);
        return new UsageSlice(start, seconds, !battery.IsPluggedIn, overallCpu, gpuPercent, drainWattHours, apps, gpuApps, ScreenBrightness.Percent, WattsEstimated: battery.IsWattsEstimated);
    }

    // The running processes behind one name in the lists, with their start time because Windows reuses process numbers.
    public IReadOnlyList<(int Id, long StartFileTime)> FindProcesses(string name) => _previousProcesses
        .Where(process => process.Value.Name.Equals(name, StringComparison.OrdinalIgnoreCase))
        .Select(process => (process.Key, process.Value.StartFileTime))
        .ToArray();

    public IReadOnlySet<string> RunningNames => _previousProcesses.Values.Select(process => process.Name).ToHashSet(StringComparer.OrdinalIgnoreCase);

    public string? FindName(int processId) => _previousProcesses.TryGetValue(processId, out ProcessCpuSnapshot process) ? process.Name : null;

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

                usageByPid.TryGetValue(processId, out GpuProcessUsage current);
                string selectedEngine = percent > current.EnginePercent ? engine : current.Engine;
                double selectedEnginePercent = Math.Max(current.EnginePercent, percent);
                usageByPid[processId] = new GpuProcessUsage(
                    Math.Clamp(current.Percent + percent, 0, 100),
                    selectedEngine,
                    selectedEnginePercent);
            }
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

    public SystemMemoryInfo GetMemoryInfo()
    {
        var status = new MemoryStatusEx();
        status.dwLength = (uint)Marshal.SizeOf<MemoryStatusEx>();
        return GlobalMemoryStatusEx(ref status)
            ? new SystemMemoryInfo { TotalBytes = status.ullTotalPhys, AvailableBytes = status.ullAvailPhys }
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
            WorkingSetBytes = item.Current?.WorkingSetBytes ?? 0,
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

    private string BuildEnergyImpactTitle(DateTimeOffset now)
    {
        if (!_energyState.IsActive || _energyState.SessionStart == default)
        {
            return "Resource Impact";
        }

        TimeSpan age = now - _energyState.SessionStart;
        string ageText = age.TotalHours >= 1
            ? $"{(int)age.TotalHours}h {age.Minutes}m"
            : $"{Math.Max(1, age.Minutes)}m";
        return $"Resource Impact ({ageText})";
    }

    private string GetFriendlyProcessName(RawProcess process)
    {
        string rawName = string.IsNullOrWhiteSpace(process.ImageName) ? $"PID {process.Id}" : NormalizeProcessName(process.ImageName);
        if (PythonExecutable.IsMatch(rawName))
        {
            return ProcessReader.ReadPythonScriptName(process.Id) is { } script ? $"Python ({script})" : "Python";
        }

        if (TryGetKnownProcessName(rawName, out string friendlyName))
        {
            return friendlyName;
        }

        if (_friendlyNameCache.TryGetValue(rawName, out string? cached))
        {
            return cached;
        }

        if (TryGetVersionName(process.Id) is not { } versionName)
        {
            // Not remembered: a process that just ended has no name, but the next one with this file name does.
            return rawName;
        }

        _friendlyNameCache[rawName] = versionName;
        return versionName;
    }

    private static bool TryGetKnownProcessName(string rawName, out string friendlyName)
    {
        string normalized = NormalizeProcessName(rawName);
        return KnownProcessNames.ByName.TryGetValue(normalized, out friendlyName!);
    }

    private static string? TryGetVersionName(int processId)
    {
        try
        {
            if (ProcessReader.ReadImagePath(processId) is not { } path)
            {
                return null;
            }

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

    private readonly record struct ProcessCpuSnapshot(long StartFileTime, long CpuTicks, string Name);

    private readonly record struct GpuProcessUsage(double Percent, string Engine, double EnginePercent);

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

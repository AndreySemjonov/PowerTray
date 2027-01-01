using System.Diagnostics;
using System.Runtime.InteropServices;

namespace PowerTray.Services;

// In megabytes per second, all disks together.
public sealed record DiskSpeed(double Read, double Written, double BusyPercent)
{
    public double Total => Read + Written;
}

// In megabytes per second, all adapters together. The adapter is the busiest one.
public sealed record NetworkSpeed(double Down, double Up, string Adapter)
{
    public double Total => Down + Up;
}

// One drive (as Windows names it, like "0 C:") or one network adapter.
public sealed record DrivePart(string Name, DiskSpeed Speed);

public readonly record struct AdapterBytes(string Name, long Received, long Sent);

public sealed class DiskAndNetwork
{
    public const double Megabyte = 1_000_000;
    private static readonly TimeSpan HelperRetry = TimeSpan.FromMinutes(5);
    private readonly WindowsBatteryUsagePipeClient _helper = new();
    private DateTimeOffset _nextHelperTry;
    // Since the averages were last taken.
    private (double Megabytes, double Seconds) _diskSum, _networkSum;
    private InstanceDataCollectionCollection? _disk;
    private bool _hasDisk = true;
    private IReadOnlyDictionary<ulong, AdapterBytes> _adapters = new Dictionary<ulong, AdapterBytes>();
    private long _adaptersReadAt;

    // Null until there are two readings, or when Windows does not tell.
    public DiskSpeed? Disk { get; private set; }
    public NetworkSpeed? Network { get; private set; }
    public IReadOnlyList<DrivePart> Drives { get; private set; } = [];
    // Each with its name, the busiest first.
    public IReadOnlyList<NetworkSpeed> Adapters { get; private set; } = [];

    public void Read(bool withDisk = true, bool withNetwork = true)
    {
        if (withDisk)
        {
            ReadDisk();
        }
        else
        {
            (_disk, Disk, Drives) = (null, null, []);
        }

        IReadOnlyDictionary<ulong, AdapterBytes> now = withNetwork ? ReadAdapters() : new Dictionary<ulong, AdapterBytes>();
        double seconds = Stopwatch.GetElapsedTime(_adaptersReadAt).TotalSeconds;
        Adapters = SpeedsOf(_adapters, now, seconds);
        Network = Together(Adapters);
        _adapters = now;
        _adaptersReadAt = Stopwatch.GetTimestamp();
        _diskSum = Add(_diskSum, Disk?.Total);
        _networkSum = Add(_networkSum, Network?.Total);

        (double, double) Add((double Megabytes, double Seconds) sum, double? speed) => speed is { } value ? (sum.Megabytes + value * seconds, sum.Seconds + seconds) : sum;
    }

    // In megabytes per second since the last call. Apps are read less often than this, and the history must not miss what happens in between.
    public (double? Disk, double? Network) TakeAverages()
    {
        (double? Disk, double? Network) averages = (Average(_diskSum), Average(_networkSum));
        _diskSum = _networkSum = default;
        return averages;

        static double? Average((double Megabytes, double Seconds) sum) => sum.Seconds > 0 ? sum.Megabytes / sum.Seconds : null;
    }

    // Sent and received by every process since the helper service began to count. Null without the helper, or with one that is too old.
    public IReadOnlyDictionary<int, long>? ReadProcesses()
    {
        if (DateTimeOffset.Now < _nextHelperTry)
        {
            return null;
        }

        if (_helper.TryGetNetworkUseAsync().GetAwaiter().GetResult() is { Success: true } result)
        {
            return NetworkMeter.Parse(result.StandardOutput);
        }

        _nextHelperTry = DateTimeOffset.Now + HelperRetry;
        return null;
    }

    // After a pause the next reading starts over.
    public void Reset()
    {
        _disk = null;
        _adapters = new Dictionary<ulong, AdapterBytes>();
        Disk = null;
        Network = null;
        Drives = [];
        Adapters = [];
        _diskSum = _networkSum = default;
        _nextHelperTry = default;
    }

    // An adapter that was not there before, or that started counting again, counts from the next reading on.
    public static IReadOnlyList<NetworkSpeed> SpeedsOf(IReadOnlyDictionary<ulong, AdapterBytes> before, IReadOnlyDictionary<ulong, AdapterBytes> now, double seconds)
    {
        return before.Count == 0 || seconds <= 0 ? [] : now.Select(adapter =>
        {
            AdapterBytes was = before.GetValueOrDefault(adapter.Key, adapter.Value);
            return new NetworkSpeed(SpeedFrom(was.Received, adapter.Value.Received), SpeedFrom(was.Sent, adapter.Value.Sent), adapter.Value.Name);
        }).OrderByDescending(adapter => adapter.Total).ToArray();

        double SpeedFrom(long was, long @is) => Math.Max(0, @is - was) / Megabyte / seconds;
    }

    public static NetworkSpeed? Together(IReadOnlyList<NetworkSpeed> adapters) => adapters.Count == 0 ? null
        : new NetworkSpeed(adapters.Sum(adapter => adapter.Down), adapters.Sum(adapter => adapter.Up), adapters[0].Total > 0 ? adapters[0].Adapter : string.Empty);

    private void ReadDisk()
    {
        if (!_hasDisk)
        {
            return;
        }

        try
        {
            InstanceDataCollectionCollection? before = _disk;
            _disk = new PerformanceCounterCategory("PhysicalDisk").ReadCategory();
            List<DrivePart> drives = [];
            foreach (string name in before is null ? [] : _disk["% Idle Time"]?.Keys.Cast<string>() ?? [])
            {
                InstanceDataCollectionCollection now = _disk;
                double Value(string counter) => now[counter]?[name]?.Sample is { } sample && before?[counter]?[name]?.Sample is { } was ? CounterSample.Calculate(was, sample) : 0;
                var speed = new DiskSpeed(Value("Disk Read Bytes/sec") / Megabyte, Value("Disk Write Bytes/sec") / Megabyte, Math.Clamp(100 - Value("% Idle Time"), 0, 100));
                drives.Add(new DrivePart(name.ToUpperInvariant(), speed));
            }

            Disk = drives.Find(drive => drive.Name == "_TOTAL")?.Speed;
            Drives = drives.Where(drive => drive.Name != "_TOTAL").OrderBy(drive => drive.Name, StringComparer.Ordinal).ToArray();
        }
        catch (Exception ex) // Broken or switched off counters.
        {
            _hasDisk = false;
            Disk = null;
            Drives = [];
            LogService.Info($"No disk speed from Windows: {ex.Message}");
        }
    }

    // Only real adapters that are connected: VPNs and virtual switches send the same bytes through these once more.
    public static IReadOnlyDictionary<ulong, AdapterBytes> ReadAdapters()
    {
        // MIB_IF_ROW2, 64-bit layout.
        const int rowSize = 1352, name = 28, flags = 1152, status = 1156, received = 1208, sent = 1280;
        const int isHardware = 1, isUp = 1;
        var adapters = new Dictionary<ulong, AdapterBytes>();
        if (GetIfTable2(out IntPtr table) != 0)
        {
            return adapters;
        }

        try
        {
            for (int i = 0; i < Marshal.ReadInt32(table); i++)
            {
                IntPtr row = table + 8 + i * rowSize;
                if ((Marshal.ReadByte(row, flags) & isHardware) != 0 && Marshal.ReadInt32(row, status) == isUp)
                {
                    adapters[(ulong)Marshal.ReadInt64(row)] = new AdapterBytes(Marshal.PtrToStringUni(row + name) ?? string.Empty, Marshal.ReadInt64(row, received), Marshal.ReadInt64(row, sent));
                }
            }

            return adapters;
        }
        finally
        {
            FreeMibTable(table);
        }
    }

    [DllImport("iphlpapi.dll")]
    private static extern int GetIfTable2(out IntPtr table);

    [DllImport("iphlpapi.dll")]
    private static extern void FreeMibTable(IntPtr table);
}

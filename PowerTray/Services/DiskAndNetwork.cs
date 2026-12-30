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

public readonly record struct AdapterBytes(string Name, long Received, long Sent);

public sealed class DiskAndNetwork
{
    public const double Megabyte = 1_000_000;
    private static readonly TimeSpan HelperRetry = TimeSpan.FromMinutes(5);
    private readonly WindowsBatteryUsagePipeClient _helper = new();
    private DateTimeOffset _nextHelperTry;
    // Since the averages were last taken.
    private (double Megabytes, double Seconds) _diskSum, _networkSum;
    private PerformanceCounter[]? _disk;
    private bool _hasDisk = true;
    private IReadOnlyDictionary<ulong, AdapterBytes> _adapters = new Dictionary<ulong, AdapterBytes>();
    private long _adaptersReadAt;

    // Null until there are two readings, or when Windows does not tell.
    public DiskSpeed? Disk { get; private set; }
    public NetworkSpeed? Network { get; private set; }

    public void Read()
    {
        ReadDisk();
        IReadOnlyDictionary<ulong, AdapterBytes> now = ReadAdapters();
        double seconds = Stopwatch.GetElapsedTime(_adaptersReadAt).TotalSeconds;
        Network = SpeedOf(_adapters, now, seconds);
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
        foreach (PerformanceCounter counter in _disk ?? [])
        {
            counter.Dispose();
        }

        _disk = null;
        _adapters = new Dictionary<ulong, AdapterBytes>();
        Disk = null;
        Network = null;
        _diskSum = _networkSum = default;
        _nextHelperTry = default;
    }

    // An adapter that was not there before, or that started counting again, counts from the next reading on.
    public static NetworkSpeed? SpeedOf(IReadOnlyDictionary<ulong, AdapterBytes> before, IReadOnlyDictionary<ulong, AdapterBytes> now, double seconds)
    {
        if (before.Count == 0 || now.Count == 0 || seconds <= 0)
        {
            return null;
        }

        (string Name, double Down, double Up)[] speeds = now.Select(adapter =>
        {
            AdapterBytes was = before.GetValueOrDefault(adapter.Key, adapter.Value);
            return (adapter.Value.Name, SpeedFrom(was.Received, adapter.Value.Received), SpeedFrom(was.Sent, adapter.Value.Sent));
        }).ToArray();
        (string name, double down, double up) = speeds.MaxBy(speed => speed.Down + speed.Up);
        return new NetworkSpeed(speeds.Sum(speed => speed.Down), speeds.Sum(speed => speed.Up), down + up > 0 ? name : string.Empty);

        double SpeedFrom(long was, long @is) => Math.Max(0, @is - was) / Megabyte / seconds;
    }

    private void ReadDisk()
    {
        if (!_hasDisk)
        {
            return;
        }

        try
        {
            bool isFirst = _disk is null;
            _disk ??= new[] { "Disk Read Bytes/sec", "Disk Write Bytes/sec", "% Idle Time" }.Select(name => new PerformanceCounter("PhysicalDisk", name, "_Total", readOnly: true)).ToArray();
            float[] values = _disk.Select(counter => counter.NextValue()).ToArray();
            Disk = isFirst ? null : new DiskSpeed(values[0] / Megabyte, values[1] / Megabyte, Math.Clamp(100 - values[2], 0, 100));
        }
        catch (Exception ex) // Broken or switched off counters.
        {
            _hasDisk = false;
            Disk = null;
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

using System.Collections.Concurrent;
using System.Globalization;
using System.Runtime.InteropServices;
using PowerTray.Models;

namespace PowerTray.Services;

// Bytes sent and received per process, from the network events of Windows. Only administrators may listen, so the helper service does it, and only while somebody asks.
public sealed class NetworkMeter : IDisposable
{
    private const string SessionName = "PowerTray network use";
    public static readonly Guid WindowsKernelNetwork = new("7dd42a49-5329-4832-8dfd-43d979153a88");
    private static readonly TimeSpan KeepListening = TimeSpan.FromSeconds(20);
    private static readonly object Sync = new();
    private static NetworkMeter? _shared;
    private static System.Threading.Timer? _stopTimer;

    private readonly ConcurrentDictionary<int, long> _bytes = new();
    private readonly EventSession _session;

    public NetworkMeter(Guid provider)
    {
        const ulong bothVersions = 0x30; // IPv4 and IPv6.
        _session = new EventSession(SessionName, OnEvent, provider, bothVersions);
    }

    // Since the meter started.
    public IReadOnlyDictionary<int, long> Bytes => _bytes;

    // For the helper service: starts to listen with the first question and stops when nobody asked for a while.
    public static CommandResult Read()
    {
        lock (Sync)
        {
            try
            {
                _shared ??= new NetworkMeter(WindowsKernelNetwork);
                _stopTimer ??= new System.Threading.Timer(_ => StopShared());
                _stopTimer.Change(KeepListening, Timeout.InfiniteTimeSpan);
                return new CommandResult { Success = true, StandardOutput = Format(_shared.Bytes) };
            }
            catch (Exception ex)
            {
                LogService.Error(ex, "Could not listen to the network events of Windows.");
                return new CommandResult { Success = false, ExitCode = -1, Message = ex.Message };
            }
        }
    }

    public static void StopShared()
    {
        lock (Sync)
        {
            _shared?.Dispose();
            _shared = null;
        }
    }

    // One "process:bytes" after the other, since the meter started.
    public static string Format(IEnumerable<KeyValuePair<int, long>> bytes) =>
        string.Join(' ', bytes.Select(process => string.Create(CultureInfo.InvariantCulture, $"{process.Key}:{process.Value}")));

    public static IReadOnlyDictionary<int, long> Parse(string text)
    {
        var bytes = new Dictionary<int, long>();
        foreach (string item in text.Split(' ', StringSplitOptions.RemoveEmptyEntries))
        {
            string[] parts = item.Split(':');
            if (parts.Length == 2 && int.TryParse(parts[0], NumberStyles.None, CultureInfo.InvariantCulture, out int processId) && long.TryParse(parts[1], NumberStyles.None, CultureInfo.InvariantCulture, out long count))
            {
                bytes[processId] = count;
            }
        }

        return bytes;
    }

    public void Dispose() => _session.Dispose();

    // Sent and received over TCP and UDP, both IP versions.
    private static bool IsTraffic(int eventId) => eventId is 10 or 11 or 26 or 27 or 42 or 43 or 58 or 59;

    private void OnEvent(IntPtr record)
    {
        // EVENT_RECORD, 64-bit layout. The data starts with the process and the number of bytes; the process in the header is just the one that happened to run.
        const int id = 40, dataLength = 86, data = 96;
        if (IsTraffic((ushort)Marshal.ReadInt16(record, id)) && (ushort)Marshal.ReadInt16(record, dataLength) >= 8)
        {
            IntPtr values = Marshal.ReadIntPtr(record, data);
            long size = (uint)Marshal.ReadInt32(values, 4);
            _bytes.AddOrUpdate(Marshal.ReadInt32(values), size, (_, sum) => sum + size);
        }
    }
}

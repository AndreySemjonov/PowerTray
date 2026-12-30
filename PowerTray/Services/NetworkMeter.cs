using System.Collections.Concurrent;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Text;
using PowerTray.Models;

namespace PowerTray.Services;

// Bytes sent and received per process, from the network events of Windows. Only administrators may listen, so the helper service does it, and only while somebody asks.
public sealed class NetworkMeter : IDisposable
{
    private const string SessionName = "PowerTray network use";
    private const int AlreadyExists = 183;
    private const int StopSession = 1;
    private const ulong InvalidTrace = ulong.MaxValue;
    public static readonly Guid WindowsKernelNetwork = new("7dd42a49-5329-4832-8dfd-43d979153a88");
    private static readonly TimeSpan KeepListening = TimeSpan.FromSeconds(20);
    private static readonly object Sync = new();
    private static NetworkMeter? _shared;
    private static System.Threading.Timer? _stopTimer;

    private readonly ConcurrentDictionary<int, long> _bytes = new();
    private readonly EventCallback _callback; // Windows holds only a raw pointer to it.
    private readonly ulong _session;
    private readonly ulong _trace;
    private readonly Thread _listener;

    public NetworkMeter(Guid provider)
    {
        _callback = OnEvent;
        byte[] properties = SessionProperties();
        int error = StartTrace(out _session, SessionName, properties);
        if (error == AlreadyExists)
        {
            // Left behind by a helper that was killed.
            _ = ControlTrace(0, SessionName, SessionProperties(), StopSession);
            error = StartTrace(out _session, SessionName, properties = SessionProperties());
        }

        if (error != 0)
        {
            throw new System.ComponentModel.Win32Exception(error);
        }

        // Everything about IPv4 and IPv6 at the level of plain information.
        const int enable = 1;
        const byte information = 4;
        const ulong bothVersions = 0x30;
        error = EnableTraceEx2(_session, provider, enable, information, bothVersions, 0, 0, IntPtr.Zero);
        _trace = error == 0 ? Open() : InvalidTrace;
        if (_trace == InvalidTrace)
        {
            error = error == 0 ? Marshal.GetLastWin32Error() : error;
            _ = ControlTrace(_session, null, SessionProperties(), StopSession);
            throw new System.ComponentModel.Win32Exception(error);
        }

        _listener = new Thread(() => ProcessTrace([_trace], 1, IntPtr.Zero, IntPtr.Zero)) { IsBackground = true, Name = "Network events" };
        _listener.Start();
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

    public void Dispose()
    {
        // Ends ProcessTrace too.
        _ = ControlTrace(_session, null, SessionProperties(), StopSession);
        _listener.Join(TimeSpan.FromSeconds(3));
        _ = CloseTrace(_trace);
    }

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

    // EVENT_TRACE_PROPERTIES, 64-bit layout, with room for the name behind it.
    private static byte[] SessionProperties()
    {
        const int structSize = 120, nameSize = 256;
        const int size = 0, clock = 40, flags = 44, mode = 64, flushSeconds = 68, nameOffset = 116;
        const int performanceCounter = 1, isTracedByGuid = 0x20000, isRealTime = 0x100;
        var properties = new byte[structSize + nameSize];
        Set(properties, size, properties.Length);
        Set(properties, clock, performanceCounter);
        Set(properties, flags, isTracedByGuid);
        Set(properties, mode, isRealTime);
        Set(properties, flushSeconds, 1);
        Set(properties, nameOffset, structSize);
        return properties;
    }

    private ulong Open()
    {
        // EVENT_TRACE_LOGFILEW, 64-bit layout.
        const int structSize = 448, loggerName = 8, mode = 28, callback = 424;
        const int realTimeAsRecords = 0x10000100;
        var logFile = new byte[structSize];
        GCHandle name = GCHandle.Alloc(Encoding.Unicode.GetBytes(SessionName + "\0"), GCHandleType.Pinned);
        try
        {
            BitConverter.TryWriteBytes(logFile.AsSpan(loggerName), name.AddrOfPinnedObject().ToInt64());
            Set(logFile, mode, realTimeAsRecords);
            BitConverter.TryWriteBytes(logFile.AsSpan(callback), Marshal.GetFunctionPointerForDelegate(_callback).ToInt64());
            return OpenTrace(logFile);
        }
        finally
        {
            name.Free();
        }
    }

    private static void Set(byte[] target, int offset, int value) => BitConverter.TryWriteBytes(target.AsSpan(offset), value);

    private delegate void EventCallback(IntPtr record);

    [DllImport("advapi32.dll", CharSet = CharSet.Unicode, EntryPoint = "StartTraceW")]
    private static extern int StartTrace(out ulong session, string name, byte[] properties);

    [DllImport("advapi32.dll", CharSet = CharSet.Unicode, EntryPoint = "ControlTraceW")]
    private static extern int ControlTrace(ulong session, string? name, byte[] properties, int control);

    [DllImport("advapi32.dll")]
    private static extern int EnableTraceEx2(ulong session, in Guid provider, int control, byte level, ulong anyKeyword, ulong allKeywords, int timeout, IntPtr parameters);

    [DllImport("advapi32.dll", CharSet = CharSet.Unicode, EntryPoint = "OpenTraceW", SetLastError = true)]
    private static extern ulong OpenTrace(byte[] logFile);

    [DllImport("advapi32.dll")]
    private static extern int ProcessTrace(ulong[] traces, int count, IntPtr start, IntPtr end);

    [DllImport("advapi32.dll")]
    private static extern int CloseTrace(ulong trace);
}

using System.Runtime.InteropServices;
using System.Text;

namespace PowerTray.Services;

// Listens to events of Windows while it exists. Only administrators may, so the helper service does it.
public sealed class EventSession : IDisposable
{
    private const int AlreadyExists = 183;
    private const int StopSession = 1;
    private const ulong InvalidTrace = ulong.MaxValue;

    private readonly EventCallback _callback; // Windows holds only a raw pointer to it.
    private readonly string _name;
    private readonly int _kernelFlags;
    private readonly ulong _session;
    private readonly ulong _trace;
    private readonly Thread _listener;

    // Either one provider with its keywords, or the kernel itself with its flags. The callback gets an EVENT_RECORD, always on the same thread.
    public EventSession(string name, Action<IntPtr> onEvent, Guid? provider = null, ulong keywords = 0, int kernelFlags = 0)
    {
        _callback = record => onEvent(record);
        _name = name;
        _kernelFlags = kernelFlags;
        int error = StartTrace(out _session, _name, Properties());
        if (error == AlreadyExists)
        {
            // Left behind by a helper that was killed.
            _ = ControlTrace(0, _name, Properties(), StopSession);
            error = StartTrace(out _session, _name, Properties());
        }

        if (error != 0)
        {
            throw new System.ComponentModel.Win32Exception(error);
        }

        const int enable = 1;
        const byte information = 4;
        error = provider is { } id ? EnableTraceEx2(_session, id, enable, information, keywords, 0, 0, IntPtr.Zero) : 0;
        _trace = error == 0 ? Open() : InvalidTrace;
        if (_trace == InvalidTrace)
        {
            error = error == 0 ? Marshal.GetLastWin32Error() : error;
            _ = ControlTrace(_session, null, Properties(), StopSession);
            throw new System.ComponentModel.Win32Exception(error);
        }

        _listener = new Thread(() => ProcessTrace([_trace], 1, IntPtr.Zero, IntPtr.Zero)) { IsBackground = true, Name = name };
        _listener.Start();
    }

    // Afterwards no more events come, and the last ones have come.
    public void Dispose()
    {
        // Ends ProcessTrace too.
        _ = ControlTrace(_session, null, Properties(), StopSession);
        _listener.Join(TimeSpan.FromSeconds(3));
        _ = CloseTrace(_trace);
    }

    // EVENT_TRACE_PROPERTIES, 64-bit layout, with room for the name behind it.
    private byte[] Properties()
    {
        const int structSize = 120, nameSize = 256;
        const int size = 0, clock = 40, flags = 44, mode = 64, flushSeconds = 68, enableFlags = 72, nameOffset = 116;
        const int performanceCounter = 1, isTracedByGuid = 0x20000, isRealTime = 0x100, isOfKernel = 0x02000000;
        var properties = new byte[structSize + nameSize];
        Set(properties, size, properties.Length);
        Set(properties, clock, performanceCounter);
        Set(properties, flags, isTracedByGuid);
        Set(properties, mode, isRealTime | (_kernelFlags != 0 ? isOfKernel : 0));
        Set(properties, flushSeconds, 1);
        Set(properties, enableFlags, _kernelFlags);
        Set(properties, nameOffset, structSize);
        return properties;
    }

    private ulong Open()
    {
        // EVENT_TRACE_LOGFILEW, 64-bit layout.
        const int structSize = 448, loggerName = 8, mode = 28, callback = 424;
        const int realTimeAsRecordsWithRawTimes = 0x10001100;
        var logFile = new byte[structSize];
        GCHandle name = GCHandle.Alloc(Encoding.Unicode.GetBytes(_name + "\0"), GCHandleType.Pinned);
        try
        {
            BitConverter.TryWriteBytes(logFile.AsSpan(loggerName), name.AddrOfPinnedObject().ToInt64());
            Set(logFile, mode, realTimeAsRecordsWithRawTimes);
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

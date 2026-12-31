using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;
using Microsoft.Win32.SafeHandles;

namespace PowerTray.Services;

// The memory is what only this process uses, the same number as in Task Manager. The disk bytes are read and written since it started, the wake-ups counted since then for the threads it has now.
public readonly record struct RawProcess(int Id, int ParentId, string ImageName, long StartFileTime, long CpuTicks, long MemoryBytes, int Threads, long DiskBytes, long Wakes);

// AppId: only of apps that came as a package, for example from the Store.
public sealed record StartCommand(string Path, string Arguments, string AppId)
{
    // Not the arguments.
    public override string ToString() => System.IO.Path.GetFileName(Path);
}

// Reads every process in one Windows call. Process.GetProcesses hides the CPU time of system and other-user processes without admin rights.
public sealed class ProcessReader
{
    private const int SystemProcessInformation = 5;
    private const int SystemProcessorPerformanceInformation = 8;
    private const int ProcessCommandLineInformation = 60;
    private const int StatusInfoLengthMismatch = unchecked((int)0xC0000004);
    private const int ProcessQueryLimitedInformation = 0x1000;
    // SYSTEM_PROCESS_INFORMATION, followed by one SYSTEM_THREAD_INFORMATION for every thread.
    private const int HeaderSize = 256, ThreadSize = 80;
    private byte[] _buffer = GC.AllocateUninitializedArray<byte>(1 << 20, pinned: true);
    private bool _failureLogged;

    public IReadOnlyList<RawProcess> ReadAll()
    {
        int status;
        while ((status = NtQuerySystemInformation(SystemProcessInformation, _buffer, _buffer.Length, out int needed)) == StatusInfoLengthMismatch)
        {
            _buffer = GC.AllocateUninitializedArray<byte>(Math.Max(needed, _buffer.Length) + (256 << 10), pinned: true);
        }

        if (status != 0)
        {
            if (!_failureLogged)
            {
                _failureLogged = true;
                LogService.Info($"Windows refused the process list (status 0x{status:X8}).");
            }

            return [];
        }

        var processes = new List<RawProcess>(512);
        IntPtr entry = Marshal.UnsafeAddrOfPinnedArrayElement(_buffer, 0);
        while (true)
        {
            // SYSTEM_PROCESS_INFORMATION, 64-bit layout (the app is built for x64 only).
            int id = (int)Marshal.ReadInt64(entry, 80);
            if (id != 0) // 0 is the idle process: its "CPU time" is unused CPU.
            {
                processes.Add(new RawProcess(
                    id,
                    (int)Marshal.ReadInt64(entry, 88),
                    ReadUnicodeString(entry + 56),
                    Marshal.ReadInt64(entry, 32),
                    Marshal.ReadInt64(entry, 40) + Marshal.ReadInt64(entry, 48),
                    Marshal.ReadInt64(entry, 8),
                    Marshal.ReadInt32(entry, 4),
                    ReadDiskBytes(entry),
                    ReadWakes(entry)));
            }

            int next = Marshal.ReadInt32(entry);
            if (next == 0)
            {
                return processes;
            }

            entry += next;
        }
    }

    // What really went to and from the disk, not what came from memory. It lies between the threads and the name; older Windows has nothing there.
    private static long ReadDiskBytes(IntPtr entry)
    {
        const int countersSize = 40;
        IntPtr counters = entry + HeaderSize + Marshal.ReadInt32(entry, 4) * ThreadSize;
        return Marshal.ReadInt64(entry, 64) - counters.ToInt64() >= countersSize ? Marshal.ReadInt64(counters) + Marshal.ReadInt64(counters, 8) : 0;
    }

    // How often Windows let a thread of it run: every time the processor had to stop resting, or something else.
    private static long ReadWakes(IntPtr entry)
    {
        const int contextSwitches = 64;
        long wakes = 0;
        int threads = Marshal.ReadInt32(entry, 4);
        for (IntPtr thread = entry + HeaderSize; threads > 0; threads--, thread += ThreadSize)
        {
            wakes += (uint)Marshal.ReadInt32(thread, contextSwitches);
        }

        return wakes;
    }

    // CPU time of the whole computer since boot, summed over all processors, in the same 100 ns ticks as RawProcess.CpuTicks.
    public static (long Busy, long Total) ReadSystemTicks()
    {
        if (!GetSystemTimes(out long idle, out long kernel, out long user))
        {
            return default;
        }

        long total = kernel + user; // Kernel time includes idle time.
        return (total - idle, total);
    }

    // Works right after a process started and for administrator processes, unlike Process.MainModule.
    public static string? ReadImagePath(int processId)
    {
        const int queryLimitedInformation = 0x1000;
        IntPtr process = OpenProcess(queryLimitedInformation, false, processId);
        if (process == IntPtr.Zero)
        {
            return null;
        }

        try
        {
            var path = new StringBuilder(1024);
            int length = path.Capacity;
            return QueryFullProcessImageName(process, 0, path, ref length) ? path.ToString() : null;
        }
        finally
        {
            CloseHandle(process);
        }
    }

    // The script, module or class a process like PowerShell or Python runs, or null when Windows does not allow reading it (other users' processes).
    public static string? ReadScriptName(string fileName, int processId)
    {
        for (int depth = 0; depth < 5 && ReadCommandLine(processId) is { } commandLine; depth++)
        {
            // Python's multiprocessing workers carry no script name: the process that started them does.
            Match parent = Regex.Match(commandLine, @"\bspawn_main\(.*?\bparent_pid=(\d+)");
            if (!parent.Success || !int.TryParse(parent.Groups[1].Value, out processId))
            {
                return ScriptNames.Parse(fileName, commandLine);
            }
        }

        return null;
    }

    public static (string Part, int Page) ReadBrowserPart(string fileName, int processId) => ReadCommandLine(processId) is { } commandLine ? (BrowserParts.Parse(fileName, commandLine), BrowserParts.ParsePage(commandLine)) : (string.Empty, 0);

    // 0 when Windows does not tell.
    public static int ReadParentId(int processId)
    {
        const int basicInformation = 0;
        int size = 6 * IntPtr.Size, parent = 5 * IntPtr.Size;
        using SafeProcessHandle? process = Open(processId);
        IntPtr buffer = Marshal.AllocHGlobal(size);
        try
        {
            return process is not null && NtQueryInformationProcess(process.DangerousGetHandle(), basicInformation, buffer, size, out _) == 0 ? (int)Marshal.ReadIntPtr(buffer, parent) : 0;
        }
        finally
        {
            Marshal.FreeHGlobal(buffer);
        }
    }

    // How to start the same program again. The arguments can hold passwords: they only go back to Windows, never into a list or the log.
    public static StartCommand? ReadStartCommand(int processId)
    {
        if (ReadImagePath(processId) is not { } path)
        {
            return null;
        }

        using SafeProcessHandle? process = Open(processId);
        var appId = new StringBuilder(256);
        int length = appId.Capacity;
        return new StartCommand(path, ArgumentsOf(ReadCommandLine(processId) ?? string.Empty, path), process is not null && GetApplicationUserModelId(process, ref length, appId) == 0 ? appId.ToString() : string.Empty);
    }

    // What follows the program itself in a command line.
    public static string ArgumentsOf(string commandLine, string path)
    {
        commandLine = commandLine.Trim();
        int end = commandLine.StartsWith('"') ? commandLine.IndexOf('"', 1) + 1
            // Without quotes a path can have spaces too.
            : commandLine.StartsWith(path, StringComparison.OrdinalIgnoreCase) ? path.Length
            : commandLine.IndexOf(' ');
        return end <= 0 ? string.Empty : commandLine[end..].Trim();
    }

    // Keeps the CPU time of a process readable after it has ended. Null for processes Windows protects.
    public static SafeProcessHandle? Open(int processId)
    {
        SafeProcessHandle handle = OpenProcessHandle(ProcessQueryLimitedInformation, false, processId);
        if (!handle.IsInvalid)
        {
            return handle;
        }

        handle.Dispose();
        return null;
    }

    public static long? ReadCpuTicks(SafeProcessHandle process) =>
        !process.IsClosed && GetProcessTimes(process, out _, out _, out long kernel, out long user) ? kernel + user : null;

    // Ends one process at once. False when Windows does not allow it, or when the PC would crash without it.
    public static bool End(int processId, long startFileTime)
    {
        const int terminate = 0x0001;
        using SafeProcessHandle process = OpenProcessHandle(terminate | ProcessQueryLimitedInformation, false, processId);
        // Windows reuses process numbers: never end a different process that got the number since.
        return !process.IsInvalid && GetProcessTimes(process, out long started, out _, out _, out _) && started == startFileTime &&
            IsProcessCritical(process, out bool isCritical) && !isCritical && TerminateProcess(process, 1);
    }

    // CPU time of drivers answering the hardware since boot, over all processors. Windows charges it to no process.
    public static long ReadInterruptTicks() => ReadProcessors((times, at) => BitConverter.ToInt64(times, at + 24) + BitConverter.ToInt64(times, at + 32)).Sum();

    // The same for every processor by itself, in the order of Windows.
    // shortcut: the first 64 processors, read every processor group if someone has more.
    public static (long Busy, long Total)[] ReadProcessorTicks() => ReadProcessors((times, at) =>
    {
        long idle = BitConverter.ToInt64(times, at), total = BitConverter.ToInt64(times, at + 8) + BitConverter.ToInt64(times, at + 16); // Kernel time includes idle time.
        return (total - idle, total);
    });

    private static T[] ReadProcessors<T>(Func<byte[], int, T> read)
    {
        const int size = 48; // SYSTEM_PROCESSOR_PERFORMANCE_INFORMATION: idle, kernel, user, DPC and interrupt time, then a count.
        var processors = new byte[size * Environment.ProcessorCount];
        return NtQuerySystemInformation(SystemProcessorPerformanceInformation, processors, processors.Length, out int length) == 0
            ? Enumerable.Range(0, length / size).Select(i => read(processors, i * size)).ToArray()
            : [];
    }

    private static string? ReadCommandLine(int processId)
    {
        IntPtr process = OpenProcess(ProcessQueryLimitedInformation, false, processId);
        if (process == IntPtr.Zero)
        {
            return null;
        }

        IntPtr buffer = IntPtr.Zero;
        try
        {
            _ = NtQueryInformationProcess(process, ProcessCommandLineInformation, IntPtr.Zero, 0, out int size);
            if (size <= 0)
            {
                return null;
            }

            buffer = Marshal.AllocHGlobal(size);
            return NtQueryInformationProcess(process, ProcessCommandLineInformation, buffer, size, out _) == 0
                ? ReadUnicodeString(buffer)
                : null;
        }
        finally
        {
            Marshal.FreeHGlobal(buffer);
            CloseHandle(process);
        }
    }

    private static string ReadUnicodeString(IntPtr address)
    {
        int length = (ushort)Marshal.ReadInt16(address) / 2;
        IntPtr text = Marshal.ReadIntPtr(address, 8);
        return text == IntPtr.Zero ? string.Empty : Marshal.PtrToStringUni(text, length);
    }

    [DllImport("ntdll.dll")]
    private static extern int NtQuerySystemInformation(int informationClass, byte[] buffer, int length, out int returnLength);

    [DllImport("ntdll.dll")]
    private static extern int NtQueryInformationProcess(IntPtr process, int informationClass, IntPtr buffer, int length, out int returnLength);

    [DllImport("kernel32.dll")]
    private static extern bool GetSystemTimes(out long idle, out long kernel, out long user);

    [DllImport("kernel32.dll")]
    private static extern IntPtr OpenProcess(int access, bool inheritHandle, int processId);

    [DllImport("kernel32.dll", EntryPoint = "OpenProcess")]
    private static extern SafeProcessHandle OpenProcessHandle(int access, bool inheritHandle, int processId);

    [DllImport("kernel32.dll")]
    private static extern bool GetProcessTimes(SafeProcessHandle process, out long creation, out long exit, out long kernel, out long user);

    [DllImport("kernel32.dll")]
    private static extern bool IsProcessCritical(SafeProcessHandle process, out bool isCritical);

    [DllImport("kernel32.dll")]
    private static extern bool TerminateProcess(SafeProcessHandle process, uint exitCode);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
    private static extern int GetApplicationUserModelId(SafeProcessHandle process, ref int length, StringBuilder id);

    [DllImport("kernel32.dll")]
    private static extern bool CloseHandle(IntPtr handle);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
    private static extern bool QueryFullProcessImageName(IntPtr process, int flags, StringBuilder path, ref int length);
}

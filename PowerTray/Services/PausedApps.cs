using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace PowerTray.Services;

// Stops programs without ending them. Windows lets them go on by itself when PowerTray closes or crashes, because each pause lives only as long as its handle.
public sealed class PausedApps : IDisposable
{
    private const int SuspendResume = 0x0800, SetInformation = 0x0200, QueryLimitedInformation = 0x1000;
    private const uint ChangeState = 0x1F0001;
    private const int Suspend = 0;
    private readonly Dictionary<(int Id, long StartFileTime), Pause> _paused = [];

    // Windows 10 does not have it. There a crash of PowerTray would leave the programs stopped for good.
    public static bool IsSupported => Environment.OSVersion.Version.Build >= 22000;

    public int Count => _paused.Count;

    public IReadOnlyCollection<(int Id, long StartFileTime)> Processes => _paused.Keys;

    public bool IsPaused(int processId, long startFileTime) => _paused.ContainsKey((processId, startFileTime));

    // How many of them are paused now. Never PowerTray itself.
    public int Add(IEnumerable<(int Id, long StartFileTime)> processes)
    {
        if (!IsSupported)
        {
            return 0;
        }

        foreach ((int Id, long StartFileTime) process in processes.Where(process => process.Id != Environment.ProcessId && !_paused.ContainsKey(process)))
        {
            SafeProcessHandle handle = OpenProcess(SuspendResume | SetInformation | QueryLimitedInformation, false, process.Id);
            // Windows reuses process numbers: never stop a different process that got the number since.
            if (!handle.IsInvalid && GetProcessTimes(handle, out long started, out _, out _, out _) && started == process.StartFileTime &&
                NtCreateProcessStateChange(out SafeFileHandle state, ChangeState, IntPtr.Zero, handle, 0) == 0)
            {
                if (NtChangeProcessState(state, handle, Suspend, IntPtr.Zero, 0, 0) == 0)
                {
                    _paused[process] = new Pause(handle, state);
                    continue;
                }

                state.Dispose();
            }

            handle.Dispose();
        }

        return processes.Count(_paused.ContainsKey);
    }

    public void Remove(IEnumerable<(int Id, long StartFileTime)> processes)
    {
        foreach ((int, long) process in processes.ToArray())
        {
            if (_paused.Remove(process, out Pause? pause))
            {
                pause.Dispose();
            }
        }
    }

    // Forgets those that were ended.
    public void Keep(IReadOnlySet<(int Id, long StartFileTime)> running) => Remove(_paused.Keys.Where(process => !running.Contains(process)));

    public void Dispose() => Remove(_paused.Keys);

    // Closing the state lets the process go on.
    private sealed record Pause(SafeProcessHandle Process, SafeFileHandle State) : IDisposable
    {
        public void Dispose()
        {
            State.Dispose();
            Process.Dispose();
        }
    }

    [DllImport("kernel32.dll")]
    private static extern SafeProcessHandle OpenProcess(int access, bool inheritHandle, int processId);

    [DllImport("kernel32.dll")]
    private static extern bool GetProcessTimes(SafeProcessHandle process, out long creation, out long exit, out long kernel, out long user);

    [DllImport("ntdll.dll")]
    private static extern int NtCreateProcessStateChange(out SafeFileHandle state, uint access, IntPtr attributes, SafeProcessHandle process, ulong reserved);

    [DllImport("ntdll.dll")]
    private static extern int NtChangeProcessState(SafeFileHandle state, SafeProcessHandle process, int change, IntPtr extended, nuint extendedLength, ulong reserved);
}

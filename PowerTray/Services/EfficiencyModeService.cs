using System.Runtime.InteropServices;

namespace PowerTray.Services;

// Windows' Efficiency mode, the same as in Task Manager: lowest priority plus power-saving CPU speed. Needs no admin rights for the user's own apps.
public sealed class EfficiencyModeService
{
    private const int ProcessSetInformation = 0x0200;
    private const int ProcessQueryLimitedInformation = 0x1000;
    private const int ProcessPowerThrottling = 4;
    private const uint IdlePriority = 0x40;

    // Changed processes with their app and the priority they had before.
    private readonly Dictionary<(int Id, long StartFileTime), (string App, uint Priority)> _changed = [];

    public IReadOnlyCollection<string> Apps => _changed.Values.Select(change => change.App).ToHashSet(StringComparer.OrdinalIgnoreCase);

    public bool IsOn(string app) => _changed.Values.Any(change => IsSame(change.App, app));

    public IEnumerable<ChangedProcess> Changes => _changed.Select(change => new ChangedProcess(change.Key.Id, change.Key.StartFileTime, change.Value.Priority, true, 0));

    public static bool EndThrottling((int Id, long StartFileTime) process) => WithProcess(process, handle => SetThrottling(handle, on: false));

    // Slows down every process of the app that is not slowed yet. Call it again to include processes that started later.
    public void SlowDown(string app, IReadOnlyList<(int Id, long StartFileTime)> processes)
    {
        foreach ((int, long) ended in _changed.Where(change => IsSame(change.Value.App, app)).Select(change => change.Key).Except(processes).ToArray())
        {
            _changed.Remove(ended);
        }

        // A process started by a slowed one inherits its low priority: it goes back to what the app had before.
        // Low priority on the first call is the app's own choice, as browsers do for background tabs, and stays.
        uint? inherited = _changed.Values.Where(change => IsSame(change.App, app)).Select(change => (uint?)change.Priority).FirstOrDefault(priority => priority != IdlePriority);
        foreach ((int, long) process in processes.Where(process => !_changed.ContainsKey(process)))
        {
            TurnOn(app, process, inherited);
        }
    }

    public void Restore(string app)
    {
        foreach ((int, long) process in _changed.Where(change => IsSame(change.Value.App, app)).Select(change => change.Key).ToArray())
        {
            TurnOff(process);
        }
    }

    // Nothing else would undo it once PowerTray is closed.
    public void RestoreAll()
    {
        foreach (string app in Apps)
        {
            Restore(app);
        }
    }

    public static bool CanChange(IReadOnlyList<(int Id, long StartFileTime)> processes) => processes.Any(process => WithProcess(process, _ => true));

    // 0 when Windows does not tell.
    public static uint GetPriority((int Id, long StartFileTime) process)
    {
        uint priority = 0;
        WithProcess(process, handle => (priority = GetPriorityClass(handle)) > 0, ProcessQueryLimitedInformation);
        return priority;
    }

    public static bool SetPriority((int Id, long StartFileTime) process, uint priority) => WithProcess(process, handle => SetPriorityClass(handle, priority));

    private static bool IsSame(string left, string right) => left.Equals(right, StringComparison.OrdinalIgnoreCase);

    private void TurnOn(string app, (int Id, long StartFileTime) process, uint? inherited) => WithProcess(process, handle =>
    {
        uint priority = GetPriorityClass(handle);
        priority = priority == IdlePriority ? inherited ?? priority : priority;
        if (priority == 0 || !SetPriorityClass(handle, IdlePriority))
        {
            return false;
        }

        _changed[process] = (app, priority);
        return SetThrottling(handle, on: true);
    });

    private void TurnOff((int Id, long StartFileTime) process)
    {
        WithProcess(process, handle => SetPriorityClass(handle, _changed[process].Priority) & SetThrottling(handle, on: false));
        _changed.Remove(process);
    }

    internal static bool WithProcess((int Id, long StartFileTime) process, Func<IntPtr, bool> action, int access = ProcessSetInformation | ProcessQueryLimitedInformation)
    {
        IntPtr handle = OpenProcess(access, false, process.Id);
        if (handle == IntPtr.Zero)
        {
            return false;
        }

        try
        {
            // Windows reuses process numbers: never touch a different process that got the number since.
            return GetProcessTimes(handle, out long started, out _, out _, out _) && started == process.StartFileTime && action(handle);
        }
        finally
        {
            CloseHandle(handle);
        }
    }

    private static bool SetThrottling(IntPtr handle, bool on)
    {
        // "Off" gives the decision back to Windows instead of forcing full speed.
        var state = new PowerThrottlingState { Version = 1, ControlMask = on ? 1u : 0u, StateMask = on ? 1u : 0u };
        return SetProcessInformation(handle, ProcessPowerThrottling, ref state, Marshal.SizeOf<PowerThrottlingState>());
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct PowerThrottlingState
    {
        public uint Version;
        public uint ControlMask;
        public uint StateMask;
    }

    [DllImport("kernel32.dll")]
    private static extern IntPtr OpenProcess(int access, bool inheritHandle, int processId);

    [DllImport("kernel32.dll")]
    private static extern bool CloseHandle(IntPtr handle);

    [DllImport("kernel32.dll")]
    private static extern uint GetPriorityClass(IntPtr process);

    [DllImport("kernel32.dll")]
    private static extern bool SetPriorityClass(IntPtr process, uint priorityClass);

    [DllImport("kernel32.dll")]
    private static extern bool GetProcessTimes(IntPtr process, out long creation, out long exit, out long kernel, out long user);

    [DllImport("kernel32.dll")]
    private static extern bool SetProcessInformation(IntPtr process, int informationClass, ref PowerThrottlingState information, int size);
}

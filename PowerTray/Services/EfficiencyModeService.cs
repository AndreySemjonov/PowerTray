using System.Runtime.InteropServices;
using PowerTray.Models;

namespace PowerTray.Services;

// Windows' Efficiency mode, the same as in Task Manager: lowest priority plus power-saving CPU speed. Needs no admin rights for the user's own apps.
public sealed class EfficiencyModeService
{
    private const int ProcessSetInformation = 0x0200;
    private const int ProcessQueryLimitedInformation = 0x1000;
    private const int ProcessPowerThrottling = 4;
    private const uint IdlePriority = 0x40;

    // Changed processes with the priority they had before.
    private readonly Dictionary<(int Id, long StartFileTime), uint> _changed = [];

    public bool IsOn(IEnumerable<(int Id, long StartFileTime)> processes) => processes.Any(_changed.ContainsKey);

    public CommandResult Toggle(string appName, IReadOnlyList<(int Id, long StartFileTime)> processes)
    {
        if (processes.Count == 0)
        {
            return new CommandResult { Message = $"{appName} is not running now." };
        }

        bool turnOn = !IsOn(processes);
        int done = processes.Count(process => turnOn ? TurnOn(process) : !_changed.ContainsKey(process) || TurnOff(process));
        string state = turnOn ? "on" : "off";
        return done == 0
            ? new CommandResult { Message = $"Windows does not allow PowerTray to change {appName}." }
            : new CommandResult
            {
                Success = done == processes.Count,
                Message = done == processes.Count
                    ? $"Efficiency mode {state} for {appName}."
                    : $"Efficiency mode {state} for {done} of {processes.Count} processes of {appName}."
            };
    }

    // Nothing else would undo it once PowerTray is closed.
    public void RestoreAll()
    {
        foreach ((int Id, long StartFileTime) process in _changed.Keys.ToArray())
        {
            TurnOff(process);
        }
    }

    private bool TurnOn((int Id, long StartFileTime) process) => WithProcess(process, handle =>
    {
        uint priority = GetPriorityClass(handle);
        if (priority == 0 || !SetPriorityClass(handle, IdlePriority))
        {
            return false;
        }

        _changed.TryAdd(process, priority);
        return SetThrottling(handle, on: true);
    });

    private bool TurnOff((int Id, long StartFileTime) process)
    {
        bool restored = WithProcess(process, handle => SetPriorityClass(handle, _changed[process]) & SetThrottling(handle, on: false));
        _changed.Remove(process);
        return restored;
    }

    private static bool WithProcess((int Id, long StartFileTime) process, Func<IntPtr, bool> action)
    {
        IntPtr handle = OpenProcess(ProcessSetInformation | ProcessQueryLimitedInformation, false, process.Id);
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

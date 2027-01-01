using System.Runtime.InteropServices;
using System.Windows.Forms;

namespace PowerTray.Services;

// Puts the PC to sleep, as somebody would who walks away from it.
public static class PcSleep
{
    private const int SystemS3 = 5; // Where the answer of Windows says whether the PC knows classic sleep.
    private const int SystemExecutionState = 16;
    private const uint DisplayRequired = 2;
    private const uint SystemCommand = 0x0112;
    private const nint MonitorPower = 0xF170, Off = 2, Everybody = 0xFFFF;

    // How long nobody touched the mouse or the keyboard.
    public static TimeSpan Idle
    {
        get
        {
            var last = new LastInput { Size = Marshal.SizeOf<LastInput>() };
            return GetLastInputInfo(ref last) ? TimeSpan.FromMilliseconds(unchecked((uint)Environment.TickCount - last.Time)) : TimeSpan.Zero;
        }
    }

    // A film, a call or a presentation runs: a program has asked Windows to keep the screen on.
    public static bool IsScreenNeeded => CallNtPowerInformation(SystemExecutionState, 0, 0, out uint state, sizeof(uint)) == 0 && (state & DisplayRequired) != 0;

    public static void Start()
    {
        LogService.Info("Putting the PC to sleep.");
        var abilities = new byte[128];
        if (GetPwrCapabilities(abilities) && abilities[SystemS3] != 0)
        {
            Application.SetSuspendState(PowerState.Suspend, force: false, disableWakeEvent: false);
            return;
        }

        // With Modern Standby there is no such call: the PC sleeps as soon as its screen is off.
        PostMessage(Everybody, SystemCommand, MonitorPower, Off);
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct LastInput
    {
        public int Size;
        public uint Time;
    }

    [DllImport("user32.dll")]
    private static extern bool GetLastInputInfo(ref LastInput last);

    [DllImport("powrprof.dll")]
    private static extern uint CallNtPowerInformation(int level, nint input, uint inputSize, out uint state, uint size);

    [DllImport("powrprof.dll")]
    [return: MarshalAs(UnmanagedType.U1)]
    private static extern bool GetPwrCapabilities([Out] byte[] abilities);

    [DllImport("user32.dll")]
    private static extern bool PostMessage(nint window, uint message, nint command, nint value);
}

using System.Management;
using System.Runtime.InteropServices;

namespace PowerTray.Services;

// Brightness of the built-in screen. Windows calls back once at the start and then on every change, so nothing is polled.
public static class ScreenBrightness
{
    private const uint DeviceNotifyCallback = 2;
    private static readonly Guid MonitorBrightness = new("8ffee2c6-2d01-46be-adb9-398addc5b4ff");
    private static readonly Guid ConsoleDisplayState = new("6fe69556-704a-47a0-8f24-c28d936fda47");
    // Kept in a static field: Windows holds only a raw pointer to it.
    private static readonly NotifyCallback Callback = OnPowerSetting;
    private static volatile int _brightness = -1;
    private static volatile bool _isOff;

    private static int _started;

    // On any thread. Only after somebody asked for the brightness.
    public static event Action? TurnedOn;
    public static event Action? Changed;

    // Not in a static constructor: Windows may call back on another thread before registering returns, which would deadlock there.
    private static void Start()
    {
        foreach (Guid setting in new[] { MonitorBrightness, ConsoleDisplayState })
        {
            var parameters = new SubscribeParameters { Callback = Callback };
            uint error = PowerSettingRegisterNotification(setting, DeviceNotifyCallback, parameters, out _);
            if (error != 0)
            {
                LogService.Error($"Windows does not report screen brightness (error {error}).");
            }
        }
    }

    // 0 while the screen is off, null when Windows does not know (no built-in screen).
    public static double? Percent
    {
        get
        {
            StartOnce();
            return _brightness < 0 ? null : _isOff ? 0 : _brightness;
        }
    }

    // All screens, not only the built-in one.
    public static bool IsOff
    {
        get
        {
            StartOnce();
            return _isOff;
        }
    }

    // False without a built-in screen that is on. Slow: not for the UI thread.
    public static bool Set(int percent)
    {
        bool isSet = false;
        try
        {
            using var searcher = new ManagementObjectSearcher("root\\WMI", "SELECT * FROM WmiMonitorBrightnessMethods WHERE Active = TRUE");
            using ManagementObjectCollection screens = searcher.Get();
            foreach (ManagementObject screen in screens.Cast<ManagementObject>())
            {
                screen.InvokeMethod("WmiSetBrightness", [1u, (byte)Math.Clamp(percent, 0, 100)]);
                isSet = true;
            }
        }
        catch (Exception ex)
        {
            LogService.Error(ex, "Failed to set the screen brightness.");
        }

        return isSet;
    }

    private static void StartOnce()
    {
        if (Interlocked.Exchange(ref _started, 1) == 0)
        {
            Start();
        }
    }

    private static uint OnPowerSetting(IntPtr context, uint type, IntPtr setting)
    {
        // POWERBROADCAST_SETTING: a Guid, the data length, then the data.
        if (setting != IntPtr.Zero && Marshal.ReadInt32(setting, 16) >= 4)
        {
            Guid id = Marshal.PtrToStructure<Guid>(setting);
            int value = Marshal.ReadInt32(setting, 20);
            if (id == MonitorBrightness)
            {
                _brightness = Math.Clamp(value, 0, 100);
                Changed?.Invoke();
            }
            else if (id == ConsoleDisplayState)
            {
                bool wasOff = _isOff;
                _isOff = value == 0;
                if (wasOff && !_isOff)
                {
                    TurnedOn?.Invoke();
                }
            }
        }

        return 0;
    }

    private delegate uint NotifyCallback(IntPtr context, uint type, IntPtr setting);

    [StructLayout(LayoutKind.Sequential)]
    private struct SubscribeParameters
    {
        public NotifyCallback Callback;
        public IntPtr Context;
    }

    [DllImport("powrprof.dll")]
    private static extern uint PowerSettingRegisterNotification(in Guid setting, uint flags, in SubscribeParameters recipient, out IntPtr registration);
}

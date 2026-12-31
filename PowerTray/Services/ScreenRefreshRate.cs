using System.Management;
using System.Runtime.InteropServices;

namespace PowerTray.Services;

// Refresh rate of the built-in screen. Changes are temporary: Windows keeps the user's own rate saved and goes back to it at the next sign-in, whatever happens to PowerTray.
public static class ScreenRefreshRate
{
    private const int CurrentSettings = -1;
    private const int SavedSettings = -2;
    private const uint DisplayFrequencyField = 0x400000;
    private const int LowestOffered = 48; // Below this, scrolling and the mouse pointer visibly stutter.
    private static readonly uint[] BuiltInConnections = [0x80000000, 6, 11, 13]; // Internal, LVDS, embedded DisplayPort, embedded UDI.
    private static readonly object Sync = new();
    private static bool _isLowered;

    // Rates of the built-in screen at its present resolution, below its highest one. Empty without such a screen.
    public static IReadOnlyList<int> LowerRates()
    {
        if (FindBuiltInScreen() is not { } screen || Read(screen, CurrentSettings) is not { } current)
        {
            return [];
        }

        var rates = new SortedSet<int>();
        for (int i = 0; Read(screen, i) is { } mode; i++)
        {
            if ((mode.Width, mode.Height) == (current.Width, current.Height) && mode.Frequency >= LowestOffered)
            {
                rates.Add((int)mode.Frequency);
            }
        }

        return rates.SkipLast(1).ToArray();
    }

    // Lowers the rate on battery, never raises it, and goes back to the saved one otherwise. 0 leaves the screen alone.
    // wasLowered: PowerTray lowered it, maybe before it was started again.
    public static void Apply(bool pluggedIn, int batteryRate, bool wasLowered)
    {
        lock (Sync)
        {
            if ((batteryRate <= 0 && !_isLowered && !wasLowered) || FindBuiltInScreen() is not { } screen || Read(screen, CurrentSettings) is not { } current)
            {
                return;
            }

            if (!pluggedIn && batteryRate > 0)
            {
                if (current.Frequency > batteryRate)
                {
                    current.Fields = DisplayFrequencyField;
                    current.Frequency = (uint)batteryRate;
                    int result = ChangeDisplaySettingsEx(screen, ref current, IntPtr.Zero, 0, IntPtr.Zero);
                    _isLowered |= result == 0;
                    LogService.Info(result == 0 ? $"Screen lowered to {batteryRate} Hz on battery." : $"Windows refused {batteryRate} Hz for the screen ({result}).");
                }
                else
                {
                    _isLowered |= current.Frequency == batteryRate && IsBelowSaved(screen, current); // By an earlier PowerTray.
                }
            }
            // The second check finds a rate that an earlier PowerTray lowered and could not restore.
            else if (_isLowered || ((wasLowered || current.Frequency == batteryRate) && IsBelowSaved(screen, current)))
            {
                int result = ChangeDisplaySettingsEx(screen, IntPtr.Zero, IntPtr.Zero, 0, IntPtr.Zero);
                _isLowered = false;
                LogService.Info(result == 0 ? "Screen is back to its own refresh rate." : $"Windows did not restore the refresh rate ({result}).");
            }
        }
    }

    private static bool IsBelowSaved(string screen, DisplayMode current) => Read(screen, SavedSettings) is { } saved && saved.Frequency > current.Frequency;

    public static int? Current => FindBuiltInScreen() is { } screen ? (int?)Read(screen, CurrentSettings)?.Frequency : null;

    // The Windows name (\\.\DISPLAY1) of the built-in screen, when it is on.
    private static string? FindBuiltInScreen()
    {
        try
        {
            using var searcher = new ManagementObjectSearcher("root\\WMI", "SELECT InstanceName, VideoOutputTechnology FROM WmiMonitorConnectionParams WHERE Active = TRUE");
            using ManagementObjectCollection monitors = searcher.Get();
            // "DISPLAY\SHP1234\5&1a2b&0&UID1_0" here is "\\?\DISPLAY#SHP1234#5&1a2b&0&UID1#{...}" there.
            string[] builtIn = monitors.Cast<ManagementObject>()
                .Where(monitor => BuiltInConnections.Contains(Convert.ToUInt32(monitor["VideoOutputTechnology"])))
                .Select(monitor => (string)monitor["InstanceName"])
                .Select(name => $"#{name[(name.IndexOf('\\') + 1)..name.LastIndexOf('_')].Replace('\\', '#')}#")
                .ToArray();
            for (uint i = 0; Device(null, i, 0) is { } adapter; i++)
            {
                for (uint j = 0; Device(adapter.Name, j, 1) is { } monitor; j++)
                {
                    if (builtIn.Any(name => monitor.Id.Contains(name, StringComparison.OrdinalIgnoreCase)))
                    {
                        return adapter.Name;
                    }
                }
            }
        }
        catch (Exception ex)
        {
            LogService.Error(ex, "Failed to find the built-in screen.");
        }

        return null;

        static DisplayDevice? Device(string? adapter, uint index, uint flags)
        {
            var device = new DisplayDevice { Size = Marshal.SizeOf<DisplayDevice>() };
            return EnumDisplayDevices(adapter, index, ref device, flags) ? device : null;
        }
    }

    private static DisplayMode? Read(string screen, int index)
    {
        var mode = new DisplayMode { Size = (ushort)Marshal.SizeOf<DisplayMode>() };
        return EnumDisplaySettings(screen, index, ref mode) ? mode : null;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct DisplayDevice
    {
        public int Size;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)]
        public string Name;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)]
        public string Description;
        public int State;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)]
        public string Id;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)]
        public string Key;
    }

    // DEVMODE.
    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct DisplayMode
    {
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)]
        public string DeviceName;
        public ushort SpecVersion, DriverVersion, Size, DriverExtra;
        public uint Fields;
        public int PositionX, PositionY;
        public uint Orientation, FixedOutput;
        public short Color, Duplex, YResolution, TrueType, Collate;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)]
        public string FormName;
        public ushort LogPixels;
        public uint BitsPerPixel, Width, Height, Flags, Frequency;
        public uint IcmMethod, IcmIntent, MediaType, DitherType, Reserved1, Reserved2, PanningWidth, PanningHeight;
    }

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern bool EnumDisplayDevices(string? adapter, uint index, ref DisplayDevice device, uint flags);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern bool EnumDisplaySettings(string screen, int index, ref DisplayMode mode);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern int ChangeDisplaySettingsEx(string screen, ref DisplayMode mode, IntPtr window, uint flags, IntPtr parameter);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern int ChangeDisplaySettingsEx(string screen, IntPtr mode, IntPtr window, uint flags, IntPtr parameter);
}

using System.Runtime.InteropServices;

namespace PowerTray.Services;

// Intel's graphics driver can let the built-in screen use less power by changing the picture a little, in levels: DPST, or OPST on OLED screens.
// Through Intel's Graphics Control Library, which comes with the driver. The driver keeps what is set.
public static class ScreenPowerSaving
{
    public const int Off = 0;
    private const uint ApiVersion = 0x10001;
    private const uint Feature = 4; // CTL_POWER_OPTIMIZATION_FLAG_DPST, also for OLED.
    private static readonly object Sync = new();

    // The highest level. Null without such a screen and driver.
    public static int? Highest() => Use(pluggedIn: false, static (ref State state) => state.Highest);

    // Null when the driver does not offer it for that power source.
    public static int? Read(bool pluggedIn) => Use(pluggedIn, static (ref State state) => state.IsOn == 0 ? Off : state.Level);

    public static void Set(bool pluggedIn, int level) => Use(pluggedIn, (ref State state) =>
    {
        state.IsOn = (byte)(level > Off ? 1 : 0);
        state.Level = (byte)Math.Clamp(level, state.Lowest, state.Highest);
        uint kinds = state.Enabled != 0 ? state.Enabled : state.Supported;
        state.Enabled = kinds & (0 - kinds); // The driver takes one at a time.
        return level;
    }, save: true);

    private delegate int Work(ref State state);

    public static string NameOf(int level, int highest) => level switch
    {
        Off => "Off",
        _ when highest != 3 => $"Level {level} of {highest}",
        1 => "Low",
        2 => "Medium",
        _ => "High"
    };

    private static int? Use(bool pluggedIn, Work work, bool save = false)
    {
        lock (Sync)
        {
            IntPtr api = IntPtr.Zero;
            try
            {
                var start = new StartArguments { Size = Marshal.SizeOf<StartArguments>(), AppVersion = ApiVersion };
                if (ctlInit(ref start, out api) != 0)
                {
                    return null;
                }

                foreach (IntPtr output in List(api, ctlEnumerateDevices).SelectMany(adapter => List(adapter, ctlEnumerateDisplayOutputs)))
                {
                    var abilities = new Abilities { Size = Marshal.SizeOf<Abilities>(), Version = 1 };
                    if (ctlGetPowerOptimizationCaps(output, ref abilities) != 0 || (abilities.Features & Feature) == 0)
                    {
                        continue;
                    }

                    var state = new State { Size = Marshal.SizeOf<State>(), Version = 1, Feature = Feature, DetailsSize = 16, IsOnBattery = pluggedIn ? 0 : 1 };
                    if (ctlGetPowerOptimizationSetting(output, ref state) != 0 || state.Highest == 0)
                    {
                        continue;
                    }

                    int result = work(ref state);
                    uint problem = save ? ctlSetPowerOptimizationSetting(output, ref state) : 0;
                    return problem == 0 ? result : throw new InvalidOperationException($"The graphics driver refused it (0x{problem:X8}).");
                }
            }
            catch (Exception ex) when (ex is DllNotFoundException or EntryPointNotFoundException)
            {
                // No Intel driver, or one from before this existed.
            }
            finally
            {
                if (api != IntPtr.Zero)
                {
                    _ = ctlClose(api);
                }
            }

            return null;
        }
    }

    private delegate uint Enumerate(IntPtr of, ref int count, IntPtr[]? found);

    private static IntPtr[] List(IntPtr of, Enumerate enumerate)
    {
        int count = 0;
        if (enumerate(of, ref count, null) != 0 || count <= 0)
        {
            return [];
        }

        var found = new IntPtr[count];
        return enumerate(of, ref count, found) == 0 ? found : [];
    }

    // ctl_init_args_t.
    [StructLayout(LayoutKind.Sequential)]
    private struct StartArguments
    {
        public int Size;
        public byte Version;
        public uint AppVersion, Flags, SupportedVersion;
        public int Id1, Id2, Id3, Id4;
    }

    // ctl_power_optimization_caps_t.
    [StructLayout(LayoutKind.Sequential)]
    private struct Abilities
    {
        public int Size;
        public byte Version;
        public uint Features;
    }

    // ctl_power_optimization_settings_t with the DPST part of its union.
    [StructLayout(LayoutKind.Sequential)]
    private struct State
    {
        public int Size;
        public byte Version;
        public int Plan;
        public uint Feature;
        public byte IsOn;
        public int DetailsSize;
        public byte DetailsVersion, Lowest, Highest, Level;
        public uint Supported, Enabled;
        public int RestOfUnion;
        public int IsOnBattery;
    }

    [DllImport("ControlLib.dll")]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern uint ctlInit(ref StartArguments arguments, out IntPtr api);

    [DllImport("ControlLib.dll")]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern uint ctlClose(IntPtr api);

    [DllImport("ControlLib.dll")]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern uint ctlEnumerateDevices(IntPtr api, ref int count, [In, Out] IntPtr[]? adapters);

    [DllImport("ControlLib.dll")]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern uint ctlEnumerateDisplayOutputs(IntPtr adapter, ref int count, [In, Out] IntPtr[]? outputs);

    [DllImport("ControlLib.dll")]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern uint ctlGetPowerOptimizationCaps(IntPtr output, ref Abilities abilities);

    [DllImport("ControlLib.dll")]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern uint ctlGetPowerOptimizationSetting(IntPtr output, ref State state);

    [DllImport("ControlLib.dll")]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern uint ctlSetPowerOptimizationSetting(IntPtr output, ref State state);
}

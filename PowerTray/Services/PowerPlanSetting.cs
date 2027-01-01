using System.ComponentModel;
using System.Runtime.InteropServices;

namespace PowerTray.Services;

// One advanced setting of the power plan. Windows keeps a value for the charger and one for the battery.
public sealed class PowerPlanSetting(string group, string setting)
{
    private readonly Guid _group = Guid.Parse(group);
    private readonly Guid _setting = Guid.Parse(setting);

    // Empty when Windows does not tell.
    public static Guid ActivePlan()
    {
        if (PowerGetActiveScheme(IntPtr.Zero, out IntPtr plan) != 0)
        {
            return Guid.Empty;
        }

        try
        {
            return Marshal.PtrToStructure<Guid>(plan);
        }
        finally
        {
            LocalFree(plan);
        }
    }

    // Null when the plan or the setting is not there.
    public int? Read(bool pluggedIn, Guid plan) =>
        (pluggedIn ? PowerReadACValueIndex(IntPtr.Zero, plan, _group, _setting, out uint value) : PowerReadDCValueIndex(IntPtr.Zero, plan, _group, _setting, out value)) == 0 ? (int)value : null;

    public void Write(bool pluggedIn, Guid plan, int value)
    {
        uint problem = pluggedIn ? PowerWriteACValueIndex(IntPtr.Zero, plan, _group, _setting, (uint)value) : PowerWriteDCValueIndex(IntPtr.Zero, plan, _group, _setting, (uint)value);
        if (problem == 0 && plan == ActivePlan())
        {
            problem = PowerSetActiveScheme(IntPtr.Zero, plan); // Windows looks at the plan again only when it is chosen again.
        }

        if (problem != 0)
        {
            throw new Win32Exception((int)problem);
        }
    }

    [DllImport("powrprof.dll")]
    private static extern uint PowerGetActiveScheme(IntPtr root, out IntPtr scheme);

    [DllImport("powrprof.dll")]
    private static extern uint PowerSetActiveScheme(IntPtr root, in Guid scheme);

    [DllImport("powrprof.dll")]
    private static extern uint PowerReadACValueIndex(IntPtr root, in Guid scheme, in Guid group, in Guid setting, out uint value);

    [DllImport("powrprof.dll")]
    private static extern uint PowerReadDCValueIndex(IntPtr root, in Guid scheme, in Guid group, in Guid setting, out uint value);

    [DllImport("powrprof.dll")]
    private static extern uint PowerWriteACValueIndex(IntPtr root, in Guid scheme, in Guid group, in Guid setting, uint value);

    [DllImport("powrprof.dll")]
    private static extern uint PowerWriteDCValueIndex(IntPtr root, in Guid scheme, in Guid group, in Guid setting, uint value);

    [DllImport("kernel32.dll")]
    private static extern IntPtr LocalFree(IntPtr memory);
}

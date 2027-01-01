using System.ComponentModel;
using System.Runtime.InteropServices;
using Microsoft.Win32;

namespace PowerTray.Services;

// One advanced setting of the power plan. Windows keeps a value for the charger and one for the battery.
public sealed class PowerPlanSetting(string group, string setting)
{
    private const string PowerKey = @"SYSTEM\CurrentControlSet\Control\Power";
    // "Power efficiency", "Balanced" and "Performance" of Windows lie over the plan. Where one has a value of its own, that one counts.
    private static readonly Guid[] Modes = [new("961cc777-2547-4f9d-8174-7d86181b8a7a"), new("3af9b8d9-7c97-431d-ad78-34a8bfea439f"), new("ded574b5-45a0-4f42-8737-46345c09c238")];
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

    // The plan, and every power mode that would otherwise win over it.
    public IReadOnlyList<Guid> Plans(bool pluggedIn) => [ActivePlan(), .. Modes.Where(mode => HasOwnValue(mode, pluggedIn))];

    private bool HasOwnValue(Guid mode, bool pluggedIn)
    {
        string kind = pluggedIn ? "AcSettingIndex" : "DcSettingIndex";
        using RegistryKey? chosen = Registry.LocalMachine.OpenSubKey($@"{PowerKey}\User\PowerSchemes\{mode}\{_group}\{_setting}");
        using RegistryKey? given = Registry.LocalMachine.OpenSubKey($@"{PowerKey}\PowerSettings\{_group}\{_setting}\DefaultPowerSchemeValues\{mode}");
        return chosen?.GetValue(kind) is not null || given?.GetValue(kind) is not null || given?.GetValue("Prov" + kind) is not null;
    }

    // Null when the plan or the setting is not there.
    public int? Read(bool pluggedIn, Guid plan) =>
        (pluggedIn ? PowerReadACValueIndex(IntPtr.Zero, plan, _group, _setting, out uint value) : PowerReadDCValueIndex(IntPtr.Zero, plan, _group, _setting, out value)) == 0 ? (int)value : null;

    public void Write(bool pluggedIn, Guid plan, int value)
    {
        uint problem = pluggedIn ? PowerWriteACValueIndex(IntPtr.Zero, plan, _group, _setting, (uint)value) : PowerWriteDCValueIndex(IntPtr.Zero, plan, _group, _setting, (uint)value);
        if (problem == 0 && ActivePlan() is var active && (plan == active || Modes.Contains(plan)))
        {
            problem = PowerSetActiveScheme(IntPtr.Zero, active); // Windows looks at the plan again only when it is chosen again.
        }

        if (problem != 0)
        {
            throw new Win32Exception((int)problem);
        }
    }

    // What Windows really uses now, whatever the plan says. Null when it does not tell.
    public int? InEffect()
    {
        int? value = null;
        using var told = new ManualResetEventSlim();
        PowerChanged onChanged = (_, _, setting) =>
        {
            // The id of the setting, the length of the value, the value.
            if (Marshal.ReadInt32(setting, 16) == sizeof(int))
            {
                value = Marshal.ReadInt32(setting, 20);
            }

            told.Set();
            return 0;
        };
        var target = new ChangeTarget { OnChanged = Marshal.GetFunctionPointerForDelegate(onChanged) };
        if (PowerSettingRegisterNotification(_setting, CallFunction, ref target, out IntPtr registration) != 0)
        {
            return null;
        }

        told.Wait(TimeSpan.FromSeconds(1));
        _ = PowerSettingUnregisterNotification(registration); // Waits until no call is under way.
        GC.KeepAlive(onChanged);
        return value is { } known ? FromWindows(known) : null;
    }

    // For the lid Windows tells the number of the action, not its place in the list.
    private int FromWindows(int value)
    {
        using RegistryKey? setting = Registry.LocalMachine.OpenSubKey($@"{PowerKey}\PowerSettings\{_group}\{_setting}");
        foreach (string name in setting?.GetSubKeyNames() ?? [])
        {
            using RegistryKey? choice = int.TryParse(name, out _) ? setting!.OpenSubKey(name) : null;
            if (choice?.GetValue("SettingValue") is int number && number == value)
            {
                return int.Parse(name);
            }
        }

        return value;
    }

    private const int CallFunction = 2;

    private delegate uint PowerChanged(IntPtr context, uint type, IntPtr setting);

    private struct ChangeTarget
    {
        public IntPtr OnChanged;
        public IntPtr Context;
    }

    [DllImport("powrprof.dll")]
    private static extern uint PowerSettingRegisterNotification(in Guid setting, int flags, ref ChangeTarget target, out IntPtr registration);

    [DllImport("powrprof.dll")]
    private static extern uint PowerSettingUnregisterNotification(IntPtr registration);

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

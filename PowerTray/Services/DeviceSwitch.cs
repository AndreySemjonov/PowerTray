using System.Runtime.InteropServices;
using System.Text;
using PowerTray.Models;

namespace PowerTray.Services;

// The touch screen and the camera. Everybody can see whether they are on, only the helper service may switch them.
// shortcut: a camera in the old group "Imaging devices" is not found, that group has scanners too.
public static class DeviceSwitch
{
    public const LaptopDevices Devices = LaptopDevices.TouchScreen | LaptopDevices.Camera;
    private const string CameraClass = "{ca3e7ab9-b4c3-4ae6-8251-579ef933890f}", HumanInterfaceClass = "{745a17a0-74d3-11d0-b6fe-00a0c90f57da}";
    private const string TouchScreenUsage = "HID_DEVICE_UP:000D_U:0004";
    private const int DisabledByUser = 22;

    // Null: this PC has none.
    public static bool? IsOn(LaptopDevices device) => Find(device) is { Count: > 0 } nodes ? nodes.Any(node => !IsDisabled(node)) : null;

    // Without "persist", so that a restart of the PC always brings it back, whatever happens to PowerTray.
    public static CommandResult Set(LaptopDevices device, bool isOn)
    {
        IReadOnlyList<uint> nodes = Find(device);
        int[] problems = nodes.Where(node => IsDisabled(node) == isOn).Select(node => isOn ? CM_Enable_DevNode(node, 0) : CM_Disable_DevNode(node, 0)).Where(problem => problem != 0).ToArray();
        string message = nodes.Count == 0 ? "This PC has none." : problems.Length > 0 ? $"Windows refused it (code {problems[0]})." : string.Empty;
        LogService.Info($"{device} {(isOn ? "on" : "off")}: {(message.Length > 0 ? message : "done")}");
        return new CommandResult { Success = message.Length == 0, ExitCode = problems.FirstOrDefault(), Message = message };
    }

    private static IReadOnlyList<uint> Find(LaptopDevices device)
    {
        string group = device switch
        {
            LaptopDevices.Camera => CameraClass,
            LaptopDevices.TouchScreen => HumanInterfaceClass,
            _ => throw new ArgumentOutOfRangeException(nameof(device)) // The request can come from any program on this PC.
        };
        const uint presentInClass = 0x200 | 0x100;
        if (CM_Get_Device_ID_List_Size(out int length, group, presentInClass) != 0 || length <= 1)
        {
            return [];
        }

        var ids = new char[length];
        if (CM_Get_Device_ID_List(group, ids, length, presentInClass) != 0)
        {
            return [];
        }

        var nodes = new List<uint>();
        foreach (string id in new string(ids).Split('\0', StringSplitOptions.RemoveEmptyEntries))
        {
            if (CM_Locate_DevNode(out uint node, id, 0) == 0 && (device != LaptopDevices.TouchScreen || HardwareIdsOf(node).Contains(TouchScreenUsage, StringComparison.OrdinalIgnoreCase)))
            {
                nodes.Add(node);
            }
        }

        return nodes;
    }

    private static bool IsDisabled(uint node) => CM_Get_DevNode_Status(out _, out int problem, node, 0) == 0 && problem == DisabledByUser;

    private static string HardwareIdsOf(uint node)
    {
        const uint hardwareIds = 2;
        var value = new byte[4096];
        int size = value.Length;
        return CM_Get_DevNode_Registry_Property(node, hardwareIds, out _, value, ref size, 0) == 0 ? Encoding.Unicode.GetString(value, 0, size) : string.Empty;
    }

    [DllImport("cfgmgr32.dll", EntryPoint = "CM_Get_Device_ID_List_SizeW", CharSet = CharSet.Unicode)]
    private static extern int CM_Get_Device_ID_List_Size(out int length, string filter, uint flags);

    [DllImport("cfgmgr32.dll", EntryPoint = "CM_Get_Device_ID_ListW", CharSet = CharSet.Unicode)]
    private static extern int CM_Get_Device_ID_List(string filter, [Out] char[] ids, int length, uint flags);

    [DllImport("cfgmgr32.dll", EntryPoint = "CM_Locate_DevNodeW", CharSet = CharSet.Unicode)]
    private static extern int CM_Locate_DevNode(out uint node, string id, uint flags);

    [DllImport("cfgmgr32.dll")]
    private static extern int CM_Get_DevNode_Status(out uint status, out int problem, uint node, uint flags);

    [DllImport("cfgmgr32.dll", EntryPoint = "CM_Get_DevNode_Registry_PropertyW")]
    private static extern int CM_Get_DevNode_Registry_Property(uint node, uint property, out uint type, [Out] byte[] value, ref int size, uint flags);

    [DllImport("cfgmgr32.dll")]
    private static extern int CM_Enable_DevNode(uint node, uint flags);

    [DllImport("cfgmgr32.dll")]
    private static extern int CM_Disable_DevNode(uint node, uint flags);
}

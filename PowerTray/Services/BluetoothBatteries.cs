using System.Runtime.InteropServices;
using System.Text;

namespace PowerTray.Services;

public sealed record BluetoothBattery(string Name, int Percent, bool IsConnected);

// The battery level of a mouse, headset and so on, as Windows shows it in its Bluetooth settings.
// shortcut: Bluetooth only, a mouse with its own USB receiver tells its level only to the program of its maker.
public static class BluetoothBatteries
{
    public const int LowPercent = 20;
    // It has to go above this before the next warning: a level that goes up and down by one must not warn each time.
    private const int FinePercent = 30;
    private static readonly string[] Buses = ["BTHENUM", "BTHLE", "BTHLEDevice", "BTHHFENUM"];
    private static readonly PropertyKey Level = new(new("104EA319-6EE2-4701-BD47-8DDBF425BBE5"), 2);
    private static readonly PropertyKey Connected = new(new("83DA6326-97A6-4088-9453-A1923F573B29"), 15);
    // The same for every part of one device.
    private static readonly PropertyKey Container = new(new("8C7ED206-3F8A-4827-B3AB-AE9E1FAEFC6C"), 2);
    private static readonly PropertyKey DisplayName = new(new("B725F130-47EF-101A-A5F1-02608C9EEBAC"), 10);

    // Those in use first. The level of one that is not connected is the one Windows saw last.
    public static IReadOnlyList<BluetoothBattery> Read()
    {
        var parts = new List<(Guid Device, bool IsDevice, string Name, bool IsConnected, int? Percent)>();
        foreach (string bus in Buses)
        {
            const uint presentOnBus = 0x1 | 0x100;
            if (CM_Get_Device_ID_List_Size(out int length, bus, presentOnBus) != 0 || length <= 1)
            {
                continue;
            }

            var ids = new char[length];
            if (CM_Get_Device_ID_List(bus, ids, length, presentOnBus) != 0)
            {
                continue;
            }

            foreach (string id in new string(ids).Split('\0', StringSplitOptions.RemoveEmptyEntries))
            {
                if (CM_Locate_DevNode(out uint node, id, 0) == 0 && Read(node, Container) is { Length: 16 } container)
                {
                    parts.Add((new Guid(container), id.Contains(@"\DEV_", StringComparison.OrdinalIgnoreCase), Encoding.Unicode.GetString(Read(node, DisplayName) ?? []).TrimEnd('\0'),
                        Read(node, Connected) is [not 0, ..], Read(node, Level) is [<= 100 and var percent, ..] ? percent : null));
                }
            }
        }

        return parts.GroupBy(part => part.Device).Where(device => device.Any(part => part.Percent.HasValue))
            // Its services have names of their own: "... Hands-Free".
            .Select(device => new BluetoothBattery(device.OrderByDescending(part => part.IsDevice).First().Name, device.Min(part => part.Percent)!.Value, device.Any(part => part.IsConnected)))
            .Where(device => device.Name.Length > 0)
            .OrderByDescending(device => device.IsConnected).ThenBy(device => device.Name, StringComparer.CurrentCultureIgnoreCase)
            // Paired again it is there twice.
            .DistinctBy(device => device.Name).ToArray();
    }

    // The devices to warn about now. told: those that were warned about and not charged since.
    public static IReadOnlyList<BluetoothBattery> FindLow(IReadOnlyList<BluetoothBattery> devices, ISet<string> told)
    {
        foreach (BluetoothBattery device in devices.Where(device => device.Percent > FinePercent))
        {
            told.Remove(device.Name);
        }

        return devices.Where(device => device.IsConnected && device.Percent <= LowPercent && told.Add(device.Name)).ToArray();
    }

    private static byte[]? Read(uint node, PropertyKey key)
    {
        var value = new byte[512];
        int size = value.Length;
        return CM_Get_DevNode_Property(node, key, out _, value, ref size, 0) == 0 ? value[..size] : null;
    }

    private readonly record struct PropertyKey(Guid Set, uint Id);

    [DllImport("cfgmgr32.dll", EntryPoint = "CM_Get_Device_ID_List_SizeW", CharSet = CharSet.Unicode)]
    private static extern int CM_Get_Device_ID_List_Size(out int length, string filter, uint flags);

    [DllImport("cfgmgr32.dll", EntryPoint = "CM_Get_Device_ID_ListW", CharSet = CharSet.Unicode)]
    private static extern int CM_Get_Device_ID_List(string filter, [Out] char[] ids, int length, uint flags);

    [DllImport("cfgmgr32.dll", EntryPoint = "CM_Locate_DevNodeW", CharSet = CharSet.Unicode)]
    private static extern int CM_Locate_DevNode(out uint node, string id, uint flags);

    [DllImport("cfgmgr32.dll", EntryPoint = "CM_Get_DevNode_PropertyW")]
    private static extern int CM_Get_DevNode_Property(uint node, in PropertyKey key, out uint type, [Out] byte[] value, ref int size, uint flags);
}

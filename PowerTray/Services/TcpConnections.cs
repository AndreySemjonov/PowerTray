using System.Buffers.Binary;
using System.Net;
using System.Net.Sockets;
using System.Runtime.InteropServices;

namespace PowerTray.Services;

public sealed record TcpConnection(int ProcessId, IPEndPoint Local, IPEndPoint Remote, int State)
{
    public bool IsWaiting => State == 2;
    public bool IsConnected => State == 5;
    public string StateText => State switch { 2 => "Waiting", 3 or 4 => "Connecting", 5 => "Connected", _ => "Closing" };
}

// Every TCP connection with the process it belongs to. Windows does not tell the other side of UDP.
public static class TcpConnections
{
    private const int Closed = 1, TimeWait = 11;

    public static IReadOnlyList<TcpConnection> ReadAll() => [.. Read(AddressFamily.InterNetwork), .. Read(AddressFamily.InterNetworkV6)];

    // Where the other side is.
    public static string PlaceOf(IPAddress address)
    {
        if (IPAddress.IsLoopback(address))
        {
            return "This PC";
        }

        byte[] bytes = address.GetAddressBytes();
        bool isLocal = bytes.Length == 4
            // Home and company networks, addresses without a router, and those of providers and VPNs like Tailscale.
            ? bytes[0] == 10 || (bytes[0] == 172 && bytes[1] is >= 16 and < 32) || (bytes[0] == 192 && bytes[1] == 168) || (bytes[0] == 169 && bytes[1] == 254) || (bytes[0] == 100 && bytes[1] is >= 64 and < 128)
            : address.IsIPv6LinkLocal || (bytes[0] & 0xFE) == 0xFC;
        return isLocal ? "Local network" : "Internet";
    }

    private static List<TcpConnection> Read(AddressFamily family)
    {
        const int everyStateWithProcess = 5, tooSmall = 122;
        bool isV4 = family == AddressFamily.InterNetwork;
        int rowSize = isV4 ? 24 : 56, size = 1 << 16, error;
        byte[] table;
        do
        {
            table = new byte[size += 1 << 12];
            error = GetExtendedTcpTable(table, ref size, false, (int)family, everyStateWithProcess, 0);
        }
        while (error == tooSmall);

        var connections = new List<TcpConnection>();
        if (error != 0)
        {
            return connections;
        }

        for (int i = 0; i < BitConverter.ToInt32(table); i++)
        {
            ReadOnlySpan<byte> row = table.AsSpan(4 + i * rowSize, rowSize);
            // MIB_TCPROW_OWNER_PID and MIB_TCP6ROW_OWNER_PID; ports have the high byte first.
            TcpConnection connection = isV4
                ? new(BitConverter.ToInt32(row[20..]), Side(row[4..8], row[8..]), Side(row[12..16], row[16..]), BitConverter.ToInt32(row))
                : new(BitConverter.ToInt32(row[52..]), Side(row[..16], row[20..]), Side(row[24..40], row[44..]), BitConverter.ToInt32(row[48..]));
            // Hundreds of closed ones only wait for late packets and belong to no process any more.
            if (connection.State is not (Closed or TimeWait))
            {
                connections.Add(connection);
            }
        }

        return connections;
    }

    private static IPEndPoint Side(ReadOnlySpan<byte> address, ReadOnlySpan<byte> port)
    {
        var ip = new IPAddress(address);
        return new IPEndPoint(ip.IsIPv4MappedToIPv6 ? ip.MapToIPv4() : ip, BinaryPrimitives.ReadUInt16BigEndian(port));
    }

    [DllImport("iphlpapi.dll")]
    private static extern int GetExtendedTcpTable(byte[] table, ref int size, bool isSorted, int family, int tableClass, int reserved);
}

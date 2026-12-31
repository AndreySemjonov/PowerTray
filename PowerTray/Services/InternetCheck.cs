using System.Diagnostics;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Runtime.InteropServices;

namespace PowerTray.Services;

// Milliseconds until an answer, null without one. The signal is in dBm, only for Wi-Fi: -50 is strong, -80 is weak.
public sealed record InternetReading(string Adapter, bool IsWifi, double? RouterMs, double? InternetMs, double LostPercent, int? Signal, double? LinkMegabits)
{
    public int? SignalPercent => Signal is { } signal ? Math.Clamp(2 * (signal + 100), 0, 100) : null;

    // Where the slow part is.
    public string Judge() => Adapter.Length == 0 ? "Not connected"
        : InternetMs is null && RouterMs is null ? $"No answer, not even from the router: {(IsWifi ? "the Wi-Fi" : "the cable")} or the router"
        : InternetMs is null ? "The router answers, the internet does not: your provider"
        : IsWifi && Signal < -75 ? "Weak Wi-Fi: closer to the router it gets faster"
        : RouterMs > 40 ? $"Slow already on the way to the router{(IsWifi ? ": the Wi-Fi is busy or disturbed" : "")}"
        : LostPercent >= 10 ? "Some answers get lost"
        : InternetMs > 150 ? "Slow behind the router: your provider, or a VPN"
        : "Fine. When a page is slow, it is the page";
}

// How fast the router and the internet answer, for "is it my PC, my Wi-Fi or the internet?". It asks only when it is told to.
public sealed class InternetCheck
{
    private const int Timeout = 2000;
    private const int Remembered = 20;
    // A public server with a fixed address, so no name has to be looked up first. It gets nothing but the question whether it is there.
    private static readonly IPAddress Server = IPAddress.Parse("1.1.1.1");
    private static readonly TimeSpan Between = TimeSpan.FromSeconds(3), IsFresh = TimeSpan.FromSeconds(15);
    private readonly Queue<bool> _answered = new();
    private DateTimeOffset _last;
    private Task _running = Task.CompletedTask;
    private InternetReading? _latest;

    public InternetReading? Latest => (DateTimeOffset.Now - _last).Duration() < IsFresh ? _latest : null;

    public void Start()
    {
        if (_running.IsCompleted && (DateTimeOffset.Now - _last).Duration() >= Between)
        {
            _last = DateTimeOffset.Now;
            _running = Task.Run(ReadAsync);
        }
    }

    private async Task ReadAsync()
    {
        try
        {
            if (FindAdapter() is not { } adapter)
            {
                _latest = new InternetReading(string.Empty, false, null, null, 0, null, null);
                return;
            }

            bool isWifi = adapter.NetworkInterfaceType == NetworkInterfaceType.Wireless80211;
            IPAddress? router = adapter.GetIPProperties().GatewayAddresses.Select(gateway => gateway.Address).FirstOrDefault(address => address.AddressFamily == AddressFamily.InterNetwork && !address.Equals(IPAddress.Any));
            Task<double?> toRouter = router is null ? Task.FromResult<double?>(null) : PingAsync(router);
            double? internet = await PingAsync(Server) ?? await ConnectAsync(Server); // Some networks let no ping through.
            _answered.Enqueue(internet is not null);
            if (_answered.Count > Remembered)
            {
                _answered.Dequeue();
            }

            _latest = new InternetReading(adapter.Name, isWifi, await toRouter, internet, 100d * _answered.Count(answered => !answered) / _answered.Count, isWifi ? ReadSignal(new Guid(adapter.Id)) : null, adapter.Speed > 0 ? adapter.Speed / 1e6 : null);
        }
        catch (Exception ex)
        {
            LogService.Error(ex, "Could not check the internet.");
            _latest = null;
        }
    }

    // The one that Windows would use. Connecting without a protocol sends nothing.
    private static NetworkInterface? FindAdapter()
    {
        try
        {
            using var socket = new Socket(AddressFamily.InterNetwork, SocketType.Dgram, ProtocolType.Udp);
            socket.Connect(Server, 443);
            IPAddress own = ((IPEndPoint)socket.LocalEndPoint!).Address;
            return NetworkInterface.GetAllNetworkInterfaces().FirstOrDefault(adapter => adapter.GetIPProperties().UnicastAddresses.Any(address => address.Address.Equals(own)));
        }
        catch (SocketException)
        {
            return null;
        }
    }

    private static async Task<double?> PingAsync(IPAddress address)
    {
        try
        {
            using var ping = new Ping();
            PingReply reply = await ping.SendPingAsync(address, Timeout);
            return reply.Status == IPStatus.Success ? reply.RoundtripTime : null;
        }
        catch (PingException)
        {
            return null;
        }
    }

    private static async Task<double?> ConnectAsync(IPAddress address)
    {
        try
        {
            using var socket = new Socket(AddressFamily.InterNetwork, SocketType.Stream, ProtocolType.Tcp);
            using var tooLong = new CancellationTokenSource(Timeout);
            long start = Stopwatch.GetTimestamp();
            await socket.ConnectAsync(new IPEndPoint(address, 443), tooLong.Token);
            return Stopwatch.GetElapsedTime(start).TotalMilliseconds;
        }
        catch (Exception ex) when (ex is SocketException or OperationCanceledException)
        {
            return null;
        }
    }

    // Only the strength. For more, Windows wants the permission for the location.
    private static int? ReadSignal(Guid adapter)
    {
        const int Rssi = 0x10000102;
        if (WlanOpenHandle(2, 0, out _, out nint client) != 0)
        {
            return null;
        }

        try
        {
            if (WlanQueryInterface(client, ref adapter, Rssi, 0, out _, out nint data, 0) != 0)
            {
                return null;
            }

            int signal = Marshal.ReadInt32(data);
            WlanFreeMemory(data);
            return signal is < 0 and > -120 ? signal : null;
        }
        finally
        {
            _ = WlanCloseHandle(client, 0);
        }
    }

    [DllImport("wlanapi.dll")]
    private static extern int WlanOpenHandle(uint version, nint reserved, out uint negotiated, out nint client);

    [DllImport("wlanapi.dll")]
    private static extern int WlanCloseHandle(nint client, nint reserved);

    [DllImport("wlanapi.dll")]
    private static extern int WlanQueryInterface(nint client, ref Guid adapter, int code, nint reserved, out int size, out nint data, nint type);

    [DllImport("wlanapi.dll")]
    private static extern void WlanFreeMemory(nint memory);
}

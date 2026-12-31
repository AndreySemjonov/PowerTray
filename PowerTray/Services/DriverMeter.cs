using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using PowerTray.Models;

namespace PowerTray.Services;

// The file of a driver, and how much of the whole CPU it used to answer the hardware.
public sealed record DriverUse(string File, double Percent);

// Which drivers are behind the hardware interrupts: Windows tells administrators how long every call into a driver took. The helper service listens for a few seconds when it is asked.
public static class DriverMeter
{
    private static readonly TimeSpan ListenTime = TimeSpan.FromSeconds(3);
    private static readonly Guid PerfInfo = new("ce1dbfb4-137e-4da6-87b0-3f59aa102cbc");
    private static readonly object Sync = new();
    private const int SentDrivers = 20;

    // For the helper service.
    public static CommandResult Read()
    {
        lock (Sync)
        {
            try
            {
                return new CommandResult { Success = true, StandardOutput = Format(Listen().Take(SentDrivers)) };
            }
            catch (Exception ex)
            {
                LogService.Error(ex, "Could not listen to the drivers.");
                return new CommandResult { Success = false, ExitCode = -1, Message = ex.Message };
            }
        }
    }

    public static IReadOnlyList<DriverUse> Listen()
    {
        const int calls = 0x20, interrupts = 0x40;
        IReadOnlyList<(long Start, string File)> drivers = ReadDrivers();
        var ticks = new Dictionary<long, long>();
        long started = Stopwatch.GetTimestamp();
        using (new EventSession("PowerTray drivers", record =>
        {
            // EVENT_RECORD, 64-bit layout. The time of the event is the end of the call; the data starts with its beginning and the address of the called code.
            const int time = 16, provider = 24, opcode = 45, dataLength = 86, data = 96;
            if (IsCall(Marshal.ReadByte(record, opcode)) && Marshal.PtrToStructure<Guid>(record + provider) == PerfInfo && (ushort)Marshal.ReadInt16(record, dataLength) >= 16)
            {
                IntPtr values = Marshal.ReadIntPtr(record, data);
                long routine = Marshal.ReadInt64(values, 8);
                ticks[routine] = ticks.GetValueOrDefault(routine) + Math.Max(0, Marshal.ReadInt64(record, time) - Marshal.ReadInt64(values));
            }
        }, kernelFlags: calls | interrupts))
        {
            Thread.Sleep(ListenTime);
        }

        return Summarize(ticks, drivers, (double)(Stopwatch.GetTimestamp() - started) * Environment.ProcessorCount);
    }

    // Interrupts, also those by message, and the work that they put off for a moment: usual, by a thread and by a timer.
    private static bool IsCall(byte opcode) => opcode is 50 or 66 or 67 or 68 or 69;

    // The code belongs to the driver that starts last before it. An unknown one keeps an empty name.
    public static IReadOnlyList<DriverUse> Summarize(IReadOnlyDictionary<long, long> ticksByAddress, IReadOnlyList<(long Start, string File)> drivers, double allTicks)
    {
        // Addresses of the kernel have the highest bit set, so as numbers without a sign.
        (ulong Start, string File)[] ordered = drivers.Select(driver => ((ulong)driver.Start, driver.File)).OrderBy(driver => driver.Item1).ToArray();
        return ticksByAddress.GroupBy(item => ordered.LastOrDefault(driver => driver.Start <= (ulong)item.Key).File ?? string.Empty, StringComparer.OrdinalIgnoreCase)
            .Select(driver => new DriverUse(driver.Key, driver.Sum(item => (double)item.Value) / allTicks * 100))
            .OrderByDescending(driver => driver.Percent).ToArray();
    }

    // One "percent|file" per line.
    public static string Format(IEnumerable<DriverUse> drivers) => string.Join('\n', drivers.Select(driver => string.Create(CultureInfo.InvariantCulture, $"{driver.Percent:0.###}|{driver.File}")));

    public static IReadOnlyList<DriverUse> Parse(string text) => text.Split('\n', StringSplitOptions.RemoveEmptyEntries)
        .Select(line => line.Trim().Split('|', 2))
        .Where(parts => parts.Length == 2 && double.TryParse(parts[0], NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out _))
        .Select(parts => new DriverUse(parts[1], double.Parse(parts[0], CultureInfo.InvariantCulture))).ToArray();

    // "Intel(R) Wi-Fi Driver (Netwtw14.sys)"
    public static string Describe(string file)
    {
        if (file.Length == 0)
        {
            return "An unknown driver";
        }

        string name = Path.GetFileName(file);
        try
        {
            string? description = File.Exists(file) ? FileVersionInfo.GetVersionInfo(file).FileDescription?.Trim() : null;
            return name.Equals("ntoskrnl.exe", StringComparison.OrdinalIgnoreCase) ? "Windows itself" : string.IsNullOrEmpty(description) ? name : $"{description} ({name})";
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return name;
        }
    }

    private static IReadOnlyList<(long Start, string File)> ReadDrivers()
    {
        // Since Windows 11 24H2 the addresses are zero without this.
        const int debugPrivilege = 20;
        _ = RtlAdjustPrivilege(debugPrivilege, true, false, out _);
        _ = EnumDeviceDrivers(null, 0, out int size);
        var starts = new long[size / sizeof(long)];
        if (!EnumDeviceDrivers(starts, size, out size))
        {
            throw new Win32Exception();
        }

        string windows = Environment.GetFolderPath(Environment.SpecialFolder.Windows);
        return starts.Where(start => start != 0).Select(start =>
        {
            var path = new StringBuilder(512);
            _ = GetDeviceDriverFileName((IntPtr)start, path, path.Capacity);
            string file = path.ToString();
            const string systemRoot = @"\SystemRoot", device = @"\??\";
            return (start, file.StartsWith(systemRoot, StringComparison.OrdinalIgnoreCase) ? windows + file[systemRoot.Length..] : file.StartsWith(device, StringComparison.Ordinal) ? file[device.Length..] : file);
        }).ToArray();
    }

    [DllImport("ntdll.dll")]
    private static extern int RtlAdjustPrivilege(int privilege, [MarshalAs(UnmanagedType.U1)] bool enable, [MarshalAs(UnmanagedType.U1)] bool onlyThisThread, [MarshalAs(UnmanagedType.U1)] out bool wasEnabled);

    [DllImport("psapi.dll", SetLastError = true)]
    private static extern bool EnumDeviceDrivers(long[]? starts, int size, out int needed);

    [DllImport("psapi.dll", CharSet = CharSet.Unicode, EntryPoint = "GetDeviceDriverFileNameW")]
    private static extern int GetDeviceDriverFileName(IntPtr start, StringBuilder path, int size);
}

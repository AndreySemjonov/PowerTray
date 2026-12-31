using System.Runtime.InteropServices;
using System.Text;
using Microsoft.Win32.SafeHandles;

namespace PowerTray.Services;

// What an SSD says about itself. Needs no administrator.
// shortcut: only NVMe drives, which is what laptops have; add the SMART values of SATA drives if somebody needs them.
public sealed record DriveHealth(string Name, int UsedPercent, int Celsius, double WrittenTerabytes, long Hours, long Errors, int Spare, int LeastSpare, int Warnings)
{
    private const int LogSize = 512, HeaderSize = 48, MostDrives = 16;
    private const int SpareWarning = 1, ReliabilityWarning = 4, ReadOnlyWarning = 8;

    // Empty when it is fine. The percentage changes all the time, so it is not in the text.
    public string Problem => (Warnings & ReadOnlyWarning) != 0 ? "it can only be read any more."
        : (Warnings & ReliabilityWarning) != 0 ? "it says that it is not reliable any more."
        : (Warnings & SpareWarning) != 0 || Spare < LeastSpare ? "it is running out of spare parts."
        : UsedPercent >= 90 ? "90% of its planned life is used."
        : string.Empty;

    public int LeftPercent => Math.Clamp(100 - UsedPercent, 0, 100);

    public string Text => $"SSD health. {(Problem.Length > 0 ? $"Warning: {Problem} " : "")}{WrittenTerabytes:N1} TB written, {Celsius} °C, on for {Hours:N0} hours{(Errors > 0 ? $", {Errors:N0} read or write errors" : "")}";

    public static IReadOnlyList<DriveHealth> ReadAll() => Enumerable.Range(0, MostDrives).Select(Read).OfType<DriveHealth>().ToArray();

    private static DriveHealth? Read(int number)
    {
        // Without any rights: enough to ask.
        using SafeFileHandle drive = CreateFile($@"\\.\PhysicalDrive{number}", 0, 3, IntPtr.Zero, 3, 0, IntPtr.Zero);
        if (drive.IsInvalid)
        {
            return null;
        }

        // Page 2 of the NVMe log holds the health.
        const int healthProperty = 50, nameProperty = 0, nvme = 3, logPage = 2;
        return Ask(drive, [healthProperty, 0, nvme, logPage, 2, 0, HeaderSize - 8, LogSize], HeaderSize + LogSize) is { } health
            ? Parse(Ask(drive, [nameProperty, 0], 1024) is { } description ? NameIn(description) : string.Empty, health.AsSpan(HeaderSize, LogSize)) : null;
    }

    // Null when it is all zeros: some drives answer without saying anything.
    public static DriveHealth? Parse(string name, ReadOnlySpan<byte> log)
    {
        int kelvin = BitConverter.ToUInt16(log[1..]);
        return kelvin == 0 ? null : new DriveHealth(name.Length > 0 ? name : "SSD", log[5], kelvin - 273, BitConverter.ToUInt64(log[48..]) * 512_000d / 1e12, (long)BitConverter.ToUInt64(log[128..]), (long)BitConverter.ToUInt64(log[160..]), log[3], log[4], log[0]);
    }

    private static string NameIn(byte[] description)
    {
        int start = BitConverter.ToInt32(description, 16);
        return start <= 0 || start >= description.Length ? string.Empty : Encoding.ASCII.GetString(description, start, Math.Max(0, Array.IndexOf(description, (byte)0, start) - start)).Trim();
    }

    private static byte[]? Ask(SafeFileHandle drive, int[] question, int size)
    {
        const uint queryProperty = 0x2D1400;
        byte[] buffer = new byte[size];
        Buffer.BlockCopy(question, 0, buffer, 0, question.Length * sizeof(int));
        return DeviceIoControl(drive, queryProperty, buffer, size, buffer, size, out _, IntPtr.Zero) ? buffer : null;
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, EntryPoint = "CreateFileW")]
    private static extern SafeFileHandle CreateFile(string name, uint access, uint share, IntPtr security, uint creation, uint flags, IntPtr template);

    [DllImport("kernel32.dll")]
    private static extern bool DeviceIoControl(SafeFileHandle device, uint code, byte[] input, int inputSize, byte[] output, int outputSize, out int returned, IntPtr overlapped);
}

using System.Globalization;
using System.IO;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using Microsoft.Win32;
using PowerTray.Controls;
using PowerTray.Models;

namespace PowerTray.Services;

// What this PC is made of. Without the serial number: these lines end up in screenshots.
public static class ComputerInfo
{
    private const string HardwareKey = @"HARDWARE\DESCRIPTION\System\";
    // Of all graphics cards.
    private const string GraphicsKey = @"SYSTEM\CurrentControlSet\Control\Class\{4d36e968-e325-11ce-bfc1-08002be10318}";

    public static IReadOnlyList<LiveFact> Read(SystemMemoryInfo memory)
    {
        var facts = new List<LiveFact>();
        DateTime started = DateTime.Now - TimeSpan.FromMilliseconds(Environment.TickCount64);
        Add("Computer", $"{Text(HardwareKey + "BIOS", "SystemManufacturer")} {Text(HardwareKey + "BIOS", "SystemProductName")}");
        Add("Name", Environment.MachineName);
        Add("Windows", WindowsName(Text(@"SOFTWARE\Microsoft\Windows NT\CurrentVersion", "ProductName"), Environment.OSVersion.Version.Build, Text(@"SOFTWARE\Microsoft\Windows NT\CurrentVersion", "DisplayVersion"), Text(@"SOFTWARE\Microsoft\Windows NT\CurrentVersion", "UBR")));
        Add("Running since", $"{started:g}, {AppUsageRow.FormatUpTime(DateTime.Now - started)}");
        int fast = CpuCores.AreFast.Count(isFast => isFast);
        Add("Processor", $"{Text(HardwareKey + @"CentralProcessor\0", "ProcessorNameString")}, {Environment.ProcessorCount} processors{(fast > 0 ? $", {fast} of them fast" : "")}");
        Add("Memory", $"{memory.TotalText}, {memory.UsedText} in use");
        foreach (string card in SubKeys(GraphicsKey))
        {
            // Drivers of a remote desktop have no version here.
            if (Text(card, "DriverDesc") is { Length: > 0 } name && Text(card, "DriverVersion") is { Length: > 0 } version)
            {
                Add("Graphics", $"{name}, driver {version} of {Date(Text(card, "DriverDate"))}");
            }
        }

        foreach (System.Windows.Forms.Screen screen in System.Windows.Forms.Screen.AllScreens)
        {
            Add("Screen", $"{screen.Bounds.Width} × {screen.Bounds.Height}{(screen.Primary ? ", main screen" : "")}");
        }

        foreach (NetworkInterface adapter in NetworkInterface.GetAllNetworkInterfaces().Where(adapter => adapter.OperationalStatus == OperationalStatus.Up))
        {
            IPInterfaceProperties properties = adapter.GetIPProperties();
            // Only what leads out of this PC.
            if (properties.GatewayAddresses.Count > 0 && properties.UnicastAddresses.FirstOrDefault(address => address.Address.AddressFamily == AddressFamily.InterNetwork) is { } own)
            {
                Add("Network", $"{adapter.Name}, address {own.Address}");
            }
        }

        Add("BIOS", $"{Text(HardwareKey + "BIOS", "BIOSVersion")} of {Date(Text(HardwareKey + "BIOS", "BIOSReleaseDate"))}");
        return facts;

        void Add(string name, string text) => facts.Add(new LiveFact(name, text.Trim()));
    }

    // Drives and battery as cards, with what their graphs show from the last readings.
    public static IReadOnlyList<LiveCard> ReadCards(BatteryHealthInfo battery, Func<string, IReadOnlyList<GraphPoint>> speedOfDrive, IReadOnlyList<GraphPoint> batteryWatts)
    {
        List<LiveCard> cards = DriveInfo.GetDrives().Where(drive => drive.DriveType == DriveType.Fixed && drive.IsReady).Select(drive =>
        {
            string letter = drive.Name.TrimEnd('\\');
            string label = drive.VolumeLabel.Length > 0 ? $"{drive.VolumeLabel} ({letter})" : $"Drive {letter}";
            return new LiveCard("Disk", label, $"{Gigabytes(drive.AvailableFreeSpace)} free", $"of {Gigabytes(drive.TotalSize)}", speedOfDrive(letter), 0, 0, " MB/s", "#,0.0")
            {
                Percent = 100d * (drive.TotalSize - drive.AvailableFreeSpace) / Math.Max(1, drive.TotalSize)
            };
        }).ToList();
        if (battery.FullChargeCapacityMilliWattHours is { } full && battery.DesignCapacityMilliWattHours is { } design)
        {
            cards.Add(new LiveCard("Battery", "Battery health", $"{battery.HealthPercent:N0}%", $"{full / 1000d:N1} Wh of {design / 1000d:N1} Wh when new{(battery.CycleCount is { } cycles ? $", {cycles:N0} charge cycles" : "")}", batteryWatts, 0, 0, " W", "N1")
            {
                Percent = battery.HealthPercent
            });
        }

        return cards;
    }

    // Windows 11 still calls itself 10 in the registry.
    public static string WindowsName(string product, int build, string version, string revision) =>
        $"{(build >= 22000 ? product.Replace("Windows 10", "Windows 11") : product)} {version} ({build}{(revision.Length > 0 ? "." : "")}{revision})";

    // Hardware makers write the month first.
    public static string Date(string text) =>
        DateTime.TryParse(text, CultureInfo.InvariantCulture, out DateTime date) ? date.ToString("d") : text;

    private static string Gigabytes(long bytes) => $"{bytes / (double)(1L << 30):N0} GB";

    private static string Text(string key, string name)
    {
        using RegistryKey? opened = Registry.LocalMachine.OpenSubKey(key);
        return opened?.GetValue(name)?.ToString()?.Trim() ?? string.Empty;
    }

    private static IEnumerable<string> SubKeys(string key)
    {
        using RegistryKey? opened = Registry.LocalMachine.OpenSubKey(key);
        // The others are closed to users.
        return (opened?.GetSubKeyNames() ?? []).Where(name => name.All(char.IsDigit)).Select(name => $@"{key}\{name}").ToArray();
    }
}

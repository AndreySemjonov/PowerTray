namespace PowerTray.Models;

public sealed class ProcessUsageInfo
{
    public const string WindowsProductName = "Microsoft\u00AE Windows\u00AE Operating System";

    public const string OriginSeparator = " › ";
    // Not a process, but shown like one of Windows.
    public const string InterruptsName = "Hardware interrupts";

    private static readonly HashSet<string> SystemProcessNames = new(StringComparer.OrdinalIgnoreCase)
    {
        WindowsProductName, // In history saved before 0.9.9.
        "Application Frame Host",
        "COM Surrogate",
        "Console Window Host",
        "Data Exchange Host",
        "Desktop Window Manager",
        "File Explorer",
        InterruptsName,
        "Host Process for Windows Services",
        "Host Process for Windows Tasks",
        "Microsoft Defender",
        "Microsoft Defender SmartScreen",
        "Runtime Broker",
        "Shell Infrastructure Host",
        "ShellHost",
        "Start Menu",
        "System",
        "System Idle",
        "Text Input",
        "Windows Audio",
        "Windows Client Server Runtime",
        "Windows Sign-in Security",
        "User OOBE Broker",
        "Windows Explorer",
        "Windows Search",
        "Windows Security",
        "Windows Service Host",
        "Windows Shell",
        "Windows Shell Experience Host",
        "Windows Start Experience Host",
        "WMI Provider Host"
    };

    public int ProcessId { get; init; }
    public int ParentId { get; init; }
    public string Name { get; init; } = string.Empty;
    public double CpuPercent { get; init; }
    public double GpuPercent { get; init; }
    public string GpuEngine { get; init; } = string.Empty;
    // Of the processor for AI.
    public double NpuPercent { get; init; }
    public long MemoryBytes { get; init; }
    // Read and written, in megabytes per second.
    public double DiskSpeed { get; init; }
    // How often a second its threads got to run.
    public double Wakes { get; init; }
    // Sent and received, in megabytes per second. Only the helper service can tell.
    public double? NetworkSpeed { get; init; }
    // Which site a process of a browser shows. Only with the browser extension, and never saved.
    public string Site { get; init; } = string.Empty;
    public DateTime Started { get; init; }
    // The programs that started it, first one first.
    public string Origin { get; init; } = string.Empty;
    // For PowerShell, Python, Node.js and so on: the terminal, editor or other app it was started in. Empty for all others.
    public string Starter { get; init; } = string.Empty;
    // For browsers: what this process is for. Empty for all others.
    public string Part { get; init; } = string.Empty;
    public double EstimatedEnergyImpact { get; init; }
    public double EstimatedEnergyImpactBarPercent { get; init; }
    public double EstimatedEnergyPercent { get; init; }

    public string MemoryText => $"{MemoryBytes / 1024d / 1024d:N0} MB";
    public string CpuText => $"{CpuPercent:N1}%";
    public string GpuText => GpuPercent >= 0.05 ? $"{GpuPercent:N1}%" : "0%";
    public string GpuDetailText => string.IsNullOrWhiteSpace(GpuEngine)
        ? GpuText
        : $"{GpuText} · {GpuEngine}";
    public string EnergyText => $"{EstimatedEnergyPercent:N1}%";
    public bool IsSystemProcess => IsSystemName(Name);
    public static bool IsSystemName(string name) => SystemProcessNames.Contains(name);
    public string ResourceImpactBadgeText => IsSystemProcess ? "System" : "CPU";
    public string ResourceImpactText => $"{EstimatedEnergyImpactBarPercent:N0}";
    public string EstimatedDrainShareText => EstimatedEnergyPercent > 0.05
        ? $"{EstimatedEnergyPercent:N1}% of observed battery drop"
        : "not enough battery drop observed yet";
    public string ResourceImpactToolTip
    {
        get
        {
            string ownerText = IsSystemProcess
                ? "Windows/system process. Other apps can indirectly drive this work."
                : "App process ranked by CPU-attributed activity.";
            return string.Join(Environment.NewLine,
                Name,
                $"Type: {ResourceImpactBadgeText}",
                $"Current CPU: {CpuText}",
                $"Current GPU: {GpuDetailText}",
                $"Memory: {MemoryText}",
                $"Relative score: {ResourceImpactText}",
                $"Estimated share: {EstimatedDrainShareText}",
                ownerText,
                "Note: Windows does not expose exact per-app battery drain here.");
        }
    }
}

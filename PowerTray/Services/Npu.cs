using Microsoft.Win32;

namespace PowerTray.Services;

// The processor for AI in newer laptops. Windows counts it like a graphics card that cannot draw.
public static class Npu
{
    private const string ClassKey = @"SYSTEM\CurrentControlSet\Control\Class\{f01a9d53-3ff6-48d2-9f97-c8a7004be10c}";

    // Null without one. While no program uses it, Windows has no counter for it either.
    public static string? Name { get; } = ReadName();

    // The part of a counter's name that says which device it is about: "luid_0x00000000_0x00014D58".
    public static string AdapterOf(string instance)
    {
        int start = instance.IndexOf("luid_", StringComparison.Ordinal), end = instance.IndexOf("_phys", StringComparison.Ordinal);
        return start >= 0 && end > start ? instance[start..end] : string.Empty;
    }

    // Every graphics card has a 3D engine, also the one that Windows itself pretends to have.
    public static IReadOnlySet<string> AdaptersIn(IReadOnlyCollection<string> instances)
    {
        HashSet<string> graphics = instances.Where(instance => instance.EndsWith("engtype_3D", StringComparison.OrdinalIgnoreCase)).Select(AdapterOf).ToHashSet();
        return instances.Where(instance => instance.EndsWith("engtype_Neural", StringComparison.OrdinalIgnoreCase) || instance.Contains("engtype_Compute", StringComparison.OrdinalIgnoreCase))
            .Select(AdapterOf).Where(adapter => adapter.Length > 0 && !graphics.Contains(adapter)).ToHashSet();
    }

    private static string? ReadName()
    {
        try
        {
            using RegistryKey? devices = Registry.LocalMachine.OpenSubKey(ClassKey);
            foreach (string device in devices?.GetSubKeyNames().Where(name => name.All(char.IsDigit)) ?? [])
            {
                using RegistryKey? key = devices!.OpenSubKey(device);
                if (key?.GetValue("DriverDesc") is string { Length: > 0 } name)
                {
                    return name;
                }
            }
        }
        catch (Exception ex)
        {
            LogService.Info($"Could not look for an NPU: {ex.Message}");
        }

        return null;
    }
}

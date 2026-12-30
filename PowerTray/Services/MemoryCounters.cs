using System.Diagnostics;

namespace PowerTray.Services;

// In bytes: what Windows and its drivers hold, files kept in case somebody wants them again, and what nobody uses.
public sealed record MemoryParts(double Windows, double KeptFiles, double Free);

// The own memory of the graphics card, and what it uses of the PC. In bytes.
public sealed record GpuMemory(double Own, double Shared);

// Null when the counters of Windows are broken or switched off.
public static class MemoryCounters
{
    private static readonly HashSet<string> Missing = [];

    public static MemoryParts? ReadParts() => Read("Memory") is not { } counters ? null : new MemoryParts(
        Sum(counters, "Pool Nonpaged Bytes", "Pool Paged Resident Bytes", "System Driver Resident Bytes", "System Code Resident Bytes"),
        Sum(counters, "Standby Cache Normal Priority Bytes", "Standby Cache Reserve Bytes", "Standby Cache Core Bytes"),
        Sum(counters, "Free & Zero Page List Bytes"));

    public static GpuMemory? ReadGpu() => Read("GPU Adapter Memory") is not { } counters ? null : new GpuMemory(Sum(counters, "Dedicated Usage"), Sum(counters, "Shared Usage"));

    private static double Sum(InstanceDataCollectionCollection counters, params string[] names) =>
        names.Sum(name => counters[name]?.Values.Cast<InstanceData>().Sum(data => (double)data.RawValue) ?? 0);

    private static InstanceDataCollectionCollection? Read(string category)
    {
        lock (Missing)
        {
            if (Missing.Contains(category))
            {
                return null;
            }
        }

        try
        {
            return new PerformanceCounterCategory(category).ReadCategory();
        }
        catch (Exception ex)
        {
            lock (Missing)
            {
                Missing.Add(category);
            }

            LogService.Info($"Windows does not count \"{category}\": {ex.Message}");
            return null;
        }
    }
}

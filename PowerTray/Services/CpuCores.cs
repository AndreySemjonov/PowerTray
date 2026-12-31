using System.Diagnostics;
using System.Runtime.InteropServices;

namespace PowerTray.Services;

// How busy each processor is, which ones are the fast ones, and the speed they run at.
public sealed class CpuCores
{
    private const int RelationProcessorCore = 0;
    private (long Busy, long Total)[] _previous = [];
    private PerformanceCounter? _speed;
    private PerformanceCounter? _limit;
    private bool _hasSpeed = true;

    // Empty when all are alike.
    public static IReadOnlyList<bool> AreFast { get; } = ReadFastCores();

    // The speed of the busy ones, in GHz. Null until Windows tells.
    public double? Gigahertz { get; private set; }

    // How fast Windows and the BIOS let it run, 100 = no limit.
    public double? LimitPercent { get; private set; }

    // Empty until there are two readings.
    public IReadOnlyList<double> Read()
    {
        (long Busy, long Total)[] now = ProcessReader.ReadProcessorTicks();
        (long Busy, long Total)[] previous = _previous;
        _previous = now;
        return Percents(previous, now);
    }

    // After a pause the next reading starts over.
    public void Reset() => _previous = [];

    public static IReadOnlyList<double> Percents((long Busy, long Total)[] before, (long Busy, long Total)[] now) =>
        before.Length != now.Length ? [] : before.Zip(now, (was, @is) => @is.Total > was.Total ? Math.Clamp((@is.Busy - was.Busy) * 100d / (@is.Total - was.Total), 0, 100) : 0).ToArray();

    public void ReadSpeed()
    {
        if (!_hasSpeed)
        {
            return;
        }

        try
        {
            _speed ??= new PerformanceCounter("Processor Information", "Actual Frequency", "_Total", readOnly: true);
            Gigahertz = _speed.NextValue() is > 0 and var megahertz ? megahertz / 1000 : null;
            _limit ??= new PerformanceCounter("Processor Information", "% Performance Limit", "_Total", readOnly: true);
            LimitPercent = _limit.NextValue();
        }
        catch (Exception ex) // Older Windows, or broken counters.
        {
            _hasSpeed = false;
            LogService.Info($"No CPU speed from Windows: {ex.Message}");
        }
    }

    private static IReadOnlyList<bool> ReadFastCores()
    {
        int length = 0;
        _ = GetLogicalProcessorInformationEx(RelationProcessorCore, IntPtr.Zero, ref length);
        IntPtr buffer = Marshal.AllocHGlobal(length);
        try
        {
            if (!GetLogicalProcessorInformationEx(RelationProcessorCore, buffer, ref length))
            {
                return [];
            }

            var classes = new byte[Environment.ProcessorCount];
            for (int at = 0; at < length; at += Marshal.ReadInt32(buffer, at + 4))
            {
                // PROCESSOR_RELATIONSHIP: flags, efficiency class, 20 unused bytes, group count, then the mask of its logical processors.
                byte efficiencyClass = Marshal.ReadByte(buffer, at + 9);
                long mask = Marshal.ReadInt64(buffer, at + 32);
                for (int i = 0; i < Math.Min(64, classes.Length); i++)
                {
                    if ((mask >> i & 1) != 0)
                    {
                        classes[i] = efficiencyClass;
                    }
                }
            }

            return classes.Distinct().Count() < 2 ? [] : classes.Select(value => value == classes.Max()).ToArray();
        }
        finally
        {
            Marshal.FreeHGlobal(buffer);
        }
    }

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool GetLogicalProcessorInformationEx(int relation, IntPtr buffer, ref int length);
}

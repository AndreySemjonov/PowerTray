using System.Diagnostics;
using System.Runtime.InteropServices;

namespace PowerTray.Services;

// The same small jobs again and again, with pauses, as real use has them. So a slower CPU has as much to do as a fast one, and the watts can be compared.
public sealed class CpuWork : IDisposable
{
    private const int Workers = 4, PieceOfWork = 20_000, ThreadPowerThrottling = 3;
    private static readonly TimeSpan JobLength = TimeSpan.FromMilliseconds(40), Warmup = TimeSpan.FromMilliseconds(300);
    // Long enough for a CPU that needs seven times as long.
    private static readonly TimeSpan Period = TimeSpan.FromMilliseconds(300);
    private readonly List<(DateTimeOffset At, double Milliseconds)> _jobs = [];
    private CancellationTokenSource? _stop;

    public void Start()
    {
        Dispose();
        _jobs.Clear();
        _stop = new CancellationTokenSource();
        CancellationToken stop = _stop.Token;
        new Thread(() =>
        {
            UseFullSpeed();
            Work(Warmup, stop);
            int pieces = Work(JobLength, stop); // As much as fits now. From here on every job is that large.
            for (int i = 1; i < Workers; i++)
            {
                NewWorker(() => Repeat(pieces, stop)).Start();
            }

            Repeat(pieces, stop);
        })
        { IsBackground = true, Name = "CPU work" }.Start();
    }

    // How long a job took since then. The middle one: some have to wait for other programs.
    public double? MillisecondsSince(DateTimeOffset start)
    {
        lock (_jobs)
        {
            _jobs.RemoveAll(job => job.At < start);
            double[] times = _jobs.Select(job => job.Milliseconds).Order().ToArray();
            return times.Length == 0 ? null : times[times.Length / 2];
        }
    }

    // The speed of the fastest core while one of them has as much to do as it can. Null when Windows does not tell.
    public static async Task<double?> ReadTopGigahertzAsync()
    {
        try
        {
            return await Task.Factory.StartNew(() =>
            {
                UseFullSpeed();
                var category = new PerformanceCounterCategory("Processor Information");
                Work(Warmup, CancellationToken.None);
                InstanceDataCollection before = Read();
                Work(TimeSpan.FromSeconds(1), CancellationToken.None);
                InstanceDataCollection after = Read();
                double megahertz = after.Values.Cast<InstanceData>().Where(core => !core.InstanceName.Contains("_Total", StringComparison.OrdinalIgnoreCase) && before.Contains(core.InstanceName))
                    .Select(core => (double)CounterSample.Calculate(before[core.InstanceName]!.Sample, core.Sample)).DefaultIfEmpty().Max();
                return megahertz > 0 ? megahertz / 1000 : (double?)null;

                InstanceDataCollection Read() => category.ReadCategory()["Actual Frequency"]!;
            }, CancellationToken.None, TaskCreationOptions.LongRunning, TaskScheduler.Default); // A thread of its own, because of its speed.
        }
        catch (Exception ex) // Older Windows, or broken counters.
        {
            LogService.Info($"The speed of the CPU could not be checked: {ex.Message}");
            return null;
        }
    }

    public void Dispose()
    {
        _stop?.Cancel();
        _stop = null;
    }

    private static Thread NewWorker(Action run) => new(() =>
    {
        UseFullSpeed();
        run();
    })
    { IsBackground = true, Name = "CPU work" };

    private void Repeat(int pieces, CancellationToken stop)
    {
        while (!stop.IsCancellationRequested)
        {
            long start = Stopwatch.GetTimestamp();
            for (int i = 0; i < pieces; i++)
            {
                DoPiece();
            }

            TimeSpan took = Stopwatch.GetElapsedTime(start);
            lock (_jobs)
            {
                _jobs.Add((DateTimeOffset.Now, took.TotalMilliseconds));
            }

            stop.WaitHandle.WaitOne(took < Period ? Period - took : TimeSpan.Zero);
        }
    }

    // Returns how many pieces fit.
    private static int Work(TimeSpan length, CancellationToken stop)
    {
        int pieces = 0;
        for (long start = Stopwatch.GetTimestamp(); Stopwatch.GetElapsedTime(start) < length && !stop.IsCancellationRequested; pieces++)
        {
            DoPiece();
        }

        return Math.Max(1, pieces);
    }

    private static void DoPiece()
    {
        double value = 1;
        for (int n = 0; n < PieceOfWork; n++)
        {
            value = Math.Sqrt(value + n);
        }

        GC.KeepAlive(value);
    }

    // Windows slows programs without a visible window on battery, whatever the power plan says.
    private static void UseFullSpeed()
    {
        var state = new ThrottlingState { Version = 1, ControlMask = 1, StateMask = 0 };
        _ = SetThreadInformation(GetCurrentThread(), ThreadPowerThrottling, ref state, Marshal.SizeOf<ThrottlingState>());
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct ThrottlingState
    {
        public uint Version;
        public uint ControlMask;
        public uint StateMask;
    }

    [DllImport("kernel32.dll")]
    private static extern IntPtr GetCurrentThread();

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetThreadInformation(IntPtr thread, int informationClass, ref ThrottlingState information, int size);
}

namespace PowerTray.Services;

// Keeps a part of the CPU busy, for measuring. Below normal priority, so the PC stays usable.
public sealed class CpuLoad : IDisposable
{
    private CancellationTokenSource? _stop;

    public void Set(double share)
    {
        Dispose();
        if (share <= 0)
        {
            return;
        }

        _stop = new CancellationTokenSource();
        CancellationToken stop = _stop.Token;
        for (int i = Math.Max(1, (int)Math.Round(Environment.ProcessorCount * share)); i > 0; i--)
        {
            new Thread(() =>
            {
                double value = 1;
                while (!stop.IsCancellationRequested)
                {
                    for (int n = 0; n < 100_000; n++)
                    {
                        value = Math.Sqrt(value + n);
                    }
                }

                GC.KeepAlive(value);
            })
            { IsBackground = true, Priority = ThreadPriority.BelowNormal, Name = "CPU load" }.Start();
        }
    }

    public void Dispose()
    {
        _stop?.Cancel();
        _stop = null;
    }
}

using System.Runtime.InteropServices;

namespace PowerTray.Services;

// Lets an app use only some of the processors, so the PC stays quick and cooler while it works.
public sealed class ProcessorLimits
{
    // Limited processes with their app, the processors they had before and those they got.
    private readonly Dictionary<(int Id, long StartFileTime), (string App, long Before, long Mask)> _limited = [];

    public IReadOnlyCollection<string> Apps => _limited.Values.Select(limit => limit.App).ToHashSet(StringComparer.OrdinalIgnoreCase);

    public IEnumerable<ChangedProcess> Changes => _limited.Select(limit => new ChangedProcess(limit.Key.Id, limit.Key.StartFileTime, 0, false, limit.Value.Before));

    public static bool SetProcessors((int Id, long StartFileTime) process, long mask) => EfficiencyModeService.WithProcess(process, handle => SetProcessAffinityMask(handle, (nint)mask));

    // The slow ones first: they heat less, and the fast ones stay free for everything else.
    // shortcut: at most 64 processors, use CPU sets if a larger PC ever needs it.
    public static long MaskFor(int count, IReadOnlyList<bool> areFast, int processors) =>
        Enumerable.Range(0, Math.Min(64, processors)).OrderBy(areFast.ElementAtOrDefault).Take(count).Aggregate(0L, (mask, processor) => mask | 1L << processor);

    // Call it again to include processes that started later.
    public void Limit(string app, int count, IReadOnlyList<(int Id, long StartFileTime)> processes)
    {
        foreach ((int, long) ended in Of(app).Except(processes).ToArray())
        {
            _limited.Remove(ended);
        }

        long mask = MaskFor(count, CpuCores.AreFast, Environment.ProcessorCount);
        foreach ((int Id, long StartFileTime) process in processes.Where(process => !_limited.TryGetValue(process, out var limit) || limit.Mask != mask))
        {
            EfficiencyModeService.WithProcess(process, handle =>
            {
                if (!GetProcessAffinityMask(handle, out nint now, out nint all) || now == 0)
                {
                    return false;
                }

                // A process started by a limited one gets the same limit from Windows: it had no choice of its own before.
                long before = _limited.TryGetValue(process, out var known) ? known.Before : now == mask ? all : now;
                // An app that chose its processors itself keeps to them.
                long wanted = (before & mask) != 0 ? before & mask : mask;
                if (!SetProcessAffinityMask(handle, (nint)wanted))
                {
                    return false;
                }

                _limited[process] = (app, before, mask);
                return true;
            });
        }
    }

    // shortcut: programs with another name that it started while limited keep the limit until they close, follow the parents if that ever matters.
    public void Restore(string app)
    {
        foreach ((int, long) process in Of(app).ToArray())
        {
            SetProcessors(process, _limited[process].Before);
            _limited.Remove(process);
        }
    }

    // Nothing else would undo it once PowerTray is closed.
    public void RestoreAll()
    {
        foreach (string app in Apps)
        {
            Restore(app);
        }
    }

    private IEnumerable<(int Id, long StartFileTime)> Of(string app) => _limited.Where(limit => limit.Value.App.Equals(app, StringComparison.OrdinalIgnoreCase)).Select(limit => limit.Key);

    [DllImport("kernel32.dll")]
    private static extern bool GetProcessAffinityMask(IntPtr process, out nint processMask, out nint systemMask);

    [DllImport("kernel32.dll")]
    private static extern bool SetProcessAffinityMask(IntPtr process, nint mask);
}

namespace PowerTray.Services;

// Gives an app the same priority every time it runs.
public sealed class AppPriorities
{
    // Changed processes with their app, the priority they had before and the one they got.
    private readonly Dictionary<(int Id, long StartFileTime), (string App, uint Before, uint Priority)> _changed = [];

    public IReadOnlyCollection<string> Apps => _changed.Values.Select(change => change.App).ToHashSet(StringComparer.OrdinalIgnoreCase);

    public IEnumerable<ChangedProcess> Changes => _changed.Select(change => new ChangedProcess(change.Key.Id, change.Key.StartFileTime, change.Value.Before, false, 0));

    // Call it again to include processes that started later. Once per process: what the user sets by hand afterwards stays.
    public void Set(string app, uint priority, IReadOnlyList<(int Id, long StartFileTime)> processes)
    {
        foreach ((int, long) ended in Of(app).Except(processes).ToArray())
        {
            _changed.Remove(ended);
        }

        foreach ((int Id, long StartFileTime) process in processes.Where(process => !_changed.TryGetValue(process, out var change) || change.Priority != priority))
        {
            uint before = _changed.TryGetValue(process, out var known) ? known.Before : EfficiencyModeService.GetPriority(process);
            if (before > 0 && EfficiencyModeService.SetPriority(process, priority))
            {
                _changed[process] = (app, before, priority);
            }
        }
    }

    public void Restore(string app)
    {
        foreach ((int, long) process in Of(app).ToArray())
        {
            EfficiencyModeService.SetPriority(process, _changed[process].Before);
            _changed.Remove(process);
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

    private IEnumerable<(int Id, long StartFileTime)> Of(string app) => _changed.Where(change => change.Value.App.Equals(app, StringComparison.OrdinalIgnoreCase)).Select(change => change.Key);
}

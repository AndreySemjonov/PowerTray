using PowerTray.Models;

namespace PowerTray.Services;

// Another power plan while an app runs, and the user's own one again afterwards. What was there before is saved, so it also comes back after a crash.
// Read and set work on the plan for the charger (true) or the battery (false): Windows keeps both.
public sealed class AppPowerPlan(SettingsService settings, Func<bool, WindowsPowerMode?> read, Func<bool, WindowsPowerMode, Task> set)
{
    // The user chose another plan while these run: left alone until they close.
    private readonly HashSet<string> _leftAlone = new(StringComparer.OrdinalIgnoreCase);
    private string[] _running = [];
    private bool _isBusy;

    public BeforeAppPlan? Current => settings.Current.BeforeAppPlan;

    // Call it after every list of processes. Not allowed: something else decides about the plan now.
    public async Task UpdateAsync(IReadOnlySet<string> running, bool pluggedIn, bool isAllowed = true)
    {
        if (_isBusy)
        {
            return;
        }

        _isBusy = true;
        try
        {
            _running = settings.Current.AppRules.Where(rule => rule.Plan is not null && running.Contains(rule.App)).Select(rule => rule.App).ToArray();
            _leftAlone.IntersectWith(_running);
            // The strongest one, when several of these apps run.
            AppRule? wanted = isAllowed ? settings.Current.AppRules.Where(rule => _running.Contains(rule.App) && !_leftAlone.Contains(rule.App)).MaxBy(rule => rule.Plan) : null;
            if (Current is { } current && (current.Plan != wanted?.Plan || current.PluggedIn != pluggedIn))
            {
                await PutBackAsync();
            }

            if (wanted is { Plan: { } plan } && Current is null && read(pluggedIn) is { } before && before != plan)
            {
                Save(new BeforeAppPlan(wanted.App, plan, before, pluggedIn));
                await set(pluggedIn, plan);
            }
        }
        finally
        {
            _isBusy = false;
        }
    }

    // Only when the plan still is what the app got: a later choice in Windows' own settings stays.
    public async Task PutBackAsync()
    {
        if (Current is not { } before)
        {
            return;
        }

        Save(null);
        if (read(before.PluggedIn) == before.Plan)
        {
            await set(before.PluggedIn, before.Before);
        }
    }

    // The user clicked a plan: that one stays.
    public void UserChose()
    {
        _leftAlone.UnionWith(_running);
        if (Current is not null)
        {
            Save(null);
        }
    }

    // A Wi-Fi profile wants a plan. True: it has to wait until the app is done.
    public bool Waits(bool pluggedIn, WindowsPowerMode mode)
    {
        if (Current is not { } current || current.PluggedIn != pluggedIn)
        {
            return false;
        }

        Save(current with { Before = mode });
        return true;
    }

    private void Save(BeforeAppPlan? before)
    {
        settings.Current.BeforeAppPlan = before;
        settings.Save(settings.Current);
    }
}

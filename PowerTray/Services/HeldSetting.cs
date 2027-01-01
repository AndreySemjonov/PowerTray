namespace PowerTray.Services;

// What a setting was before PowerTray changed it. Plan: the power plan it belongs to, empty for a driver.
public sealed record HeldValue(bool PluggedIn, int Before, int Now, Guid Plan);

// A setting outside PowerTray, with one value for the charger and one for the battery. The old one is saved before it changes, so it also comes back after a crash.
public sealed class HeldSetting(Func<bool, Guid, int?> read, Action<bool, Guid, int> set, Func<Guid> readPlan, Func<List<HeldValue>> held, Action save)
{
    private readonly SemaphoreSlim _busy = new(1);
    private readonly object _sync = new();
    private bool _isClosed;

    // What it would be without PowerTray.
    public int? Own(bool pluggedIn) => held().Find(value => value.PluggedIn == pluggedIn)?.Before ?? read(pluggedIn, readPlan());

    // Wanted: null leaves the user's own value alone. Call it on the thread of the window; the slow part runs elsewhere.
    public async Task UpdateAsync(Func<bool, int?> wanted)
    {
        await _busy.WaitAsync();
        try
        {
            foreach (bool pluggedIn in new[] { false, true })
            {
                HeldValue? old = held().Find(value => value.PluggedIn == pluggedIn);
                int? target = wanted(pluggedIn);
                if (old is null && target is null)
                {
                    continue;
                }

                Guid plan = readPlan();
                if (old is not null && (target != old.Now || plan != old.Plan))
                {
                    await Task.Run(() => PutBack(old));
                    Forget(old);
                    old = null;
                }

                if (old is null && target is { } value && await Task.Run(() => read(pluggedIn, plan)) is { } before && before != value && !_isClosed)
                {
                    var changed = new HeldValue(pluggedIn, before, value, plan);
                    held().Add(changed);
                    save();
                    try
                    {
                        await Task.Run(() =>
                        {
                            lock (_sync)
                            {
                                if (!_isClosed)
                                {
                                    set(pluggedIn, plan, value);
                                }
                            }
                        });
                    }
                    catch
                    {
                        Forget(changed);
                        throw;
                    }
                }
            }
        }
        finally
        {
            _busy.Release();
        }
    }

    // When PowerTray closes. Nothing is changed afterwards.
    public void Close()
    {
        lock (_sync)
        {
            _isClosed = true;
            foreach (HeldValue old in held().ToArray())
            {
                PutBack(old);
                Forget(old);
            }
        }
    }

    // Only what still is as PowerTray set it: a later choice elsewhere stays.
    private void PutBack(HeldValue old)
    {
        if (read(old.PluggedIn, old.Plan) == old.Now)
        {
            set(old.PluggedIn, old.Plan, old.Before);
        }
    }

    private void Forget(HeldValue old)
    {
        held().Remove(old);
        save();
    }
}

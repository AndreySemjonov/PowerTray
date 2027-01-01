namespace PowerTray.Services;

// What a setting was before PowerTray changed it. Plan: the power plan it belongs to, empty for a driver.
public sealed record HeldValue(bool PluggedIn, int Before, int Now, Guid Plan);

// A setting outside PowerTray, with one value for the charger and one for the battery. The old one is saved before it changes, so it also comes back after a crash.
public sealed class HeldSetting(Func<bool, Guid, int?> read, Action<bool, Guid, int> set, Func<bool, IReadOnlyList<Guid>> readPlans, Func<List<HeldValue>> held, Action save)
{
    private readonly SemaphoreSlim _busy = new(1);
    private readonly object _sync = new();
    private bool _isClosed;

    // What it would be without PowerTray.
    public int? Own(bool pluggedIn) => held().Find(value => value.PluggedIn == pluggedIn)?.Before ?? (readPlans(pluggedIn) is [var plan, ..] ? read(pluggedIn, plan) : null);

    // Wanted: null leaves the user's own value alone. Call it on the thread of the window; the slow part runs elsewhere.
    public async Task UpdateAsync(Func<bool, int?> wanted)
    {
        await _busy.WaitAsync();
        try
        {
            foreach (bool pluggedIn in new[] { false, true })
            {
                HeldValue[] olds = held().Where(value => value.PluggedIn == pluggedIn).ToArray();
                int? target = wanted(pluggedIn);
                if (olds.Length == 0 && target is null)
                {
                    continue;
                }

                IReadOnlyList<Guid> plans = await Task.Run(() => readPlans(pluggedIn));
                foreach (HeldValue old in olds.Where(old => target != old.Now || !plans.Contains(old.Plan)))
                {
                    await Task.Run(() => PutBack(old));
                    Forget(old);
                }

                foreach (Guid plan in target is null ? [] : plans.Where(plan => !held().Exists(value => value.PluggedIn == pluggedIn && value.Plan == plan)))
                {
                    await HoldAsync(pluggedIn, plan, target.GetValueOrDefault());
                }
            }
        }
        finally
        {
            _busy.Release();
        }
    }

    private async Task HoldAsync(bool pluggedIn, Guid plan, int value)
    {
        if (await Task.Run(() => read(pluggedIn, plan)) is not { } before || before == value || _isClosed)
        {
            return;
        }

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

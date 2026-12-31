namespace PowerTray.Services;

// Notices when the clock of the PC was set, for example by Windows after a start with an empty clock battery. Sleep and summer time are no reason.
public sealed class ClockWatch
{
    private static readonly TimeSpan Tolerance = TimeSpan.FromMinutes(2);
    private DateTimeOffset? _started;

    // sinceStart also counts while the PC sleeps.
    public bool WasSet(DateTimeOffset now, TimeSpan sinceStart)
    {
        DateTimeOffset started = now - sinceStart;
        bool wasSet = _started is { } before && (started - before).Duration() > Tolerance;
        _started = started;
        return wasSet;
    }
}

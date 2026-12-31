using System.Runtime.InteropServices;

namespace PowerTray.Services;

// Remembers when each program was last in front. Windows calls back on every change of the active window; create and use it on the UI thread.
public sealed class ForegroundWatch : IDisposable
{
    private const uint ForegroundChanged = 3;
    private static readonly TimeSpan Remembered = TimeSpan.FromHours(2);
    private readonly Dictionary<int, DateTimeOffset> _lastInFront = [];
    private readonly WinEventCallback _callback; // Windows holds only a raw pointer to it.
    private readonly IntPtr _hook;
    private int[] _current = [];

    public ForegroundWatch()
    {
        _callback = (_, _, window, _, _, _, _) => OnForeground(window);
        _hook = SetWinEventHook(ForegroundChanged, ForegroundChanged, IntPtr.Zero, _callback, 0, 0, 0);
        OnForeground(GetForegroundWindow());
    }

    public DateTimeOffset Started { get; } = DateTimeOffset.Now;
    public event EventHandler<int>? Changed;
    // The program that is in front now. More than one when Windows hosts its window.
    public IReadOnlyCollection<int> InFront => _current;

    // The programs that are in front now or were within this time, up to two hours.
    public IReadOnlyCollection<int> UsedWithin(TimeSpan time)
    {
        DateTimeOffset now = DateTimeOffset.Now;
        Touch(now);
        foreach (int old in _lastInFront.Where(app => now - app.Value > Remembered).Select(app => app.Key).ToArray())
        {
            _lastInFront.Remove(old);
        }

        return _lastInFront.Where(app => now - app.Value <= time).Select(app => app.Key).ToArray();
    }

    public void Dispose() => UnhookWinEvent(_hook);

    private void OnForeground(IntPtr window)
    {
        if (GetWindowThreadProcessId(window, out int processId) == 0)
        {
            return;
        }

        Touch(DateTimeOffset.Now);
        var inFront = new HashSet<int> { processId };
        // A Store app's window belongs to a Windows host process; the app itself owns a window inside it.
        EnumChildWindows(window, (child, _) =>
        {
            GetWindowThreadProcessId(child, out int childProcessId);
            if (childProcessId != 0)
            {
                inFront.Add(childProcessId);
            }

            return true;
        }, IntPtr.Zero);
        _current = [.. inFront];
        Touch(DateTimeOffset.Now);
        foreach (int id in _current)
        {
            Changed?.Invoke(this, id);
        }
    }

    private void Touch(DateTimeOffset now)
    {
        foreach (int id in _current)
        {
            _lastInFront[id] = now;
        }
    }

    private delegate void WinEventCallback(IntPtr hook, uint eventType, IntPtr window, int objectId, int childId, uint thread, uint time);
    private delegate bool WindowCallback(IntPtr window, IntPtr parameter);

    [DllImport("user32.dll")]
    private static extern IntPtr SetWinEventHook(uint first, uint last, IntPtr module, WinEventCallback callback, uint processId, uint threadId, uint flags);

    [DllImport("user32.dll")]
    private static extern bool UnhookWinEvent(IntPtr hook);

    [DllImport("user32.dll")]
    private static extern IntPtr GetForegroundWindow();

    [DllImport("user32.dll")]
    private static extern uint GetWindowThreadProcessId(IntPtr window, out int processId);

    [DllImport("user32.dll")]
    private static extern bool EnumChildWindows(IntPtr window, WindowCallback callback, IntPtr parameter);
}

using System.Runtime.InteropServices;
using System.Text;

namespace PowerTray.Services;

// Which processes have a window somebody can see or bring back from the taskbar, and which one a place on the screen belongs to.
public static class AppWindows
{
    private const int ExtendedStyle = -20, ToolWindow = 0x80, Owner = 4, Cloaked = 14;

    private delegate bool EnumWindowsCallback(IntPtr window, IntPtr parameter);

    public static HashSet<int> ReadProcessIds() => ReadAll().Select(window => window.ProcessId).ToHashSet();

    // Asks the windows to close, like the X in their corner: an app can still offer to save.
    public static void Close(IReadOnlySet<int> processes)
    {
        const int close = 0x0010;
        foreach ((IntPtr window, _) in ReadAll().Where(window => processes.Contains(window.ProcessId)))
        {
            PostMessage(window, close, IntPtr.Zero, IntPtr.Zero);
        }
    }

    // The process behind the window below the mouse. Windows that let clicks through, such as the screen dimmer, do not count.
    public static int? FindBelowMouse()
    {
        const int root = 2;
        return GetCursorPos(out Place mouse) && WindowFromPoint(mouse) is var window && window != IntPtr.Zero && ProcessOf(GetAncestor(window, root)) is > 0 and var processId ? processId : null;
    }

    // Those that Windows calls "Not responding".
    public static IEnumerable<int> ReadNotAnswering() => ReadAll().Where(window => IsHungAppWindow(window.Window)).Select(window => window.ProcessId).Distinct();

    private static List<(IntPtr Window, int ProcessId)> ReadAll()
    {
        var windows = new List<(IntPtr, int)>();
        EnumWindows((window, _) =>
        {
            // On another desktop it is cloaked too, but by the shell (2); an app of the Store that sleeps cloaks itself (1).
            if (IsWindowVisible(window) && GetWindow(window, Owner) == IntPtr.Zero && (GetWindowLong(window, ExtendedStyle) & ToolWindow) == 0 && GetWindowTextLength(window) > 0
                && !(DwmGetWindowAttribute(window, Cloaked, out int cloaked, sizeof(int)) == 0 && (cloaked & 1) != 0)
                && ProcessOf(window) is > 0 and var processId)
            {
                windows.Add((window, processId));
            }

            return true;
        }, IntPtr.Zero);
        return windows;
    }

    // 0 for the desktop.
    private static int ProcessOf(IntPtr window)
    {
        var name = new StringBuilder(64);
        GetClassName(window, name, name.Capacity);
        string kind = name.ToString();
        // The frame around an app of the Store belongs to Windows, the window in it to the app.
        IntPtr content = kind == "ApplicationFrameWindow" ? FindWindowEx(window, IntPtr.Zero, "Windows.UI.Core.CoreWindow", null) : window;
        return kind is not ("Progman" or "WorkerW") && content != IntPtr.Zero && GetWindowThreadProcessId(content, out int processId) != 0 ? processId : 0;
    }

    private struct Place
    {
        public int X, Y;
    }

    [DllImport("user32.dll")]
    private static extern bool GetCursorPos(out Place place);

    [DllImport("user32.dll")]
    private static extern bool IsHungAppWindow(IntPtr window);

    [DllImport("user32.dll")]
    private static extern IntPtr WindowFromPoint(Place place);

    [DllImport("user32.dll")]
    private static extern IntPtr GetAncestor(IntPtr window, int kind);

    [DllImport("user32.dll", EntryPoint = "PostMessageW")]
    private static extern bool PostMessage(IntPtr window, int message, IntPtr first, IntPtr second);

    [DllImport("user32.dll")]
    private static extern bool EnumWindows(EnumWindowsCallback callback, IntPtr parameter);

    [DllImport("user32.dll")]
    private static extern bool IsWindowVisible(IntPtr window);

    [DllImport("user32.dll")]
    private static extern IntPtr GetWindow(IntPtr window, int command);

    [DllImport("user32.dll", EntryPoint = "GetWindowLongW")]
    private static extern int GetWindowLong(IntPtr window, int index);

    [DllImport("user32.dll", EntryPoint = "GetWindowTextLengthW")]
    private static extern int GetWindowTextLength(IntPtr window);

    [DllImport("user32.dll", EntryPoint = "GetClassNameW", CharSet = CharSet.Unicode)]
    private static extern int GetClassName(IntPtr window, StringBuilder name, int length);

    [DllImport("user32.dll", EntryPoint = "FindWindowExW", CharSet = CharSet.Unicode)]
    private static extern IntPtr FindWindowEx(IntPtr parent, IntPtr after, string className, string? title);

    [DllImport("user32.dll")]
    private static extern int GetWindowThreadProcessId(IntPtr window, out int processId);

    [DllImport("dwmapi.dll")]
    private static extern int DwmGetWindowAttribute(IntPtr window, int attribute, out int value, int size);
}

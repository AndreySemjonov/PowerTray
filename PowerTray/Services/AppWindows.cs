using System.Runtime.InteropServices;
using System.Text;

namespace PowerTray.Services;

// Which processes have a window somebody can see or bring back from the taskbar.
public static class AppWindows
{
    private const int ExtendedStyle = -20, ToolWindow = 0x80, Owner = 4, Cloaked = 14;

    private delegate bool EnumWindowsCallback(IntPtr window, IntPtr parameter);

    public static HashSet<int> ReadProcessIds()
    {
        var processes = new HashSet<int>();
        var name = new StringBuilder(64);
        EnumWindows((window, _) =>
        {
            // On another desktop it is cloaked too, but by the shell (2); an app of the Store that sleeps cloaks itself (1).
            if (!IsWindowVisible(window) || GetWindow(window, Owner) != IntPtr.Zero || (GetWindowLong(window, ExtendedStyle) & ToolWindow) != 0 || GetWindowTextLength(window) == 0
                || (DwmGetWindowAttribute(window, Cloaked, out int cloaked, sizeof(int)) == 0 && (cloaked & 1) != 0))
            {
                return true;
            }

            GetClassName(window, name.Clear(), name.Capacity);
            string kind = name.ToString();
            // The frame around an app of the Store belongs to Windows, the window in it to the app.
            IntPtr content = kind == "ApplicationFrameWindow" ? FindWindowEx(window, IntPtr.Zero, "Windows.UI.Core.CoreWindow", null) : window;
            if (kind != "Progman" && content != IntPtr.Zero && GetWindowThreadProcessId(content, out int processId) != 0)
            {
                processes.Add(processId);
            }

            return true;
        }, IntPtr.Zero);
        return processes;
    }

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

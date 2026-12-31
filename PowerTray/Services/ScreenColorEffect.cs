using System.Runtime.InteropServices;
using Microsoft.Win32;

namespace PowerTray.Services;

// Makes everything on all screens darker, the mouse pointer, Alt+Tab and Start too. Windows made it for its Magnifier.
// There is one effect for the whole PC, and Windows takes it away by itself when this process ends, also after a crash.
public static class ScreenColorEffect
{
    private static readonly float[] None = Matrix(1);
    private static float[]? _own;

    // Percent darker, 0 to end it. False: Windows refuses, or another program or a color filter uses it and keeps it.
    public static bool Dim(double percent)
    {
        try
        {
            return percent > 0 ? Set(Matrix((float)(1 - percent / 100))) : End();
        }
        catch (Exception ex) when (ex is DllNotFoundException or EntryPointNotFoundException)
        {
            return false;
        }
    }

    private static bool Set(float[] wanted)
    {
        if (_own is null && !MagInitialize())
        {
            return false;
        }

        if (Read() is { } now && !IsUsedByWindows() && (IsSame(now, None) || (_own is not null && IsSame(now, _own))))
        {
            if (IsSame(now, wanted) || MagSetFullscreenColorEffect(wanted))
            {
                _own = wanted;
                return true;
            }
        }

        if (_own is null)
        {
            MagUninitialize();
        }

        End();
        return false;
    }

    private static bool End()
    {
        if (_own is null)
        {
            return true;
        }

        // Not when somebody else has set another one meanwhile.
        bool isDone = Read() is not { } now || !IsSame(now, _own) || MagSetFullscreenColorEffect(None);
        _own = null;
        MagUninitialize();
        return isDone;
    }

    private static float[]? Read()
    {
        var effect = new float[25];
        return MagGetFullscreenColorEffect(effect) ? effect : null;
    }

    // A color filter or the Magnifier.
    private static bool IsUsedByWindows() => Registry.GetValue(@"HKEY_CURRENT_USER\Software\Microsoft\ColorFiltering", "Active", 0) is 1
        || Registry.GetValue(@"HKEY_CURRENT_USER\Software\Microsoft\ScreenMagnifier", "RunningState", 0) is 1;

    public static bool IsSame(float[] one, float[] other) => one.Zip(other, (a, b) => Math.Abs(a - b)).All(difference => difference < 0.001f);

    // Red, green and blue times this; transparency and the fixed part stay.
    public static float[] Matrix(float brightness) =>
    [
        brightness, 0, 0, 0, 0,
        0, brightness, 0, 0, 0,
        0, 0, brightness, 0, 0,
        0, 0, 0, 1, 0,
        0, 0, 0, 0, 1
    ];

    [DllImport("magnification.dll")]
    private static extern bool MagInitialize();

    [DllImport("magnification.dll")]
    private static extern bool MagUninitialize();

    [DllImport("magnification.dll")]
    private static extern bool MagSetFullscreenColorEffect([In] float[] effect);

    [DllImport("magnification.dll")]
    private static extern bool MagGetFullscreenColorEffect([Out] float[] effect);
}

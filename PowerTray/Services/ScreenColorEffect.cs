using System.Runtime.InteropServices;
using Microsoft.Win32;
using PowerTray.Models;

namespace PowerTray.Services;

// Makes everything on all screens darker, warmer or grey, the mouse pointer, Alt+Tab and Start too. Windows made it for its Magnifier.
// There is one effect for the whole PC, and Windows takes it away by itself when this process ends, also after a crash.
public static class ScreenColorEffect
{
    public static readonly float[] None = Picture(1);
    private static float[]? _own;

    // None ends it. False: Windows refuses, or another program or a color filter uses it and keeps it.
    public static bool Show(float[] effect)
    {
        try
        {
            return IsSame(effect, None) ? End() : Set(effect);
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

    public static float[] Mix(float[] one, float[] other, double share) => one.Zip(other, (a, b) => (float)(a + (b - a) * share)).ToArray();

    // Each line says how much red, green and blue one of the three gives; transparency and the fixed part stay.
    public static float[] Picture(double brightness, DimmerColors colors = DimmerColors.Normal, double share = 1)
    {
        (float R, float G, float B) = colors == DimmerColors.Warm ? (1f, 0.8f, 0.55f) : (1f, 1f, 1f);
        float[] wanted = colors == DimmerColors.Grey
            ? [0.3f, 0.3f, 0.3f, 0, 0, 0.59f, 0.59f, 0.59f, 0, 0, 0.11f, 0.11f, 0.11f, 0, 0, 0, 0, 0, 1, 0, 0, 0, 0, 0, 1]
            : [R, 0, 0, 0, 0, 0, G, 0, 0, 0, 0, 0, B, 0, 0, 0, 0, 0, 1, 0, 0, 0, 0, 0, 1];
        if (share < 1)
        {
            wanted = Mix(Picture(1), wanted, share);
        }

        for (int i = 0; i < 15; i++)
        {
            wanted[i] *= (float)brightness;
        }

        return wanted;
    }

    [DllImport("magnification.dll")]
    private static extern bool MagInitialize();

    [DllImport("magnification.dll")]
    private static extern bool MagUninitialize();

    [DllImport("magnification.dll")]
    private static extern bool MagSetFullscreenColorEffect([In] float[] effect);

    [DllImport("magnification.dll")]
    private static extern bool MagGetFullscreenColorEffect([Out] float[] effect);
}

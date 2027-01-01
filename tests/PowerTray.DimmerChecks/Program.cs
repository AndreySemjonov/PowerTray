using PowerTray.Models;
using System.Collections;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Threading;
using PowerTray.Services;

internal static class Program
{
    [STAThread]
    private static int Main(string[] args)
    {
        LogService.AppDataRoot = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "PowerTrayDimmerChecks"); // Not the user's real log.
        if (args is ["--inspect-process", var processId])
        {
            var expected = GetMonitorBounds();
            var actual = new List<NativeRect>();
            EnumWindows((hwnd, _) =>
            {
                GetWindowThreadProcessId(hwnd, out uint pid);
                if (pid == uint.Parse(processId) && IsWindowVisible(hwnd) &&
                    (GetWindowLong(hwnd, -20) & 0x20) != 0)
                {
                    Marshal.ThrowExceptionForHR(DwmGetWindowAttribute(hwnd, 9, out NativeRect rect, Marshal.SizeOf<NativeRect>()));
                    actual.Add(rect);
                    Console.WriteLine($"Live overlay: {rect}; DPI={GetDpiForWindow(hwnd)}");
                }
                return true;
            }, 0);
            if (actual.Count == 0)
            {
                Console.WriteLine("No visible dimmer overlays in this process; enable dimming before inspection.");
                return 2;
            }
            foreach (var rect in expected)
                Console.WriteLine($"{(actual.Contains(rect) ? "PASS" : "FAIL")} live monitor {rect}: exact overlay coverage");
            return expected.All(actual.Contains) && expected.Count == actual.Count ? 0 : 1;
        }
        if (args is ["--per-monitor"])
            SetThreadDpiAwarenessContext(new nint(-4));
        // Exercise the production service without loading or saving user settings.
        var app = new System.Windows.Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
        if (args is ["--per-monitor"])
            SetThreadDpiAwarenessContext(new nint(-4));
        var settings = new SettingsService();
        settings.Current.EnableScreenDimmer = true;
        settings.Current.ScreenDimmerLevel = 1;
        settings.Current.ExtendBrightnessKeysWithDimmer = false;
        using var service = new ScreenDimmerService(settings);
        try
        {
            service.ApplySettings();
            Pump();
            var expected = GetMonitorBounds();
            Window[] CurrentOverlays() => ((IEnumerable)typeof(ScreenDimmerService)
                .GetField("_overlays", BindingFlags.NonPublic | BindingFlags.Instance)!
                .GetValue(service)!).Cast<Window>().ToArray();
            var overlays = CurrentOverlays();
            var actual = overlays.Select(GetBounds).ToArray();
            foreach (var overlay in overlays)
                Console.WriteLine($"WPF size={overlay.Width}x{overlay.Height}; DPI={GetDpiForWindow(new WindowInteropHelper(overlay).Handle)}");
            int failures = 0;
            foreach (var rect in expected)
            {
                bool covered = actual.Contains(rect);
                Console.WriteLine($"{(covered ? "PASS" : "FAIL")} monitor {rect}: exact overlay coverage");
                if (!covered) failures++;
            }
            foreach (var rect in actual) Console.WriteLine($"Actual overlay: {rect}");
            if (overlays.Length != expected.Count) failures++;

            // A DPI transition can resize an existing WPF window while the monitor
            // count remains unchanged. Drive the real display-change handler after
            // reproducing that stale rectangle; it must restore full coverage.
            overlays[0].Width *= 0.75;
            Pump();
            typeof(ScreenDimmerService).GetMethod("SystemEvents_DisplaySettingsChanged",
                BindingFlags.NonPublic | BindingFlags.Instance)!.Invoke(service, [null, EventArgs.Empty]);
            Pump();
            actual = overlays.Select(GetBounds).ToArray();
            bool restored = expected.All(actual.Contains);
            Console.WriteLine($"{(restored ? "PASS" : "FAIL")} display change with unchanged monitor count restores coverage");
            if (!restored) failures++;

            overlays[0].Width *= 0.75;
            Pump();
            typeof(ScreenDimmerService).GetMethod("TopmostTimer_Tick",
                BindingFlags.NonPublic | BindingFlags.Instance)!.Invoke(service, [null, EventArgs.Empty]);
            Pump();
            restored = expected.All(overlays.Select(GetBounds).Contains);
            Console.WriteLine($"{(restored ? "PASS" : "FAIL")} maintenance restores coverage after a delayed resize");
            if (!restored) failures++;

            settings.Current.ScreenDimmerLevel = 5;
            service.ApplySettings();
            Pump();
            bool behaviorPreserved = overlays.All(window =>
                (GetWindowLong(new WindowInteropHelper(window).Handle, -20) & 0x080000A0) == 0x080000A0 &&
                ((System.Windows.Media.SolidColorBrush)window.Background).Color.A == (byte)(0.05 * 255));
            Console.WriteLine($"{(behaviorPreserved ? "PASS" : "FAIL")} opacity updates preserve click-through and non-activation styles");
            if (!behaviorPreserved) failures++;

            service.SetDimLevel(10);
            service.Toggle();
            bool off = !service.IsDimming;
            service.Toggle();
            bool toggled = off && service.DimLevel == 10 && settings.Current.ScreenDimmerLastLevel == 10;
            Console.WriteLine($"{(toggled ? "PASS" : "FAIL")} the dimmer button goes back to the last level");
            if (!toggled) failures++;

            overlays = CurrentOverlays(); // New ones since the button.
            bool isNotFullScreen = overlays.Length > 0 && overlays.All(window => GetProp(new WindowInteropHelper(window).Handle, "NonRudeHWND") != 0);
            Console.WriteLine($"{(isNotFullScreen ? "PASS" : "FAIL")} Windows does not take the overlay for a full-screen app");
            if (!isNotFullScreen) failures++;

            service.PausedFor = "Photos";
            Pump();
            bool paused = overlays.All(window => !window.IsVisible) && service.DimLevel == 10;
            service.PausedFor = null;
            overlays = CurrentOverlays();
            paused &= overlays.Length == expected.Count && overlays.All(window => window.IsVisible);
            Console.WriteLine($"{(paused ? "PASS" : "FAIL")} no overlay while an app without dimmer is in front, and the level stays");
            if (!paused) failures++;

            int minute = (int)DateTime.Now.TimeOfDay.TotalMinutes, hourAgo = (minute + 1380) % 1440, inAnHour = (minute + 60) % 1440;
            settings.Current.DimmerEveningLevel = 20;
            (settings.Current.DimmerEveningStart, settings.Current.DimmerEveningEnd) = (hourAgo, inAnHour);
            settings.Current.EnableDimmerSchedule = true;
            service.ApplySettings();
            bool evening = service.DimLevel == 20;
            service.SetDimLevel(5);
            service.ApplySettings();
            evening &= service.DimLevel == 5; // What the user sets in the evening stays.
            (settings.Current.DimmerEveningStart, settings.Current.DimmerEveningEnd) = (inAnHour, hourAgo);
            service.ApplySettings();
            evening &= service.DimLevel == 10 && settings.Current.DimmerLevelBeforeEvening is null;
            evening &= ScreenDimmerService.IsEvening(60, 1200, 420) && ScreenDimmerService.IsEvening(1200, 1200, 420) && !ScreenDimmerService.IsEvening(420, 1200, 420) && ScreenDimmerService.IsEvening(60, 30, 90) && !ScreenDimmerService.IsEvening(90, 30, 90) && !ScreenDimmerService.IsEvening(60, 60, 60);
            Console.WriteLine($"{(evening ? "PASS" : "FAIL")} dims in the evening, keeps what the user sets, and goes back in the morning");
            if (!evening) failures++;
            settings.Current.EnableDimmerSchedule = false;

            settings.Current.ScreenDimmerLevel = 0;
            service.ApplySettings();
            bool closed = overlays.All(window => !window.IsVisible);
            Console.WriteLine($"{(closed ? "PASS" : "FAIL")} turning dimming off closes all overlays");
            if (!closed) failures++;
            failures += ScreenFirst(expected.Count);
            return failures == 0 ? 0 : 1;
        }
        finally
        {
            service.Dispose();
            app.Shutdown();
        }
    }

    private static int ColorEffect(int screens)
    {
        int failures = 0;
        bool isFree = true;
        var asked = new List<float[]>();
        var settings = new SettingsService();
        settings.Current.EnableScreenDimmer = true;
        settings.Current.ScreenDimmerLevel = 2;
        using (var service = new ScreenDimmerService(settings, showPicture: shown =>
        {
            asked.Add(shown);
            return isFree;
        }))
        {
            int Overlays() => ((ICollection)typeof(ScreenDimmerService).GetField("_overlays", BindingFlags.NonPublic | BindingFlags.Instance)!.GetValue(service)!).Count;
            service.ApplySettings();
            bool isSoft = asked[^1][0] is > 0.98f and < 1;
            Wait();
            Check("the color effect glides to the level, without an overlay", isSoft && Math.Abs(asked[^1][0] - 0.98) < 0.001 && Overlays() == 0);
            isFree = false;
            typeof(ScreenDimmerService).GetMethod("TopmostTimer_Tick", BindingFlags.NonPublic | BindingFlags.Instance)!.Invoke(service, [null, EventArgs.Empty]);
            Check("the overlay takes over when another program has the effect", Overlays() == screens);
            isFree = true;
            typeof(ScreenDimmerService).GetMethod("TopmostTimer_Tick", BindingFlags.NonPublic | BindingFlags.Instance)!.Invoke(service, [null, EventArgs.Empty]);
            Check("and goes when the effect is free again", Overlays() == 0);
            service.PausedFor = "an app";
            Wait();
            Check("the effect ends for an app without dimmer", ScreenColorEffect.IsSame(asked[^1], ScreenColorEffect.None));
            service.PausedFor = null;
        }

        Check("the effect ends with PowerTray", ScreenColorEffect.IsSame(asked[^1], ScreenColorEffect.None));

        // The real one, hardly visible and only for a moment. A PowerTray that dims this screen now keeps it.
        var now = new float[25];
        if (MagInitialize() && MagGetFullscreenColorEffect(now) && MagUninitialize() && !ScreenColorEffect.IsSame(now, ScreenColorEffect.None))
        {
            Check("Windows leaves the real effect to the program that has it", !ScreenColorEffect.Show(ScreenColorEffect.Picture(0.99)));
            return failures;
        }

        bool isOn = ScreenColorEffect.Show(ScreenColorEffect.Picture(0.99)), isSetTwice = ScreenColorEffect.Show(ScreenColorEffect.Picture(1, DimmerColors.Warm, 0.05)), isOff = ScreenColorEffect.Show(ScreenColorEffect.None);
        Check("Windows takes the real effect and gives it back", isOn && isSetTwice && isOff);
        return failures;

        static void Wait()
        {
            var frame = new DispatcherFrame();
            var timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(0.7) };
            timer.Tick += (_, _) => frame.Continue = false;
            timer.Start();
            Dispatcher.PushFrame(frame);
            timer.Stop();
        }

        void Check(string name, bool isRight)
        {
            Console.WriteLine($"{(isRight ? "PASS" : "FAIL")} {name}");
            failures += isRight ? 0 : 1;
        }
    }

    // A screen that exists only here. The overlay stays nearly invisible.
    private static int ScreenFirst(int screens)
    {
        int failures = 0;
        double? brightness = 80;
        bool pluggedIn = false, hasScreen = true;
        var settings = new SettingsService();
        settings.Current.EnableScreenDimmer = true;
        failures += ColorEffect(screens);
        using var service = new ScreenDimmerService(settings, () => brightness, percent =>
        {
            if (hasScreen)
            {
                brightness = percent;
            }

            return hasScreen;
        }, () => pluggedIn);
        int Overlays() => ((ICollection)typeof(ScreenDimmerService).GetField("_overlays", BindingFlags.NonPublic | BindingFlags.Instance)!.GetValue(service)!).Count;
        service.ApplySettings();
        Settle();
        Check("the dimmer starts at the brightness of the screen", service.LowersScreen && service.DimLevel == 10 && brightness == 80);
        service.SetDimLevel(30);
        service.SetDimLevel(35);
        Settle();
        Check("up to the mark it lowers the screen, without an overlay", brightness == 30 && Overlays() == 0 && !service.IsDimming);
        service.SetDimLevel(51);
        Settle();
        Check("behind the mark the screen is at its lowest and the overlay comes on top", brightness == 0 && Overlays() == screens && Math.Abs(service.OverlayLevel - 2.25) < 0.01);
        brightness = 40;
        service.FollowScreen();
        Settle();
        Check("a brighter screen by the keys turns the overlay off", service.DimLevel == 30 && Overlays() == 0 && brightness == 40);
        settings.Current.ScreenDimmerLastLevel = 51;
        service.Toggle();
        Settle();
        bool isDark = brightness == 0 && service.DimLevel == 51;
        service.Toggle();
        Settle();
        Check("the button goes to the dark and back to the last brightness", isDark && brightness == 40 && service.DimLevel == 30);
        service.SetDimLevel(51);
        Settle();
        pluggedIn = true;
        brightness = 90; // Windows has another one for the charger.
        service.FollowScreen();
        Settle();
        Check("the charger does not end the dark", brightness == 0 && service.DimLevel == 51);
        service.AcceptBrightness(60);
        brightness = 60;
        service.FollowScreen();
        Settle();
        Check("a brightness that PowerTray puts back moves the dimmer", brightness == 60 && service.DimLevel == 20);
        hasScreen = false;
        service.SetDimLevel(52);
        Settle();
        Check("without the built-in screen the dimmer is only the overlay", !service.LowersScreen && service.OverlayLevel is > 4 and < 5);
        service.SetDimLevel(0);
        Settle();
        return failures;

        void Settle()
        {
            var frame = new DispatcherFrame();
            var timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1.9) };
            timer.Tick += (_, _) => frame.Continue = false;
            timer.Start();
            Dispatcher.PushFrame(frame);
            timer.Stop();
        }

        void Check(string name, bool passed)
        {
            Console.WriteLine($"{(passed ? "PASS" : "FAIL")} {name} (brightness {brightness}, dimmer {service.DimLevel})");
            failures += passed ? 0 : 1;
        }
    }

    private static void Pump() => Dispatcher.CurrentDispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle);

    private static List<NativeRect> GetMonitorBounds()
    {
        var result = new List<NativeRect>();
        nint previous = SetThreadDpiAwarenessContext(new nint(-4));
        try
        {
            EnumDisplayMonitors(0, 0, (nint monitor, nint dc, ref NativeRect rect, nint data) =>
            {
                result.Add(rect);
                return true;
            }, 0);
        }
        finally { SetThreadDpiAwarenessContext(previous); }
        return result;
    }

    private static NativeRect GetBounds(Window window)
    {
        int error = DwmGetWindowAttribute(new WindowInteropHelper(window).Handle, 9,
            out NativeRect rect, Marshal.SizeOf<NativeRect>());
        Marshal.ThrowExceptionForHR(error);
        return rect;
    }

    [StructLayout(LayoutKind.Sequential)]
    private record struct NativeRect(int Left, int Top, int Right, int Bottom);
    private delegate bool MonitorCallback(nint monitor, nint dc, ref NativeRect rect, nint data);
    private delegate bool WindowCallback(nint hwnd, nint data);
    [DllImport("magnification.dll")]
    private static extern bool MagInitialize();

    [DllImport("magnification.dll")]
    private static extern bool MagUninitialize();

    [DllImport("magnification.dll")]
    private static extern bool MagGetFullscreenColorEffect([Out] float[] effect);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern nint GetProp(nint hwnd, string name);

    [DllImport("user32.dll")]
    private static extern bool EnumWindows(WindowCallback callback, nint data);
    [DllImport("user32.dll")]
    private static extern uint GetWindowThreadProcessId(nint hwnd, out uint processId);
    [DllImport("user32.dll")]
    private static extern bool IsWindowVisible(nint hwnd);
    [DllImport("user32.dll")]
    private static extern int GetWindowLong(nint hwnd, int index);
    [DllImport("user32.dll")]
    private static extern uint GetDpiForWindow(nint hwnd);
    [DllImport("user32.dll")]
    private static extern bool EnumDisplayMonitors(nint dc, nint clip, MonitorCallback callback, nint data);
    [DllImport("user32.dll")]
    private static extern nint SetThreadDpiAwarenessContext(nint context);
    [DllImport("dwmapi.dll")]
    private static extern int DwmGetWindowAttribute(nint hwnd, int attribute, out NativeRect value, int size);
}

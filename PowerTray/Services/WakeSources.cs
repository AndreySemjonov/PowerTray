using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Text.RegularExpressions;

namespace PowerTray.Services;

// A program that asked Windows to wake the PC at a time.
public sealed record WakeTimer(string Name, string Reason, string When);

public sealed record WakeDevice(string Name, bool MayWake);

// What Windows lets wake this PC from sleep: devices, and timers of programs and scheduled tasks.
public static class WakeSources
{
    private static readonly Guid SleepGroup = Guid.Parse("238c9fa8-0aad-41ed-83f4-97be242c8f20");
    private static readonly Guid WakeTimersSetting = Guid.Parse("bd3b718a-0680-4d9d-8ab2-e1d2b4ac806d");
    private static readonly Regex TimerLine = new(@"^\S.*?\[\w+\]\s+(?<source>.+?\.(?:exe|sys)(?:\s+\([^)]*\))?|\S+)(?<rest>.*)$", RegexOptions.IgnoreCase);
    private static readonly Regex Clock = new(@"\d{1,2}[:.]\d{2}[:.]\d{2}(?:\s?[AP]M)?", RegexOptions.IgnoreCase);

    public static IReadOnlyList<WakeDevice> ReadDevices() =>
        Devices(WindowsBatteryUsageService.RunPowerCfg("/devicequery wake_armed").StandardOutput, WindowsBatteryUsageService.RunPowerCfg("/devicequery wake_programmable").StandardOutput);

    // The first list has those that may wake the PC, the second one those that can be switched.
    public static IReadOnlyList<WakeDevice> Devices(string armed, string switchable)
    {
        string[] on = Lines(armed);
        return [.. on.Select(name => new WakeDevice(name, true)), .. Lines(switchable).Except(on).Select(name => new WakeDevice(name, false))];

        static string[] Lines(string output) => output.Split('\n').Select(line => line.Trim()).Where(line => line.Length > 0 && line != "NONE").Distinct().ToArray();
    }

    // Windows asks for an administrator. Returns what went wrong, or null.
    public static async Task<string?> SwitchDeviceAsync(string name, bool mayWake)
    {
        // Only a name that Windows gave: it goes on an administrator's command line.
        if (name.Contains('"') || !(await Task.Run(ReadDevices)).Any(device => device.Name == name))
        {
            return "Windows does not know this device any more.";
        }

        try
        {
            using Process? process = Process.Start(new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, "powercfg.exe"), [mayWake ? "/deviceenablewake" : "/devicedisablewake", name])
            {
                UseShellExecute = true,
                Verb = "runas",
                WindowStyle = ProcessWindowStyle.Hidden
            });
            if (process is null)
            {
                return "Windows did not start the command.";
            }

            await process.WaitForExitAsync();
            return process.ExitCode == 0 ? null : "Windows did not change it.";
        }
        catch (Win32Exception ex) // Also when the question is answered with No.
        {
            return ex.Message;
        }
    }

    // "Timer set by [SERVICE] \Device\...\svchost.exe (SystemEventsBroker) expires at 3:15:32 AM on 11/25/2020." and the reason below it. Only names: a path can hold the user's name.
    public static IReadOnlyList<WakeTimer> ParseTimers(string output)
    {
        var timers = new List<WakeTimer>();
        foreach (string line in output.Split('\n').Select(line => line.TrimEnd()))
        {
            if (TimerLine.Match(line) is { Success: true } timer)
            {
                timers.Add(new WakeTimer(PowerRequests.NameOf(timer.Groups["source"].Value), string.Empty, Clock.Match(timer.Groups["rest"].Value).Value));
            }
            else if (timers.Count > 0 && timers[^1].Reason.Length == 0 && line.Length > 0 && char.IsWhiteSpace(line[0]))
            {
                timers[^1] = timers[^1] with { Reason = line[(line.IndexOf(':') + 1)..].Trim() };
            }
        }

        return timers;
    }

    // The setting of the power plan: 0 none, 1 all, 2 only important ones. Null when Windows does not tell.
    public static uint? ReadTimerSetting(bool pluggedIn) => WithPlan(plan =>
        (pluggedIn ? PowerReadACValueIndex(IntPtr.Zero, plan, SleepGroup, WakeTimersSetting, out uint value) : PowerReadDCValueIndex(IntPtr.Zero, plan, SleepGroup, WakeTimersSetting, out value)) == 0 ? value : (uint?)null);

    public static void SetTimerSetting(bool pluggedIn, bool isOn)
    {
        uint value = isOn ? 1u : 0, problem = WithPlan(plan =>
        {
            uint result = pluggedIn ? PowerWriteACValueIndex(IntPtr.Zero, plan, SleepGroup, WakeTimersSetting, value) : PowerWriteDCValueIndex(IntPtr.Zero, plan, SleepGroup, WakeTimersSetting, value);
            // Windows looks at the plan again only when it is chosen again.
            return result != 0 ? result : PowerSetActiveScheme(IntPtr.Zero, plan);
        });
        if (problem != 0)
        {
            throw new Win32Exception((int)problem);
        }
    }

    private static T? WithPlan<T>(Func<Guid, T> use)
    {
        if (PowerGetActiveScheme(IntPtr.Zero, out IntPtr plan) != 0)
        {
            return default;
        }

        try
        {
            return use(Marshal.PtrToStructure<Guid>(plan));
        }
        finally
        {
            LocalFree(plan);
        }
    }

    [DllImport("powrprof.dll")]
    private static extern uint PowerGetActiveScheme(IntPtr root, out IntPtr scheme);

    [DllImport("powrprof.dll")]
    private static extern uint PowerSetActiveScheme(IntPtr root, in Guid scheme);

    [DllImport("powrprof.dll")]
    private static extern uint PowerReadACValueIndex(IntPtr root, in Guid scheme, in Guid group, in Guid setting, out uint value);

    [DllImport("powrprof.dll")]
    private static extern uint PowerReadDCValueIndex(IntPtr root, in Guid scheme, in Guid group, in Guid setting, out uint value);

    [DllImport("powrprof.dll")]
    private static extern uint PowerWriteACValueIndex(IntPtr root, in Guid scheme, in Guid group, in Guid setting, uint value);

    [DllImport("powrprof.dll")]
    private static extern uint PowerWriteDCValueIndex(IntPtr root, in Guid scheme, in Guid group, in Guid setting, uint value);

    [DllImport("kernel32.dll")]
    private static extern IntPtr LocalFree(IntPtr memory);
}

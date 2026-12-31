using PowerTray.Models;
using PowerTray.Services;

namespace PowerTray.ViewModels;

// What may wake this PC, on the System tab.
public sealed partial class MainViewModel
{
    private const string BatteryTimers = "timers battery", ChargerTimers = "timers charger", DeviceKey = "device ", TaskKey = "task ";
    private const string WakeNote = "What Windows lets wake this PC from sleep. A task that is off here still runs while the PC is awake. What really woke it is on the History tab under Sleep.";
    private string _wakeNote = WakeNote;

    private async Task<(IReadOnlyList<SystemRow>, string)> ReadWakeAsync()
    {
        string[] turnedOff = [.. _settingsService.Current.WakeTasksTurnedOff];
        // Each one takes a few seconds, so they run at the same time.
        Task<IReadOnlyList<WakeTask>> tasks = Task.Run(() => ScheduledTasks.ReadWaking(turnedOff));
        Task<IReadOnlyList<WakeDevice>> devices = Task.Run(WakeSources.ReadDevices);
        CommandResult? timers = await _programsClient.TryGetWakeTimersAsync();
        if (timers is null && IsAdministrator)
        {
            timers = await Task.Run(PowerRequests.RunWakeTimers);
        }

        _wakeNote = timers is { Success: true } ? WakeNote : $"{WakeNote} Programs with a wake-up time are missing: only the helper service of this version can see them. Install PowerTray with its setup.";
        SystemRow[] rows = WakeRows(WakeSources.ReadTimerSetting(pluggedIn: false), WakeSources.ReadTimerSetting(pluggedIn: true),
            WakeSources.ParseTimers(timers is { Success: true } ? timers.StandardOutput : string.Empty), await tasks, await devices);
        return (rows, $"{rows.Count(row => row.IsOn && row.Key is not (BatteryTimers or ChargerTimers))} may wake this PC");
    }

    public static SystemRow[] WakeRows(uint? onBattery, uint? onCharger, IReadOnlyList<WakeTimer> timers, IReadOnlyList<WakeTask> tasks, IReadOnlyList<WakeDevice> devices)
    {
        return
        [
            .. new[] { Setting(BatteryTimers, "Timers and tasks, on battery", onBattery), Setting(ChargerTimers, "Timers and tasks, with the charger", onCharger) }.OfType<SystemRow>(),
            .. timers.Select((timer, i) => new SystemRow($"timer {i} {timer.Name}", timer.Name, timer.Reason, "Program", timer.When, string.Empty, "May wake", true)),
            .. tasks.OrderByDescending(task => task.MayWake).ThenBy(task => task.NextRun ?? DateTime.MaxValue).Select(task => new SystemRow(TaskKey + task.Path, task.Path[(task.Path.LastIndexOf('\\') + 1)..], string.Empty,
                ScheduledTasks.Source, task.NextRun is { } next ? $"{next:ddd d MMM HH:mm}" : string.Empty, string.Empty, task.MayWake ? "May wake" : "Off", task.MayWake)
            {
                Action = ActionFor(task.MayWake),
                Amounts = task.NextRun is { } run ? new Dictionary<SystemColumn, double> { [SystemColumn.Second] = run.Ticks } : null
            }),
            .. devices.OrderByDescending(device => device.MayWake).ThenBy(device => device.Name, StringComparer.CurrentCultureIgnoreCase)
                .Select(device => new SystemRow(DeviceKey + device.Name, device.Name, string.Empty, "Device", string.Empty, string.Empty, device.MayWake ? "May wake" : "Off", device.MayWake) { Action = ActionFor(device.MayWake) })
        ];

        static string ActionFor(bool isOn) => isOn ? "Turn off" : "Turn on";

        // No row when Windows does not tell.
        static SystemRow? Setting(string key, string name, uint? value) => value is not { } setting ? null
            : new SystemRow(key, name, string.Empty, "Power plan", string.Empty, string.Empty, setting switch { 0 => "Off", 1 => "Allowed", _ => "Important only" }, setting > 0) { Action = ActionFor(setting > 0) };
    }

    private async Task SwitchWakeAsync(SystemRow row)
    {
        bool mayWake = !row.IsOn;
        if (row.Key is BatteryTimers or ChargerTimers)
        {
            WakeSources.SetTimerSetting(row.Key == ChargerTimers, mayWake);
        }
        else if (row.Key.StartsWith(TaskKey))
        {
            string path = row.Key[TaskKey.Length..];
            await Task.Run(() => ScheduledTasks.SetMayWake(path, mayWake));
            // Otherwise it would be gone from the list, with no way back.
            _settingsService.Current.WakeTasksTurnedOff.RemoveAll(task => task.Equals(path, StringComparison.OrdinalIgnoreCase));
            if (!mayWake)
            {
                _settingsService.Current.WakeTasksTurnedOff.Add(path);
            }

            _settingsService.Save(_settingsService.Current);
        }
        else if (await WakeSources.SwitchDeviceAsync(row.Key[DeviceKey.Length..], mayWake) is { } problem)
        {
            Notify($"{row.Name}: {problem}");
            return;
        }

        LogService.Info($"{row.First} {row.Name} may {(mayWake ? "wake this PC again" : "not wake this PC any more")}.");
    }
}

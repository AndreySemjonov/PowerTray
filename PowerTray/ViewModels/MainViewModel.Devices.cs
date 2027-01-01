using System.Windows.Input;
using PowerTray.Models;
using PowerTray.Services;

namespace PowerTray.ViewModels;

public sealed record DeviceState(LaptopDevices Device, bool IsOn)
{
    public string Name => MainViewModel.NameOf(Device);
    public string ToolTip => Device switch
    {
        LaptopDevices.Wifi => "As in the quick settings of Windows.",
        LaptopDevices.Bluetooth => "A mouse, keyboard or headset with Bluetooth stops too.",
        LaptopDevices.TouchScreen => "The touchpad goes on working.",
        _ => "No app can use it then, and Windows Hello does not see your face."
    };
}

// Wi-Fi, Bluetooth, touch screen and camera: off with a click, or while a mode is on.
public sealed partial class MainViewModel
{
    private static readonly LaptopDevices[] AllDevices = [LaptopDevices.Wifi, LaptopDevices.Bluetooth, LaptopDevices.TouchScreen, LaptopDevices.Camera];
    // Fields, so that the checks leave the real ones alone.
    private Func<Task<(LaptopDevices There, LaptopDevices On)>> _readDevices = () => Task.Run(LaptopSwitches.ReadAsync);
    private Func<LaptopDevices, bool, Task<string?>> _switchDevice = LaptopSwitches.SetAsync; // On the thread of the window: Windows wants to be asked there.
    private ICommand? _toggleDeviceCommand;

    public bool HasDeviceSwitches => IsOn(Feature.Devices);

    public static string NameOf(LaptopDevices device) => device switch
    {
        LaptopDevices.Wifi => "Wi-Fi",
        LaptopDevices.TouchScreen => "Touch screen",
        _ => $"{device}"
    };

    // Only those this PC has.
    public async Task<IReadOnlyList<DeviceState>> ReadDevicesAsync()
    {
        (LaptopDevices there, LaptopDevices on) = await _readDevices();
        return Each(there).Select(device => new DeviceState(device, on.HasFlag(device))).ToArray();
    }

    public ICommand ToggleDeviceCommand => _toggleDeviceCommand ??= new RelayCommand(async parameter =>
    {
        if (parameter is DeviceState device)
        {
            await SwitchByHandAsync(device.Device, !device.IsOn);
            await RefreshDevicesAsync(); // Also when it did not work: the switch goes back.
            NotifyControlsChanged();
        }
    });

    private async Task SwitchByHandAsync(LaptopDevices device, bool isOn)
    {
        if (!await SwitchDeviceAsync(device, isOn))
        {
            return;
        }

        AppSettings settings = _settingsService.Current;
        // Windows remembers the radios itself. The others come back with a restart of the PC, and PowerTray turns them off again.
        settings.DevicesOff = isOn ? settings.DevicesOff & ~device : settings.DevicesOff | (device & DeviceSwitch.Devices);
        if (settings.BeforeMode is { } before)
        {
            settings.BeforeMode = before with { DevicesOff = before.DevicesOff & ~device }; // The click counts more than the mode.
        }

        _settingsService.Save(settings);
    }

    private async Task<bool> SwitchDeviceAsync(LaptopDevices device, bool isOn)
    {
        string? problem;
        try
        {
            problem = await _switchDevice(device, isOn);
        }
        catch (Exception ex)
        {
            LogService.Error(ex, $"Could not turn {NameOf(device)} {(isOn ? "on" : "off")}.");
            problem = ex.Message;
        }

        if (problem is null)
        {
            LogService.Info($"{NameOf(device)} {(isOn ? "on" : "off")}.");
            return true;
        }

        Notify($"{NameOf(device)} could not be turned {(isOn ? "on" : "off")}. {problem}");
        return false;
    }

    // What the mode turns off and is on now, so only that comes back later. A mode that the Wi-Fi started would end itself without Wi-Fi.
    private async Task<LaptopDevices> DevicesToTurnOffAsync(WorkMode mode, bool byWifi)
    {
        LaptopDevices off = byWifi ? mode.DevicesOff & ~LaptopDevices.Wifi : mode.DevicesOff;
        return off == LaptopDevices.None || !HasDeviceSwitches ? LaptopDevices.None : off & (await _readDevices()).On;
    }

    private async Task SwitchDevicesAsync(LaptopDevices devices, bool isOn)
    {
        foreach (LaptopDevices device in Each(devices))
        {
            await SwitchDeviceAsync(device, isOn);
        }
    }

    // At the start: after a restart of the PC they are on again.
    private async Task KeepDevicesOffAsync()
    {
        LaptopDevices off = (_settingsService.Current.DevicesOff | (_settingsService.Current.BeforeMode?.DevicesOff ?? LaptopDevices.None)) & DeviceSwitch.Devices;
        if (off != LaptopDevices.None && HasDeviceSwitches)
        {
            await SwitchDevicesAsync(off & (await _readDevices()).On, isOn: false);
        }
    }

    // When the switches are turned off on the Features page.
    private async Task TurnDevicesOnAsync()
    {
        LaptopDevices off = _settingsService.Current.DevicesOff;
        _settingsService.Current.DevicesOff = LaptopDevices.None;
        _settingsService.Save(_settingsService.Current);
        await SwitchDevicesAsync(off, isOn: true);
    }

    private static IEnumerable<LaptopDevices> Each(LaptopDevices devices) => AllDevices.Where(device => devices.HasFlag(device));
}

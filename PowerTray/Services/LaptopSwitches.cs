using PowerTray.Models;
using Windows.Devices.Radios;

namespace PowerTray.Services;

// Wi-Fi and Bluetooth, as the quick settings of Windows switch them, and the devices of the helper service.
public static class LaptopSwitches
{
    private static readonly WindowsBatteryUsagePipeClient Helper = new();

    public static async Task<(LaptopDevices There, LaptopDevices On)> ReadAsync()
    {
        LaptopDevices there = LaptopDevices.None, on = LaptopDevices.None;
        try
        {
            foreach (Radio radio in await Radio.GetRadiosAsync())
            {
                there |= DeviceOf(radio);
                on |= radio.State == RadioState.On ? DeviceOf(radio) : LaptopDevices.None;
            }
        }
        catch (Exception ex)
        {
            LogService.Error(ex, "Could not read whether Wi-Fi and Bluetooth are on.");
        }

        foreach (LaptopDevices device in new[] { LaptopDevices.TouchScreen, LaptopDevices.Camera })
        {
            if (DeviceSwitch.IsOn(device) is { } isOn)
            {
                there |= device;
                on |= isOn ? device : LaptopDevices.None;
            }
        }

        return (there, on);
    }

    // Returns what went wrong, or null.
    public static async Task<string?> SetAsync(LaptopDevices device, bool isOn)
    {
        if (DeviceSwitch.Devices.HasFlag(device))
        {
            CommandResult? result = await Helper.TrySwitchDeviceAsync(device, isOn);
            // An older one answers something else, without a message.
            return result is { Success: true } ? null : result is { Message.Length: > 0 } ? result.Message : "This needs the helper service of PowerTray, as new as PowerTray itself. The installer brings it.";
        }

        if (await Radio.RequestAccessAsync() != RadioAccessStatus.Allowed)
        {
            return "Windows does not let apps switch it: Settings > Privacy & security > Radios.";
        }

        string? problem = null;
        foreach (Radio radio in (await Radio.GetRadiosAsync()).Where(radio => DeviceOf(radio) == device))
        {
            if (await radio.SetStateAsync(isOn ? RadioState.On : RadioState.Off) is var answer and not RadioAccessStatus.Allowed)
            {
                problem = $"Windows refused it ({answer}).";
            }
        }

        return problem;
    }

    private static LaptopDevices DeviceOf(Radio radio) => radio.Kind switch
    {
        RadioKind.WiFi => LaptopDevices.Wifi,
        RadioKind.Bluetooth => LaptopDevices.Bluetooth,
        _ => LaptopDevices.None
    };
}

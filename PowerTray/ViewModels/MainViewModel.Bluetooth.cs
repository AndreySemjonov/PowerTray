using PowerTray.Models;
using PowerTray.Services;

namespace PowerTray.ViewModels;

// The batteries of mouse, headset and so on: cards on This PC, and a warning when one is low.
public sealed partial class MainViewModel
{
    private static readonly TimeSpan BluetoothInterval = TimeSpan.FromMinutes(10), BluetoothShownInterval = TimeSpan.FromSeconds(30);
    private readonly HashSet<string> _toldLowDevices = [];
    private IReadOnlyList<BluetoothBattery> _bluetoothBatteries = [];
    private DateTimeOffset _lastBluetoothRead;

    private async Task CheckBluetoothAsync(DateTimeOffset now)
    {
        bool isShown = IsDashboardVisible && IsSystemPageVisible && _systemView == SystemView.Computer;
        if ((!isShown && !_settingsService.Current.EnableDeviceBatteryAlert) || (now - _lastBluetoothRead).Duration() < (isShown ? BluetoothShownInterval : BluetoothInterval))
        {
            return;
        }

        _lastBluetoothRead = now;
        try
        {
            _bluetoothBatteries = await Task.Run(BluetoothBatteries.Read);
            if (_settingsService.Current.EnableDeviceBatteryAlert && BluetoothBatteries.FindLow(_bluetoothBatteries, _toldLowDevices) is { Count: > 0 } low)
            {
                Warn(low.Count == 1 ? $"{low[0].Name}: battery low" : "Batteries low", $"{string.Join(", ", low.Select(device => $"{device.Name} has {device.Percent}%"))}. Charge it or change its battery soon.");
            }
        }
        catch (Exception ex)
        {
            LogService.Error(ex, "Could not read the batteries of the Bluetooth devices.");
        }
    }

    // The ones that are not connected would only fill the page.
    private static IEnumerable<LiveCard> BluetoothCards(IReadOnlyList<BluetoothBattery> devices) => devices.Where(device => device.IsConnected)
        .Select(device => new LiveCard("Device", device.Name, $"{device.Percent}%", device.Percent <= BluetoothBatteries.LowPercent ? "Bluetooth, battery low" : "Bluetooth, battery level", [], 0, 0, "%", "N0", IsOverLimit: device.Percent <= BluetoothBatteries.LowPercent) { Percent = device.Percent });

    private static IEnumerable<LiveFact> BluetoothFacts(IReadOnlyList<BluetoothBattery> devices)
    {
        string text = string.Join(", ", devices.Where(device => !device.IsConnected).Select(device => $"{device.Name} {device.Percent}%"));
        return text.Length > 0 ? [new LiveFact("Not connected", $"{text}. The battery levels of the last time.")] : [];
    }

    private IEnumerable<LiveFact> CameraFacts() => new LiveFact[]
    {
        new("Camera", CameraAndMicrophone.Describe(CameraAndMicrophone.Camera, _processStatsService.FindName)),
        new("Microphone", CameraAndMicrophone.Describe(CameraAndMicrophone.Microphone, _processStatsService.FindName))
    }.Where(fact => fact.Text.Length > 0);
}

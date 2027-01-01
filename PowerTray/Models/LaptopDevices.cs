namespace PowerTray.Models;

// What can be switched off like with a key on the keyboard. The numbers are saved, and sent to the helper service.
[Flags]
public enum LaptopDevices
{
    None = 0,
    Wifi = 1,
    Bluetooth = 2,
    TouchScreen = 4,
    Camera = 8
}

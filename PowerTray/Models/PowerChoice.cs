namespace PowerTray.Models;

// What PowerTray can set in the power plan of Windows. New ones at the end: the number is saved.
public enum PowerControl
{
    ScreenOff,
    Sleep,
    Hibernate,
    Lid,
    SleepNetwork,
    CpuPreference,
    CpuSpeed
}

// Only what the user chose. Everything else stays as it is in Windows.
public sealed record PowerChoice(PowerControl Control, bool PluggedIn, int Value);

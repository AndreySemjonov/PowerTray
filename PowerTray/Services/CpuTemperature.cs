using System.Globalization;

namespace PowerTray.Services;

// What makes the processor run slower than it was asked to, besides heat.
public enum CpuBrake
{
    None,
    // It may not use more watts.
    Power,
    // Another part of the PC asks for it, such as the charger.
    Signal
}

// How Intel processors report their temperature, shared with the helper service, which may read it.
public static class CpuTemperature
{
    public const uint TemperatureTargetRegister = 0x1A2;
    public const uint PackageThermalStatusRegister = 0x1B1;
    // Not in every processor.
    public const uint LimitReasonsRegister = 0x64F;

    // The processor gives its highest allowed temperature, and how many degrees it is below that now. Null without a valid reading.
    public static int? FromRegisters(ulong temperatureTarget, ulong packageThermalStatus)
    {
        int highest = (int)(temperatureTarget >> 16 & 0xFF);
        int below = (int)(packageThermalStatus >> 16 & 0x7F);
        bool isValid = (packageThermalStatus >> 31 & 1) == 1;
        return isValid && highest > below ? highest - below : null;
    }

    // The processor runs slower right now, because it reached that temperature.
    public static bool IsSlowedByHeat(ulong packageThermalStatus) => (packageThermalStatus & 1) == 1;

    // The lower bits of both say what is so right now, the upper ones what was so once.
    public static CpuBrake FindBrake(ulong packageThermalStatus, ulong limitReasons)
    {
        const ulong isPowerLimited = 1 << 10, isSignaled = 1 << 2;
        const ulong longPowerLimit = 1 << 10, shortPowerLimit = 1 << 11, signalReason = 1;
        return (packageThermalStatus & isPowerLimited) != 0 || (limitReasons & (longPowerLimit | shortPowerLimit)) != 0 ? CpuBrake.Power
            // The processor sends the signal itself when it is too hot.
            : !IsSlowedByHeat(packageThermalStatus) && ((packageThermalStatus & isSignaled) != 0 || (limitReasons & signalReason) != 0) ? CpuBrake.Signal
            : CpuBrake.None;
    }

    // From the helper service to the app. Helpers from before 0.23.0 send only the number, those from before 0.28.0 no brake.
    public static string Format(int degrees, bool isSlowed, CpuBrake brake) => $"{degrees.ToString(CultureInfo.InvariantCulture)} {(isSlowed ? "slowed" : "normal")} {brake}";

    public static (double Degrees, bool? IsSlowed, CpuBrake? Brake)? Parse(string text)
    {
        string[] parts = text.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        return parts.Length > 0 && double.TryParse(parts[0], CultureInfo.InvariantCulture, out double degrees)
            ? (degrees, parts.Length > 1 ? parts[1] == "slowed" : null, parts.Length > 2 && Enum.TryParse(parts[2], out CpuBrake brake) ? brake : null)
            : null;
    }
}

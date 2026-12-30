using System.Globalization;

namespace PowerTray.Services;

// How Intel processors report their temperature, shared with the helper service, which may read it.
public static class CpuTemperature
{
    public const uint TemperatureTargetRegister = 0x1A2;
    public const uint PackageThermalStatusRegister = 0x1B1;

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

    // From the helper service to the app. Helpers from before 0.23.0 send only the number.
    public static string Format(int degrees, bool isSlowed) => $"{degrees.ToString(CultureInfo.InvariantCulture)} {(isSlowed ? "slowed" : "normal")}";

    public static (double Degrees, bool? IsSlowed)? Parse(string text)
    {
        string[] parts = text.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        return parts.Length > 0 && double.TryParse(parts[0], CultureInfo.InvariantCulture, out double degrees) ? (degrees, parts.Length > 1 ? parts[1] == "slowed" : null) : null;
    }
}

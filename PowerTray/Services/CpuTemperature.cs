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
}

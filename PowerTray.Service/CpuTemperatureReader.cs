using System.Globalization;
using LibreHardwareMonitor.PawnIo;
using PowerTray.Models;
using PowerTray.Services;

namespace PowerTray.Service;

// The library's own sensors do not know the newest Intel processors, but the two registers are the same on all of them.
internal static class CpuTemperatureReader
{
    public static CommandResult Read()
    {
        // Opened for every reading: an open driver could not be updated or removed.
        var registers = new IntelMsr();
        try
        {
            return registers.ReadMsr(CpuTemperature.TemperatureTargetRegister, out ulong target) &&
                registers.ReadMsr(CpuTemperature.PackageThermalStatusRegister, out ulong status) &&
                CpuTemperature.FromRegisters(target, status) is { } degrees
                    ? new CommandResult { Success = true, StandardOutput = degrees.ToString(CultureInfo.InvariantCulture) }
                    : new CommandResult { Success = false, ExitCode = -1, Message = "needs an Intel processor and the PawnIO driver" };
        }
        finally
        {
            registers.Close();
        }
    }
}

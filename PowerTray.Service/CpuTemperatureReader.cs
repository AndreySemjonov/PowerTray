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
            _ = registers.ReadMsr(CpuTemperature.LimitReasonsRegister, out ulong reasons); // Zero when it is not there.
            return registers.ReadMsr(CpuTemperature.TemperatureTargetRegister, out ulong target) &&
                registers.ReadMsr(CpuTemperature.PackageThermalStatusRegister, out ulong status) &&
                CpuTemperature.FromRegisters(target, status) is { } degrees
                    ? new CommandResult { Success = true, StandardOutput = CpuTemperature.Format(degrees, CpuTemperature.IsSlowedByHeat(status), CpuTemperature.FindBrake(status, reasons)) }
                    : new CommandResult { Success = false, ExitCode = -1, Message = "needs an Intel processor and the PawnIO driver" };
        }
        finally
        {
            registers.Close();
        }
    }
}

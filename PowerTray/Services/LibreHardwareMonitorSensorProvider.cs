using LibreHardwareMonitor.Hardware;
using PowerTray.Models;

namespace PowerTray.Services;

public sealed class LibreHardwareMonitorSensorProvider : ISensorProvider, IDisposable
{
    private readonly object _lock = new();
    private Computer? _computer;
    private bool _openFailed;

    public string Name => "LibreHardwareMonitor";

    public SensorReadings Read()
    {
        lock (_lock)
        {
            try
            {
                Computer computer = EnsureComputer();
                double? cpuTemp = null;
                double? cpuPower = null;
                double? cpuUsage = null;
                double? gpuUsage = null;
                var fans = new Dictionary<string, double>(StringComparer.OrdinalIgnoreCase);
                var diagnostics = new List<string>();

                foreach (IHardware hardware in computer.Hardware)
                {
                    ReadHardware(hardware, diagnostics, ref cpuTemp, ref cpuPower, ref cpuUsage, ref gpuUsage, fans);
                }

                bool hasAnySensor = cpuTemp is not null || cpuPower is not null || cpuUsage is not null || gpuUsage is not null || fans.Count > 0;
                if (!hasAnySensor)
                {
                    LogDiagnosticsIfNeeded("no matching sensors", diagnostics);
                    return Unavailable("LibreHardwareMonitor available but no matching sensors were found");
                }

                bool isPartial = cpuTemp is null || cpuPower is null;
                if (isPartial)
                {
                    LogDiagnosticsIfNeeded($"partial sensors: CPU temp={Format(cpuTemp)}, CPU power={Format(cpuPower)}, fans={fans.Count}", diagnostics);
                }

                return new SensorReadings
                {
                    IsAvailable = true,
                    Status = isPartial
                        ? "LibreHardwareMonitor partial; CPU sensors may require administrator rights"
                        : "LibreHardwareMonitor sensors active",
                    CpuUsagePercent = cpuUsage,
                    CpuTemperatureCelsius = cpuTemp,
                    CpuPackagePowerWatts = cpuPower,
                    GpuUsagePercent = gpuUsage,
                    FanRpm = fans
                };
            }
            catch (Exception ex)
            {
                LogService.FeatureErrorAny([LogFeature.BatteryWatts, LogFeature.CpuGpuUsage], ex, "Failed to read LibreHardwareMonitor sensors.");
                return Unavailable(CctkService.IsAdministrator()
                    ? "LibreHardwareMonitor sensors unavailable"
                    : "LibreHardwareMonitor may require administrator rights");
            }
        }
    }

    public void Dispose()
    {
        lock (_lock)
        {
            _computer?.Close();
            _computer = null;
        }
    }

    private Computer EnsureComputer()
    {
        if (_computer is not null)
        {
            return _computer;
        }

        if (_openFailed)
        {
            throw new InvalidOperationException("LibreHardwareMonitor initialization failed earlier in this session.");
        }

        var computer = new Computer
        {
            // No battery: its rate once stayed frozen at -34 W for days until a restart. BatteryService reads it live from Windows.
            IsCpuEnabled = true,
            // No GPU: it loads about 40 MB of graphics driver and keeps a second GPU awake. ProcessStatsService gets the GPU use from Windows.
            IsMotherboardEnabled = true,
            IsControllerEnabled = true
        };
        try
        {
            computer.Open();
        }
        catch
        {
            _openFailed = true;
            throw;
        }

        _computer = computer;
        return computer;
    }

    private static void ReadHardware(
        IHardware hardware,
        List<string> diagnostics,
        ref double? cpuTemp,
        ref double? cpuPower,
        ref double? cpuUsage,
        ref double? gpuUsage,
        Dictionary<string, double> fans)
    {
        hardware.Update();
        diagnostics.Add($"{hardware.HardwareType}: {hardware.Name}");

        foreach (IHardware subHardware in hardware.SubHardware)
        {
            ReadHardware(subHardware, diagnostics, ref cpuTemp, ref cpuPower, ref cpuUsage, ref gpuUsage, fans);
        }

        foreach (ISensor sensor in hardware.Sensors)
        {
            if (sensor.Value is not { } rawValue || double.IsNaN(rawValue) || double.IsInfinity(rawValue))
            {
                if (hardware.HardwareType == HardwareType.Cpu ||
                    sensor.SensorType is SensorType.Temperature or SensorType.Power)
                {
                    diagnostics.Add($"{hardware.HardwareType}: {hardware.Name} / {sensor.SensorType} / {sensor.Name} = unavailable");
                }

                continue;
            }

            double value = rawValue;
            string haystack = $"{hardware.Name} {sensor.Name} {sensor.SensorType}";
            diagnostics.Add($"{hardware.HardwareType}: {hardware.Name} / {sensor.SensorType} / {sensor.Name} = {value:N2}");

            if (cpuTemp is null &&
                sensor.SensorType == SensorType.Temperature &&
                (ContainsAny(haystack, "CPU Package", "Core Max", "Core Temperatures", "CPU Core") ||
                 hardware.HardwareType == HardwareType.Cpu))
            {
                cpuTemp = value;
                continue;
            }

            if (cpuPower is null &&
                sensor.SensorType == SensorType.Power &&
                (ContainsAny(haystack, "CPU Package", "Package", "IA Cores", "Processor") ||
                 hardware.HardwareType == HardwareType.Cpu))
            {
                cpuPower = Math.Abs(value);
                continue;
            }

            if (cpuUsage is null &&
                sensor.SensorType == SensorType.Load &&
                hardware.HardwareType == HardwareType.Cpu &&
                ContainsAny(haystack, "CPU Total", "Total", "CPU Package", "Processor"))
            {
                cpuUsage = Math.Clamp(value, 0, 100);
                continue;
            }

            if (gpuUsage is null &&
                sensor.SensorType == SensorType.Load &&
                IsGpuHardware(hardware.HardwareType) &&
                ContainsAny(haystack, "GPU Core", "GPU Total", "3D", "D3D", "Graphics", "Core"))
            {
                gpuUsage = Math.Clamp(value, 0, 100);
                continue;
            }

            if (sensor.SensorType == SensorType.Fan || ContainsAny(haystack, "Fan", "RPM"))
            {
                fans[sensor.Name] = value;
            }
        }
    }

    private static bool ContainsAny(string value, params string[] terms) =>
        terms.Any(term => value.Contains(term, StringComparison.OrdinalIgnoreCase));

    private static bool IsGpuHardware(HardwareType hardwareType) =>
        hardwareType is HardwareType.GpuAmd or HardwareType.GpuIntel or HardwareType.GpuNvidia;

    private static void LogDiagnosticsIfNeeded(string reason, IReadOnlyList<string> diagnostics)
    {
        string sample = string.Join(Environment.NewLine, diagnostics.Take(140));
        LogService.FeatureInfoOnChange([LogFeature.BatteryWatts, LogFeature.CpuGpuUsage], "lhm-diagnostics", reason,
            $"LibreHardwareMonitor diagnostics: {reason}.{Environment.NewLine}{sample}");
    }

    private static string Format(double? value) => value?.ToString("N1") ?? "none";

    private static SensorReadings Unavailable(string status) => new() { IsAvailable = false, Status = status };
}

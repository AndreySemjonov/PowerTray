using System.Runtime.InteropServices;
using System.Management;
using System.Reflection;
using Microsoft.Win32;
using PowerTray.Models;

namespace PowerTray.Services;

public sealed class BatteryService
{
    private readonly WattsCheck _wattsCheck = new();

    public BatteryStatus GetStatus(double? sensorBatteryWatts = null, BatteryHealthInfo? cachedBatteryHealth = null, bool includeTelemetry = true)
    {
        if (!GetSystemPowerStatus(out SystemPowerStatus status))
        {
            return new BatteryStatus
            {
                Percentage = 0,
                IsPluggedIn = false,
                ChargeRateWatts = sensorBatteryWatts,
                HealthStatus = "Unavailable",
                BatteryHealth = cachedBatteryHealth ?? (includeTelemetry ? TryGetBatteryHealthInfo() : new BatteryHealthInfo())
            };
        }

        TimeSpan? remaining = status.BatteryLifeTime >= 0
            ? TimeSpan.FromSeconds(status.BatteryLifeTime)
            : null;

        int percent = status.BatteryLifePercent == 255 ? 0 : status.BatteryLifePercent;
        bool pluggedIn = status.ACLineStatus == 1;
        BatteryHealthInfo health = cachedBatteryHealth ?? (includeTelemetry ? TryGetBatteryHealthInfo() : new BatteryHealthInfo());
        double? watts = sensorBatteryWatts ?? (includeTelemetry ? ReadBatteryWatts() ?? TryGetBatteryPowerWattsFromWmi() : null);
        bool estimated = false;
        if (includeTelemetry)
        {
            (watts, estimated) = _wattsCheck.Check(DateTimeOffset.Now, pluggedIn, percent, watts, health.FullChargeCapacityMilliWattHours / 1000d);
        }

        return new BatteryStatus
        {
            Percentage = percent,
            IsPluggedIn = pluggedIn,
            IsPowerSave = IsEnergySaverActive(status),
            IsCritical = (status.BatteryFlag & 4) == 4 || (status.BatteryLifePercent != 255 && status.BatteryLifePercent <= 10),
            EstimatedTimeRemaining = remaining,
            ChargeRateWatts = watts,
            IsWattsEstimated = estimated,
            HealthStatus = status.BatteryFlag switch
            {
                128 => "No battery",
                255 => "Unknown",
                _ => null
            },
            BatteryHealth = health
        };
    }

    private static BatteryHealthInfo TryGetBatteryHealthInfo()
    {
        try
        {
            int? designCapacity = ReadFirstInt(@"root\WMI", "SELECT DesignedCapacity FROM BatteryStaticData", "DesignedCapacity")
                ?? ReadFirstInt(@"root\CIMV2", "SELECT DesignCapacity FROM Win32_Battery", "DesignCapacity");
            int? fullChargeCapacity = ReadFirstInt(@"root\WMI", "SELECT FullChargedCapacity FROM BatteryFullChargedCapacity", "FullChargedCapacity")
                ?? ReadFirstInt(@"root\CIMV2", "SELECT FullChargeCapacity FROM Win32_Battery", "FullChargeCapacity");
            int? cycleCount = ReadFirstInt(@"root\WMI", "SELECT CycleCount FROM BatteryCycleCount", "CycleCount");

            bool hasAnyValue = designCapacity.HasValue || fullChargeCapacity.HasValue || cycleCount.HasValue;
            return new BatteryHealthInfo
            {
                DesignCapacityMilliWattHours = designCapacity,
                FullChargeCapacityMilliWattHours = fullChargeCapacity,
                CycleCount = cycleCount,
                Source = hasAnyValue ? "Windows battery WMI" : "Unavailable"
            };
        }
        catch (Exception ex)
        {
            LogService.Error(ex, "Failed to read battery health information from WMI.");
            return new BatteryHealthInfo();
        }
    }

    private static int? ReadFirstInt(string scope, string query, string propertyName)
    {
        try
        {
            using var searcher = new ManagementObjectSearcher(scope, query);
            foreach (ManagementObject item in searcher.Get().Cast<ManagementObject>())
            {
                using (item)
                {
                    return ToInt(item[propertyName]);
                }
            }
        }
        catch (ManagementException)
        {
            return null;
        }
        catch (UnauthorizedAccessException)
        {
            return null;
        }

        return null;
    }

    private static int? ToInt(object? value)
    {
        if (value is null)
        {
            return null;
        }

        try
        {
            int result = Convert.ToInt32(value);
            return result > 0 ? result : null;
        }
        catch
        {
            return null;
        }
    }

    // The same number as from WMI, for a hundredth of the CPU time. Null when Windows does not know it.
    public static double? ReadBatteryWatts()
    {
        const int systemBatteryState = 5, unknownRate = int.MinValue;
        var state = new byte[32]; // SYSTEM_BATTERY_STATE: battery present at 1, the rate in milliwatts at 16.
        return CallNtPowerInformation(systemBatteryState, IntPtr.Zero, 0, state, state.Length) == 0 && state[1] != 0 && BitConverter.ToInt32(state, 16) is not unknownRate and var milliwatts
            ? milliwatts / 1000d
            : null;
    }

    private static double? TryGetBatteryPowerWattsFromWmi()
    {
        try
        {
            using var searcher = new ManagementObjectSearcher(@"root\WMI", "SELECT ChargeRate, DischargeRate, Charging FROM BatteryStatus");
            foreach (ManagementObject battery in searcher.Get().Cast<ManagementObject>())
            {
                using (battery)
                {
                    double? dischargeRateWatts = MilliwattsToWatts(battery["DischargeRate"]);
                    double? chargeRateWatts = MilliwattsToWatts(battery["ChargeRate"]);
                    bool charging = battery["Charging"] is bool c && c;

                    return SignedWatts(chargeRateWatts, dischargeRateWatts, charging);
                }
            }
        }
        catch (Exception ex)
        {
            LogService.Error(ex, "Failed to read battery charge/discharge rate from WMI.");
        }

        return null;
    }

    // Positive while charging, negative while draining, 0 when the battery is held on the charger, null when unknown.
    public static double? SignedWatts(double? chargeWatts, double? dischargeWatts, bool charging) =>
        dischargeWatts is > 0 && !(charging && chargeWatts is > 0) ? -dischargeWatts : chargeWatts ?? -dischargeWatts;

    private static double? MilliwattsToWatts(object? value)
    {
        if (value is null)
        {
            return null;
        }

        try
        {
            double milliwatts = Convert.ToDouble(value);
            return milliwatts >= 0 && milliwatts < 1_000_000 ? milliwatts / 1000d : null;
        }
        catch
        {
            return null;
        }
    }

    private static bool IsEnergySaverActive(SystemPowerStatus status)
    {
        bool? registryEnergySaverStatus = TryReadEnergySaverState();
        if (registryEnergySaverStatus.HasValue)
        {
            return registryEnergySaverStatus.Value;
        }

        bool? liveEnergySaverStatus = TryReadLiveEnergySaverStatus();
        return liveEnergySaverStatus ?? status.SystemStatusFlag == 1;
    }

    private static bool? TryReadEnergySaverState()
    {
        try
        {
            object? value = Registry.GetValue(@"HKEY_LOCAL_MACHINE\SYSTEM\CurrentControlSet\Control\Power", "EnergySaverState", null);
            return Convert.ToInt32(value) switch
            {
                1 => true,
                0 or 2 => false,
                _ => null
            };
        }
        catch
        {
            return null;
        }
    }

    private static bool? TryReadLiveEnergySaverStatus()
    {
        const string WindowsSystemPowerManager = "Windows.System.Power.PowerManager, Windows.System, ContentType=WindowsRuntime";
        const string WindowsPowerManager = "Windows.System.Power.PowerManager, Windows, ContentType=WindowsRuntime";

        try
        {
            Type? powerManagerType = Type.GetType(WindowsSystemPowerManager, throwOnError: false)
                ?? Type.GetType(WindowsPowerManager, throwOnError: false);
            object? status = powerManagerType?
                .GetProperty("EnergySaverStatus", BindingFlags.Public | BindingFlags.Static)?
                .GetValue(null);

            return status?.ToString() switch
            {
                "On" => true,
                "Off" or "Disabled" => false,
                _ => null
            };
        }
        catch
        {
            return null;
        }
    }

    [DllImport("powrprof.dll")]
    private static extern int CallNtPowerInformation(int level, IntPtr input, int inputLength, byte[] output, int outputLength);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool GetSystemPowerStatus(out SystemPowerStatus lpSystemPowerStatus);

    [StructLayout(LayoutKind.Sequential)]
    private struct SystemPowerStatus
    {
        public byte ACLineStatus;
        public byte BatteryFlag;
        public byte BatteryLifePercent;
        public byte SystemStatusFlag;
        public int BatteryLifeTime;
        public int BatteryFullLifeTime;
    }
}

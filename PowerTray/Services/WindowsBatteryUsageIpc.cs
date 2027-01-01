using System.IO;
using System.Text.Json;

namespace PowerTray.Services;

// Names, limits and message format shared by the tray app and the helper service.
public static class WindowsBatteryUsageIpc
{
    public const string PipeName = "PowerTray.WindowsBatteryUsage.v1";
    public const string WindowsBatteryUsageRequestType = "windowsBatteryUsage";
    public const string CctkReadbackRequestType = "cctkReadback";
    public const string CctkWriteRequestType = "cctkWrite";
    public const string PowerRequestsRequestType = "powerRequests";
    public const string CpuTemperatureRequestType = "cpuTemperature";
    public const string NetworkUseRequestType = "networkUse";
    public const string DriverUseRequestType = "driverUse";
    public const string EnergyCheckRequestType = "energyCheck";
    public const string ProgramStartsRequestType = "programStarts";
    public const string WakeTimersRequestType = "wakeTimers";
    public const string DeviceSwitchRequestType = "deviceSwitch";
    public const string PrimaryBatteryChargeReadback = "PrimaryBattChargeCfg";
    public const string ThermalManagementReadback = "ThermalManagement";
    public const string ThermalOptimizedWrite = "ThermalOptimized";
    public const string ThermalCoolWrite = "ThermalCool";
    public const string ThermalQuietWrite = "ThermalQuiet";
    public const string ThermalUltraPerformanceWrite = "ThermalUltraPerformance";
    public const string ChargeStandardWrite = "ChargeStandard";
    public const string ChargePrimarilyAcUseWrite = "ChargePrimarilyAcUse";
    public const string ChargeAdaptiveWrite = "ChargeAdaptive";
    public const string ChargeCustomWrite = "ChargeCustom";
    public const int MaxMessageBytes = 1024 * 1024;
    public static readonly TimeSpan ConnectTimeout = TimeSpan.FromMilliseconds(450);
    public static readonly TimeSpan ResponseTimeout = TimeSpan.FromSeconds(45);
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);

    // A message is a 4-byte length followed by UTF-8 JSON.
    public static async Task WriteMessageAsync<T>(Stream stream, T value, CancellationToken cancellationToken)
    {
        byte[] payload = JsonSerializer.SerializeToUtf8Bytes(value, JsonOptions);
        byte[] length = BitConverter.GetBytes(payload.Length);
        await stream.WriteAsync(length, cancellationToken);
        await stream.WriteAsync(payload, cancellationToken);
        await stream.FlushAsync(cancellationToken);
    }

    public static async Task<T?> ReadMessageAsync<T>(Stream stream, CancellationToken cancellationToken)
    {
        byte[] lengthBuffer = new byte[sizeof(int)];
        await stream.ReadExactlyAsync(lengthBuffer, cancellationToken);
        int length = BitConverter.ToInt32(lengthBuffer);
        if (length <= 0 || length > MaxMessageBytes)
        {
            throw new IOException($"Invalid pipe message length: {length}.");
        }

        byte[] payload = new byte[length];
        await stream.ReadExactlyAsync(payload, cancellationToken);
        return JsonSerializer.Deserialize<T>(payload, JsonOptions);
    }
}

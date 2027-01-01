using System.IO;
using System.IO.Pipes;
using System.Security.Principal;
using PowerTray.Models;

namespace PowerTray.Services;

public sealed class WindowsBatteryUsagePipeClient
{
    public async Task<WindowsBatteryUsageSnapshot?> TryGetSnapshotAsync(DateTimeOffset? rangeStart, DateTimeOffset? rangeEnd)
    {
        try
        {
            var request = new WindowsBatteryUsageRequest { RangeStart = rangeStart, RangeEnd = rangeEnd };
            return await SendRequestAsync<WindowsBatteryUsageSnapshot>(request);
        }
        catch (Exception ex) when (ex is TimeoutException or OperationCanceledException or IOException or UnauthorizedAccessException)
        {
            LogService.FeatureInfo(LogFeature.BatteryUsage, $"Windows battery usage helper unavailable: {ex.Message}");
            return null;
        }
        catch (Exception ex)
        {
            LogService.FeatureError(LogFeature.BatteryUsage, ex, "Failed to query Windows battery usage helper.");
            return null;
        }
    }

    public async Task<CommandResult?> TryGetCctkReadbackAsync(string cctkPath, string readback)
    {
        try
        {
            var request = new WindowsBatteryUsageRequest
            {
                RequestType = WindowsBatteryUsageIpc.CctkReadbackRequestType,
                CctkPath = cctkPath,
                CctkReadback = readback
            };

            return await SendRequestAsync<CommandResult>(request);
        }
        catch (Exception ex) when (ex is TimeoutException or OperationCanceledException or IOException or UnauthorizedAccessException)
        {
            LogService.Info($"PowerTray helper CCTK readback unavailable: {ex.Message}");
            return null;
        }
        catch (Exception ex)
        {
            LogService.Error(ex, "Failed to query PowerTray helper CCTK readback.");
            return null;
        }
    }

    public Task<CommandResult?> TryGetPowerRequestsAsync() => TryGetAsync(WindowsBatteryUsageIpc.PowerRequestsRequestType, WindowsBatteryUsageIpc.ResponseTimeout);

    // It holds up the other readings, so it may not take long.
    public Task<CommandResult?> TryGetCpuTemperatureAsync() => TryGetAsync(WindowsBatteryUsageIpc.CpuTemperatureRequestType, TimeSpan.FromSeconds(3));

    public Task<CommandResult?> TryGetNetworkUseAsync() => TryGetAsync(WindowsBatteryUsageIpc.NetworkUseRequestType, TimeSpan.FromSeconds(3));

    // It listens for some seconds first.
    public Task<CommandResult?> TryGetDriverUseAsync() => TryGetAsync(WindowsBatteryUsageIpc.DriverUseRequestType, TimeSpan.FromSeconds(12));

    public Task<CommandResult?> TryCheckEnergyAsync() => TryGetAsync(WindowsBatteryUsageIpc.EnergyCheckRequestType, EnergyCheck.Timeout + TimeSpan.FromSeconds(10));

    public Task<CommandResult?> TryGetProgramStartsAsync() => TryGetAsync(WindowsBatteryUsageIpc.ProgramStartsRequestType, TimeSpan.FromSeconds(5));

    public Task<CommandResult?> TryGetWakeTimersAsync() => TryGetAsync(WindowsBatteryUsageIpc.WakeTimersRequestType, WindowsBatteryUsageIpc.ResponseTimeout);

    public Task<CommandResult?> TrySwitchDeviceAsync(LaptopDevices device, bool isOn) =>
        TryGetAsync(new WindowsBatteryUsageRequest { RequestType = WindowsBatteryUsageIpc.DeviceSwitchRequestType, Device = device, DeviceOn = isOn }, TimeSpan.FromSeconds(20));

    private static Task<CommandResult?> TryGetAsync(string requestType, TimeSpan timeout) => TryGetAsync(new WindowsBatteryUsageRequest { RequestType = requestType }, timeout);

    // Unsuccessful when the installed helper is older than this request.
    private static async Task<CommandResult?> TryGetAsync(WindowsBatteryUsageRequest request, TimeSpan timeout)
    {
        try
        {
            return await SendRequestAsync<CommandResult>(request, timeout).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            LogService.Info($"PowerTray helper {request.RequestType} unavailable: {ex.Message}");
            return null;
        }
    }

    public async Task<CommandResult?> TryApplyCctkWriteAsync(
        string cctkPath,
        string action,
        int chargeStart,
        int chargeStop,
        string setupPassword)
    {
        try
        {
            var request = new WindowsBatteryUsageRequest
            {
                RequestType = WindowsBatteryUsageIpc.CctkWriteRequestType,
                CctkPath = cctkPath,
                CctkWriteAction = action,
                CctkChargeStart = chargeStart,
                CctkChargeStop = chargeStop,
                CctkSetupPassword = setupPassword
            };

            return await SendRequestAsync<CommandResult>(request);
        }
        catch (Exception ex) when (ex is TimeoutException or OperationCanceledException or IOException or UnauthorizedAccessException)
        {
            LogService.Info($"PowerTray helper CCTK write unavailable: {ex.Message}");
            return null;
        }
        catch (Exception ex)
        {
            LogService.Error(ex, "Failed to query PowerTray helper CCTK write.");
            return null;
        }
    }

    private static async Task<T?> SendRequestAsync<T>(WindowsBatteryUsageRequest request, TimeSpan? timeout = null)
    {
        using var pipe = new NamedPipeClientStream(".", WindowsBatteryUsageIpc.PipeName, PipeDirection.InOut, PipeOptions.Asynchronous);
        using var connectTimeout = new CancellationTokenSource(WindowsBatteryUsageIpc.ConnectTimeout);
        await pipe.ConnectAsync(connectTimeout.Token);
        if (!IsTrustedServer(pipe))
        {
            throw new UnauthorizedAccessException("The helper pipe is not owned by Windows SYSTEM or Administrators.");
        }

        using var responseTimeout = new CancellationTokenSource(timeout ?? WindowsBatteryUsageIpc.ResponseTimeout);
        await WindowsBatteryUsageIpc.WriteMessageAsync(pipe, request, responseTimeout.Token);

        return await WindowsBatteryUsageIpc.ReadMessageAsync<T>(pipe, responseTimeout.Token);
    }

    // Any local program can create this pipe name while the helper is stopped, and requests can carry the BIOS password.
    // A pipe made by the SYSTEM service is owned by SYSTEM or Administrators, which a normal program cannot fake.
    public static bool IsTrustedServer(PipeStream pipe) =>
        pipe.GetAccessControl().GetOwner(typeof(SecurityIdentifier)) is SecurityIdentifier owner &&
        (owner.IsWellKnown(WellKnownSidType.LocalSystemSid) || owner.IsWellKnown(WellKnownSidType.BuiltinAdministratorsSid));
}

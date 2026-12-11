using System.IO.Pipes;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Text.Json;
using PowerTray.Models;
using PowerTray.Services;

namespace PowerTray.Service;

public sealed class WindowsBatteryUsagePipeServer : IDisposable
{
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);
    private readonly WindowsBatteryUsageService _batteryUsageService = new();
    private static readonly TimeSpan RequestReadTimeout = TimeSpan.FromSeconds(10);
    private readonly List<Task> _clientTasks = [];

    public async Task RunAsync(CancellationToken cancellationToken)
    {
        LogService.Info("PowerTray battery impact helper pipe server started.");
        while (!cancellationToken.IsCancellationRequested)
        {
            NamedPipeServerStream? pipe = null;
            try
            {
                pipe = CreatePipe();
                await pipe.WaitForConnectionAsync(cancellationToken);
                Task task = HandleClientAsync(pipe, cancellationToken);
                pipe = null;
                lock (_clientTasks)
                {
                    _clientTasks.RemoveAll(item => item.IsCompleted);
                    _clientTasks.Add(task);
                }
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                pipe?.Dispose();
                break;
            }
            catch (Exception ex)
            {
                pipe?.Dispose();
                LogService.Error(ex, "PowerTray battery impact pipe server failed.");
                await Task.Delay(TimeSpan.FromSeconds(1), cancellationToken).ConfigureAwait(false);
            }
        }
    }

    public void Dispose()
    {
        Task[] tasks;
        lock (_clientTasks)
        {
            tasks = _clientTasks.ToArray();
            _clientTasks.Clear();
        }

        try
        {
            Task.WaitAll(tasks, TimeSpan.FromSeconds(2));
        }
        catch
        {
            // Clients can be abandoned while the service is stopping.
        }
    }

    private async Task HandleClientAsync(NamedPipeServerStream pipe, CancellationToken cancellationToken)
    {
        await using (pipe.ConfigureAwait(false))
        {
            try
            {
                // A client that connects but never sends must not hold one of the few pipe instances.
                using var readTimeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
                readTimeout.CancelAfter(RequestReadTimeout);
                WindowsBatteryUsageRequest? request = await ReadMessageAsync<WindowsBatteryUsageRequest>(pipe, readTimeout.Token);
                object response = request?.RequestType switch
                {
                    WindowsBatteryUsageIpc.CctkReadbackRequestType => await GetCctkReadbackAsync(request),
                    WindowsBatteryUsageIpc.CctkWriteRequestType => await ApplyCctkWriteAsync(request),
                    _ when request?.RangeStart is { } start && request.RangeEnd is { } end => _batteryUsageService.GetSnapshot(start, end),
                    _ => _batteryUsageService.GetSnapshot()
                };

                await WriteMessageAsync(pipe, response, cancellationToken);
                // Keep the connection until the client has read the whole reply; disposing earlier can drop it.
                pipe.WaitForPipeDrain();
            }
            catch (Exception ex) when (!cancellationToken.IsCancellationRequested)
            {
                LogService.Error(ex, "PowerTray battery impact client request failed.");
            }
        }
    }

    private static async Task WriteMessageAsync<T>(Stream stream, T value, CancellationToken cancellationToken)
    {
        byte[] payload = JsonSerializer.SerializeToUtf8Bytes(value, JsonOptions);
        byte[] length = BitConverter.GetBytes(payload.Length);
        await stream.WriteAsync(length, cancellationToken);
        await stream.WriteAsync(payload, cancellationToken);
        await stream.FlushAsync(cancellationToken);
    }

    private static async Task<T?> ReadMessageAsync<T>(Stream stream, CancellationToken cancellationToken)
    {
        byte[] lengthBuffer = new byte[sizeof(int)];
        await stream.ReadExactlyAsync(lengthBuffer, cancellationToken);
        int length = BitConverter.ToInt32(lengthBuffer);
        if (length <= 0 || length > WindowsBatteryUsageIpc.MaxMessageBytes)
        {
            throw new IOException($"Invalid client request length: {length}.");
        }

        byte[] payload = new byte[length];
        await stream.ReadExactlyAsync(payload, cancellationToken);
        return JsonSerializer.Deserialize<T>(payload, JsonOptions);
    }

    private static NamedPipeServerStream CreatePipe()
    {
        PipeSecurity security = new();
        SecurityIdentifier system = new(WellKnownSidType.LocalSystemSid, null);
        SecurityIdentifier admins = new(WellKnownSidType.BuiltinAdministratorsSid, null);
        // Interactive only: services and network logons cannot reach SYSTEM-run cctk writes.
        SecurityIdentifier users = new(WellKnownSidType.InteractiveSid, null);
        security.AddAccessRule(new PipeAccessRule(system, PipeAccessRights.FullControl, AccessControlType.Allow));
        security.AddAccessRule(new PipeAccessRule(admins, PipeAccessRights.FullControl, AccessControlType.Allow));
        security.AddAccessRule(new PipeAccessRule(users, PipeAccessRights.ReadWrite, AccessControlType.Allow));

        return NamedPipeServerStreamAcl.Create(
            WindowsBatteryUsageIpc.PipeName,
            PipeDirection.InOut,
            maxNumberOfServerInstances: 4,
            PipeTransmissionMode.Byte,
            PipeOptions.Asynchronous,
            inBufferSize: 16 * 1024,
            outBufferSize: 16 * 1024,
            pipeSecurity: security);
    }

    private static async Task<CommandResult> GetCctkReadbackAsync(WindowsBatteryUsageRequest request)
    {
        if (!CctkCommand.IsTrustedHelperPath(request.CctkPath))
        {
            return CctkNotFound();
        }

        return request.CctkReadback switch
        {
            WindowsBatteryUsageIpc.PrimaryBatteryChargeReadback => await CctkCommand.RunAsync(request.CctkPath, "--PrimaryBattChargeCfg"),
            WindowsBatteryUsageIpc.ThermalManagementReadback => await ReadThermalManagementAsync(request.CctkPath),
            _ => new CommandResult { Success = false, ExitCode = -1, Message = "Unsupported CCTK readback request." }
        };
    }

    private static async Task<CommandResult> ReadThermalManagementAsync(string cctkPath)
    {
        CommandResult result = await CctkCommand.RunAsync(cctkPath, "--thermalmanagement");
        return result.Success || !CctkCommand.RequiresThermalExportReadback(result)
            ? result
            : await CctkCommand.ReadThermalFromExportAsync(argument => CctkCommand.RunAsync(cctkPath, argument));
    }

    private static async Task<CommandResult> ApplyCctkWriteAsync(WindowsBatteryUsageRequest request)
    {
        if (!CctkCommand.IsTrustedHelperPath(request.CctkPath))
        {
            return CctkNotFound();
        }

        string? argument = CctkCommand.BuildHelperWriteArgument(request.CctkWriteAction, request.CctkChargeStart, request.CctkChargeStop);
        if (argument is null)
        {
            return new CommandResult { Success = false, ExitCode = -1, Message = "Unsupported CCTK write request." };
        }

        CommandResult direct = await CctkCommand.RunAsync(request.CctkPath, CctkCommand.AppendSetupPassword(argument, request.CctkSetupPassword));
        if (direct.Success || request.CctkWriteAction != WindowsBatteryUsageIpc.ChargeCustomWrite)
        {
            return direct;
        }

        string fallback = $"--PrimaryBattChargeCfg=Custom --CustomChargeStart={request.CctkChargeStart} --CustomChargeStop={request.CctkChargeStop}";
        CommandResult fallbackResult = await CctkCommand.RunAsync(request.CctkPath, CctkCommand.AppendSetupPassword(fallback, request.CctkSetupPassword));
        return fallbackResult.Success ? fallbackResult : direct;
    }

    private static CommandResult CctkNotFound()
    {
        string message = "Dell Command | Configure cctk.exe was not found.";
        return new CommandResult { Success = false, ExitCode = -1, Message = message, StandardError = message };
    }
}

using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Reflection;
using System.Security.Principal;
using System.Text.Json;
using PowerTray.Models;

namespace PowerTray.Services;

public sealed class CctkService
{
    private const string QueryArgument = "--PrimaryBattChargeCfg";
    private const string ThermalQueryArgument = "--thermalmanagement";
    private readonly SettingsService _settingsService;
    private readonly WindowsBatteryUsagePipeClient _helperClient = new();
    private readonly SemaphoreSlim _writeLock = new(1, 1);

    public CctkService(SettingsService settingsService)
    {
        _settingsService = settingsService;
    }

    public static string? FindDefaultCctkPath()
    {
        string[] candidates =
        [
            @"C:\Program Files (x86)\Dell\Command Configure\X86_64\cctk.exe",
            @"C:\Program Files\Dell\Command Configure\X86_64\cctk.exe"
        ];

        return candidates.FirstOrDefault(File.Exists);
    }

    public bool IsConfigured => File.Exists(_settingsService.Current.CctkPath);

    public static bool IsAdministrator()
    {
        using WindowsIdentity identity = WindowsIdentity.GetCurrent();
        var principal = new WindowsPrincipal(identity);
        return principal.IsInRole(WindowsBuiltInRole.Administrator);
    }

    public async Task<CommandResult> ShowCurrentAsync(bool allowElevation = false)
    {
        // The helper goes first: without admin rights Dell usually refuses the direct read, after a second or more.
        CommandResult? helperResult = IsAdministrator() ? null : await TryReadViaHelperAsync(WindowsBatteryUsageIpc.PrimaryBatteryChargeReadback);
        if (helperResult is { Success: true })
        {
            return helperResult;
        }

        CommandResult result = await ExecuteAsync(QueryArgument, requiresAdmin: false);
        if (result.Success || IsAdministrator())
        {
            return result;
        }

        if (helperResult is not null && RequiresAdministrator(result))
        {
            return helperResult;
        }

        return allowElevation
            ? await ExecuteAsync(QueryArgument, requiresAdmin: true)
            : result;
    }

    // Whether the charge mode can be changed later without anybody there. Null without the helper service.
    public async Task<CommandResult?> ReadChargeWithoutPromptAsync() =>
        IsAdministrator() ? await ExecuteAsync(QueryArgument, requiresAdmin: false) : await TryReadViaHelperAsync(WindowsBatteryUsageIpc.PrimaryBatteryChargeReadback);

    public async Task<CommandResult> ShowThermalManagementAsync(bool allowElevation = false)
    {
        CommandResult? helperResult = IsAdministrator() ? null : await TryReadViaHelperAsync(WindowsBatteryUsageIpc.ThermalManagementReadback);
        if (helperResult is { Success: true })
        {
            return helperResult;
        }

        CommandResult result = await ExecuteAsync(ThermalQueryArgument, requiresAdmin: false);
        if (result.Success)
        {
            return result;
        }

        if (RequiresAdministrator(result) && !IsAdministrator())
        {
            if (helperResult is not null)
            {
                return helperResult;
            }

            if (allowElevation)
            {
                return await ReadThermalManagementFromExportAsync(allowElevation: true);
            }
        }

        if (CctkCommand.RequiresThermalExportReadback(result))
        {
            CommandResult exportResult = await ReadThermalManagementFromExportAsync(allowElevation);
            if (exportResult.Success || !allowElevation || IsAdministrator())
            {
                return exportResult;
            }
        }

        if (!allowElevation || IsAdministrator())
        {
            return result;
        }

        CommandResult elevatedResult = await ExecuteAsync(ThermalQueryArgument, requiresAdmin: true);
        return CctkCommand.RequiresThermalExportReadback(elevatedResult)
            ? await ReadThermalManagementFromExportAsync(allowElevation: true)
            : elevatedResult;
    }

    // Manual picks, power-source, power-plan and Wi-Fi rules can fire together: BIOS writes run one at a time, in arrival order.
    public Task<CommandResult> ApplyThermalProfileAsync(DellThermalProfile profile, bool allowElevation = true) =>
        RunExclusiveAsync(() => ApplyThermalProfileCoreAsync(profile, allowElevation));

    // For automation rules: reads first and skips the BIOS write when the profile is already active. The read is inside
    // the lock, because two rules that fire together would otherwise both see the old profile and both write.
    public Task<CommandResult> EnsureThermalProfileAsync(DellThermalProfile profile, bool allowElevation) =>
        RunExclusiveAsync(async () =>
        {
            CommandResult current = await ShowThermalManagementAsync(allowElevation: false);
            return current.Success && DellThermalRules.FormatReadback(current.StandardOutput.Trim()) == DellThermalRules.DisplayName(profile)
                ? new CommandResult { Success = true, ExitCode = 0, Message = "Dell thermal profile already set." }
                : await ApplyThermalProfileCoreAsync(profile, allowElevation);
        });

    // allowElevation only matters for the modes without a range.
    public Task<CommandResult> ApplyPresetAsync(BatteryPreset preset, bool allowElevation = true) =>
        RunExclusiveAsync(() => ApplyPresetCoreAsync(preset, allowElevation));

    public Task<CommandResult> ApplyCustomRangeAsync(int start, int stop, string label) =>
        RunExclusiveAsync(() => ApplyCustomPresetAsync(start, stop, label));

    private async Task<CommandResult> RunExclusiveAsync(Func<Task<CommandResult>> write)
    {
        await _writeLock.WaitAsync();
        try
        {
            return await write();
        }
        finally
        {
            _writeLock.Release();
        }
    }

    private async Task<CommandResult> ApplyThermalProfileCoreAsync(DellThermalProfile profile, bool allowElevation)
    {
        if (!IsAdministrator())
        {
            CommandResult? helperResult = await TryWriteViaHelperAsync(ToHelperThermalWriteAction(profile));
            if (helperResult is not null)
            {
                return helperResult;
            }
        }

        if (!allowElevation)
        {
            return new CommandResult
            {
                Success = false,
                ExitCode = 95,
                Message = "Dell thermal profile requires the PowerTray helper service or administrator approval."
            };
        }

        string argument = $"--thermalmanagement={ToCctkThermalValue(profile)}";
        return await ExecuteAsync(argument, requiresAdmin: true);
    }

    private async Task<CommandResult> ApplyPresetCoreAsync(BatteryPreset preset, bool allowElevation)
    {
        AppSettings settings = _settingsService.Current;
        if (preset == BatteryPreset.Health)
        {
            return await ApplyCustomPresetAsync(settings.HealthStart, settings.HealthStop, "Battery Health");
        }

        if (preset == BatteryPreset.Balanced)
        {
            return await ApplyCustomPresetAsync(settings.BalancedStart, settings.BalancedStop, "Balanced");
        }

        string argument = preset switch
        {
            BatteryPreset.Standard => "--PrimaryBattChargeCfg=Standard",
            BatteryPreset.PrimarilyAcUse => "--PrimaryBattChargeCfg=PrimAcUse",
            BatteryPreset.Adaptive => "--PrimaryBattChargeCfg=Adaptive",
            _ => throw new ArgumentOutOfRangeException(nameof(preset), preset, null)
        };

        if (!IsAdministrator())
        {
            CommandResult? helperResult = await TryWriteViaHelperAsync(ToHelperChargeWriteAction(preset));
            if (helperResult is not null)
            {
                return helperResult;
            }

            if (!allowElevation)
            {
                return new CommandResult { Success = false, ExitCode = 95, Message = "The PowerTray helper service did not answer, and nobody was there to give administrator rights." };
            }
        }

        return await ExecuteAsync(argument, requiresAdmin: true);
    }

    public async Task<CommandResult> ExecuteAsync(string argument, bool requiresAdmin)
    {
        string cctkPath = _settingsService.Current.CctkPath;
        if (!File.Exists(cctkPath))
        {
            string message = "Dell Command | Configure cctk.exe was not found. Open Settings and select cctk.exe.";
            return new CommandResult { Success = false, ExitCode = -1, Message = message, StandardError = message };
        }

        if (requiresAdmin && !IsAdministrator())
        {
            return await ExecuteElevatedViaSelfAsync(cctkPath, argument);
        }

        return await CctkCommand.RunAsync(cctkPath, BuildArgumentWithSetupPassword(argument, _settingsService.Current, requiresAdmin));
    }

    // Elevated child: --run-cctk <cctkPath> <argument> <outputPath>
    public static async Task<int> RunElevatedCommandChildAsync(string[] args)
    {
        if (args.Length < 4)
        {
            return -2;
        }

        AppSettings settings = new SettingsService().Load();
        CommandResult result = await CctkCommand.RunAsync(args[1], BuildArgumentWithSetupPassword(args[2], settings, includeSetupPassword: true));
        return await WriteChildResultAsync(args[3], result);
    }

    // Elevated child: --apply-charge-range <start> <stop> <label> <outputPath>
    // Applies, verifies and falls back in one elevated process, so the user sees one UAC prompt.
    public static async Task<int> RunElevatedChargeRangeChildAsync(string[] args)
    {
        if (args.Length < 5 || !int.TryParse(args[1], out int start) || !int.TryParse(args[2], out int stop))
        {
            return -2;
        }

        var settingsService = new SettingsService();
        settingsService.Load();
        CommandResult result = await new CctkService(settingsService).ApplyCustomPresetAsync(start, stop, args[3]);
        return await WriteChildResultAsync(args[4], result);
    }

    private static async Task<int> WriteChildResultAsync(string outputPath, CommandResult result)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(outputPath)!);
        await File.WriteAllTextAsync(outputPath, JsonSerializer.Serialize(result));
        return result.ExitCode;
    }

    private static Task<CommandResult> ExecuteElevatedViaSelfAsync(string cctkPath, string argument) =>
        RunElevatedChildAsync($"--run-cctk {CctkCommand.Quote(cctkPath)} {CctkCommand.Quote(argument)}", argument);

    private static async Task<CommandResult> RunElevatedChildAsync(string childArguments, string logLabel)
    {
        (string fileName, string prefixArguments) = GetSelfLaunchInfo();
        if (string.IsNullOrWhiteSpace(fileName))
        {
            return new CommandResult { Success = false, ExitCode = -1, Message = "Could not locate the tray executable for elevation." };
        }

        string outputPath = Path.Combine(Path.GetTempPath(), "PowerTray", $"{Guid.NewGuid():N}.json");
        string elevatedArgs = $"{prefixArguments} {childArguments} {CctkCommand.Quote(outputPath)}".Trim();

        try
        {
            var startInfo = new ProcessStartInfo
            {
                FileName = fileName,
                Arguments = elevatedArgs,
                UseShellExecute = true,
                Verb = "runas",
                WindowStyle = ProcessWindowStyle.Hidden
            };

            using Process process = Process.Start(startInfo) ?? throw new InvalidOperationException("The elevated cctk helper did not start.");
            await process.WaitForExitAsync();

            if (File.Exists(outputPath))
            {
                string json = await File.ReadAllTextAsync(outputPath);
                File.Delete(outputPath);
                CommandResult result = JsonSerializer.Deserialize<CommandResult>(json) ??
                       new CommandResult { Success = false, ExitCode = process.ExitCode, Message = "Elevated command returned no readable result." };
                LogService.Info($"elevated cctk {CctkCommand.RedactSetupPassword(logLabel)} -> exit {result.ExitCode}. stdout: {CctkCommand.RedactSetupPassword(result.StandardOutput.Trim())} stderr: {CctkCommand.RedactSetupPassword(result.StandardError.Trim())}");
                return result;
            }

            return new CommandResult
            {
                Success = false,
                ExitCode = process.ExitCode,
                Message = process.ExitCode == 0
                    ? "Elevated command completed but no result was returned."
                    : "Administrator approval was cancelled or the elevated command failed."
            };
        }
        catch (Win32Exception ex) when ((uint)ex.NativeErrorCode == 1223)
        {
            return new CommandResult { Success = false, ExitCode = -1, Message = "Administrator approval was cancelled." };
        }
        catch (Exception ex)
        {
            LogService.Error(ex, "Failed to launch elevated cctk helper.");
            return new CommandResult { Success = false, ExitCode = -1, Message = ex.Message, StandardError = ex.ToString() };
        }
    }

    private static string BuildArgumentWithSetupPassword(string argument, AppSettings settings, bool includeSetupPassword) =>
        includeSetupPassword && settings.UseBiosSetupPassword
            ? CctkCommand.AppendSetupPassword(argument, SecretProtectionService.Unprotect(settings.EncryptedBiosSetupPassword))
            : argument;

    private Task<CommandResult> ReadThermalManagementFromExportAsync(bool allowElevation) =>
        CctkCommand.ReadThermalFromExportAsync(argument => ExecuteAsync(argument, requiresAdmin: allowElevation));

    private async Task<CommandResult?> TryReadViaHelperAsync(string readback)
    {
        CommandResult? result = await _helperClient.TryGetCctkReadbackAsync(_settingsService.Current.CctkPath, readback);
        if (result is null)
        {
            return null;
        }

        LogService.Info($"helper cctk readback {readback} -> exit {result.ExitCode}.");
        return result;
    }

    private async Task<CommandResult?> TryWriteViaHelperAsync(string action, int chargeStart = 0, int chargeStop = 0)
    {
        CommandResult? result = await _helperClient.TryApplyCctkWriteAsync(
            _settingsService.Current.CctkPath,
            action,
            chargeStart,
            chargeStop,
            GetSetupPasswordForHelper());
        if (result is null)
        {
            return null;
        }

        LogService.Info($"helper cctk write {action} -> exit {result.ExitCode}.");
        return result;
    }

    private static bool RequiresAdministrator(CommandResult result) =>
        result.ExitCode == 95 ||
        result.Message.Contains("admin/root", StringComparison.OrdinalIgnoreCase);

    private static string ToCctkThermalValue(DellThermalProfile profile) => profile switch
    {
        DellThermalProfile.Optimized => "optimized",
        DellThermalProfile.Cool => "cool",
        DellThermalProfile.Quiet => "quiet",
        DellThermalProfile.UltraPerformance => "ultraperformance",
        _ => "optimized"
    };

    private static string ToHelperThermalWriteAction(DellThermalProfile profile) => profile switch
    {
        DellThermalProfile.Optimized => WindowsBatteryUsageIpc.ThermalOptimizedWrite,
        DellThermalProfile.Cool => WindowsBatteryUsageIpc.ThermalCoolWrite,
        DellThermalProfile.Quiet => WindowsBatteryUsageIpc.ThermalQuietWrite,
        DellThermalProfile.UltraPerformance => WindowsBatteryUsageIpc.ThermalUltraPerformanceWrite,
        _ => WindowsBatteryUsageIpc.ThermalOptimizedWrite
    };

    private static string ToHelperChargeWriteAction(BatteryPreset preset) => preset switch
    {
        BatteryPreset.Standard => WindowsBatteryUsageIpc.ChargeStandardWrite,
        BatteryPreset.PrimarilyAcUse => WindowsBatteryUsageIpc.ChargePrimarilyAcUseWrite,
        BatteryPreset.Adaptive => WindowsBatteryUsageIpc.ChargeAdaptiveWrite,
        _ => WindowsBatteryUsageIpc.ChargeCustomWrite
    };

    private string GetSetupPasswordForHelper()
    {
        AppSettings settings = _settingsService.Current;
        if (!settings.UseBiosSetupPassword)
        {
            return string.Empty;
        }

        return SecretProtectionService.Unprotect(settings.EncryptedBiosSetupPassword) ?? string.Empty;
    }

    private async Task<CommandResult> ApplyCustomPresetAsync(int start, int stop, string label)
    {
        if (!CctkCommand.IsValidCustomRange(start, stop))
        {
            return new CommandResult
            {
                Success = false,
                ExitCode = -1,
                Message = $"{label} range is invalid. Custom start must be 50-95, stop must be 55-100, and stop-start must be at least 5."
            };
        }

        string expected = $"Custom:{start}-{stop}";
        if (!IsAdministrator())
        {
            CommandResult? helperResult = await TryWriteViaHelperAsync(WindowsBatteryUsageIpc.ChargeCustomWrite, start, stop);
            if (helperResult is not null)
            {
                return helperResult.Success
                    ? new CommandResult
                    {
                        Success = true,
                        ExitCode = helperResult.ExitCode,
                        StandardOutput = helperResult.StandardOutput,
                        StandardError = helperResult.StandardError,
                        Message = $"{label} applied: {expected}"
                    }
                    : helperResult;
            }

            // Without admin rights this process cannot verify, so a second UAC prompt would follow for the fallback.
            return await RunElevatedChildAsync($"--apply-charge-range {start} {stop} {CctkCommand.Quote(label)}", $"charge range {expected}");
        }

        string directArgument = $"--PrimaryBattChargeCfg={expected}";
        CommandResult direct = await ExecuteAsync(directArgument, requiresAdmin: true);

        if (direct.Success && IsCustomVerified(CombineOutput(direct), start, stop))
        {
            return new CommandResult
            {
                Success = true,
                ExitCode = direct.ExitCode,
                StandardOutput = direct.StandardOutput,
                StandardError = direct.StandardError,
                Message = $"{label} applied: {expected}"
            };
        }

        CommandResult? verification = null;
        if (direct.Success)
        {
            verification = await QueryCustomChargeAsync();
            if (IsCustomVerified(CombineOutput(verification), start, stop))
            {
                return new CommandResult
                {
                    Success = true,
                    ExitCode = direct.ExitCode,
                    StandardOutput = verification.StandardOutput,
                    StandardError = direct.StandardError,
                    Message = $"{label} applied: {expected}"
                };
            }
        }

        LogService.Info($"{label} direct custom command did not verify. Direct: {direct.Message}. Verification: {CombineOutput(verification).Trim()}");

        string fallbackArgument = $"--PrimaryBattChargeCfg=Custom --CustomChargeStart={start} --CustomChargeStop={stop}";
        CommandResult fallback = await ExecuteAsync(fallbackArgument, requiresAdmin: true);

        if (fallback.Success && IsCustomVerified(CombineOutput(fallback), start, stop))
        {
            return new CommandResult
            {
                Success = true,
                ExitCode = fallback.ExitCode,
                StandardOutput = fallback.StandardOutput,
                StandardError = fallback.StandardError,
                Message = $"{label} applied: {expected}"
            };
        }

        CommandResult? fallbackVerification = null;
        if (fallback.Success)
        {
            fallbackVerification = await QueryCustomChargeAsync();
            if (IsCustomVerified(CombineOutput(fallbackVerification), start, stop))
            {
                return new CommandResult
                {
                    Success = true,
                    ExitCode = fallback.ExitCode,
                    StandardOutput = fallbackVerification.StandardOutput,
                    StandardError = fallback.StandardError,
                    Message = $"{label} applied: {expected}"
                };
            }
        }

        string message = fallback.Success
            ? $"{label} command completed, but Dell did not report {expected}. Current: {CombineOutput(fallbackVerification).Trim()}"
            : $"{label} failed. Dell output: {fallback.Message}";

        return new CommandResult
        {
            Success = false,
            ExitCode = fallback.ExitCode,
            StandardOutput = $"{direct.StandardOutput}{Environment.NewLine}{verification?.StandardOutput}{Environment.NewLine}{fallback.StandardOutput}{Environment.NewLine}{fallbackVerification?.StandardOutput}",
            StandardError = $"{direct.StandardError}{Environment.NewLine}{verification?.StandardError}{Environment.NewLine}{fallback.StandardError}{Environment.NewLine}{fallbackVerification?.StandardError}",
            Message = message
        };
    }

    private Task<CommandResult> QueryCustomChargeAsync() =>
        ExecuteAsync("--PrimaryBattChargeCfg --CustomChargeStart --CustomChargeStop", requiresAdmin: false);

    private static bool IsCustomVerified(string output, int start, int stop)
    {
        string normalized = string.Concat(output.Where(c => !char.IsWhiteSpace(c)));
        return normalized.Contains($"PrimaryBattChargeCfg=Custom:{start}-{stop}", StringComparison.OrdinalIgnoreCase) ||
               (normalized.Contains("PrimaryBattChargeCfg=Custom", StringComparison.OrdinalIgnoreCase) &&
                normalized.Contains($"CustomChargeStart={start}", StringComparison.OrdinalIgnoreCase) &&
                normalized.Contains($"CustomChargeStop={stop}", StringComparison.OrdinalIgnoreCase));
    }

    private static string CombineOutput(CommandResult? result)
    {
        if (result is null)
        {
            return string.Empty;
        }

        return $"{result.StandardOutput}{Environment.NewLine}{result.StandardError}{Environment.NewLine}{result.Message}";
    }

    private static (string FileName, string PrefixArguments) GetSelfLaunchInfo()
    {
        string? processPath = Environment.ProcessPath;
        string assemblyPath = Assembly.GetEntryAssembly()?.Location ?? string.Empty;
        if (string.IsNullOrWhiteSpace(processPath))
        {
            return (string.Empty, string.Empty);
        }

        if (Path.GetFileName(processPath).Equals("dotnet.exe", StringComparison.OrdinalIgnoreCase) && !string.IsNullOrWhiteSpace(assemblyPath))
        {
            return (processPath, CctkCommand.Quote(assemblyPath));
        }

        return (processPath, string.Empty);
    }
}

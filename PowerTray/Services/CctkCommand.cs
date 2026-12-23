using System.Diagnostics;
using System.IO;
using System.Text.RegularExpressions;
using PowerTray.Models;

namespace PowerTray.Services;

// Shared by the tray app and the SYSTEM helper service (linked into PowerTray.Service).
public static class CctkCommand
{
    private const string ThermalExportName = "ThermalManagement";
    // A helper request runs cctk at most twice, so it always answers within WindowsBatteryUsageIpc.ResponseTimeout (45 s).
    private static readonly TimeSpan RunTimeout = TimeSpan.FromSeconds(20);

    public static Task<CommandResult> RunAsync(string cctkPath, string argument, TimeSpan? timeout = null) =>
        DellThermalCompatibility.ExecuteAsync(argument, value => RunCoreAsync(cctkPath, value, timeout ?? RunTimeout));

    private static async Task<CommandResult> RunCoreAsync(string cctkPath, string argument, TimeSpan timeout)
    {
        try
        {
            var startInfo = new ProcessStartInfo
            {
                FileName = cctkPath,
                Arguments = argument,
                UseShellExecute = false,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                CreateNoWindow = true
            };

            using Process process = Process.Start(startInfo) ?? throw new InvalidOperationException("Could not start cctk.exe.");
            Task<string> stdoutTask = process.StandardOutput.ReadToEndAsync();
            Task<string> stderrTask = process.StandardError.ReadToEndAsync();
            try
            {
                await Task.WhenAll(stdoutTask, stderrTask, process.WaitForExitAsync()).WaitAsync(timeout);
            }
            catch (TimeoutException)
            {
                process.Kill(entireProcessTree: true);
                string timeoutMessage = $"Dell command did not finish within {timeout.TotalSeconds:N0} seconds and was stopped.";
                LogService.Error($"cctk {RedactSetupPassword(argument)}: {timeoutMessage}");
                return new CommandResult { Success = false, ExitCode = -1, Message = timeoutMessage, StandardError = timeoutMessage };
            }

            string stdout = RedactSetupPassword(await stdoutTask);
            string stderr = RedactSetupPassword(await stderrTask);
            string message = string.IsNullOrWhiteSpace(stderr) ? stdout.Trim() : stderr.Trim();
            if (string.IsNullOrWhiteSpace(message))
            {
                message = process.ExitCode == 0 ? "Command completed." : $"Command failed with exit code {process.ExitCode}.";
            }

            var result = new CommandResult
            {
                Success = process.ExitCode == 0,
                ExitCode = process.ExitCode,
                StandardOutput = stdout,
                StandardError = stderr,
                Message = BuildFriendlyMessage(process.ExitCode, message)
            };
            LogService.Info($"cctk {RedactSetupPassword(argument)} -> exit {result.ExitCode}. stdout: {stdout.Trim()} stderr: {stderr.Trim()}");
            return result;
        }
        catch (Exception ex)
        {
            LogService.Error(ex, "Failed to run cctk.exe.");
            return new CommandResult { Success = false, ExitCode = -1, Message = ex.Message, StandardError = ex.ToString() };
        }
    }

    // Runs "cctk -o <file>" through runCctk and reads ThermalManagement from the exported INI.
    public static async Task<CommandResult> ReadThermalFromExportAsync(Func<string, Task<CommandResult>> runCctk)
    {
        string exportDirectory = Path.Combine(Path.GetTempPath(), "PowerTray");
        Directory.CreateDirectory(exportDirectory);
        string exportPath = Path.Combine(exportDirectory, $"{Guid.NewGuid():N}.ini");

        try
        {
            CommandResult result = await runCctk($"-o {Quote(exportPath)}");
            if (!result.Success)
            {
                return result;
            }

            string? thermalValue = File.Exists(exportPath) ? ReadIniValue(exportPath, ThermalExportName) : null;
            if (string.IsNullOrWhiteSpace(thermalValue))
            {
                return new CommandResult { Success = false, ExitCode = -1, Message = "Dell thermal setting was not found in the CCTK export." };
            }

            string output = $"{ThermalExportName}={thermalValue.Trim()}";
            return new CommandResult { Success = true, ExitCode = 0, StandardOutput = output, Message = output };
        }
        finally
        {
            try
            {
                File.Delete(exportPath);
            }
            catch (Exception ex)
            {
                LogService.Error(ex, "Failed to delete temporary CCTK export.");
            }
        }
    }

    // Quotes one argument so CommandLineToArgvW / the MSVC runtime read it back unchanged.
    public static string Quote(string value)
    {
        string escaped = Regex.Replace(value, @"(\\*)""", @"$1$1\""");
        escaped = Regex.Replace(escaped, @"(\\+)$", "$1$1");
        return "\"" + escaped + "\"";
    }

    public static string AppendSetupPassword(string argument, string? setupPassword) =>
        string.IsNullOrEmpty(setupPassword)
            ? argument
            : $"{argument} --ValSetupPwd={Quote(setupPassword)}";

    public static string RedactSetupPassword(string text)
    {
        if (string.IsNullOrEmpty(text))
        {
            return text;
        }

        return Regex.Replace(text, @"--ValSetupPwd(?:=|\s+)(?:""(?:\\.|[^""\\])*""?|\S+)", "--ValSetupPwd=<redacted>", RegexOptions.IgnoreCase);
    }

    public static bool IsValidCustomRange(int start, int stop) =>
        start is >= 50 and <= 95 && stop is >= 55 and <= 100 && stop - start >= 5;

    public static bool RequiresThermalExportReadback(CommandResult result) =>
        result.ExitCode == 65 &&
        result.Message.Contains(ThermalExportName, StringComparison.OrdinalIgnoreCase) &&
        result.Message.Contains("requires an argument", StringComparison.OrdinalIgnoreCase);

    // The helper service runs cctk as SYSTEM: only Dell's install locations are trusted.
    public static bool IsTrustedHelperPath(string? path)
    {
        if (string.IsNullOrWhiteSpace(path) || !File.Exists(path))
        {
            return false;
        }

        string fullPath = Path.GetFullPath(path);
        return new[] { Environment.SpecialFolder.ProgramFilesX86, Environment.SpecialFolder.ProgramFiles }
            .Select(folder => Environment.GetFolderPath(folder))
            .Where(root => !string.IsNullOrWhiteSpace(root))
            .Select(root => Path.GetFullPath(Path.Combine(root, @"Dell\Command Configure\X86_64\cctk.exe")))
            .Any(candidate => candidate.Equals(fullPath, StringComparison.OrdinalIgnoreCase));
    }

    // Maps a helper write action to its fixed cctk argument; null for anything not allowed.
    public static string? BuildHelperWriteArgument(string? action, int chargeStart, int chargeStop) => action switch
    {
        WindowsBatteryUsageIpc.ThermalOptimizedWrite => "--thermalmanagement=optimized",
        WindowsBatteryUsageIpc.ThermalCoolWrite => "--thermalmanagement=cool",
        WindowsBatteryUsageIpc.ThermalQuietWrite => "--thermalmanagement=quiet",
        WindowsBatteryUsageIpc.ThermalUltraPerformanceWrite => "--thermalmanagement=ultraperformance",
        WindowsBatteryUsageIpc.ChargeStandardWrite => "--PrimaryBattChargeCfg=Standard",
        WindowsBatteryUsageIpc.ChargePrimarilyAcUseWrite => "--PrimaryBattChargeCfg=PrimAcUse",
        WindowsBatteryUsageIpc.ChargeAdaptiveWrite => "--PrimaryBattChargeCfg=Adaptive",
        WindowsBatteryUsageIpc.ChargeCustomWrite when IsValidCustomRange(chargeStart, chargeStop)
            => $"--PrimaryBattChargeCfg=Custom:{chargeStart}-{chargeStop}",
        _ => null
    };

    private static string BuildFriendlyMessage(int exitCode, string message)
    {
        if (exitCode == 65 && message.Contains("Setup Password is required", StringComparison.OrdinalIgnoreCase))
        {
            return "BIOS setup password is required. Open Settings and save your BIOS setup password for Dell commands.";
        }

        return message;
    }

    private static string? ReadIniValue(string path, string key)
    {
        foreach (string line in File.ReadLines(path))
        {
            string trimmed = line.Trim();
            if (trimmed.Length == 0 || trimmed.StartsWith(';') || trimmed.StartsWith('['))
            {
                continue;
            }

            int separator = trimmed.IndexOf('=');
            if (separator > 0 && trimmed[..separator].Trim().Equals(key, StringComparison.OrdinalIgnoreCase))
            {
                return trimmed[(separator + 1)..].Trim();
            }
        }

        return null;
    }
}

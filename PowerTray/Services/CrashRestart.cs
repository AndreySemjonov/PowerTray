using System.IO;
using System.Runtime.InteropServices;
using System.Text.Json;

namespace PowerTray.Services;

// A process as it was before PowerTray changed it. Priority 0 and Processors 0: not changed.
public sealed record ChangedProcess(int Id, long StartFileTime, uint Priority, bool IsSlowed, long Processors);

// After a crash Windows starts PowerTray again, and this puts back what the crash left behind in other programs.
public static class CrashRestart
{
    public const string Argument = "--restarted";
    private static readonly object Sync = new();
    private static ChangedProcess[] _saved = [];

    private static string FilePath => Path.Combine(LogService.AppDataRoot, "changed-processes.json");

    // Windows does it only when PowerTray ran for a minute, so a crash at the start does not go round in circles.
    public static void Register()
    {
        const int notAfterUpdate = 4, notAfterReboot = 8;
        if (RegisterApplicationRestart($"{Argument} --minimized", notAfterUpdate | notAfterReboot) != 0)
        {
            LogService.Info("Windows will not start PowerTray again after a crash.");
        }
    }

    // Call it after every change. Writes only when something is different.
    public static void Remember(IEnumerable<ChangedProcess> changes)
    {
        ChangedProcess[] now = [.. changes];
        lock (Sync)
        {
            if (now.SequenceEqual(_saved))
            {
                return;
            }

            try
            {
                if (now.Length == 0)
                {
                    File.Delete(FilePath);
                }
                else
                {
                    Directory.CreateDirectory(LogService.AppDataRoot);
                    File.WriteAllText(FilePath, JsonSerializer.Serialize(now));
                }

                _saved = now;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                LogService.Error(ex, "Could not save what PowerTray changed.");
            }
        }
    }

    // How many processes. None after a normal end: then there is no file.
    public static int PutBack()
    {
        ChangedProcess[] left;
        try
        {
            left = File.Exists(FilePath) ? JsonSerializer.Deserialize<ChangedProcess[]>(File.ReadAllText(FilePath)) ?? [] : [];
            File.Delete(FilePath);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
            LogService.Error(ex, "Could not read what PowerTray changed before.");
            return 0;
        }

        return left.Count(process =>
        {
            bool isSlowed = process.IsSlowed && EfficiencyModeService.EndThrottling((process.Id, process.StartFileTime));
            bool hasPriority = process.Priority > 0 && EfficiencyModeService.SetPriority((process.Id, process.StartFileTime), process.Priority);
            bool isLimited = process.Processors != 0 && ProcessorLimits.SetProcessors((process.Id, process.StartFileTime), process.Processors);
            return isSlowed || hasPriority || isLimited;
        });
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
    private static extern int RegisterApplicationRestart(string arguments, int flags);
}

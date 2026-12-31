using System.Collections.Concurrent;
using System.Diagnostics;
using System.IO;
using System.Text.Json;

namespace PowerTray.Services;

// What a program and everything it started used in the first minutes.
public sealed record StartupCost(string Path, double CpuSeconds, double DiskMegabytes);

public sealed record StartupReport(DateTimeOffset SignedIn, IReadOnlyList<StartupCost> Programs);

public sealed record StartedProcess(int Id, int ParentId, long StartFileTime, string Path, long CpuTicks, long DiskBytes);

// Measures once per sign-in what every program did until the PC came to rest, to tell which startup apps are worth turning off.
public static class StartupCosts
{
    public static readonly TimeSpan Watched = TimeSpan.FromMinutes(5);
    private static readonly TimeSpan Interval = TimeSpan.FromSeconds(10);
    private static readonly ConcurrentDictionary<string, string> LinkTargets = new(StringComparer.OrdinalIgnoreCase);

    private static string FilePath => Path.Combine(LogService.AppDataRoot, "startup-costs.json");

    // The one of the last sign-in, null when it was not measured yet.
    public static StartupReport? Read()
    {
        try
        {
            return File.Exists(FilePath) ? JsonSerializer.Deserialize<StartupReport>(File.ReadAllText(FilePath)) : null;
        }
        catch (Exception ex) when (ex is IOException or JsonException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    // Does nothing when PowerTray was started later on.
    public static async Task WatchAsync()
    {
        try
        {
            if (SignInTime() is not { } signedIn || DateTimeOffset.Now >= signedIn + Watched)
            {
                return;
            }

            var reader = new ProcessReader();
            var seen = new Dictionary<(int, long), StartedProcess>();
            while (DateTimeOffset.Now < signedIn + Watched)
            {
                // Windows counts from the start of a process, so only what ends between two looks is missed.
                Observe(seen, reader.ReadAll(), signedIn.ToFileTime());
                await Task.Delay(Interval).ConfigureAwait(false);
            }

            var report = new StartupReport(signedIn, Sum(seen.Values));
            SettingsService.WriteAllTextAtomic(FilePath, JsonSerializer.Serialize(report));
            LogService.Info($"Measured the first minutes after sign-in: {report.Programs.Count} programs.");
        }
        catch (Exception ex)
        {
            LogService.Error(ex, "Could not measure the startup apps.");
        }
    }

    // The desktop starts with the sign-in. Explorer alone can have been restarted since.
    private static DateTimeOffset? SignInTime()
    {
        int session = Process.GetCurrentProcess().SessionId;
        DateTime[] starts = new[] { "explorer", "sihost" }.SelectMany(Process.GetProcessesByName).Where(process => process.SessionId == session).Select(process => process.StartTime).ToArray();
        return starts.Length == 0 ? null : starts.Min();
    }

    private static void Observe(Dictionary<(int, long), StartedProcess> seen, IReadOnlyList<RawProcess> processes, long since)
    {
        foreach (RawProcess process in processes.Where(process => process.StartFileTime >= since))
        {
            var key = (process.Id, process.StartFileTime);
            string path = seen.TryGetValue(key, out StartedProcess? known) ? known.Path : ProcessReader.ReadImagePath(process.Id) ?? process.ImageName;
            seen[key] = new StartedProcess(process.Id, process.ParentId, process.StartFileTime, path, process.CpuTicks, process.DiskBytes);
        }
    }

    // What a program started counts for the program: browsers and chat apps do their work in helpers.
    public static IReadOnlyList<StartupCost> Sum(IReadOnlyCollection<StartedProcess> processes)
    {
        ILookup<int, StartedProcess> byId = processes.ToLookup(process => process.Id);
        return processes.GroupBy(process => RootOf(process).Path, StringComparer.OrdinalIgnoreCase)
            .Select(program => new StartupCost(program.Key, Math.Round(program.Sum(process => process.CpuTicks) / (double)TimeSpan.TicksPerSecond, 1), Math.Round(program.Sum(process => process.DiskBytes) / DiskAndNetwork.Megabyte, 1)))
            .Where(program => program.CpuSeconds > 0 || program.DiskMegabytes >= 1)
            .OrderByDescending(program => program.CpuSeconds).ToArray();

        StartedProcess RootOf(StartedProcess process)
        {
            // Older ones only: Windows reuses process numbers.
            while (byId[process.ParentId].FirstOrDefault(parent => parent.StartFileTime < process.StartFileTime) is { } parent && !ProcessStatsService.SilentParents.Contains(Path.GetFileNameWithoutExtension(parent.Path)))
            {
                process = parent;
            }

            return process;
        }
    }

    // The cost of every startup app that ran. A program in the folder of an app counts too: many are started by an updater beside them.
    public static IReadOnlyDictionary<StartupApp, StartupCost> Match(IReadOnlyList<StartupApp> apps, IReadOnlyList<StartupCost> programs)
    {
        (StartupApp App, string Target)[] targets = apps.Select(app => (app, TargetOf(app.Path))).ToArray();
        return programs.SelectMany(program =>
            {
                StartupApp[] exact = targets.Where(app => IsSameProgram(app.Target, program.Path)).Select(app => app.App).ToArray();
                return (exact.Length > 0 ? exact : targets.Where(app => IsInFolderOf(app.Target, program.Path) || IsOfStoreApp(app.App, program.Path)).Select(app => app.App)).Select(app => (App: app, Program: program));
            })
            .GroupBy(pair => pair.App)
            .ToDictionary(app => app.Key, app => new StartupCost(app.Key.Path, app.Sum(pair => pair.Program.CpuSeconds), app.Sum(pair => pair.Program.DiskMegabytes)));
    }

    // Some entries have only the name of a file that Windows finds by itself.
    private static bool IsSameProgram(string target, string program) => target.Length > 0 && target.Equals(target.Contains('\\') ? program : Path.GetFileName(program), StringComparison.OrdinalIgnoreCase);

    // Not the folders that many programs share, like C:\Windows\System32 or C:\Program Files.
    private static bool IsInFolderOf(string target, string program) =>
        Path.GetDirectoryName(target) is { } folder && folder.Split('\\').Length > 2 && !folder.StartsWith(Environment.GetFolderPath(Environment.SpecialFolder.Windows), StringComparison.OrdinalIgnoreCase)
        && program.StartsWith(folder + '\\', StringComparison.OrdinalIgnoreCase);

    // Entry: name_publisher and a task. Folder: name_version_processor_language_publisher.
    private static bool IsOfStoreApp(StartupApp app, string program) => app.Path.Length == 0 && app.ValueName.Split(' ')[0].Split('_') is [var name, var publisher]
        && program.Split('\\').Any(folder => folder.StartsWith(name + "_", StringComparison.OrdinalIgnoreCase) && folder.EndsWith("_" + publisher, StringComparison.OrdinalIgnoreCase));

    // Startup folders hold links.
    private static string TargetOf(string path) => !path.EndsWith(".lnk", StringComparison.OrdinalIgnoreCase) ? path : LinkTargets.GetOrAdd(path, link =>
    {
        try
        {
            dynamic shell = Activator.CreateInstance(Type.GetTypeFromProgID("WScript.Shell", throwOnError: true)!)!;
            return (string)shell.CreateShortcut(link).TargetPath;
        }
        catch (Exception ex)
        {
            LogService.Info($"Could not read a link in the startup folder: {ex.Message}");
            return string.Empty;
        }
    });
}

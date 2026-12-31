using System.Diagnostics;
using System.IO;

namespace PowerTray.Services;

// Closes an app and starts it again the way it was started before.
public static class AppRestart
{
    private static readonly TimeSpan CloseTime = TimeSpan.FromSeconds(10);

    // The programs to start again: of the processes with a window, the first one of the same app above it. Empty when Windows does not tell.
    public static IReadOnlyList<StartCommand> FindStarts(IReadOnlyList<(int Id, int ParentId)> processes, IReadOnlySet<int> withWindow, Func<int, StartCommand?> read)
    {
        Dictionary<int, int> parents = processes.DistinctBy(process => process.Id).ToDictionary(process => process.Id, process => process.ParentId);
        return parents.Keys.Where(withWindow.Contains).Select(First).Distinct().Select(read).OfType<StartCommand>().Distinct().ToArray();

        int First(int id)
        {
            // Numbers are used again, so this could go round in circles.
            for (int steps = 0; steps < parents.Count && parents[id] != id && parents.ContainsKey(parents[id]); steps++)
            {
                id = parents[id];
            }

            return id;
        }
    }

    // False when something of it still runs after ten seconds, for example because it asks whether to save.
    public static async Task<bool> CloseAsync(IReadOnlyList<(int Id, long StartFileTime)> processes)
    {
        AppWindows.Close(processes.Select(process => process.Id).ToHashSet());
        var reader = new ProcessReader();
        for (var waited = Stopwatch.StartNew(); waited.Elapsed < CloseTime;)
        {
            await Task.Delay(300);
            HashSet<(int, long)> running = reader.ReadAll().Select(process => (process.Id, process.StartFileTime)).ToHashSet();
            if (!processes.Any(running.Contains))
            {
                return true;
            }
        }

        return false;
    }

    public static void Start(StartCommand command)
    {
        // Windows starts apps of the Store by their name only.
        using Process? started = Process.Start(command.AppId.Length > 0
            ? new ProcessStartInfo("explorer.exe", $@"shell:AppsFolder\{command.AppId}") { UseShellExecute = false }
            // shortcut: starts in its own folder, a program that was started in another one may miss that.
            : new ProcessStartInfo(command.Path, command.Arguments) { UseShellExecute = true, WorkingDirectory = Path.GetDirectoryName(command.Path) });
    }
}

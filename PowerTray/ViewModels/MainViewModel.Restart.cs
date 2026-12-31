using System.IO;
using PowerTray.Models;
using PowerTray.Services;

namespace PowerTray.ViewModels;

// The target beside the filter, which finds the process of a window, and "Restart" in the menu of an app.
public sealed partial class MainViewModel
{
    private string? _targetText;

    // While the target is dragged over the screen: the app below it.
    public void PointAtWindow()
    {
        _targetText = AppWindows.FindBelowMouse() is not { } id || id == Environment.ProcessId ? "Drag it onto a window of another app..." : $"Let go to find {_processStatsService.ReadName(id) ?? $"process {id}"}";
        OnPropertyChanged(nameof(ProcessListText));
    }

    public void StopPointing(bool isChosen)
    {
        _targetText = null;
        OnPropertyChanged(nameof(ProcessListText));
        if (!isChosen || AppWindows.FindBelowMouse() is not { } id || id == Environment.ProcessId)
        {
            return;
        }

        if (CanShowProcess(id))
        {
            ShowProcess(id);
        }
        else
        {
            StatusMessage = "That program started just now. Try again in a few seconds.";
        }
    }

    // Only apps with a window: others are started by Windows or by another app. No terminals: what runs in them would be gone. As administrator, PowerTray would start it as one too.
    public bool CanRestart(ProcessRow row) => row is { CanEnd: true, IsProcess: false } && !IsAdministrator && row.FileName.Length > 0 && row.FileName.Split(", ").All(file => ScriptNames.HostName(Path.GetFileNameWithoutExtension(file)) is null)
        && AppWindows.ReadProcessIds() is var withWindow && OwnInfosOf(row) is { Length: > 0 } own && own.Any(process => withWindow.Contains(process.ProcessId)) && own.All(process => process.ProcessId != Environment.ProcessId);

    // The app itself, without the scripts somebody started in it.
    private ProcessUsageInfo[] OwnInfosOf(ProcessRow row) => InfosOf(row).Where(process => process.Name.Equals(row.Name, StringComparison.OrdinalIgnoreCase)).ToArray();

    // endAnyway: asked when it does not close by itself.
    public async Task RestartAppAsync(ProcessRow row, Func<bool> endAnyway)
    {
        ProcessUsageInfo[] own = OwnInfosOf(row);
        (int Id, long StartFileTime)[] processes = own.Select(process => (process.ProcessId, process.Started.ToFileTime())).ToArray();
        // Read before it closes.
        IReadOnlyList<StartCommand> starts = AppRestart.FindStarts(own.Select(process => (process.ProcessId, process.ParentId)).ToArray(), AppWindows.ReadProcessIds(), ProcessReader.ReadStartCommand);
        if (starts.Count == 0)
        {
            Notify($"Windows does not tell how {row.Name} was started, so it stays open.");
            return;
        }

        StatusMessage = $"Closing {row.Name}...";
        if (!await AppRestart.CloseAsync(processes))
        {
            if (!endAnyway())
            {
                Notify($"{row.Name} was not restarted.");
                return;
            }

            EndProcesses(row.Name, processes);
            await Task.Delay(500);
        }

        try
        {
            foreach (StartCommand start in starts)
            {
                AppRestart.Start(start);
            }

            LogService.Info($"Restarted {row.Name}.");
            Notify($"{row.Name} starts again.");
        }
        catch (Exception ex)
        {
            LogService.Error(ex, $"Could not start {row.Name} again.");
            Notify($"{row.Name} is closed, but it could not be started again: {ex.Message}");
        }
    }
}

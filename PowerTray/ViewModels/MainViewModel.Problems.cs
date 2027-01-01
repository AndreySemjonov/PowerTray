using System.IO;
using PowerTray.Models;
using PowerTray.Services;

namespace PowerTray.ViewModels;

// Three lists of the System tab: what went wrong on this PC, what fills its drives, and which Store apps work in the background.
public sealed partial class MainViewModel
{
    private const string BackgroundNote = "Store apps that may work while their window is closed, for example to fetch messages. Turned off, an app saves battery but tells you nothing until you open it.";
    private static readonly TimeSpan FolderInterval = TimeSpan.FromDays(7), FolderIsNew = TimeSpan.FromHours(1);
    private readonly FolderSizes _folderSizes = new(Path.Combine(LogService.AppDataRoot, "folders.json"));
    private IReadOnlyList<PcProblem> _problemsOnGraphs = [];
    private DateTimeOffset _lastProblemRead;
    private (IReadOnlyList<SystemRow>, string) _problemList = ([], string.Empty);
    private DateTimeOffset _problemListAt;
    private DateTimeOffset _lastSpaceCheck;
    private string _spaceNote = string.Empty;

    // For the marks on the graphs.
    private async Task ReadProblemsAsync(DateTimeOffset now)
    {
        if (!_settingsService.Current.ShowGraphMarks || !IsOn(Feature.ProblemList) || (now - _lastProblemRead).Duration() < TimeSpan.FromHours(1))
        {
            return;
        }

        _lastProblemRead = now;
        _problemsOnGraphs = await Task.Run(() => PcProblems.ForGraphs(PcProblems.Read(now.AddDays(-PcProblems.Days))));
    }

    // The page asks every few seconds, but the logs of Windows can be long.
    private (IReadOnlyList<SystemRow>, string) ReadProblems()
    {
        if ((DateTimeOffset.Now - _problemListAt).Duration() < TimeSpan.FromMinutes(1))
        {
            return _problemList;
        }

        IReadOnlyList<PcProblem> problems = PcProblems.Read(DateTimeOffset.Now.AddDays(-PcProblems.Days));
        SystemRow[] rows = problems.GroupBy(problem => (problem.Kind, problem.Name)).Select(group =>
        {
            PcProblem last = group.First();
            return new SystemRow($"{group.Key.Kind} {group.Key.Name}", group.Key.Name, last.Detail, group.Key.Kind, $"{group.Count():N0}", string.Empty, $"{last.At.LocalDateTime:d MMM HH:mm}", false)
            {
                Icon = _icons.Find(group.Key.Name),
                Amounts = new Dictionary<SystemColumn, double> { [SystemColumn.Second] = group.Count(), [SystemColumn.Status] = last.At.UtcTicks }
            };
        }).ToArray();
        _problemListAt = DateTimeOffset.Now;
        return _problemList = (rows, rows.Length == 0 ? $"Nothing went wrong in the last {PcProblems.Days} days" : $"{problems.Count:N0} in the last {PcProblems.Days} days");
    }

    private (IReadOnlyList<SystemRow>, string) ReadBackground()
    {
        SystemRow[] rows = BackgroundApps.ReadAll().OrderByDescending(app => app.IsAllowed).ThenBy(app => app.Name, StringComparer.CurrentCultureIgnoreCase)
            .Select(app => new SystemRow(app.Family, app.Name, string.Empty, app.StartedBy, string.Empty, string.Empty, app.IsAllowed ? "Allowed" : "Off", app.IsAllowed) { Icon = _icons.Find(app.Name), Action = app.IsAllowed ? "Turn off" : "Turn on" }).ToArray();
        return (rows, $"{rows.Count(row => row.IsOn)} of {rows.Length} may work in the background");
    }

    private (IReadOnlyList<SystemRow>, string) ReadSpace()
    {
        DriveInfo[] drives = DriveInfo.GetDrives().Where(drive => drive.DriveType == DriveType.Fixed && drive.IsReady).ToArray();
        string free = string.Join(", ", drives.Select(drive => $"{drive.Name[..2]} {SizeText(drive.AvailableFreeSpace)} free of {SizeText(drive.TotalSize)}"));
        if (_folderSizes.Newest is not { } newest || (DateTimeOffset.Now - newest.At).Duration() > FolderIsNew)
        {
            _ = MeasureFoldersAsync();
        }

        FolderSnapshot? before = _folderSizes.Before;
        _spaceNote = (_folderSizes.IsMeasuring ? "Measuring now. This can take a few minutes. " : _folderSizes.Newest is { } last ? $"Measured {last.At.LocalDateTime:ddd d MMM HH:mm}. " : string.Empty)
            + (before is not null ? $"\"Grew\" is since {before.At.LocalDateTime:ddd d MMM}. " : "\"Grew\" comes after the next measurement: PowerTray makes one per week, while the charger is in. ")
            + "Each line is without the folders that have their own line. Folders this user may not open are left out.";
        if (_folderSizes.Newest is not { } now)
        {
            return ([], free);
        }

        SystemRow[] rows = FolderSizes.Describe(now.Sizes, before?.Sizes).Select(folder => new SystemRow(folder.Path, folder.Path, string.Empty, string.Empty, SizeText(folder.Size),
            folder.Grew is { } grew && Math.Abs(grew) >= 1 << 20 ? $"{(grew > 0 ? "+" : "-")}{SizeText(Math.Abs(grew))}" : string.Empty, drives.FirstOrDefault(drive => folder.Path.StartsWith(drive.Name, StringComparison.OrdinalIgnoreCase)) is { } drive ? $"{100d * folder.Size / drive.TotalSize:N0}%" : string.Empty, false)
        {
            Action = "Open",
            Amounts = new Dictionary<SystemColumn, double> { [SystemColumn.Second] = folder.Size, [SystemColumn.Third] = folder.Grew ?? 0 }
        }).ToArray();
        return (rows, free);
    }

    private async Task MeasureFoldersAsync()
    {
        try
        {
            await _folderSizes.MeasureAsync(inBackground: false);
        }
        catch (Exception ex)
        {
            LogService.Error(ex, "Could not measure the folders.");
            return;
        }

        if (_systemView == SystemView.Space)
        {
            await RefreshSystemAsync();
        }
    }

    // Tells once when a drive gets full, and measures the folders once a week, so that it can say what grew.
    private async Task CheckSpaceAsync(DateTimeOffset now, bool pluggedIn)
    {
        if (!_settingsService.Current.EnableSpaceAlert || (now - _lastSpaceCheck).Duration() < TimeSpan.FromMinutes(30))
        {
            return;
        }

        bool isFirst = _lastSpaceCheck == default;
        _lastSpaceCheck = now;
        try
        {
            List<string> told = _settingsService.Current.FullDrives;
            (string Name, long Free, long Total)[] drives = await Task.Run(() => DriveInfo.GetDrives().Where(drive => drive.DriveType == DriveType.Fixed && drive.IsReady).Select(drive => (drive.Name, drive.AvailableFreeSpace, drive.TotalSize)).ToArray());
            string[] full = SystemAlertRules.FindFullDrives(drives, told);
            if (!full.ToHashSet().SetEquals(told))
            {
                _settingsService.Current.FullDrives = [.. full];
                _settingsService.Save(_settingsService.Current);
            }

            if (drives.FirstOrDefault(drive => full.Contains(drive.Name) && !told.Contains(drive.Name)) is { Name: not null } low)
            {
                FolderGrowth? grown = _folderSizes.Newest is { } newest && _folderSizes.Before is { } before
                    ? FolderSizes.Describe(newest.Sizes, before.Sizes).FirstOrDefault(folder => folder.Grew > 0 && folder.Path.StartsWith(low.Name, StringComparison.OrdinalIgnoreCase)) : null;
                ShowAlert(new Alert("Drive almost full", $"{low.Name[..2]} has {SizeText(low.Free)} free of {SizeText(low.Total)}. Windows and its updates need some space to work well.{(grown is null ? "" : $" Grew most: {grown.Path}, by {SizeText(grown.Grew ?? 0)}.")}",
                    TimeSpan.FromMinutes(1), IsListOn(SystemView.Space) ? [new("Show folders", "The System tab with the largest folders and what they grew", () => ShowSystemView(SystemView.Space), OpensDashboard: true)] : []));
            }

            // Not right after the start, when everything else works too.
            if (!isFirst && pluggedIn && IsOn(Feature.SpaceList) && (_folderSizes.Newest is not { } last || (now - last.At).Duration() > FolderInterval))
            {
                await _folderSizes.MeasureAsync(inBackground: true);
            }
        }
        catch (Exception ex)
        {
            LogService.Error(ex, "Could not check the space on the drives.");
        }
    }

    private void ShowSystemView(SystemView view)
    {
        ShowPage(DashboardPage.System);
        SystemViewIndex = (int)view;
    }

    private static string SizeText(long bytes) => bytes >= 1L << 30 ? $"{bytes / (double)(1L << 30):N1} GB" : $"{bytes / (double)(1L << 20):N0} MB";
}

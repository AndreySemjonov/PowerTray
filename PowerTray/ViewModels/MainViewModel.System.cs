using System.Collections.ObjectModel;
using System.Diagnostics;
using System.IO;
using System.Windows.Input;
using Microsoft.Win32;
using PowerTray.Controls;
using PowerTray.Models;
using PowerTray.Services;

namespace PowerTray.ViewModels;

// The System tab: what starts with Windows, services, connections, and what this PC is made of.
public sealed partial class MainViewModel
{
    private SystemView _systemView;
    private string _systemFilter = string.Empty;
    private SystemColumn? _systemSort;
    private bool _isSystemSortAscending;
    private bool _isReadingSystem;
    private IReadOnlyList<SystemRow> _systemRows = [];
    private RowItem<SystemRow>? _selectedSystemRow;
    private ICommand? _showSystemCommand;
    private ICommand? _sortSystemCommand;
    private ICommand? _openInWindowsCommand;

    public bool ShowSystemTab => _settingsService.Current.ShowSystemTab && Enum.GetValues<SystemView>().Any(view => IsOn((Feature)view)); // Without a list there is nothing on it.
    public bool IsSystemPageVisible => _page == DashboardPage.System;
    public ObservableCollection<RowItem<SystemRow>> SystemItems { get; } = [];
    public IReadOnlyDictionary<string, string> SystemHeaders { get; private set; } = Enum.GetNames<SystemColumn>().ToDictionary(name => name, _ => string.Empty);
    public IReadOnlyList<LiveFact> ComputerFacts { get; private set; } = [];
    public IReadOnlyList<LiveCard> ComputerCards { get; private set; } = [];
    // Startup apps mostly do not run.
    public bool HasSystemTrend => _systemView is SystemView.Services or SystemView.Connections;
    private string _startupNote = string.Empty;
    public string SystemNote => _systemView switch { SystemView.Startup => _startupNote, SystemView.Programs => _programsNote, SystemView.Wake => _wakeNote, SystemView.Changes => ChangesNote, SystemView.Space => _spaceNote, SystemView.Background => BackgroundNote, _ => string.Empty };
    public bool HasFourthColumn => _systemView is SystemView.Startup or SystemView.Programs;
    public string FourthColumnToolTip => _systemView == SystemView.Startup ? "What its CPU work costs on battery. 1000 mWh are 1 Wh." : "What all its starts together used of the whole CPU.";
    // Next to nothing: 1% of the CPU, or 50 KB/s.
    public double SystemTrendLeast => _systemView == SystemView.Services ? 1 : 0.05;
    public string SystemTrendText => _systemView == SystemView.Services ? "CPU" : "Network";
    public string SystemText { get; private set; } = string.Empty;
    public bool IsComputerView => _systemView == SystemView.Computer;
    public bool IsSystemListVisible => !IsComputerView;
    // Connections have nothing to switch.
    public bool HasSystemActions => _systemView is not (SystemView.Connections or SystemView.Computer or SystemView.Programs);
    public bool HasSwitch => HasSystemActions && _systemView != SystemView.Problems;
    public bool HasWindowsList => HasSystemActions && !IsChangesView;
    public bool CanSwitchSelected => SelectedSystemRow?.Row.Action.Length > 0;
    public string SwitchSelectedText => SelectedSystemRow?.Row is { Action.Length: > 0 } row ? row.Action : _systemView switch { SystemView.Services => "Stop", SystemView.Changes => "Put back", SystemView.Space => "Open", _ => "Turn off" };
    public string SwitchSelectedToolTip => _systemView switch
    {
        SystemView.Startup => "From the next sign-in on. Apps for everyone and from the Store can only be switched in Windows settings.",
        SystemView.Wake => "Whether it may wake this PC. For a device Windows asks for an administrator.",
        SystemView.Changes => "Ends the chosen change for good.",
        SystemView.Space => "Opens the folder.",
        SystemView.Background => "Whether it may work while its window is closed. It takes effect when the app starts again.",
        _ => "Windows asks for an administrator. Some services cannot be stopped or started."
    };
    public string OpenInWindowsText => IsTaskSelected ? "Task Scheduler" : _systemView switch { SystemView.Startup => "Windows settings", SystemView.Wake => "Device Manager", SystemView.Problems => "Reliability history", SystemView.Space or SystemView.Background => "Windows settings", _ => "Windows services" };
    private bool IsTaskSelected => _systemView is SystemView.Startup or SystemView.Wake && SelectedSystemRow?.Row.First.StartsWith(ScheduledTasks.Source) == true;

    public int SystemViewIndex
    {
        get => (int)_systemView;
        set
        {
            if (value < 0 || value == (int)_systemView)
            {
                return;
            }

            _systemView = (SystemView)value;
            _systemSort = null;
            _systemRows = [];
            SystemItems.Clear();
            SystemText = string.Empty;
            NotifySystemChanged();
            ConfigureTimer();
            _ = RefreshSystemAsync();
        }
    }

    public string SystemFilter
    {
        get => _systemFilter;
        set
        {
            if (SetProperty(ref _systemFilter, value))
            {
                ArrangeSystemRows();
            }
        }
    }

    public RowItem<SystemRow>? SelectedSystemRow
    {
        get => _selectedSystemRow;
        set
        {
            if (SetProperty(ref _selectedSystemRow, value))
            {
                NotifySystemSelectionChanged();
            }
        }
    }

    public ICommand ShowSystemCommand => _showSystemCommand ??= new RelayCommand(() => ShowPage(DashboardPage.System));

    // The same column again turns the order around; the third time it is the first order again.
    public ICommand SortSystemCommand => _sortSystemCommand ??= new RelayCommand(parameter =>
    {
        if (!Enum.TryParse(parameter as string, out SystemColumn column))
        {
            return;
        }

        // Columns with numbers: the highest first.
        bool isNumber = column is SystemColumn.Third or SystemColumn.Fourth || (column == SystemColumn.Second && _systemView is SystemView.Startup or SystemView.Programs or SystemView.Problems or SystemView.Space) || (column == SystemColumn.Status && _systemView is SystemView.Programs or SystemView.Problems or SystemView.Space);
        bool startsAscending = !isNumber;
        if (_systemSort != column)
        {
            (_systemSort, _isSystemSortAscending) = (column, startsAscending);
        }
        else if (_isSystemSortAscending == startsAscending)
        {
            _isSystemSortAscending = !startsAscending;
        }
        else
        {
            _systemSort = null;
        }

        ArrangeSystemRows();
    });

    public ICommand OpenInWindowsCommand => _openInWindowsCommand ??= new RelayCommand(() =>
    {
        try
        {
            (string file, string arguments) = IsTaskSelected ? ("taskschd.msc", "") : _systemView switch
            {
                SystemView.Startup => ("ms-settings:startupapps", ""),
                SystemView.Wake => ("devmgmt.msc", ""),
                SystemView.Problems => ("perfmon.exe", "/rel"),
                SystemView.Space => ("ms-settings:storagesense", ""),
                SystemView.Background => ("ms-settings:appsfeatures", ""),
                _ => ("services.msc", "")
            };
            Process.Start(new ProcessStartInfo(file, arguments) { UseShellExecute = true })?.Dispose();
        }
        catch (Exception ex) // Also when the administrator question is answered with No.
        {
            StatusMessage = ex.Message;
        }
    });

    // The file behind a line, or null when Windows does not tell or it is gone.
    public static string? FindFile(SystemRow row)
    {
        string? path = row.FilePath.Length > 0 ? row.FilePath : row.ProcessId > 0 ? ProcessReader.ReadImagePath(row.ProcessId) : null;
        return File.Exists(path) ? path : null;
    }

    public bool CanShowProcess(int processId) => ShowTopDrain && _processStatsService.FindName(processId) is not null;

    // On the Live tab: the app with only this process below it.
    public void ShowProcess(int processId)
    {
        ShowPage(DashboardPage.Live);
        ProcessFilter = processId.ToString();
        SelectedProcess = Processes.FirstOrDefault(item => item.Row.ProcessId == processId) ?? Processes.FirstOrDefault(item => !item.Row.IsGroup);
    }

    // Switches a startup app or what may wake the PC, starts or stops a service, or ends what PowerTray does. The window asks first where that can hurt.
    public async Task SwitchSystemRowAsync(SystemRow row)
    {
        if (row.Action.Length == 0)
        {
            return;
        }

        if (_systemView == SystemView.Space)
        {
            Process.Start(new ProcessStartInfo("explorer.exe", $"\"{row.Name}\"") { UseShellExecute = true })?.Dispose();
            return;
        }

        if (_systemView == SystemView.Wake)
        {
            await SwitchWakeAsync(row);
        }
        else if (_systemView == SystemView.Background)
        {
            BackgroundApps.Switch(row.Key, !row.IsOn);
            LogService.Info($"Background permission of {row.Name} turned {(row.IsOn ? "off" : "on")}.");
        }
        else if (_systemView == SystemView.Changes)
        {
            await PutBackAsync(row);
        }
        else if (_systemView == SystemView.Startup)
        {
            if (StartupApps.ReadAll().FirstOrDefault(app => app.CanSwitch && app.IsOn == row.IsOn && KeyOf(app) == row.Key) is { } app)
            {
                StartupApps.Switch(Registry.CurrentUser, app, !app.IsOn);
                LogService.Info($"Startup app {app.Name} turned {(app.IsOn ? "off" : "on")}.");
            }
        }
        // It may have changed since the list was read.
        else if (WindowsServices.ReadAll().FirstOrDefault(service => service.Id == row.Key) is { } service && (row.IsOn ? service.CanStop : service.CanStart)
            && await WindowsServices.SwitchAsync(service, start: !row.IsOn) is { } problem)
        {
            Notify($"{service.Name}: {problem}");
        }

        await RefreshSystemAsync();
    }

    private async Task RefreshSystemAsync()
    {
        if (!IsSystemPageVisible || !IsDashboardVisible || _isReadingSystem)
        {
            return;
        }

        _isReadingSystem = true;
        SystemView view = _systemView;
        try
        {
            if (view == SystemView.Computer)
            {
                SystemMemoryInfo memory = Memory;
                BatteryHealthInfo battery = Battery.BatteryHealth;
                SensorSample[] samples = _samples.ToArray();
                await CheckBluetoothAsync(DateTimeOffset.Now);
                IReadOnlyList<BluetoothBattery> devices = _bluetoothBatteries;
                (ComputerFacts, ComputerCards) = await Task.Run<(IReadOnlyList<LiveFact>, IReadOnlyList<LiveCard>)>(() =>
                    ([.. CameraFacts(), .. BluetoothFacts(devices), .. ComputerInfo.Read(memory)], [.. ReadComputerCards(battery, samples), .. DriveCards(), .. BluetoothCards(devices)]));
                OnPropertyChanged(nameof(ComputerFacts));
                OnPropertyChanged(nameof(ComputerCards));
            }
            else
            {
                IReadOnlyList<ProcessUsageInfo> usage = _processStatsService.Usage;
                Func<IEnumerable<int>, IReadOnlyList<float>> trendOf = _processStatsService.GetTrends(TrendControl.Readings, view == SystemView.Connections ? ProcessReading.Network : ProcessReading.Cpu);
                (IReadOnlyList<SystemRow> rows, string text) = view == SystemView.Programs ? await ReadProgramStartsAsync() : view == SystemView.Wake ? await ReadWakeAsync() : view == SystemView.Changes ? ReadChanges() : await Task.Run(() => view switch
                {
                    SystemView.Startup => ReadStartup(),
                    SystemView.Services => ReadServices(usage, trendOf),
                    SystemView.Problems => ReadProblems(),
                    SystemView.Space => ReadSpace(),
                    SystemView.Background => ReadBackground(),
                    _ => ReadConnections(usage, trendOf)
                });
                if (view == _systemView)
                {
                    _systemRows = rows;
                    SystemText = text;
                    ArrangeSystemRows();
                    OnPropertyChanged(nameof(SystemText));
                }
            }
        }
        catch (Exception ex)
        {
            LogService.Error(ex, $"Could not read the {view} list.");
            SystemText = ex.Message;
            OnPropertyChanged(nameof(SystemText));
        }
        finally
        {
            _isReadingSystem = false;
        }

        if (view != _systemView)
        {
            await RefreshSystemAsync();
        }
    }

    private static IEnumerable<LiveCard> DriveCards() => DriveHealth.ReadAll()
        .Select(drive => new LiveCard("Device", drive.Name, $"{drive.LeftPercent}%", drive.Text, [], 0, 0, "%", "N0", IsOverLimit: drive.Problem.Length > 0) { Percent = drive.LeftPercent });

    // A drive letter gets the graph of the disk it is on. The letters of cloud storage are on none.
    private IReadOnlyList<LiveCard> ReadComputerCards(BatteryHealthInfo battery, SensorSample[] samples)
    {
        IReadOnlyList<DrivePart> disks = _diskAndNetwork.Drives;
        return ComputerInfo.ReadCards(battery,
            letter => disks.FirstOrDefault(disk => disk.Name.Contains(letter, StringComparison.OrdinalIgnoreCase)) is not { } disk ? []
                : Points(samples, disks.Count > 1 ? PartOf(DiskCard, disk.Name) : Readings[DiskCard].ValueOf),
            Points(samples, sample => sample.BatteryPowerWatts is { } watts ? Math.Abs(watts) : null))
            .Select(card => card with { Maximum = ScaleFor(card.Points.Select(point => point.Value), Readings[card.Kind == BatteryCard ? WattsCard : card.Kind].Scales), Period = AppUsageHistoryService.RecentPeriod }).ToArray();
    }

    private static string KeyOf(StartupApp app) => $"{app.IsForEveryone} {app.ApprovedKey} {app.ValueName}";

    private (IReadOnlyList<SystemRow>, string) ReadStartup()
    {
        IReadOnlyList<StartupApp> apps = StartupApps.ReadAll();
        StartupReport? report = StartupCosts.Read();
        IReadOnlyDictionary<StartupApp, StartupCost> costs = StartupCosts.Match(apps, report?.Programs ?? []);
        Func<double, double, double> watts = WattsOfApp();
        SystemRow[] rows = apps
            .OrderByDescending(app => app.IsOn).ThenByDescending(app => costs.GetValueOrDefault(app)?.CpuSeconds ?? 0).ThenBy(app => app.Name, StringComparer.CurrentCultureIgnoreCase)
            .Select(app =>
            {
                StartupCost? cost = costs.GetValueOrDefault(app);
                double cpu = cost?.CpuSeconds ?? 0, disk = cost?.DiskMegabytes ?? 0, milliWattHours = watts(cpu / Environment.ProcessorCount * 100, 0) / 3.6;
                return new SystemRow(KeyOf(app), app.Name, Path.GetFileName(app.Path), app.IsForEveryone ? $"{app.Source}, for everyone" : app.Source,
                    cpu >= 0.05 ? $"{cpu:N1} s" : string.Empty, disk >= 0.1 ? AppUsageHistoryService.FormatMegabytes(disk) : string.Empty, app.IsOn ? "On" : "Off", app.IsOn)
                {
                    Fourth = milliWattHours >= 0.5 ? $"{milliWattHours:N0} mWh" : string.Empty,
                    Amounts = new Dictionary<SystemColumn, double> { [SystemColumn.Second] = cpu, [SystemColumn.Third] = disk, [SystemColumn.Fourth] = milliWattHours },
                    Icon = app.Path.Length > 0 ? _icons.FindFile(app.Path) : null,
                    FilePath = app.Path,
                    Action = !app.CanSwitch ? string.Empty : app.IsOn ? "Turn off" : "Turn on"
                };
            }).ToArray();
        _startupNote = report is not null ? $"CPU, disk and battery: what each app and its helpers used in the first {StartupCosts.Watched.TotalMinutes:N0} minutes after you signed in on {report.SignedIn.LocalDateTime:ddd d MMM HH:mm}."
            : _settingsService.Current.StartWithWindows ? "What each app costs is measured in the first minutes after your next sign-in."
            : "To see what each app costs at the start, let PowerTray start with Windows (Settings > General).";
        return (rows, $"{rows.Count(row => row.IsOn)} of {rows.Length} start when you sign in");
    }

    private static (IReadOnlyList<SystemRow>, string) ReadServices(IReadOnlyList<ProcessUsageInfo> usage, Func<IEnumerable<int>, IReadOnlyList<float>> trendOf)
    {
        IReadOnlyDictionary<int, ProcessUsageInfo> processes = ByProcessId(usage);
        SystemRow[] rows = WindowsServices.ReadAll()
            .OrderByDescending(service => service.IsRunning).ThenBy(service => service.Name, StringComparer.CurrentCultureIgnoreCase)
            .Select(service => new SystemRow(service.Id, service.Name, service.Id == service.Name ? string.Empty : service.Id, service.Start, service.ProcessId > 0 ? service.ProcessId.ToString() : string.Empty,
                processes.TryGetValue(service.ProcessId, out ProcessUsageInfo? process) ? CpuText(process.CpuPercent) : string.Empty, service.StateText, service.IsRunning)
            {
                ProcessId = service.ProcessId,
                Trend = service.ProcessId > 0 ? trendOf([service.ProcessId]) : [],
                Action = service.CanStop ? "Stop" : service.CanStart ? "Start" : string.Empty
            }).ToArray();
        return (rows, $"{rows.Count(row => row.IsOn)} of {rows.Length} are running");
    }

    private (IReadOnlyList<SystemRow>, string) ReadConnections(IReadOnlyList<ProcessUsageInfo> usage, Func<IEnumerable<int>, IReadOnlyList<float>> trendOf)
    {
        IReadOnlyDictionary<int, ProcessUsageInfo> processes = ByProcessId(usage);
        (TcpConnection Connection, SystemRow Row)[] rows = TcpConnections.ReadAll()
            .Select(connection =>
            {
                string name = processes.TryGetValue(connection.ProcessId, out ProcessUsageInfo? process) ? process.Name : connection.ProcessId == 4 ? "System" : "Unknown";
                string place = connection.IsWaiting ? System.Net.IPAddress.IsLoopback(connection.Local.Address) ? "Only this PC" : "Any" : TcpConnections.PlaceOf(connection.Remote.Address);
                return (connection, new SystemRow($"{connection.ProcessId} {connection.Local} {connection.Remote}", name, $"PID {connection.ProcessId}", connection.IsWaiting ? string.Empty : connection.Remote.ToString(), place,
                    connection.Local.Port.ToString(), connection.StateText, connection.IsConnected) { Icon = _icons.Find(name), ProcessId = connection.ProcessId, Trend = connection.IsWaiting ? [] : trendOf([connection.ProcessId]) });
            })
            // Two sockets can wait at the same address.
            .DistinctBy(item => item.Item2.Key)
            .OrderBy(item => item.connection.IsWaiting).ThenBy(item => item.Item2.Second == "This PC").ThenBy(item => item.Item2.Name, StringComparer.CurrentCultureIgnoreCase).ThenBy(item => item.Item2.First, StringComparer.Ordinal)
            .ToArray();
        return (rows.Select(item => item.Row).ToArray(), $"{rows.Count(item => item.Row.Second == "Internet")} to the internet, {rows.Count(item => item.Connection.IsWaiting)} waiting for others");
    }

    // What ended since the last reading has no start time, and its number can belong to another one by now.
    private static IReadOnlyDictionary<int, ProcessUsageInfo> ByProcessId(IReadOnlyList<ProcessUsageInfo> usage) =>
        usage.Where(process => process.Started != default).ToDictionary(process => process.ProcessId);

    private static string CpuText(double percent) => percent >= 0.05 ? $"{percent:N1}%" : "0%";

    private void ArrangeSystemRows()
    {
        SyncItems(SystemItems, SystemRows.Arrange(_systemRows, SystemFilter, _systemSort, _isSystemSortAscending), row => row.Key);
        NotifySystemChanged();
    }

    private void NotifySystemChanged()
    {
        string[] names = _systemView switch
        {
            SystemView.Startup => ["Name", "From", "CPU", "Disk", "Battery", "Status"],
            SystemView.Services => ["Name", "Starts", "PID", "CPU now", "", "Status"],
            SystemView.Programs => ["Program", "Started by", "Starts", "Lasts", "CPU", "How often"],
            SystemView.Wake => ["Name", "What it is", "Next time", "", "", "Status"],
            SystemView.Changes => ["App", "How long", "", "", "", "Status"],
            SystemView.Problems => ["What", "Problem", "Times", "", "", "Last time"],
            SystemView.Space => ["Folder", "", "Size", "Grew", "", "Of the drive"],
            SystemView.Background => ["App", "Started by", "", "", "", "Status"],
            _ => ["App", "Other side", "Where", "Port here", "", "Status"]
        };
        SystemHeaders = Enum.GetValues<SystemColumn>().ToDictionary(column => column.ToString(), column => names[(int)column] + (column != _systemSort ? "" : _isSystemSortAscending ? " ↑" : " ↓"));
        foreach (string property in new[] { nameof(SystemHeaders), nameof(SystemViewIndex), nameof(SystemText), nameof(IsComputerView), nameof(IsSystemListVisible), nameof(HasSystemActions), nameof(HasSwitch), nameof(HasWindowsList), nameof(IsChangesView), nameof(HasSystemTrend), nameof(HasFourthColumn), nameof(FourthColumnToolTip), nameof(SystemNote), nameof(SystemTrendLeast), nameof(SystemTrendText) })
        {
            OnPropertyChanged(property);
        }

        NotifySystemSelectionChanged();
    }

    private void NotifySystemSelectionChanged()
    {
        foreach (string property in new[] { nameof(OpenInWindowsText), nameof(CanSwitchSelected), nameof(SwitchSelectedText), nameof(SwitchSelectedToolTip) })
        {
            OnPropertyChanged(property);
        }
    }
}

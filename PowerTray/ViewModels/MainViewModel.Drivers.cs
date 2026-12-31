using PowerTray.Models;
using PowerTray.Services;

namespace PowerTray.ViewModels;

// Which drivers are behind "Hardware interrupts". The helper service listens for them, only when somebody looks or when they take much of the CPU.
public sealed partial class MainViewModel
{
    private const double ManyInterrupts = 3;
    private const int ShownDrivers = 6;
    private static readonly TimeSpan DriversInterval = TimeSpan.FromMinutes(1);
    private readonly WindowsBatteryUsagePipeClient _driversClient = new();
    private (DateTimeOffset At, IReadOnlyList<(string Name, DriverUse Use)> List)? _drivers;
    private DateTimeOffset _lastDriversQuestion;
    private bool _isAskingDrivers;
    private bool _areDriversUnknown;

    private string DriversText => _drivers is { } drivers
        ? drivers.List.Count == 0 ? "No driver did anything worth telling." : $"At {drivers.At:HH:mm:ss}: {string.Join(", ", drivers.List.Take(ShownDrivers).Select(driver => $"{driver.Name} {FormatDriver(driver.Use)}"))}."
        : _areDriversUnknown ? "Drivers answering the network, disk, screen or USB. The helper service that setup installs can tell which one; it is missing or too old."
        : "Drivers answering the network, disk, screen or USB. Asking Windows which one...";

    // For the line in the process list.
    private string BusiestDriver => _drivers?.List is [var first, ..] ? System.IO.Path.GetFileName(first.Use.File) : string.Empty;

    private static string FormatDriver(DriverUse driver) => driver.Percent >= 0.05 ? $"{driver.Percent:N1}%" : "under 0.1%";

    private async Task AskDriversAsync(DateTimeOffset now)
    {
        bool isChosen = (IsLivePageVisible && SelectedProcess?.Row.IsHardware == true) || (IsUsageDetailsVisible && _selectedUsageApp == ProcessUsageInfo.InterruptsName);
        bool areMany = IsLivePageVisible && ShowTopDrain && _processStatsService.Usage.FirstOrDefault(process => process.Name == ProcessUsageInfo.InterruptsName)?.CpuPercent >= ManyInterrupts;
        if (!IsDashboardVisible || _isAskingDrivers || !(isChosen || areMany) || (now - _lastDriversQuestion).Duration() < DriversInterval)
        {
            return;
        }

        (_isAskingDrivers, _lastDriversQuestion) = (true, now);
        try
        {
            CommandResult? result = await _driversClient.TryGetDriverUseAsync();
            _areDriversUnknown = result is not { Success: true };
            // Old numbers would look like new ones.
            _drivers = _areDriversUnknown ? null : (DateTimeOffset.Now, await Task.Run(() => DriverMeter.Parse(result!.StandardOutput).Select(driver => (DriverMeter.Describe(driver.File), driver)).ToArray()));
            RefreshProcesses();
            if (_selectedUsageApp == ProcessUsageInfo.InterruptsName)
            {
                RefreshAppProcesses(ProcessUsageInfo.InterruptsName);
            }
        }
        catch (Exception ex)
        {
            LogService.Error(ex, "Could not ask which drivers are busy.");
        }
        finally
        {
            _isAskingDrivers = false;
        }
    }

    private IEnumerable<LiveFact> DescribeDrivers() => _drivers?.List is { Count: > 0 } drivers
        ? drivers.Take(ShownDrivers).Select(driver => new LiveFact(FormatDriver(driver.Use), driver.Name))
        : [new LiveFact("State", DriversText)];
}

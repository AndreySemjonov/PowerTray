using System.Windows.Input;
using PowerTray.Models;
using PowerTray.Services;

namespace PowerTray.ViewModels;

// One of the busiest apps in the small window.
public sealed record SmallApp(string Name, string Text);

// The small window that stays on top: watts, temperature, CPU and the apps that use the most.
public sealed partial class MainViewModel
{
    private const int SmallApps = 3;
    private bool _isSmallWindowOpen;
    private ICommand? _toggleSmallWindowCommand;

    public event EventHandler? SmallWindowRequested;

    public ICommand ToggleSmallWindowCommand => _toggleSmallWindowCommand ??= new RelayCommand(() => SmallWindowRequested?.Invoke(this, EventArgs.Empty));
    public bool ShowSmallWindowButton => _settingsService.Current.ShowSmallWindowButton;
    public WindowPlace? SmallWindowPlace => _settingsService.Current.SmallWindowPlace;
    public bool WasSmallWindowOpen => _settingsService.Current.IsSmallWindowOpen;

    public bool IsSmallWindowOpen
    {
        get => _isSmallWindowOpen;
        set
        {
            if (SetProperty(ref _isSmallWindowOpen, value))
            {
                KeepsReadingChanged();
                RefreshSmallWindow();
                _ = RefreshAsync();
            }
        }
    }

    // On battery what the PC uses, on the charger what the CPU uses.
    public string SmallWattsText => (Battery.IsPluggedIn ? CpuPackagePowerWatts : -BatteryPowerWatts) is { } watts and >= 0 ? $"{watts:N1} W" : "--";
    public string SmallWattsName => Battery.IsPluggedIn ? "CPU power" : "Battery";
    public string SmallTemperatureText => CpuTemperatureCelsius is { } degrees ? $"{degrees:N0} °C" : "--";
    public bool IsSmallTemperatureHot => CpuTemperatureCelsius >= SystemAlertRules.HotCelsius;
    public string SmallCpuText => $"{CpuUsagePercent:N0}%";
    public IReadOnlyList<SmallApp> SmallTopApps { get; private set; } = [];

    // Remembered open or closed, so it is there again after a restart.
    public void RememberSmallWindow(WindowPlace place, bool isOpen)
    {
        _settingsService.Current.SmallWindowPlace = place;
        _settingsService.Current.IsSmallWindowOpen = isOpen;
        _settingsService.Save(_settingsService.Current);
    }

    private void RefreshSmallWindow()
    {
        if (!IsSmallWindowOpen)
        {
            return;
        }

        SmallTopApps = ProcessRows.Build(_processStatsService.Usage, WattsOfApp(), new Dictionary<string, TimeSpan>(), ProcessColumn.Watts, false, string.Empty, new HashSet<string>(), CpuUsagePercent, GroupsScripts)
            .Take(SmallApps).Select(row => new SmallApp(row.Name, $"{row.CpuText}  {row.WattsText}")).ToArray();
        foreach (string property in new[] { nameof(SmallWattsText), nameof(SmallWattsName), nameof(SmallTemperatureText), nameof(IsSmallTemperatureHot), nameof(SmallCpuText), nameof(SmallTopApps) })
        {
            OnPropertyChanged(property);
        }
    }
}

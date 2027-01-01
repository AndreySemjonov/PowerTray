using System.IO;
using System.Windows.Input;
using PowerTray.Models;
using PowerTray.Services;

namespace PowerTray.ViewModels;

// "Find the best for this PC" on the Laptop page: PowerTray gives the CPU the same work with each value of "Speed or saving" and measures the watts.
public sealed partial class MainViewModel
{
    private readonly CpuWork _cpuWork = new();
    private CpuTest? _cpuTest;
    private ICommand? _startCpuTestCommand;

    public bool IsCpuTestRunning => _cpuTest is not null;

    public ICommand StartCpuTestCommand => _startCpuTestCommand ??= new RelayCommand(async () => await StartCpuTestAsync());

    private async Task StartCpuTestAsync()
    {
        string? reason = IsMeasuring ? "Wait until the other test is done."
            : _readPluggedIn() ? "Unplug the charger first: the CPU test measures the watts of the battery."
            : Battery.Percentage < LowestLessonBattery ? $"The CPU test needs at least {LowestLessonBattery}% battery."
            : ScreenBrightness.IsOff ? "The screen has to be on."
            : !_powerControls.Any(control => control.Control == PowerControl.CpuPreference && control.Setting.Own(false) is not null) ? "Windows has no such setting for this CPU."
            : null;
        if (reason is not null)
        {
            Notify(reason);
            return;
        }

        int[] values = PowerControlInfo.Of(PowerControl.CpuPreference).Values;
        _cpuTest = new CpuTest(values, DateTimeOffset.Now);
        _cpuWork.Start(); // Before the first value: the size of the jobs does not matter, only that it stays.
        Notify($"Testing the CPU for {CpuTest.LengthFor(values.Length).TotalMinutes:N0} minutes. Leave the PC alone, with the lid open and the charger out. \"Stop\" is above the app list on the Live tab.");
        OnMeasuringChanged();
        RefreshProcesses();
        await UpdatePowerSettingsAsync();
    }

    private async Task ObserveCpuTestAsync(bool pluggedIn, DateTimeOffset now)
    {
        if (_cpuTest is not { } test || !test.Observe(now, pluggedIn, Path.GetFileNameWithoutExtension(Environment.ProcessPath) ?? string.Empty, _processStatsService.UsageHistory.GetSlices, _cpuWork.MillisecondsSince))
        {
            return;
        }

        if (test.IsRunning)
        {
            await UpdatePowerSettingsAsync();
            return;
        }

        CpuTestResult? result = test.Judge();
        await EndCpuTestAsync(test.Problem);
        if (result is not null)
        {
            ShowCpuTestResult(result, now);
        }
    }

    // Message: null when the result has a window of its own.
    private async Task EndCpuTestAsync(string? message)
    {
        _cpuTest = null;
        _cpuWork.Dispose();
        if (message is not null)
        {
            Notify(message);
        }

        OnMeasuringChanged();
        RefreshProcesses();
        await UpdatePowerSettingsAsync();
    }

    private void ShowCpuTestResult(CpuTestResult result, DateTimeOffset now)
    {
        _settingsService.Current.CpuTestText = $"{now.LocalDateTime:d MMM}: {result.Text}";
        _settingsService.Save(_settingsService.Current);
        AlertButton[] buttons = result.Best is not { Value: { } value } best || WantedPower(PowerControl.CpuPreference, pluggedIn: false) == value ? []
            : [new($"Use \"{CpuTestResult.NameOf(best)}\"", "On battery. You can change it under Laptop in Settings.", () => _ = UseCpuPreferenceAsync(value)), new("Change nothing", "The result stays under Laptop in Settings", () => { })];
        ShowAlert(new Alert("The best CPU setting on battery", result.Text, TimeSpan.FromHours(1), buttons, result.Rows.OrderBy(row => row.Watts).Select(row => new AlertApp(CpuTestResult.NameOf(row), result.Detail(row))).ToArray()));
    }

    private Task UseCpuPreferenceAsync(int value)
    {
        _settingsService.Current.PowerChoices.RemoveAll(choice => choice is { Control: PowerControl.CpuPreference, PluggedIn: false });
        _settingsService.Current.PowerChoices.Add(new PowerChoice(PowerControl.CpuPreference, false, value));
        _settingsService.Save(_settingsService.Current);
        return UpdatePowerSettingsAsync();
    }
}

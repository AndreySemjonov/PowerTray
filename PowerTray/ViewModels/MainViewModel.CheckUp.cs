using System.Windows.Input;
using PowerTray.Models;
using PowerTray.Services;

namespace PowerTray.ViewModels;

// "Battery check-up" below "What to do": Windows examines the PC for a minute and says what wastes power.
public sealed partial class MainViewModel
{
    private readonly WindowsBatteryUsagePipeClient _checkUpClient = new();
    private ICommand? _checkUpCommand;

    public IReadOnlyList<EnergyAdvice> CheckUpResults { get; private set; } = [];
    public string CheckUpText { get; private set; } = "Windows watches this PC for a minute and says what wastes power: USB devices that never sleep, programs that keep it awake, settings. Leave the PC alone meanwhile.";
    public bool IsCheckingUp { get; private set; }
    public string CheckUpButtonText => IsCheckingUp ? "Checking..." : "Check now";

    public ICommand CheckUpCommand => _checkUpCommand ??= new RelayCommand(() => _ = CheckUpAsync());

    private async Task CheckUpAsync()
    {
        if (IsCheckingUp)
        {
            return;
        }

        IsCheckingUp = true;
        ShowCheckUp($"Windows is watching until about {DateTime.Now.AddSeconds(EnergyCheck.Seconds):HH:mm:ss}, then it needs some seconds more. Leave the PC alone until then.", []);
        try
        {
            CommandResult? result = await _checkUpClient.TryCheckEnergyAsync();
            if (result is null && IsAdministrator)
            {
                result = await Task.Run(() => EnergyCheck.Run());
            }

            IReadOnlyList<EnergyAdvice> found = result is { Success: true } ? EnergyCheck.Describe(EnergyCheck.Read(result.StandardOutput)) : [];
            IsCheckingUp = false;
            ShowCheckUp(result is null ? "The helper service that setup installs does this, and it does not answer."
                : !result.Success ? $"That did not work. Either the installed helper service is older than this PowerTray, or Windows said no: {result.Message}"
                : found.Count == 0 ? $"Checked at {DateTime.Now:HH:mm}: Windows found nothing that wastes power."
                : $"Checked at {DateTime.Now:HH:mm}. The red ones matter most.", found);
        }
        catch (Exception ex)
        {
            LogService.Error(ex, "Could not read the battery check-up.");
            IsCheckingUp = false;
            ShowCheckUp("Could not read what Windows found. The log says why.", []);
        }
    }

    private void ShowCheckUp(string text, IReadOnlyList<EnergyAdvice> results)
    {
        (CheckUpText, CheckUpResults) = (text, results);
        foreach (string property in new[] { nameof(CheckUpText), nameof(CheckUpResults), nameof(CheckUpButtonText) })
        {
            OnPropertyChanged(property);
        }
    }
}

using System.Windows.Input;
using PowerTray.Models;

namespace PowerTray.ViewModels;

// Which parts of the window the user wants to see: the View button, and the eye on each part.
public sealed partial class MainViewModel
{
    // So many cards fit side by side; with more they take two rows.
    private const int CardsInWideWindow = 7, CardsInNarrowWindow = 5;
    private ICommand? _changeViewCommand;

    public bool HasReadings => _settingsService.Current is { ShowBatteryWattsTile: true } or { ShowCpuGpuUsageTile: true } or { ShowTemperatureLane: true } or { ShowMemoryCard: true } or { ShowGpuLane: true } or { ShowNpuCard: true } or { ShowDiskCard: true } or { ShowNetworkCard: true } or { ShowInternetCard: true };
    public bool AreLiveCardsVisible => _settingsService.Current.ShowLiveCards && HasReadings;
    public bool IsLiveGraphVisible => _settingsService.Current.ShowLiveGraph && HasReadings;
    public bool IsDashboardGraphRowVisible => AreLiveCardsVisible || IsLiveGraphVisible;
    // Also when everything is turned off: an empty page would look broken.
    public bool ShowTopDrain => _settingsService.Current.ShowTopDrain || !IsDashboardGraphRowVisible;
    public bool IsLiveSplitterVisible => IsLiveGraphVisible && ShowTopDrain;
    public bool CanHideLivePart => new[] { AreLiveCardsVisible, IsLiveGraphVisible, ShowTopDrain }.Count(isShown => isShown) > 1;
    public bool IsLivePartHidden => !AreLiveCardsVisible || !IsLiveGraphVisible || !ShowTopDrain;
    public string ViewToolTip => IsLivePartHidden ? "Parts of the Live page are hidden. Click to bring them back." : "Choose what this window shows";
    public int CardColumns => LiveCards.Count <= (IsDashboardWide ? CardsInWideWindow : CardsInNarrowWindow) ? Math.Max(1, LiveCards.Count) : (LiveCards.Count + 1) / 2;

    // For the ticks in the menu: what the user chose, also when the button is not there right now.
    public bool WantsCpuBoost => _settingsService.Current.ShowCpuBoost;
    public bool WantsSaveBattery => _settingsService.Current.ShowSaveBattery;
    public bool WantsDellControls => _settingsService.Current.ShowDellControls;

    public ICommand ChangeViewCommand => _changeViewCommand ??= new RelayCommand(part => ChangeView(part as string));

    private void ChangeView(string? part)
    {
        AppSettings settings = _settingsService.Current;
        switch (part)
        {
            case "Cards" when CanHideLivePart || !AreLiveCardsVisible:
                settings.ShowLiveCards = !AreLiveCardsVisible;
                break;
            case "Graph" when CanHideLivePart || !IsLiveGraphVisible:
                settings.ShowLiveGraph = !IsLiveGraphVisible;
                break;
            case "List" when CanHideLivePart || !ShowTopDrain:
                settings.ShowTopDrain = !ShowTopDrain;
                break;
            case "Everything":
                (settings.ShowLiveCards, settings.ShowLiveGraph, settings.ShowTopDrain) = (true, true, true);
                break;
            case "OnlyApps":
                (settings.ShowLiveCards, settings.ShowLiveGraph, settings.ShowTopDrain) = (false, false, true);
                break;
            case "OnlyGraphs":
                (settings.ShowLiveCards, settings.ShowLiveGraph, settings.ShowTopDrain) = (true, true, false);
                break;
            case "CardsAndApps":
                (settings.ShowLiveCards, settings.ShowLiveGraph, settings.ShowTopDrain) = (true, false, true);
                break;
            case "CpuBoost":
                settings.ShowCpuBoost = !settings.ShowCpuBoost;
                break;
            case "SaveBattery":
                settings.ShowSaveBattery = !settings.ShowSaveBattery;
                break;
            case "Modes":
                settings.ShowModes = !settings.ShowModes;
                break;
            case "Dimmer":
                settings.EnableScreenDimmer = !settings.EnableScreenDimmer;
                _screenDimmerService.ApplySettings();
                NotifyScreenDimmerChanged();
                break;
            case "Dell":
                settings.ShowDellControls = !settings.ShowDellControls;
                break;
        }

        _settingsService.Save(settings);
        ApplyFeatures();
        _ = UpdatePowerSettingsAsync();
        NotifyLayoutChanged();
        RefreshProcesses(); // The list is not kept up while it is hidden.
    }

    private void NotifyLayoutChanged()
    {
        foreach (string property in new[]
        {
            nameof(HasReadings), nameof(AreLiveCardsVisible), nameof(IsLiveGraphVisible), nameof(IsDashboardGraphRowVisible), nameof(ShowTopDrain), nameof(IsLiveSplitterVisible), nameof(CanHideLivePart),
            nameof(IsLivePartHidden), nameof(ViewToolTip), nameof(CardColumns), nameof(WantsCpuBoost), nameof(WantsSaveBattery), nameof(WantsDellControls), nameof(IsCpuBoostVisible),
            nameof(IsSaveBatteryVisible), nameof(ShowModes), nameof(IsDellRowVisible)
        })
        {
            OnPropertyChanged(property);
        }
    }
}

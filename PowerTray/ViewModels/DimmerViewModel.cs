using System.Windows.Input;
using PowerTray.Services;

namespace PowerTray.ViewModels;

public sealed class DimmerViewModel : ObservableObject
{
    private readonly ScreenDimmerService _screenDimmerService;

    public DimmerViewModel(ScreenDimmerService screenDimmerService)
    {
        _screenDimmerService = screenDimmerService;
        _screenDimmerService.StateChanged += ScreenDimmerService_StateChanged;
        SetPresetCommand = new RelayCommand(SetPreset);
        ToggleCommand = new RelayCommand(_screenDimmerService.Toggle);
    }

    public bool IsFeatureEnabled => _screenDimmerService.IsFeatureEnabled;
    public bool IsDimming => _screenDimmerService.IsDimming;
    public string StatusText => _screenDimmerService.StatusText;
    public string DimLevelText => $"{DimLevel:N0}%";

    public double DimLevel
    {
        get => _screenDimmerService.DimLevel;
        set
        {
            _screenDimmerService.SetDimLevel(value);
            NotifyStateChanged();
        }
    }

    public bool ExtendBrightnessKeys
    {
        get => _screenDimmerService.ExtendBrightnessKeys;
        set
        {
            _screenDimmerService.SetExtendBrightnessKeys(value);
            NotifyStateChanged();
        }
    }

    public bool HasLevelPerPower
    {
        get => _screenDimmerService.HasLevelPerPower;
        set
        {
            _screenDimmerService.SetLevelPerPower(value, System.Windows.Forms.SystemInformation.PowerStatus.PowerLineStatus == System.Windows.Forms.PowerLineStatus.Online);
            NotifyStateChanged();
        }
    }

    public ICommand SetPresetCommand { get; }
    public ICommand ToggleCommand { get; }
    public string ToggleToolTip => IsDimming ? "Dimmer off. Right-click for presets." : "Dimmer back to its last level. Right-click for presets.";

    public void Detach() => _screenDimmerService.StateChanged -= ScreenDimmerService_StateChanged;

    private void SetPreset(object? parameter)
    {
        if (parameter is "Off" && IsDimming)
        {
            _screenDimmerService.Toggle(); // Remembers the level.
            return;
        }

        double level = parameter?.ToString() switch
        {
            "Off" => 0,
            "Low" => 20,
            "Night" => 45,
            "Dark" => 70,
            _ => DimLevel
        };

        DimLevel = level;
    }

    private void ScreenDimmerService_StateChanged(object? sender, EventArgs e) => NotifyStateChanged();

    private void NotifyStateChanged()
    {
        OnPropertyChanged(nameof(IsFeatureEnabled));
        OnPropertyChanged(nameof(IsDimming));
        OnPropertyChanged(nameof(ToggleToolTip));
        OnPropertyChanged(nameof(DimLevel));
        OnPropertyChanged(nameof(DimLevelText));
        OnPropertyChanged(nameof(ExtendBrightnessKeys));
        OnPropertyChanged(nameof(HasLevelPerPower));
        OnPropertyChanged(nameof(StatusText));
    }
}

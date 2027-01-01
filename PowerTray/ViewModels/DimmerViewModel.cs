using System.Windows.Input;
using PowerTray.Models;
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
    // Then the slider has a mark where the screen is at its lowest.
    public bool LowersScreen => _screenDimmerService.LowersScreen;
    public string LevelToolTip => LowersScreen ? $"{StatusText}{Environment.NewLine}Up to the mark it lowers the brightness of the screen, which saves battery. Behind the mark the picture itself gets darker." : StatusText;

    public double DimLevel
    {
        get => _screenDimmerService.DimLevel;
        set
        {
            _screenDimmerService.SetDimLevel(value);
            NotifyStateChanged();
        }
    }

    public bool IsWarm
    {
        get => _screenDimmerService.Colors == DimmerColors.Warm;
        set => _screenDimmerService.SetColors(value ? DimmerColors.Warm : DimmerColors.Normal);
    }

    public bool IsGrey
    {
        get => _screenDimmerService.Colors == DimmerColors.Grey;
        set => _screenDimmerService.SetColors(value ? DimmerColors.Grey : DimmerColors.Normal);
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
    public string ToggleToolTip => IsDimming ? $"{(LowersScreen ? "Back to your last brightness before the mark" : "Dimmer off")}. Right-click for presets." : $"{(LowersScreen ? "Dark, as the last time" : "Dimmer back to its last level")}. Right-click for presets.";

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
            "Off" when LowersScreen => DimLevel, // Before the mark there is nothing to turn off.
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
        OnPropertyChanged(nameof(LowersScreen));
        OnPropertyChanged(nameof(LevelToolTip));
        OnPropertyChanged(nameof(ExtendBrightnessKeys));
        OnPropertyChanged(nameof(HasLevelPerPower));
        OnPropertyChanged(nameof(StatusText));
        OnPropertyChanged(nameof(IsWarm));
        OnPropertyChanged(nameof(IsGrey));
    }
}

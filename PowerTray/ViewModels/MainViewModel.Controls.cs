using System.Windows.Input;
using PowerTray.Models;
using PowerTray.Services;

namespace PowerTray.ViewModels;

// The Controls panel: every switch of the laptop by name. It lies over the window and takes no place while it is closed.
public sealed partial class MainViewModel
{
    private bool _isControlsOpen;
    private bool _keepsControlsOpen;
    private ICommand? _chooseCpuSpeedCommand;
    private ICommand? _useWindowsCpuPreferenceCommand;
    private ICommand? _switchKeepAwakeCommand;

    public bool IsControlsOpen
    {
        get => _isControlsOpen;
        set
        {
            if (SetProperty(ref _isControlsOpen, value) && value)
            {
                NotifyControlsChanged();
                _ = RefreshDevicesAsync();
            }
        }
    }

    // The pin: a click elsewhere leaves it open, and it is there again when the window opens.
    public bool KeepsControlsOpen
    {
        get => _keepsControlsOpen;
        set => SetProperty(ref _keepsControlsOpen, value);
    }

    public string PowerControlsTitle => $"Power, {BoostTarget}";
    public bool IsCpuBoostOn => !IsCpuBoostOff;
    public bool CanSaveBattery => IsSaveBatteryVisible;
    public string SaveBatteryNote => CanSaveBattery ? string.Empty : "Only on battery";
    public string KeepAwakeNote => _awakeChoice is { Hours: 0 } ? "No time limit" : IsKeptAwake ? AwakeUntilText : string.Empty;
    public bool IsWindowsDark => !WindowsThemeService.IsLightMode();
    public string WifiProfilesText => AreWifiProfilesOn ? "On" : "Off";
    public bool HasDeviceControls => HasDeviceSwitches || ShowWifiProfilesButton;
    public IReadOnlyList<DeviceState> Devices { get; private set; } = [];

    // Windows counts from speed (0) to saving (100), the slider from saving to speed.
    public double CpuSlider
    {
        get => 100 - (ChosenPower(PowerControl.CpuPreference) ?? OwnPower(PowerControl.CpuPreference) ?? 50);
        set
        {
            if (value != CpuSlider)
            {
                _ = ChoosePowerAsync(PowerControl.CpuPreference, Battery.IsPluggedIn, 100 - (int)value);
            }
        }
    }

    public bool HasCpuSlider => IsOn(Feature.CpuControls) && OwnPower(PowerControl.CpuPreference) is not null;
    public bool HasCpuSpeed => IsOn(Feature.CpuControls) && OwnPower(PowerControl.CpuSpeed) is not null;
    public string CpuSliderText => NameOfPower(PowerControl.CpuPreference);
    public string CpuSliderNote => NoteOfPower(PowerControl.CpuPreference);
    public string CpuSliderBackText => ChosenPower(PowerControl.CpuPreference) is null ? string.Empty : "Undo";
    public string CpuSliderToolTip => $"{PowerControlInfo.Of(PowerControl.CpuPreference).ToolTip}{Environment.NewLine}Battery and charger each have their own choice. When PowerTray closes, it is as before.";
    public string CpuSpeedText => NameOfPower(PowerControl.CpuSpeed);
    public string CpuSpeedToolTip => PowerControlInfo.Of(PowerControl.CpuSpeed).ToolTip + (NoteOfPower(PowerControl.CpuSpeed) is { Length: > 0 } note ? Environment.NewLine + note : string.Empty);

    // What is not as usual, for the dot on the button while the panel is closed.
    public string ControlsToolTip => ControlsNotes() is { Count: > 0 } notes ? string.Join(Environment.NewLine, notes) : "CPU, devices, charging and more";
    public bool HasControlsNote => ControlsNotes().Count > 0;

    // With a speed in MHz, or null for the one of Windows.
    public ICommand ChooseCpuSpeedCommand => _chooseCpuSpeedCommand ??= new RelayCommand(async speed => await ChoosePowerAsync(PowerControl.CpuSpeed, Battery.IsPluggedIn, speed as int?));
    public ICommand UseWindowsCpuPreferenceCommand => _useWindowsCpuPreferenceCommand ??= new RelayCommand(async () => await ChoosePowerAsync(PowerControl.CpuPreference, Battery.IsPluggedIn, null));
    public ICommand SwitchKeepAwakeCommand => _switchKeepAwakeCommand ??= new RelayCommand(async () => await KeepAwakeAsync(IsKeptAwake ? null : new AwakeChoice(0)));

    public bool IsCpuSpeed(int? speed) => ChosenPower(PowerControl.CpuSpeed) == speed;

    public async Task RefreshDevicesAsync()
    {
        Devices = HasDeviceSwitches ? await ReadDevicesAsync() : [];
        OnPropertyChanged(nameof(Devices));
    }

    private List<string> ControlsNotes()
    {
        AppSettings settings = _settingsService.Current;
        var notes = new List<string>();
        void Add(bool isSo, string text) => notes.AddRange(isSo ? [text] : []);
        Add(IsSavingBattery, "Save battery is on");
        Add(IsCpuBoostVisible && IsCpuBoostOff, "CPU boost is off");
        Add(ChosenPower(PowerControl.CpuSpeed) > 0, $"The CPU runs at most at {CpuSpeedText}");
        Add(IsKeptAwake, $"The PC stays awake. {AwakeUntilText}");
        foreach (LaptopDevices device in Each(settings.DevicesOff | (settings.BeforeMode?.DevicesOff ?? LaptopDevices.None)))
        {
            Add(true, $"{NameOf(device)} is off");
        }

        return notes;
    }

    private int? ChosenPower(PowerControl control) => _settingsService.Current.PowerChoices.Find(choice => choice.Control == control && choice.PluggedIn == Battery.IsPluggedIn)?.Value;

    private int? OwnPower(PowerControl control) => _powerControls.FirstOrDefault(held => held.Control == control).Setting?.Own(Battery.IsPluggedIn);

    private string NameOfPower(PowerControl control) => (ChosenPower(control) ?? OwnPower(control)) is { } value ? PowerControlInfo.Of(control).NameOf(value) : string.Empty;

    private string NoteOfPower(PowerControl control) => ChosenPower(control) is null ? "As in Windows" : _powerChecks.TryGetValue(control, out string? check) ? $"{char.ToUpper(check[0])}{check[1..]}" : string.Empty;

    // Null: as it is in Windows.
    private Task ChoosePowerAsync(PowerControl control, bool pluggedIn, int? value)
    {
        List<PowerChoice> choices = _settingsService.Current.PowerChoices;
        choices.RemoveAll(choice => choice.Control == control && choice.PluggedIn == pluggedIn);
        if (value is { } chosen)
        {
            choices.Add(new PowerChoice(control, pluggedIn, chosen));
        }

        _settingsService.Save(_settingsService.Current);
        NotifyControlsChanged();
        return UpdatePowerSettingsAsync();
    }

    private void NotifyControlsChanged()
    {
        foreach (string property in new[]
        {
            nameof(PowerControlsTitle), nameof(IsCpuBoostOn), nameof(CanSaveBattery), nameof(SaveBatteryNote), nameof(KeepAwakeNote), nameof(IsWindowsDark), nameof(WifiProfilesText), nameof(HasDeviceControls),
            nameof(CpuSlider), nameof(HasCpuSlider), nameof(HasCpuSpeed), nameof(CpuSliderBackText), nameof(CpuSliderText), nameof(CpuSliderNote), nameof(CpuSpeedText), nameof(CpuSpeedToolTip),
            nameof(ControlsToolTip), nameof(HasControlsNote)
        })
        {
            OnPropertyChanged(property);
        }
    }
}

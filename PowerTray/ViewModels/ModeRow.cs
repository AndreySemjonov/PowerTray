using PowerTray.Models;
using PowerTray.Services;

namespace PowerTray.ViewModels;

public interface IHasKeys
{
    string Keys { get; set; }
}

// A keyboard shortcut in the Settings window.
public sealed class ShortcutRow(ShortcutAction action, string keys) : ObservableObject, IHasKeys
{
    private string _keys = keys;

    public ShortcutAction Action { get; } = action;
    public string Text => MainViewModel.TextOf(Action);

    public string Keys
    {
        get => _keys;
        set => SetProperty(ref _keys, value);
    }

    public override string ToString() => Text; // The search looks here.
}

// A mode in the Settings window.
public sealed class ModeRow : ObservableObject, IHasKeys
{
    private string _keys;

    public ModeRow(WorkMode mode, IReadOnlyList<Choice<string>> networks)
    {
        (Name, Plan, Dimmer, RefreshRate, SlowApps, Wifi, _keys, Colors, CpuBoost, LaptopDevices off) = mode;
        (WifiOff, BluetoothOff, TouchScreenOff, CameraOff) = (off.HasFlag(LaptopDevices.Wifi), off.HasFlag(LaptopDevices.Bluetooth), off.HasFlag(LaptopDevices.TouchScreen), off.HasFlag(LaptopDevices.Camera));
        Dimmers = Choices(new[] { 0, 10, 20, 30, 40, 50, 60, 70, 80, 90 }, mode.Dimmer ?? 0).Select(level => new Choice<int?>(level, $"Dimmer {level}%")).Prepend(new(null, "Dimmer: no change")).ToArray();
        RefreshRates = Choices(ScreenRefreshRate.LowerRates(), mode.RefreshRate).Where(rate => rate > 0).Select(rate => new Choice<int>(rate, $"{rate} Hz")).Prepend(new(0, "Hz: no change")).ToArray();
        Networks = networks;
    }

    public string Name { get; set; }
    public WindowsPowerMode? Plan { get; set; }
    public int? Dimmer { get; set; }
    public DimmerColors? Colors { get; set; }
    public bool? CpuBoost { get; set; }
    public bool WifiOff { get; set; }
    public bool BluetoothOff { get; set; }
    public bool TouchScreenOff { get; set; }
    public bool CameraOff { get; set; }
    public int RefreshRate { get; set; }
    public string SlowApps { get; set; }
    public string Wifi { get; set; }

    public string Keys
    {
        get => _keys;
        set => SetProperty(ref _keys, value);
    }

    public IReadOnlyList<Choice<WindowsPowerMode?>> Plans { get; } =
    [
        new(null, "Plan: no change"),
        .. Enum.GetValues<WindowsPowerMode>().Select(plan => new Choice<WindowsPowerMode?>(plan, WindowsPowerModeService.ToDisplayName(plan)))
    ];
    public IReadOnlyList<Choice<int?>> Dimmers { get; }
    public IReadOnlyList<Choice<bool?>> CpuBoosts { get; } = [new(null, "CPU boost: no change"), new(true, "CPU boost on"), new(false, "CPU boost off")];
    public IReadOnlyList<Choice<DimmerColors?>> ColorChoices { get; } =
        [new(null, "Colors: no change"), .. Enum.GetValues<DimmerColors>().Select(colors => new Choice<DimmerColors?>(colors, NameOf(colors)))];
    public IReadOnlyList<Choice<int>> RefreshRates { get; }
    public IReadOnlyList<Choice<string>> Networks { get; }

    public WorkMode ToMode() => new(Name.Trim(), Plan, Dimmer, RefreshRate, SlowApps.Trim(), Wifi, Keys, Colors, CpuBoost,
        (WifiOff ? LaptopDevices.Wifi : 0) | (BluetoothOff ? LaptopDevices.Bluetooth : 0) | (TouchScreenOff ? LaptopDevices.TouchScreen : 0) | (CameraOff ? LaptopDevices.Camera : 0));
    public override string ToString() => $"Modes {Name}"; // The search looks here.

    public static string NameOf(DimmerColors colors) => colors switch
    {
        DimmerColors.Warm => "Warm colors",
        DimmerColors.Grey => "Grey picture",
        _ => "Normal colors"
    };

    public static Choice<string> StartsOn(string wifi) => new(wifi, $"Starts on {wifi}");

    private static IEnumerable<int> Choices(IEnumerable<int> values, int now) => values.Append(now).Distinct().Order();

    public sealed record Choice<T>(T Value, string DisplayName)
    {
        public override string ToString() => DisplayName;
    }
}

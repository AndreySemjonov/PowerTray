using PowerTray.Models;

namespace PowerTray.ViewModels;

// A switch on the Features page of Settings.
public sealed class FeatureRow(FeatureInfo info, bool isOn) : ObservableObject
{
    private bool _isOn = isOn;

    public Feature Feature { get; } = info.Feature;
    public string Name { get; } = info.Name;
    public string Text { get; } = info.Text;

    public bool IsOn
    {
        get => _isOn;
        set => SetProperty(ref _isOn, value);
    }

    public override string ToString() => $"{Name} {Text}"; // The search looks here.
}

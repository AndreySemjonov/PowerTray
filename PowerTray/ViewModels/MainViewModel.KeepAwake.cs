using System.Windows.Input;
using System.Windows.Threading;
using PowerTray.Models;
using PowerTray.Services;

namespace PowerTray.ViewModels;

// Hours: 0 is until the user ends it.
public sealed record AwakeChoice(int Hours)
{
    public string Name => Hours switch { 0 => "Until I turn it off", 1 => "For 1 hour", _ => $"For {Hours} hours" };
}

// "Keep awake": the PC does not fall asleep by itself. The screen may turn off.
public sealed partial class MainViewModel
{
    private readonly KeepAwake _keptAwake = new("You chose Keep awake in PowerTray");
    private readonly DispatcherTimer _awakeTimer = new();
    private AwakeChoice? _awakeChoice;
    private DateTimeOffset _awakeUntil;
    private ICommand? _keepAwakeCommand;

    public static IReadOnlyList<AwakeChoice> AwakeChoices { get; } = [new(1), new(2), new(4), new(0)];

    public bool HasKeepAwake => IsOn(Feature.KeepAwake);
    public bool IsKeptAwake => _awakeChoice is not null;
    public bool IsAwakeChoice(AwakeChoice choice) => _awakeChoice == choice;
    private string AwakeUntilText => _awakeChoice is { Hours: > 0 } ? $"Until {_awakeUntil.LocalDateTime:t}" : "Until you turn it off";
    public string KeepAwakeToolTip => IsKeptAwake ? $"The PC stays awake. {AwakeUntilText}." : "Keep awake: the PC does not fall asleep by itself. The screen may still turn off, and closing the lid works as always.";

    // With a choice, or null to end it. The one that is on ends it too.
    public ICommand KeepAwakeCommand => _keepAwakeCommand ??= new RelayCommand(async choice => await KeepAwakeAsync(choice as AwakeChoice == _awakeChoice ? null : choice as AwakeChoice));

    private async Task KeepAwakeAsync(AwakeChoice? choice)
    {
        _awakeTimer.Stop();
        _awakeChoice = choice;
        _keptAwake.Set(choice is not null);
        if (choice is { Hours: > 0 })
        {
            _awakeUntil = DateTimeOffset.Now.AddHours(choice.Hours);
            _awakeTimer.Interval = TimeSpan.FromHours(choice.Hours);
            _awakeTimer.Tick -= AwakeTimer_Tick;
            _awakeTimer.Tick += AwakeTimer_Tick;
            _awakeTimer.Start();
        }

        StatusMessage = IsKeptAwake ? $"The PC stays awake. {AwakeUntilText}." : "The PC may fall asleep by itself again.";
        LogService.Info(StatusMessage);
        OnPropertyChanged(nameof(IsKeptAwake));
        OnPropertyChanged(nameof(KeepAwakeToolTip));
        await UpdatePowerSettingsAsync();
    }

    private async void AwakeTimer_Tick(object? sender, EventArgs e)
    {
        await KeepAwakeAsync(null);
        Notify("The time of \"Keep awake\" is over: the PC may fall asleep by itself again.");
    }
}

using PowerTray.Models;
using PowerTray.Services;

namespace PowerTray.ViewModels;

// After a choice on the Laptop page: does Windows really use it? Another program, a rule of a company or the PC itself can be stronger.
public sealed partial class MainViewModel
{
    private const int PowerCheckTries = 3;
    private const double HighestOverrun = 1.1; // The CPU has only some speeds to choose from.
    private readonly Dictionary<PowerControl, string> _powerChecks = [];
    private readonly HashSet<string> _toldPowerProblems = [];
    // Fields, so that the checks need no real power plan.
    private Func<PowerControl, IReadOnlyList<int>> _readPowerInEffect = control => PowerControlInfo.Of(control).Settings.Select(id => PowerControlInfo.Of(control).Setting(id).InEffect()).OfType<int>().ToArray();
    private Func<Task<double?>> _readTopGigahertz = CpuWork.ReadTopGigahertzAsync;
    private TimeSpan _powerCheckWait = TimeSpan.FromSeconds(2); // Windows needs a moment after a change.
    private string? _checkedPower, _checkedChoices;
    private int _powerCheck;

    // Only when something is new: a choice, the charger or the power plan.
    private async Task CheckPowerAsync()
    {
        int check = ++_powerCheck;
        await Task.Delay(_powerCheckWait);
        bool pluggedIn = _readPluggedIn();
        string choices = string.Join(", ", _settingsService.Current.PowerChoices), state = State();
        if (check != _powerCheck || IsMeasuring || state == _checkedPower)
        {
            return;
        }

        bool isNewChoice = _checkedChoices is not null && _checkedChoices != choices;
        (_checkedPower, _checkedChoices) = (state, choices);
        _powerChecks.Clear();
        var problems = new List<string>();
        string speed = string.Empty;
        PowerChoice[] chosen = _settingsService.Current.PowerChoices.Where(choice => choice.PluggedIn == pluggedIn).ToArray();
        foreach (PowerControl control in chosen.Select(choice => choice.Control))
        {
            PowerControlInfo info = PowerControlInfo.Of(control);
            int wanted = WantedPower(control, pluggedIn).GetValueOrDefault();
            string? instead = await FindOtherValueAsync(info, wanted);
            double? top = instead is null && control == PowerControl.CpuSpeed && wanted > 0 ? await _readTopGigahertz() : null;
            if (State() != state)
            {
                _checkedPower = _checkedPower == state ? null : _checkedPower; // Not done: the next check looks again.
                return;
            }

            bool isTooFast = top * 1000 > wanted * HighestOverrun;
            _powerChecks[control] = instead is not null ? $"Windows uses \"{instead}\"" : isTooFast ? $"but it runs at {top:0.0} GHz" : top is not null ? $"checked: {top:0.0} GHz at full work" : control == PowerControl.Sleep && IsKeptAwake ? "after Keep awake" : "checked";
            speed = top is null ? speed : $" At full work the CPU now runs at {top:0.0} GHz.";
            if (instead is not null || isTooFast)
            {
                problems.Add(instead is not null ? $"\"{info.Name}\" is \"{instead}\", not \"{info.NameOf(wanted)}\"." : $"The CPU still runs at {top:0.0} GHz, not at most {info.NameOf(wanted)}.");
            }
        }

        NotifyControlsChanged();
        string text = string.Join(" ", problems);
        if (problems.Count > 0 && _toldPowerProblems.Add(text))
        {
            Warn("Windows does not follow your choice", $"{text} It was changed in Windows, by another program or by a rule of your company, or this PC does not support it.");
        }
        else if (problems.Count == 0 && chosen.Length > 0 && isNewChoice && !IsControlsOpen) // The panel shows it beside the choice.
        {
            Notify($"Checked: Windows uses what you chose {PowerText(pluggedIn)}.{speed}");
        }

        string State() => $"{_readPluggedIn()} {CurrentWindowsPowerMode} {IsKeptAwake} {string.Join(", ", _settingsService.Current.PowerChoices)}";
    }

    // Null when Windows uses it. By name, because it has two numbers for "never".
    private async Task<string?> FindOtherValueAsync(PowerControlInfo info, int wanted)
    {
        string? other = null;
        for (int i = 0; i < PowerCheckTries; i++)
        {
            IReadOnlyList<int> used = await Task.Run(() => _readPowerInEffect(info.Control));
            other = used.Select(info.NameOf).FirstOrDefault(name => name != info.NameOf(wanted));
            if (other is null)
            {
                break;
            }

            await Task.Delay(_powerCheckWait);
        }

        return other;
    }
}

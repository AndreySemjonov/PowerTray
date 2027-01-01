using PowerTray.Models;
using PowerTray.Services;

namespace PowerTray.ViewModels;

// One line of the Laptop page in Settings: a choice for the battery and one for the charger.
public sealed class PowerRow
{
    private const int NoChange = -1;

    public PowerRow(PowerControlInfo info, AppSettings settings)
    {
        (Control, Name, ToolTip) = (info.Control, info.Name, info.ToolTip);
        (BatteryValues, Battery) = Read(info, settings, pluggedIn: false);
        (ChargerValues, Charger) = Read(info, settings, pluggedIn: true);
    }

    public PowerControl Control { get; }
    public string Name { get; }
    public string ToolTip { get; }
    public IReadOnlyList<ModeRow.Choice<int>> BatteryValues { get; }
    public IReadOnlyList<ModeRow.Choice<int>> ChargerValues { get; }
    public int Battery { get; set; }
    public int Charger { get; set; }
    public string BatteryName => $"{Name}, on battery";
    public string ChargerName => $"{Name}, with the charger";
    public bool IsThere => BatteryValues.Count > 0;
    public override string ToString() => $"{Name} {ToolTip}"; // The search looks here.

    public IEnumerable<PowerChoice> Choices() =>
        new PowerChoice[] { new(Control, false, Battery), new(Control, true, Charger) }.Where(choice => choice.Value > NoChange);

    private static (IReadOnlyList<ModeRow.Choice<int>>, int) Read(PowerControlInfo info, AppSettings settings, bool pluggedIn)
    {
        string id = info.Settings[0];
        int? own = settings.HeldPower.GetValueOrDefault(id)?.Find(held => held.PluggedIn == pluggedIn)?.Before ?? info.Setting(id).Read(pluggedIn, PowerPlanSetting.ActivePlan());
        int chosen = settings.PowerChoices.Find(choice => choice.Control == info.Control && choice.PluggedIn == pluggedIn)?.Value ?? NoChange;
        // A saved value that is no longer offered stays in the list.
        return own is null ? ([], chosen) : ([new(NoChange, $"Windows: {info.NameOf(own.Value).ToLowerInvariant()}"), .. info.Values.Concat(chosen == NoChange || info.Values.Contains(chosen) ? [] : [chosen]).Select(value => new ModeRow.Choice<int>(value, info.NameOf(value)))], chosen);
    }
}

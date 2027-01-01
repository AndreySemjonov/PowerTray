using PowerTray.Models;

namespace PowerTray.Services;

// Where Windows keeps it, and the values to choose from. Most are more than one setting: processors with fast and slow cores have one for each kind.
public sealed record PowerControlInfo(PowerControl Control, string Name, string ToolTip, string Group, string[] Settings, int[] Values, Func<int, string> NameOf)
{
    public const int Never = 0;
    private const string Sleep = "238c9fa8-0aad-41ed-83f4-97be242c8f20", Cpu = "54533251-82be-4824-96c1-47b60b740d00";

    public static IReadOnlyList<PowerControlInfo> All { get; } =
    [
        new(PowerControl.ScreenOff, "Turn the screen off after", "When nobody touches the PC. A film or a presentation keeps it on.", "7516b95f-f776-4464-8c53-06167f40cc99", ["3c0bc021-c8a8-4e07-a973-6b14cbcb2b7e"],
            [60, 120, 180, 300, 600, 900, 1800, 3600, 0], TimeText),
        new(PowerControl.Sleep, "Sleep after", "When nobody touches the PC and no program keeps it awake. Without it an open laptop runs until the battery is empty.", Sleep, ["29f6c1db-86da-48c5-9fdb-f2b67b1f44da"],
            [300, 600, 900, 1800, 3600, 7200, 0], TimeText),
        new(PowerControl.Hibernate, "Hibernate after", "So long it sleeps, then it turns itself off and keeps what was open. It then uses next to nothing, and takes longer to come back.", Sleep, ["9d7815a6-7ee4-497e-8888-515a05f02364"],
            [1800, 3600, 7200, 10800, 21600, 43200, 0], TimeText),
        new(PowerControl.Lid, "When you close the lid", "With \"Do nothing\" it keeps running: do not put it into a bag like that, it gets hot.", "4f971e89-eebd-4455-a8de-9e59040e7347", ["5ca83367-6e45-459f-a27b-476b1d01c936"],
            [0, 1, 2, 3], value => value switch { 0 => "Do nothing", 1 => "Sleep", 2 => "Hibernate", 3 => "Shut down", _ => $"{value}" }),
        new(PowerControl.SleepNetwork, "Internet during sleep", "Automatic: Windows decides. Offline can save battery at night. Mail and messages then arrive only after you wake the PC.", "fea3413e-7e05-4911-9a71-700331f1c294", ["f15576e8-98b7-4186-b944-eafa664402d9"],
            [0, 1, 2], value => value switch { 0 => "Offline", 1 => "Online", 2 => "Automatic", _ => $"{value}" }),
        new(PowerControl.CpuPreference, "Speed or saving", "How soon the CPU speeds up when there is work. It counts in all three power plans. Less speed means less heat and noise too.", Cpu, ["36687f9e-e3a5-4dbf-b1dc-15eb381c6863", "36687f9e-e3a5-4dbf-b1dc-15eb381c6864", "36687f9e-e3a5-4dbf-b1dc-15eb381c6865"],
            [0, 25, 50, 75, 100], value => value switch { 0 => "Most speed", 50 => "In between", 100 => "Most saving", < 50 => $"More speed ({value})", _ => $"More saving ({value})" }),
        new(PowerControl.CpuSpeed, "Highest speed", "The CPU never runs faster than this, also not for a moment. Everything gets slower, cooler and quieter.", Cpu, ["75b0ae3f-bce0-45a7-8c89-c9611c25e100", "75b0ae3f-bce0-45a7-8c89-c9611c25e101", "75b0ae3f-bce0-45a7-8c89-c9611c25e102"],
            [1000, 1500, 2000, 2500, 3000, 3500, 4000, 0], value => value == 0 ? "No limit" : $"{value / 1000d:0.#} GHz")
    ];

    public static PowerControlInfo Of(PowerControl control) => All.First(info => info.Control == control);

    public PowerPlanSetting Setting(string id) => new(Group, id);

    // Windows writes "never" as 0, and for hibernation also as the largest number it knows.
    private static string TimeText(int seconds) => seconds switch
    {
        <= 0 or int.MaxValue => "Never",
        < 60 => $"{seconds} seconds",
        60 => "1 minute",
        < 3600 => $"{seconds / 60d:0.#} minutes",
        3600 => "1 hour",
        _ => $"{seconds / 3600d:0.#} hours"
    };
}

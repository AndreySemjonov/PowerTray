using System.Diagnostics.Eventing.Reader;
using System.Globalization;
using System.Xml.Linq;
using PowerTray.Models;

namespace PowerTray.Services;

public sealed record SleepSession(TimeSpan Length, TimeSpan DeepSleep, string WokenBy)
{
    public DateTimeOffset Woke { get; init; }

    // Below 0 when it was charged. Null for classic sleep (S3) and hibernation: Windows records no battery level for those.
    public double? LostWattHours { get; init; }
    public double? LostPercent { get; init; }

    public double DeepShare => Length > TimeSpan.Zero ? Math.Min(1, DeepSleep / Length) : 0;
    public bool IsBad => LostPercent is { } lost && SleepDrainWatch.IsHighLoss(lost, Length);
    public string TimeText => $"{Woke - Length:ddd HH:mm} - {Woke:HH:mm}";
    public string LengthText => $"{AppUsageRow.FormatMinutes(Length)}{(WokenBy.Length > 0 ? $", woken by: {WokenBy}" : "")}";
    public string ValueText => LostPercent is not { } lost ? "Loss not recorded"
        : lost < 0 ? "Charged"
        : lost < 0.05 ? "No loss"
        : $"-{lost:N1}% ({LostWattHours:N1} Wh)";
    public string DetailText => string.Join("  |  ", new[]
    {
        $"{DeepShare * 100:N0}% deep sleep{(DeepShare < SleepReport.GoodDeepSleep ? ": something kept the PC busy" : "")}",
        LostPercent is > 0 and { } lost && Length >= TimeSpan.FromMinutes(30) ? $"{lost / Length.TotalHours:N1}% per hour" : ""
    }.Where(part => part.Length > 0));
}

// What Windows wrote in its System log about the last sleep: how deep it was and what ended it.
public static class SleepReport
{
    private const int StandbyEnded = 507;
    private const int WokeFromSleep = 1;
    public const double GoodDeepSleep = 0.8;
    public const int TipDays = 14;
    private const int TipNights = 3;
    public static readonly TimeSpan ShortestNight = TimeSpan.FromHours(3);

    // The same in every Windows language, unlike the text.
    private static readonly Dictionary<string, string> PlainReasons = new()
    {
        ["5"] = "Charger plugged in or out",
        ["28"] = "Charger plugged in or out",
        ["32"] = "Mouse",
        ["55"] = "Windows, to stop a high battery loss"
    };

    public static IReadOnlyList<SleepSession> Read(DateTimeOffset asleep, DateTimeOffset woke)
    {
        try
        {
            // The log can stamp the end of the sleep slightly after the first reading.
            string query = $"*[System[((Provider[@Name='Microsoft-Windows-Kernel-Power'] and EventID={StandbyEnded}) or (Provider[@Name='Microsoft-Windows-Power-Troubleshooter'] and EventID={WokeFromSleep}))" +
                $" and TimeCreated[@SystemTime>='{asleep.UtcDateTime:O}' and @SystemTime<='{woke.AddMinutes(1).UtcDateTime:O}']]]";
            using var reader = new EventLogReader(new EventLogQuery("System", PathType.LogName, query));
            var sessions = new List<SleepSession>();
            while (reader.ReadEvent() is { } record)
            {
                using (record)
                {
                    if (Parse(record.Id, XElement.Parse(record.ToXml()), record.FormatDescription()) is { } session)
                    {
                        sessions.Add(session);
                    }
                }
            }

            return sessions;
        }
        catch (Exception ex)
        {
            LogService.Error(ex, "Failed to read the sleep records of Windows.");
            return [];
        }
    }

    public static SleepSession? Parse(int eventId, XElement record, string? text)
    {
        Dictionary<string, string> data = record.Descendants()
            .Where(element => element.Name.LocalName == "Data" && element.Attribute("Name") is not null)
            .ToDictionary(element => element.Attribute("Name")!.Value, element => element.Value);
        if (eventId == StandbyEnded)
        {
            // The text ends with "Reason: Lid."; the data has only a number for it. Where Windows has no words for the number, the text repeats it.
            string reason = text?.Split(':')[^1].Trim().TrimEnd('.') ?? "";
            reason = PlainReasons.GetValueOrDefault(data.GetValueOrDefault("Reason") ?? "") ?? (reason.All(char.IsDigit) ? "" : reason);
            double? lost = Number("ScreenOffEnergyCapacityAtStart") - Number("BatteryRemainingCapacityOnExit");
            return Time("DurationInUs") is { } length
                ? new SleepSession(length, Time("DripsResidencyInUs") ?? TimeSpan.Zero, reason)
                {
                    Woke = record.Descendants().FirstOrDefault(element => element.Name.LocalName == "TimeCreated")?.Attribute("SystemTime") is { } stamp ? ParseTime(stamp.Value)?.ToLocalTime() ?? default : default,
                    LostWattHours = lost / 1000,
                    LostPercent = lost / Number("BatteryFullChargeCapacityOnExit") * 100
                }
                : null;
        }

        // Classic sleep (S3) and hibernation: nothing runs, so all of it counts as deep.
        return data.TryGetValue("SleepTime", out string? from) && data.TryGetValue("WakeTime", out string? to) &&
            ParseTime(from) is { } start && ParseTime(to) is { } end && end > start
            ? new SleepSession(end - start, end - start, data.GetValueOrDefault("WakeSourceText") ?? "") { Woke = end.ToLocalTime() }
            : null;

        static DateTimeOffset? ParseTime(string value) =>
            DateTimeOffset.TryParse(value, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out DateTimeOffset time) ? time : null;

        // A PC without a battery reports 0.
        double? Number(string name) => data.TryGetValue(name, out string? value) && uint.TryParse(value, out uint number) && number > 0 ? number : null;

        TimeSpan? Time(string name) => data.TryGetValue(name, out string? value) && ulong.TryParse(value, out ulong microseconds) && microseconds < long.MaxValue / 10
            ? TimeSpan.FromMicroseconds(microseconds)
            : null;
    }

    // Windows also logs many naps of a few seconds.
    public static IReadOnlyList<SleepSession> LongerThanAMoment(IEnumerable<SleepSession> sessions, DateTimeOffset from, DateTimeOffset to) =>
        sessions.Where(session => session.Length >= TimeSpan.FromMinutes(1) && session.Woke > from && session.Woke - session.Length < to).ToArray();

    // Later in the day nobody asks about the night any more.
    public static bool IsMorning(DateTimeOffset now) => now.LocalDateTime.TimeOfDay is var time && time >= TimeSpan.FromHours(4) && time < TimeSpan.FromHours(14);

    // The sleeps between the evening before that day and its early afternoon, oldest first. Empty when they were too short for a night.
    public static IReadOnlyList<SleepSession> NightBefore(DateTime day, IEnumerable<SleepSession> sessions)
    {
        SleepSession[] night = LongerThanAMoment(sessions, DateTimeOffset.MinValue, DateTimeOffset.MaxValue)
            .Where(session => session.Woke.LocalDateTime <= day.AddHours(14) && (session.Woke - session.Length).LocalDateTime >= day.AddHours(-6)).OrderBy(session => session.Woke).ToArray();
        return night.Sum(session => session.Length.TotalHours) >= ShortestNight.TotalHours ? night : [];
    }

    // topApp: what used the most in this time and how many watt-hours.
    public static string DescribeNight(IReadOnlyList<SleepSession> night, IReadOnlyList<SleepSession> nightBefore, (string Name, double WattHours)? topApp)
    {
        double? wattHours = Total(night, session => session.LostWattHours);
        string text = $"Asleep {AppUsageRow.FormatMinutes(TimeSpan.FromSeconds(night.Sum(session => session.Length.TotalSeconds)))}, {LostText(night)}{(wattHours >= 0.05 ? $" ({wattHours:N1} Wh)" : "")}.{Describe(night)}";
        // A tenth of the loss is not "because of" anybody.
        if (topApp is { } app && app.WattHours >= 0.1 && app.WattHours >= wattHours * 0.1)
        {
            text += $" Of the apps, {app.Name} used the most: about {app.WattHours:N1} Wh.";
        }

        return nightBefore.Count > 0 ? $"{text} The night before: {LostText(nightBefore)}." : text;

        static double? Total(IReadOnlyList<SleepSession> sessions, Func<SleepSession, double?> of) => sessions.Any(session => of(session) is null) ? null : sessions.Sum(session => of(session)!.Value);

        static string LostText(IReadOnlyList<SleepSession> sessions) => Total(sessions, session => session.LostPercent) switch
        {
            null => "the loss was not recorded",
            < -0.5 => "charged meanwhile",
            < 0.5 => "lost nothing",
            { } lost => $"lost {lost:N0}%"
        };
    }

    // What to do when the last nights all cost a lot. Empty when they did not.
    public static string Tip(IEnumerable<SleepSession> sessions)
    {
        // Windows often splits one night into several sleeps.
        var nights = sessions.Where(session => session.LostPercent is not null)
            .GroupBy(session => session.Woke.LocalDateTime.Date)
            .Select(night => (Day: night.Key, Lost: night.Sum(session => session.LostPercent!.Value), Hours: night.Sum(session => session.Length.TotalHours), Deep: night.Sum(session => session.DeepSleep.TotalHours)))
            .Where(night => night.Hours >= ShortestNight.TotalHours)
            .OrderByDescending(night => night.Day)
            .Take(TipNights)
            .ToArray();
        if (nights.Length < TipNights || nights.Any(night => !SleepDrainWatch.IsHighLoss(night.Lost, TimeSpan.FromHours(night.Hours))))
        {
            return string.Empty;
        }

        string text = $"The last {TipNights} nights on battery cost {nights.Average(night => night.Lost):N0}% each.";
        return nights.Sum(night => night.Deep) / nights.Sum(night => night.Hours) < GoodDeepSleep
            ? $"{text} Something keeps the PC busy in sleep: close apps before you close the lid, or use Hibernate."
            : $"{text} The sleep itself was deep, so let the PC hibernate sooner: Windows Settings > System > Power.";
    }

    // Empty when Windows recorded nothing useful.
    public static string Describe(IReadOnlyList<SleepSession> sessions)
    {
        double length = sessions.Sum(session => session.Length.TotalSeconds);
        if (length <= 0)
        {
            return string.Empty;
        }

        double deep = Math.Min(1, sessions.Sum(session => session.DeepSleep.TotalSeconds) / length);
        string text = deep < GoodDeepSleep ? $" Only {deep * 100:N0}% of it was deep sleep: something kept the PC busy." : $" {deep * 100:N0}% of it was deep sleep.";
        if (sessions.Count > 1)
        {
            string reasons = string.Join(", ", sessions.SkipLast(1).Select(session => session.WokenBy).Where(reason => reason.Length > 0).Distinct().Take(3));
            text += $" Interrupted {(sessions.Count == 2 ? "once" : $"{sessions.Count - 1} times")}{(reasons.Length > 0 ? $" ({reasons})" : "")}.";
        }

        return sessions[^1].WokenBy.Length > 0 ? $"{text} Woken by: {sessions[^1].WokenBy}." : text;
    }
}

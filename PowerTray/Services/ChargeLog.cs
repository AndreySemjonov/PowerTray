using PowerTray.Models;

namespace PowerTray.Services;

public readonly record struct ChargeReading(DateTimeOffset At, int Percent, bool IsPluggedIn, double? Watts);

// One charge of the battery. The watts are null when it charged while nobody read them, for example asleep.
public sealed record ChargeSession(DateTimeOffset From, DateTimeOffset To, int FromPercent, int ToPercent, double? AverageWatts, double? HighestWatts, bool IsBad)
{
    public string TimeText => $"{From.LocalDateTime:ddd HH:mm} - {To.LocalDateTime:HH:mm}";
    public string LengthText => $"{FromPercent}% to {ToPercent}% in {AppUsageRow.FormatMinutes(To - From)}";
    public string DetailText => string.Join("  |  ", new[]
    {
        AverageWatts is null ? "Watts not recorded" : $"up to {HighestWatts:N0} W",
        To - From >= TimeSpan.FromMinutes(10) ? $"{(ToPercent - FromPercent) / (To - From).TotalHours:N0}% per hour" : "",
        IsBad ? "slow: check the charger and the cable, or plug it straight into the laptop" : ""
    }.Where(part => part.Length > 0));
    public string ValueText => AverageWatts is { } watts ? $"{watts:N0} W on average" : "";
}

// Every charge, found in the readings of the battery.
public static class ChargeLog
{
    private const int LeastGained = 2; // The reading can wobble by 1%.
    // A battery held at its limit is topped up now and then; that is not one long charge.
    private static readonly TimeSpan LongestPause = TimeSpan.FromMinutes(5);

    public static IReadOnlyList<ChargeSession> Find(IEnumerable<ChargeReading> readings)
    {
        var sessions = new List<ChargeSession>();
        var charge = new List<ChargeReading>();
        ChargeReading? before = null;
        foreach (ChargeReading reading in readings)
        {
            bool gained = before is { } last && reading.Percent > last.Percent;
            if (reading.IsPluggedIn && (reading.Watts > DellChargeRules.ChargingWatts || gained))
            {
                // It charged in a gap that nobody saw: that belongs to it.
                if (charge.Count == 0 && gained)
                {
                    charge.Add(before!.Value with { Watts = null });
                }

                charge.Add(reading);
            }
            else if (!reading.IsPluggedIn || (charge.Count > 0 && reading.At - charge[^1].At > LongestPause))
            {
                Finish();
            }

            before = reading;
        }

        Finish();
        return sessions;

        void Finish()
        {
            if (charge.Count > 1 && charge[^1].Percent - charge[0].Percent >= LeastGained)
            {
                double[] watts = charge.Where(reading => reading.Watts > DellChargeRules.ChargingWatts).Select(reading => reading.Watts!.Value).ToArray();
                // Above that level slow is normal.
                double[] early = charge.Where(reading => reading.Percent < ChargerAlertRules.SlowChargeMaxPercent && reading.Watts > DellChargeRules.ChargingWatts).Select(reading => reading.Watts!.Value).ToArray();
                sessions.Add(new ChargeSession(charge[0].At, charge[^1].At, charge[0].Percent, charge[^1].Percent, watts.Length > 0 ? watts.Average() : null, watts.Length > 0 ? watts.Max() : null,
                    early.Length >= 5 && early.Average() < ChargerAlertRules.SlowChargeWatts));
            }

            charge.Clear();
        }
    }
}

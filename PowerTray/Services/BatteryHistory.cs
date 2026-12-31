using PowerTray.Models;

namespace PowerTray.Services;

public sealed record BatteryUse(TimeSpan OnBattery, TimeSpan Charging, TimeSpan Held, TimeSpan Asleep, double UsedPercent, double SleepPercent);

// What the battery did in a part of the history, going by its blocks of 15 minutes.
public static class BatteryHistory
{
    // The level at the end of every slot, null where nobody knows it.
    public static double?[] Levels(IReadOnlyList<BatteryUsageBucket> buckets, DateTimeOffset start, TimeSpan slot, int count)
    {
        var levels = new double?[count];
        foreach (BatteryUsageBucket bucket in buckets.Where(bucket => bucket.IsKnown))
        {
            int index = (int)Math.Floor((bucket.Start - start) / slot);
            if (index >= 0 && index < count)
            {
                levels[index] = bucket.BatteryPercent;
            }
        }

        return levels;
    }

    // Where the level goes from now on when the PC is used as on the days before: every block loses what it usually lost at that time of day. It ends at 0%. Empty when too little is known.
    public static double?[] Forecast(IReadOnlyList<BatteryUsageBucket> past, DateTimeOffset start, TimeSpan slot, int count, DateTimeOffset now, double level)
    {
        const int leastBlocks = 8, leastDays = 2;
        (TimeSpan Time, double Lost)[] losses = past.Zip(past.Skip(1))
            .Where(pair => pair is { First.IsKnown: true, Second: { IsKnown: true, IsPluggedIn: false } } && pair.First.BatteryPercent - pair.Second.BatteryPercent >= -1)
            .Select(pair => (pair.Second.Start.LocalDateTime.TimeOfDay, (double)(pair.First.BatteryPercent - pair.Second.BatteryPercent))).ToArray();
        int first = (int)Math.Floor((now - start) / slot);
        if (losses.Length < leastBlocks || first < 0 || first >= count || level <= 0)
        {
            return [];
        }

        double usual = Math.Max(0, losses.Average(loss => loss.Lost));
        ILookup<TimeSpan, double> byTime = losses.ToLookup(loss => loss.Time, loss => loss.Lost);
        var levels = new double?[count];
        levels[first] = level;
        for (int i = first + 1; i < count && level > 0; i++)
        {
            double[] then = byTime[(start + slot * i).LocalDateTime.TimeOfDay].ToArray();
            level = Math.Max(0, level - (then.Length >= leastDays ? Math.Max(0, then.Average()) : usual));
            levels[i] = level;
        }

        return levels;
    }

    // How long a full battery lasted in each week, sleep included, newest first. Weeks with little time on battery say nothing.
    public static IReadOnlyList<(DateOnly Monday, TimeSpan Lasts)> FullBatteryPerWeek(IEnumerable<BatteryDay> days, int weeks)
    {
        const double leastPercent = 30;
        return days.GroupBy(day => day.Date.AddDays(-(((int)day.Date.DayOfWeek + 6) % 7)))
            .Select(week => (week.Key, Percent: week.Sum(day => day.Percent), Minutes: week.Sum(day => day.Minutes)))
            .Where(week => week.Percent >= leastPercent && week.Minutes > 0)
            .OrderByDescending(week => week.Key).Take(weeks)
            .Select(week => (week.Key, TimeSpan.FromMinutes(week.Minutes / week.Percent * 100))).ToArray();
    }

    public static IReadOnlyList<GraphBand> Bands(IReadOnlyList<BatteryUsageBucket> buckets)
    {
        var bands = new List<GraphBand>();
        Add(bucket => bucket.Kind == BatteryUsageBucketKind.Sleep, GraphBandKind.Sleep, "asleep");
        Add(bucket => bucket.IsCharging, GraphBandKind.Charging, "charging");
        Add(bucket => bucket.Kind == BatteryUsageBucketKind.ChargeHold, GraphBandKind.Held, "plugged in, not charging");
        Add(bucket => bucket.IsPowerSave, GraphBandKind.Saver, "energy saver");
        foreach (WindowsPowerMode mode in buckets.Select(bucket => bucket.PowerMode).OfType<WindowsPowerMode>().Distinct().ToArray())
        {
            Add(bucket => bucket.PowerMode == mode, GraphBandKind.Plan, WindowsPowerModeService.ToDisplayName(mode));
        }

        return bands;

        void Add(Func<BatteryUsageBucket, bool> isIn, GraphBandKind kind, string text)
        {
            GraphBand? open = null;
            foreach (BatteryUsageBucket bucket in buckets)
            {
                bool counts = isIn(bucket);
                if (open is not null && (!counts || bucket.Start != open.To))
                {
                    bands.Add(open);
                    open = null;
                }

                open = !counts ? null : open is null ? new GraphBand(bucket.Start, bucket.End, kind, text) : open with { To = bucket.End };
            }

            if (open is not null)
            {
                bands.Add(open);
            }
        }
    }

    public static BatteryUse Sum(IReadOnlyList<BatteryUsageBucket> buckets, DateTimeOffset from, DateTimeOffset to)
    {
        double used = 0, slept = 0;
        BatteryUsageBucket? before = null;
        foreach (BatteryUsageBucket bucket in buckets.Where(bucket => bucket.IsKnown && bucket.Start < to))
        {
            // The reading can wobble by 1%; a bigger rise means it was charged.
            if (before is not null && bucket.Start >= from && !bucket.IsPluggedIn && before.BatteryPercent - bucket.BatteryPercent is >= -1 and var lost)
            {
                used += lost;
                slept += bucket.Kind == BatteryUsageBucketKind.Sleep ? lost : 0;
            }

            before = bucket;
        }

        return new BatteryUse(
            Time(bucket => bucket.HasData && !bucket.IsPluggedIn),
            Time(bucket => bucket.IsCharging),
            Time(bucket => bucket.Kind == BatteryUsageBucketKind.ChargeHold),
            Time(bucket => bucket.Kind == BatteryUsageBucketKind.Sleep),
            Math.Max(0, used),
            Math.Max(0, slept));

        TimeSpan Time(Func<BatteryUsageBucket, bool> counts) => TimeSpan.FromTicks(buckets.Where(counts)
            .Sum(bucket => Math.Max(0, (bucket.End < to ? bucket.End : to).UtcTicks - (bucket.Start > from ? bucket.Start : from).UtcTicks)));
    }
}

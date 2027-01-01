using PowerTray.Models;

namespace PowerTray.Services;

// What the user can change to save battery.
public sealed record PcState(WindowsPowerMode? Plan, int? Brightness, int Dimmer, bool IsSaving, IReadOnlySet<string> Slowed, bool IsBoostOff = false, int? ScreenSaving = null);

public sealed record ChangeResult(string Name, string Text, double Watts, bool IsScreenOnly, IReadOnlyList<string> Slowed);

// Tells what a change did to the battery watts: 3 minutes before it against 3 minutes after it. Changes close together count as one.
public sealed class ChangeWatch
{
    // Nobody leaves the PC alone for this, so its other work has to be steadier than in a test.
    private const double MaxOtherCpuChange = 2;
    private const int BrightnessNoise = 2;
    private static readonly TimeSpan LongestGap = TimeSpan.FromMinutes(2); // More is sleep or paused readings.
    // The readings before the first change are kept for 10 minutes only.
    private static readonly TimeSpan LongestChange = TimeSpan.FromMinutes(5);

    private PcState? _last;
    private DateTimeOffset _lastSeen;
    private (PcState Before, DateTimeOffset Seen, DateTimeOffset At)? _change;
    private string _text = string.Empty;

    public void Reset() => (_last, _change, _text) = (null, null, string.Empty);

    // The last change, or how long its answer takes.
    public string Describe(DateTimeOffset now) => _change is not { } change || _last is null || Name(change.Before, _last) is not { Length: > 0 } name ? _text
        : $"{name}: comparing, {AppUsageRow.FormatDuration(change.At + AppTest.SettleTime + AppTest.PartLength - now)} left";

    // Call it after every list of processes on battery. Returns a result once per change.
    public ChangeResult? Observe(DateTimeOffset now, PcState state, Func<DateTimeOffset, IReadOnlyList<UsageSlice>> getSlices)
    {
        if ((now - _lastSeen).Duration() > LongestGap)
        {
            Reset();
        }

        if (_last is not null && !IsSame(_last, state))
        {
            _change = _change is { } running ? running with { At = now } : (_last, _lastSeen, now);
        }

        (_last, _lastSeen) = (state, now);
        if (_change is not { } change || now < change.At + AppTest.SettleTime + AppTest.PartLength)
        {
            return null;
        }

        _change = null;
        string name = Name(change.Before, state);
        if (name.Length == 0 || change.At - change.Seen > LongestChange)
        {
            return null;
        }

        string[] slowed = state.Slowed.Except(change.Before.Slowed, StringComparer.OrdinalIgnoreCase).ToArray();
        // An app that was slowed may do less; everything else has to do the same as before.
        string app = slowed.Length == 1 ? slowed[0] : string.Empty;
        if (AppTest.Measure(app, getSlices, change.Seen - AppTest.PartLength) is not { } before || AppTest.Measure(app, getSlices, change.At + AppTest.SettleTime) is not { } after)
        {
            _text = $"{name}: no answer, too few battery readings";
            return null;
        }

        if (Math.Abs(after.OtherCpuPercent - before.OtherCpuPercent) >= MaxOtherCpuChange)
        {
            _text = $"{name}: no answer, the PC had {(after.OtherCpuPercent > before.OtherCpuPercent ? "more" : "less")} to do";
            return null;
        }

        (double saved, double error) = AppTest.Difference(before, after);
        double watts = Math.Abs(saved) <= error ? 0 : saved;
        _text = $"{name}: {(watts == 0 ? "no clear difference" : $"{Math.Abs(watts):N1} W {(watts > 0 ? "less" : "more")}")}";
        return new ChangeResult(name, $"{_text}. {before.Watts:N1} W before, {after.Watts:N1} W after (± {error:N1} W).", watts,
            state.Plan == change.Before.Plan && state.IsSaving == change.Before.IsSaving && state.IsBoostOff == change.Before.IsBoostOff && state.ScreenSaving == change.Before.ScreenSaving && slowed.Length == 0, slowed);
    }

    // An app that is no longer slowed mostly just ended, so that is no change.
    private static bool IsSame(PcState a, PcState b) => a.Plan == b.Plan && a.IsSaving == b.IsSaving && !IsOther(a.Brightness, b.Brightness) && a.Dimmer == b.Dimmer && a.IsBoostOff == b.IsBoostOff && a.ScreenSaving == b.ScreenSaving && b.Slowed.IsSubsetOf(a.Slowed);

    private static bool IsOther(int? before, int? after) => before is { } was && after is { } now && Math.Abs(now - was) > BrightnessNoise;

    // Empty when everything is as it was. "Save battery" changes the others itself.
    public static string Name(PcState before, PcState after)
    {
        if (before.IsSaving != after.IsSaving)
        {
            return $"Save battery {(after.IsSaving ? "on" : "off")}";
        }

        var parts = new List<string>();
        if (after.Plan is { } plan && plan != before.Plan)
        {
            parts.Add($"{WindowsPowerModeService.ToDisplayName(plan)} plan");
        }

        if (before.IsBoostOff != after.IsBoostOff)
        {
            parts.Add($"CPU boost {(after.IsBoostOff ? "off" : "on")}");
        }

        if (before.ScreenSaving != after.ScreenSaving)
        {
            parts.Add("Power saving of the screen changed");
        }

        if (IsOther(before.Brightness, after.Brightness))
        {
            parts.Add($"Screen {(after.Brightness < before.Brightness ? "darker" : "brighter")}");
        }

        if (before.Dimmer != after.Dimmer)
        {
            parts.Add($"Dimmer {(after.Dimmer > before.Dimmer ? "stronger" : "weaker")}");
        }

        string[] slowed = after.Slowed.Except(before.Slowed, StringComparer.OrdinalIgnoreCase).ToArray();
        if (slowed.Length > 0)
        {
            parts.Add($"{(slowed.Length == 1 ? slowed[0] : $"{slowed.Length} apps")} slowed");
        }

        return string.Join(" and ", parts);
    }
}

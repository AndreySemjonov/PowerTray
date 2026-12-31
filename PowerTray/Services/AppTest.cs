using PowerTray.Models;

namespace PowerTray.Services;

// Measures what one app really costs: the battery watts with it, then without it. The user closes the app in between.
public sealed class AppTest(string app, DateTimeOffset start)
{
    public static readonly TimeSpan PartLength = TimeSpan.FromMinutes(3);
    // After a click the PC needs a moment to calm down.
    public static readonly TimeSpan SettleTime = TimeSpan.FromSeconds(30);
    private static readonly TimeSpan LongestWait = TimeSpan.FromMinutes(10);
    private static readonly TimeSpan Block = TimeSpan.FromSeconds(20);
    private const double MinRecorded = 0.8;
    public const double MaxOtherCpuChange = 5;
    private const double MaxBrightnessChange = 2;
    private const double SmallestError = 0.1;

    private DateTimeOffset _from = start + SettleTime;
    private DateTimeOffset? _waitingSince;
    private AppTestPart? _before;
    private string? _result;

    public string App => app;
    // Set after a test that worked: the result without what only holds for this moment.
    public AppTestResult? Measured { get; private set; }
    public bool IsRunning => _result is null;

    public string Describe(DateTimeOffset now)
    {
        TimeSpan left = _from + PartLength - now;
        return _result
            ?? (_waitingSince is not null ? CloseText
            : $"Part {(_before is null ? $"1 of 2, with {app}" : $"2 of 2, without {app}")}: {AppUsageRow.FormatDuration(left)} left. Leave the PC alone until then.");
    }

    // Call it after every reading. Returns what the user has to know now.
    public string? Observe(DateTimeOffset now, bool isAppRunning, bool pluggedIn, double remainingWattHours, Func<DateTimeOffset, IReadOnlyList<UsageSlice>> getSlices)
    {
        if (!IsRunning)
        {
            return null;
        }

        if (pluggedIn)
        {
            return _result = "The test stopped: it needs the PC on battery.";
        }

        if (_waitingSince is { } since)
        {
            if (!isAppRunning)
            {
                _waitingSince = null;
                _from = now + SettleTime;
                return null;
            }

            return now - since > LongestWait ? _result = $"The test stopped: {app} is still running." : null;
        }

        if (!isAppRunning && _before is null)
        {
            return _result = $"The test stopped: {app} was closed before the first part was done.";
        }

        if (isAppRunning && _before is not null)
        {
            _waitingSince = now;
            return $"{app} is running again. {CloseText}";
        }

        if (now < _from + PartLength)
        {
            return null;
        }

        if (Measure(app, getSlices, _from) is not { } part)
        {
            return _result = "The test stopped: the screen went off, the PC slept or Windows reported no watts. Try again.";
        }

        if (_before is { } before)
        {
            (string text, double? watts) = Compare(app, before, part, MaxOtherCpuChange);
            Measured = watts is { } saved ? new AppTestResult(app, now.LocalDateTime.Date, text, saved) : null;
            TimeSpan extra = watts > 0 ? TimeSpan.FromHours(remainingWattHours / part.Watts - remainingWattHours / before.Watts) : TimeSpan.Zero;
            return _result = extra >= TimeSpan.FromMinutes(1) ? $"{text} That is about {AppUsageRow.FormatMinutes(extra)} more from now." : text;
        }

        _before = part;
        _waitingSince = now;
        return CloseText;
    }

    private string CloseText => $"Now close {app}, also its icon in the tray. The test goes on by itself.";

    // One part, from the given moment on. Null without steady readings.
    public static AppTestPart? Measure(string app, Func<DateTimeOffset, IReadOnlyList<UsageSlice>> getSlices, DateTimeOffset from)
    {
        DateTimeOffset to = from + PartLength;
        var blocks = new (double WattSeconds, double Seconds)[(int)(PartLength / Block)];
        double seconds = 0, otherCpu = 0, brightness = 0;
        foreach (UsageSlice slice in getSlices(from))
        {
            double overlap = AppUsageHistoryService.OverlapSeconds(slice, from, to);
            if (overlap <= 0 || slice.Away || slice.WattsEstimated || slice.DrainWattHours <= 0)
            {
                continue;
            }

            double part = overlap / slice.Seconds;
            double middle = ((slice.Start > from ? slice.Start : from) - from).TotalSeconds + overlap / 2;
            ref (double WattSeconds, double Seconds) block = ref blocks[Math.Min(blocks.Length - 1, (int)(middle / Block.TotalSeconds))];
            block = (block.WattSeconds + slice.DrainWattHours * 3600 * part, block.Seconds + overlap);
            seconds += overlap;
            otherCpu += (slice.AppCpuSeconds.Values.Sum() - slice.AppCpuSeconds.GetValueOrDefault(app)) * part;
            brightness += (slice.Brightness ?? 0) * overlap;
        }

        if (seconds < PartLength.TotalSeconds * MinRecorded)
        {
            return null;
        }

        // The spread between blocks says how exact the average is: single readings follow each other too closely for that.
        double[] watts = blocks.Where(block => block.Seconds > 0).Select(block => block.WattSeconds / block.Seconds).ToArray();
        double average = watts.Average();
        double error = Math.Sqrt(watts.Sum(value => (value - average) * (value - average)) / (watts.Length - 1) / watts.Length);
        return new AppTestPart(blocks.Sum(block => block.WattSeconds) / seconds, error, otherCpu / seconds, brightness / seconds);
    }

    // The watts saved, and how much of that can be chance.
    public static (double Saved, double Error) Difference(AppTestPart before, AppTestPart after) =>
        (before.Watts - after.Watts, Math.Max(SmallestError, 2 * Math.Sqrt(before.Error * before.Error + after.Error * after.Error)));

    // The watts are 0 without a clear difference, and null when the two parts cannot be compared.
    public static (string Text, double? Watts) Compare(string app, AppTestPart before, AppTestPart after, double maxOtherCpuChange)
    {
        double otherChange = after.OtherCpuPercent - before.OtherCpuPercent;
        if (Math.Abs(otherChange) >= maxOtherCpuChange)
        {
            return ($"No reliable result: the other apps used {Math.Abs(otherChange):N0}% CPU {(otherChange > 0 ? "more" : "less")} in the second part. Try again when the PC is quiet.", null);
        }

        if (Math.Abs(after.Brightness - before.Brightness) > MaxBrightnessChange)
        {
            return ("No reliable result: the screen brightness changed. Try again.", null);
        }

        (double saved, double error) = Difference(before, after);
        string numbers = $"{before.Watts:N1} W with it, {after.Watts:N1} W without (± {error:N1} W)";
        return saved <= error ? ($"{app} makes no clear difference: {numbers}.", 0) : ($"Without {app}: {saved:N1} W less. {numbers}.", saved);
    }
}

public readonly record struct AppTestPart(double Watts, double Error, double OtherCpuPercent, double Brightness);

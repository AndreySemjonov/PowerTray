using System.Diagnostics;
using System.IO;
using System.Text.Json;
using PowerTray.Models;

namespace PowerTray.Services;

// The version of an app's program file since when, and the one before.
public sealed record AppVersion(string File, string Version, DateTimeOffset Since, string? Before = null, bool IsTold = false);

// Remembers the version of each app and notices when a new one works clearly more than the one before.
public sealed class AppVersions(string path)
{
    public static readonly TimeSpan Compared = TimeSpan.FromDays(7);
    private static readonly TimeSpan MinBefore = TimeSpan.FromHours(3);
    private static readonly TimeSpan MinAfter = TimeSpan.FromHours(2);
    private const double SmallestRatio = 1.5;
    // A third of a core, on processors with many of them.
    private static readonly double SmallestCpu = Math.Min(2, 32d / Environment.ProcessorCount);
    private const double SmallestGpu = 5;
    private Dictionary<string, AppVersion>? _versions;

    // With the files of the processes that each app has now.
    public IReadOnlyDictionary<string, AppVersion> Update(IReadOnlyDictionary<string, IReadOnlyList<string>> running, DateTimeOffset now)
    {
        _versions ??= Load();
        bool isChanged = false;
        foreach ((string app, IReadOnlyList<string> files) in running)
        {
            AppVersion? known = _versions.GetValueOrDefault(app);
            if (Next(known, files.Distinct(StringComparer.OrdinalIgnoreCase).Select(file => (Path.GetFileName(file), ReadVersion(file))).ToArray(), now) is { } next && next != known)
            {
                _versions[app] = next;
                isChanged = true;
            }
        }

        if (isChanged)
        {
            Save();
        }

        return _versions;
    }

    public void SetTold(string app)
    {
        _versions![app] = _versions[app] with { IsTold = true };
        Save();
    }

    // Only a higher number is an update: some programs are installed twice, and an old version runs on until the app restarts.
    public static AppVersion? Next(AppVersion? known, IReadOnlyList<(string File, Version? Version)> running, DateTimeOffset now)
    {
        string? file = known?.File ?? running.FirstOrDefault(program => program.Version is not null).File;
        Version? newest = running.Where(program => program.File.Equals(file, StringComparison.OrdinalIgnoreCase)).Max(program => program.Version);
        return newest is null ? known
            : known is null ? new AppVersion(file!, newest.ToString(), now)
            : newest > Version.Parse(known.Version) ? new AppVersion(known.File, newest.ToString(), now, known.Version)
            : known;
    }

    // What to tell when it got worse, else null. Compares the usual use, so one long job does not count as a change.
    public static string? Describe(string app, AppVersion version, IReadOnlyList<UsageSlice> slices, LearnedDrain? learned)
    {
        if (version.Before is null || version.IsTold)
        {
            return null;
        }

        UsageSlice[] used = slices.Where(slice => !slice.Away).ToArray();
        UsageSlice[] before = used.Where(slice => slice.Start >= version.Since - Compared && slice.Start.AddSeconds(slice.Seconds) <= version.Since).ToArray(), after = used.Where(slice => slice.Start >= version.Since).ToArray();
        string? change = Change(slice => slice.AppCpuSeconds, SmallestCpu, "CPU", learned?.WattsPerCpuPercent) ?? Change(slice => slice.AppGpuSeconds, SmallestGpu, "GPU", learned?.WattsPerGpuPercent);
        return change is null ? null : $"{app} was updated on {version.Since.LocalDateTime:d MMM} ({version.Before} to {version.Version}). {change}";

        string? Change(Func<UsageSlice, Dictionary<string, double>?> amounts, double smallest, string unit, double? wattsPerPercent)
        {
            if (Usual(before, amounts, MinBefore) is not { } old || Usual(after, amounts, MinAfter) is not { } usual || usual < old * SmallestRatio || usual - old < smallest)
            {
                return null;
            }

            double watts = (usual - old) * (wattsPerPercent ?? 0);
            return $"While it runs it now uses about {usual:N1}% {unit}, before the update {old:N1}%.{(watts >= 0.1 ? $" On battery that is about {watts:N1} W more." : "")}";
        }

        // The middle one of its percentages, by time. Null when it did not run long enough.
        double? Usual(UsageSlice[] time, Func<UsageSlice, Dictionary<string, double>?> amounts, TimeSpan least)
        {
            (double Percent, double Seconds)[] parts = time.Where(slice => amounts(slice)?.ContainsKey(app) == true).Select(slice => (Percent: amounts(slice)![app] / slice.Seconds, slice.Seconds)).OrderBy(part => part.Percent).ToArray();
            double all = parts.Sum(part => part.Seconds), sum = 0;
            return all < least.TotalSeconds ? null : parts.First(part => (sum += part.Seconds) >= all / 2).Percent;
        }
    }

    private static Version? ReadVersion(string file)
    {
        try
        {
            FileVersionInfo info = FileVersionInfo.GetVersionInfo(file);
            var version = new Version(info.FileMajorPart, info.FileMinorPart, info.FileBuildPart, info.FilePrivatePart);
            return version > new Version(0, 0, 0, 0) ? version : null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    private Dictionary<string, AppVersion> Load()
    {
        try
        {
            if (File.Exists(path) && JsonSerializer.Deserialize<Dictionary<string, AppVersion>>(File.ReadAllText(path)) is { } saved)
            {
                return new(saved, StringComparer.OrdinalIgnoreCase);
            }
        }
        catch (Exception ex) when (ex is IOException or JsonException or UnauthorizedAccessException)
        {
            LogService.Error(ex, "Could not read the versions of the apps.");
        }

        return new(StringComparer.OrdinalIgnoreCase);
    }

    private void Save() => SettingsService.WriteAllTextAtomic(path, JsonSerializer.Serialize(_versions));
}

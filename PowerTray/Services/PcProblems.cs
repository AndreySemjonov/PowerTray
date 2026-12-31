using System.Diagnostics;
using System.Diagnostics.Eventing.Reader;
using System.Globalization;
using System.IO;

namespace PowerTray.Services;

public sealed record PcProblem(DateTimeOffset At, string Kind, string Name, string Detail);

// Crashes, blue screens and errors of drivers and drives, from the logs of Windows. Reading them needs no administrator.
public static class PcProblems
{
    public const int Days = 14;
    private const int MostEvents = 2000; // A service that crashes in a loop writes thousands.
    private const string Blue = "Blue screen", PowerOff = "Sudden power off";

    public static IReadOnlyList<PcProblem> Read(DateTimeOffset since)
    {
        string time = $"TimeCreated[@SystemTime>='{since.UtcDateTime:O}']";
        IEnumerable<PcProblem> found = ReadLog("Application", $"*[System[((Provider[@Name='Application Error'] and EventID=1000) or (Provider[@Name='Application Hang'] and EventID=1002)) and {time}]]")
            .Concat(ReadLog("System", $"*[System[((Provider[@Name='Microsoft-Windows-WER-SystemErrorReporting'] and EventID=1001) or (Provider[@Name='Microsoft-Windows-Kernel-Power'] and EventID=41) or (Provider[@Name='Display'] and EventID=4101)"
                + " or (Provider[@Name='Service Control Manager'] and (EventID=7031 or EventID=7034)) or (Provider[@Name='disk'] and (EventID=7 or EventID=51 or EventID=52 or EventID=153)) or (Provider[@Name='Ntfs'] and EventID=55)"
                + $" or (Provider[@Name='Microsoft-Windows-WHEA-Logger'] and (EventID=17 or EventID=18 or EventID=19 or EventID=20))) and {time}]]"));
        return WithoutDoubles(found).OrderByDescending(problem => problem.At).ToArray();
    }

    private static List<PcProblem> ReadLog(string log, string query)
    {
        var problems = new List<PcProblem>();
        try
        {
            using var reader = new EventLogReader(new EventLogQuery(log, PathType.LogName, query) { ReverseDirection = true });
            while (problems.Count < MostEvents && reader.ReadEvent() is { } record)
            {
                using (record)
                {
                    if (record.TimeCreated is { } at && Parse(record.ProviderName, record.Id, record.Properties.Select(property => Convert.ToString(property.Value, CultureInfo.InvariantCulture) ?? string.Empty).ToArray()) is { } problem)
                    {
                        problems.Add(problem with { At = at });
                    }
                }
            }
        }
        catch (Exception ex)
        {
            LogService.Error(ex, $"Could not read the {log} log of Windows.");
        }

        return problems;
    }

    // The values of an event are the same in every Windows language, unlike its text.
    public static PcProblem? Parse(string provider, int id, IReadOnlyList<string> values)
    {
        string At(int index) => index < values.Count ? values[index].Trim() : string.Empty;
        (string Kind, string Name, string Detail) = provider switch
        {
            "Application Error" => ("App crashed", NameOf(At(0), At(10)), At(3) is { Length: > 0 } module && !module.Equals(At(0), StringComparison.OrdinalIgnoreCase) ? $"in {module}" : string.Empty),
            "Application Hang" => ("App did not answer", NameOf(At(0), At(5)), string.Empty),
            "Microsoft-Windows-WER-SystemErrorReporting" => (Blue, "Windows", At(0).Split(' ')[0]),
            "Microsoft-Windows-Kernel-Power" => At(0) is "0" or "" ? (PowerOff, "Windows", "the PC lost its power, hung or was held off") : (Blue, "Windows", uint.TryParse(At(0), out uint code) ? $"0x{code:x8}" : At(0)),
            "Display" => ("Graphics driver restarted", values.LastOrDefault(value => value.Trim().Length > 0) ?? "Graphics", string.Empty),
            "Service Control Manager" => ("Service crashed", At(0), string.Empty),
            "disk" => (id == 52 ? "Drive may fail soon" : "Drive error", At(0), string.Empty),
            "Ntfs" => ("Damaged files on a drive", values.FirstOrDefault(value => value.Contains(':')) ?? "Drive", string.Empty),
            "Microsoft-Windows-WHEA-Logger" => ("Hardware error", "Processor, memory or a slot", id is 17 or 19 ? "corrected by itself" : string.Empty),
            _ => default
        };
        return string.IsNullOrEmpty(Kind) || string.IsNullOrEmpty(Name) ? null : new PcProblem(default, Kind, Name, Detail);
    }

    // As in the other lists, when the program still is there.
    private static string NameOf(string file, string path)
    {
        try
        {
            if (File.Exists(path) && FileVersionInfo.GetVersionInfo(path) is var version && new[] { version.ProductName, version.FileDescription }.FirstOrDefault(name => !string.IsNullOrWhiteSpace(name)) is { } name)
            {
                return name.Trim();
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
        {
        }

        return Path.GetFileNameWithoutExtension(file);
    }

    // Two sources tell about the same blue screen, at the next start.
    public static IEnumerable<PcProblem> WithoutDoubles(IEnumerable<PcProblem> problems)
    {
        PcProblem? last = null;
        foreach (PcProblem problem in problems.OrderBy(problem => problem.At).ThenBy(problem => problem.Detail.Length))
        {
            if (problem.Kind == Blue && last is not null && problem.At - last.At < TimeSpan.FromMinutes(10))
            {
                continue;
            }

            last = problem.Kind == Blue ? problem : last;
            yield return problem;
        }
    }

    // For the graphs: the same problem once an hour.
    public static IReadOnlyList<PcProblem> ForGraphs(IEnumerable<PcProblem> problems) =>
        problems.OrderBy(problem => problem.At).DistinctBy(problem => (problem.Kind, problem.Name, problem.At.UtcTicks / TimeSpan.TicksPerHour)).ToArray();
}

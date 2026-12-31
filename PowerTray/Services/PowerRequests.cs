using System.Text.RegularExpressions;
using PowerTray.Models;

namespace PowerTray.Services;

public sealed record PowerRequest(string Name, string Reason)
{
    public override string ToString() => Reason.Length > 0 ? $"{Name} ({Reason})" : Name;
}

// Programs and drivers that keep the PC or its screen awake, from "powercfg /requests". Windows shows them to administrators only.
public static class PowerRequests
{
    // The other two sections, PERFBOOST and ACTIVELOCKSCREEN, do not stop the PC from sleeping.
    private static readonly string[] AwakeSections = ["DISPLAY", "SYSTEM", "AWAYMODE", "EXECUTION"];
    private static readonly Regex Entry = new(@"^\[\w+\]\s+(?<source>.+)$");

    public static CommandResult Run() => WindowsBatteryUsageService.RunPowerCfg("/requests");

    // What will wake the PC by itself, for WakeSources.
    public static CommandResult RunWakeTimers() => WindowsBatteryUsageService.RunPowerCfg("/waketimers");

    // Only names: the paths in the output can hold the user's name.
    public static IReadOnlyList<PowerRequest> Parse(string output)
    {
        var requests = new List<PowerRequest>();
        bool keepsAwake = false, inEntry = false;
        foreach (string line in output.Split('\n').Select(line => line.Trim()))
        {
            if (Regex.IsMatch(line, @"^[A-Z]+:$"))
            {
                keepsAwake = AwakeSections.Contains(line.TrimEnd(':'));
                inEntry = false;
            }
            else if (keepsAwake && Entry.Match(line) is { Success: true } entry)
            {
                requests.Add(new PowerRequest(NameOf(entry.Groups["source"].Value), string.Empty));
                inEntry = true;
            }
            else if (inEntry && line.Length > 0)
            {
                requests[^1] = requests[^1] with { Reason = line };
                inEntry = false;
            }
        }

        return requests.GroupBy(request => request.Name).Select(same => same.MaxBy(request => request.Reason.Length > 0)!).ToArray();
    }

    // "\Device\...\chrome.exe", "\Device\...\svchost.exe (wuauserv)" or "Realtek Audio (HDAUDIO\...)".
    public static string NameOf(string source)
    {
        Match detail = Regex.Match(source, @"^(?<main>.*?)\s+\((?<detail>.*)\)$");
        string main = detail.Success ? detail.Groups["main"].Value : source;
        if (!main.StartsWith('\\'))
        {
            return main;
        }

        string file = main[(main.LastIndexOf('\\') + 1)..];
        file = file.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) ? file[..^4] : file;
        return detail.Success ? $"{detail.Groups["detail"].Value} service" : KnownProcessNames.ByName.GetValueOrDefault(file, file);
    }
}

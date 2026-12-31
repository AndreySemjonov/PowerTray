using System.IO;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Xml.Linq;
using PowerTray.Models;

namespace PowerTray.Services;

// One thing "powercfg /energy" does not like, in the words and the language of Windows. Details: a name and a value each.
public sealed record EnergyFinding(bool IsError, string Name, string Description, IReadOnlyList<KeyValuePair<string, string>> Details);

// The same for people: what it is, and which device or program it is about.
public sealed record EnergyAdvice(bool IsError, string Title, string Detail);

// Windows examines the PC for a minute: devices that never sleep, programs that keep the clock fast, settings that waste power. Only for administrators, so the helper service runs it.
public static class EnergyCheck
{
    public const int Seconds = 60;
    // Afterwards Windows still has to look through what it recorded.
    public static readonly TimeSpan Timeout = TimeSpan.FromSeconds(Seconds + 90);
    private const int ShownNames = 4;
    private static int _isRunning;

    // What Windows calls it in English, and what that means. In other languages Windows' own words are shown.
    private static readonly Dictionary<string, (string Title, string Advice)> Plain = new(StringComparer.OrdinalIgnoreCase)
    {
        ["USB Device not Entering Selective Suspend"] = ("USB device that never sleeps", "It keeps the processor from resting. Unplug it while you do not need it."),
        ["USB Device Rarely Entering Selective Suspend"] = ("USB device that hardly ever sleeps", "It keeps the processor from resting. Unplug it while you do not need it."),
        ["Outstanding Timer Request"] = ("Program that makes the clock of Windows run faster", "The processor wakes up more often because of it. Close it when you do not need it."),
        ["Outstanding Kernel Timer Request"] = ("Driver that makes the clock of Windows run faster", "The processor wakes up more often because of it."),
        ["System Required Request"] = ("Keeps the PC from going to sleep", "It asked Windows for that. Close it before you walk away."),
        ["Display Required Request"] = ("Keeps the screen on", "It asked Windows for that. Close it before you walk away."),
        ["Away Mode Request"] = ("Keeps the PC working when it should sleep", "It asked Windows for that."),
        ["Execution Required Request"] = ("Keeps the PC working when it should sleep", "It asked Windows for that."),
        ["Individual process with significant processor utilization."] = ("Busy during the check", "See on the Live tab whether it always is."),
        ["Processor utilization is moderate"] = ("The processor had some work during the check", "Check again while you do nothing: then it shows what works by itself."),
        ["Processor utilization is high"] = ("The processor had much work during the check", "Check again while you do nothing: then it shows what works by itself."),
        ["Power Plan Personality is High Performance (On Battery)"] = ("The power plan is for high performance, also on battery", "Choose a more economical one."),
        ["Display timeout disabled (On Battery)"] = ("The screen never turns off by itself on battery", "Windows Settings > System > Power & battery."),
        ["Display timeout is long (On Battery)"] = ("The screen stays on for more than 5 minutes when nobody uses the PC", "Windows Settings > System > Power & battery."),
        ["Dim timeout is disabled (On Battery)"] = ("The screen does not get darker before it turns off", "A small saving, in the advanced power settings of Windows."),
        ["Dim timeout is long (On Battery)"] = ("The screen gets darker only after more than 5 minutes", "A small saving, in the advanced power settings of Windows."),
        ["Disk idle is disabled (On Battery)"] = ("Disks never stop on battery", "That only matters for disks that turn, not for SSDs."),
        ["Disk timeout is long (On Battery)"] = ("Disks stop only after more than 30 minutes", "That only matters for disks that turn, not for SSDs."),
        ["Sleep timeout is disabled (On Battery)"] = ("The PC never goes to sleep by itself on battery", "Windows Settings > System > Power & battery."),
        ["Sleep timeout is long (On Battery)"] = ("The PC goes to sleep only after more than 30 minutes", "Windows Settings > System > Power & battery."),
        ["Minimum processor performance state is 100% (On Battery)"] = ("The processor always runs at full speed on battery", "The power plan says so: \"Minimum processor state\" in its advanced settings."),
        ["Minimum processor performance state is high (On Battery)"] = ("The processor hardly slows down on battery", "The power plan says so: \"Minimum processor state\" in its advanced settings."),
        ["Processor idle states are disabled (On Battery)"] = ("The processor may not rest on battery", "The power plan says so. Another plan helps at once."),
        ["USB Selective Suspend is disabled (On Battery)"] = ("No USB device may sleep on battery", "The power plan says so: \"USB selective suspend\" in its advanced settings."),
        ["802.11 Radio Power Policy is Maximum Performance (On Battery)"] = ("Wi-Fi never saves power on battery", "The power plan says so: \"Wireless Adapter Settings\" in its advanced settings."),
        ["PCI Express ASPM is disabled (On Battery)"] = ("The lines to the drive and the graphics card never rest on battery", "The power plan says so: \"PCI Express\" in its advanced settings."),
        ["PCI Express Active-State Power Management (ASPM) Disabled"] = ("The lines to the drive and the graphics card never rest", "Windows turned that off because this PC does not get along with it. A newer BIOS may help."),
        ["Wireless access point does not support WMM Power Save"] = ("Your Wi-Fi router does not let Wi-Fi rest", "Only another router, or its newer software, changes that.")
    };

    // Of all its details, the one that says who it is.
    private static readonly string[] Who = ["Requesting Process Path", "Process Name", "Device Name", "Requesting Service", "Requesting Driver Device", "Requesting Process", "Driver Name"];

    // As administrator only. The report itself holds paths and serial numbers, so it is thrown away at once.
    public static CommandResult Run(int seconds = Seconds)
    {
        if (Interlocked.Exchange(ref _isRunning, 1) == 1)
        {
            return new CommandResult { Success = false, ExitCode = -1, Message = "Windows is already checking this PC." };
        }

        string folder = Path.Combine(Path.GetTempPath(), "PowerTray");
        string report = Path.Combine(folder, $"energy-{Guid.NewGuid():N}.xml");
        try
        {
            Directory.CreateDirectory(folder);
            CommandResult result = WindowsBatteryUsageService.RunPowerCfg($"/energy /xml /duration {seconds} /output \"{report}\"", Timeout);
            // It also ends with an error code when it found something.
            return !File.Exists(report) ? new CommandResult { Success = false, ExitCode = result.ExitCode, Message = result.Message }
                : new CommandResult { Success = true, Message = "Done.", StandardOutput = JsonSerializer.Serialize(Parse(XDocument.Load(report))) };
        }
        catch (Exception ex)
        {
            LogService.Error(ex, "The battery check-up failed.");
            return new CommandResult { Success = false, ExitCode = -1, Message = ex.Message };
        }
        finally
        {
            try
            {
                File.Delete(report);
            }
            catch (Exception ex)
            {
                LogService.Info($"Could not delete the report of the battery check-up: {ex.Message}");
            }

            _isRunning = 0;
        }
    }

    // Only what Windows calls an error or a warning, without the settings for the charger.
    public static IReadOnlyList<EnergyFinding> Parse(XDocument report) => Named(report, "LogEntry")
        .Select(entry => (Entry: entry, Severity: Text(entry, "Severity")))
        .Where(item => item.Severity is "Error" or "Warning")
        .Select(item => new EnergyFinding(item.Severity == "Error", Text(item.Entry, "Name"), Text(item.Entry, "Description"), Named(item.Entry, "Detail").Select(DetailOf).OfType<KeyValuePair<string, string>>().ToArray()))
        .Where(finding => finding.Name.Length > 0 && !finding.Name.EndsWith("(Plugged In)", StringComparison.OrdinalIgnoreCase)).ToArray();

    public static IReadOnlyList<EnergyFinding> Read(string answer) => JsonSerializer.Deserialize<EnergyFinding[]>(answer) ?? [];

    // The worst first, the same thing about several devices or programs as one line.
    public static IReadOnlyList<EnergyAdvice> Describe(IEnumerable<EnergyFinding> findings) => findings
        // Newer laptops have Modern Standby instead of these kinds of sleep.
        .Where(finding => !finding.Name.StartsWith("System firmware (BIOS) does not support S", StringComparison.OrdinalIgnoreCase) && finding.Name != "Analysis Error")
        .GroupBy(finding => finding.Name, StringComparer.OrdinalIgnoreCase)
        .Select(same =>
        {
            bool isKnown = Plain.TryGetValue(same.Key, out (string Title, string Advice) plain);
            string[] names = same.Select(NameOf).Where(name => name.Length > 0).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
            string who = string.Join(", ", names.Take(ShownNames)) + (names.Length > ShownNames ? $" and {names.Length - ShownNames} more" : "");
            // The first sentence says it; the rest is for administrators.
            string advice = isKnown ? plain.Advice : Regex.Match(same.First().Description, @"^.*?[.。](?=\s|$)|^.*").Value.Trim();
            return new EnergyAdvice(same.Any(finding => finding.IsError), isKnown ? plain.Title : same.Key, who.Length > 0 ? $"{who}. {advice}" : advice);
        })
        .OrderByDescending(advice => advice.IsError).ToArray();

    private static string NameOf(EnergyFinding finding) => Who.Select(name => finding.Details.FirstOrDefault(detail => detail.Key.Equals(name, StringComparison.OrdinalIgnoreCase)).Value).FirstOrDefault(value => !string.IsNullOrWhiteSpace(value))
        // In another language the first one that is no bare number.
        ?? (Plain.ContainsKey(finding.Name) ? string.Empty : finding.Details.Select(detail => detail.Value).FirstOrDefault(value => value.Any(char.IsLetter)) ?? string.Empty);

    // A path only as the name of its file: it can hold the name of the user.
    private static KeyValuePair<string, string>? DetailOf(XElement detail)
    {
        string name = Text(detail, "Name"), value = Text(detail, "Value");
        if (value.Contains(".exe", StringComparison.OrdinalIgnoreCase) && Path.GetFileNameWithoutExtension(value) is { Length: > 0 } file)
        {
            value = KnownProcessNames.ByName.GetValueOrDefault(file, file);
        }

        return value.Length > 0 ? new(name, value) : null;
    }

    private static IEnumerable<XElement> Named(XContainer parent, string name) => parent.Descendants().Where(element => element.Name.LocalName == name);

    private static string Text(XElement parent, string name) => parent.Elements().FirstOrDefault(element => element.Name.LocalName == name)?.Value.Trim() ?? string.Empty;
}

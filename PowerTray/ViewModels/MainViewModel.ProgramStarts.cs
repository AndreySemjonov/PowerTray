using PowerTray.Models;
using PowerTray.Services;

namespace PowerTray.ViewModels;

// The programs behind "Other / short-lived" on the System tab. The helper service listens for them only while this list is open.
public sealed partial class MainViewModel
{
    private const string ProgramsNote = "Programs that started and ended since you opened this list: too short-lived for the other lists. Many starts by one script or app are often what keeps a quiet PC busy. PowerTray listens only while you look.";
    private readonly WindowsBatteryUsagePipeClient _programsClient = new();
    // A starter can end while its programs are still shown.
    private readonly Dictionary<int, string> _starterNames = [];
    private string _programsNote = ProgramsNote;

    private void ShowShortLivedPrograms()
    {
        SystemViewIndex = (int)SystemView.Programs;
        ShowPage(DashboardPage.System);
    }

    private async Task<(IReadOnlyList<SystemRow>, string)> ReadProgramStartsAsync()
    {
        CommandResult? result = await _programsClient.TryGetProgramStartsAsync();
        if (result is not { Success: true })
        {
            _programsNote = "The helper service that setup installs can name these programs. It is missing or too old: install this version of PowerTray with its setup.";
            return ([], string.Empty);
        }

        _programsNote = ProgramsNote;
        (TimeSpan listening, IReadOnlyList<ProgramStart> programs) = ProgramStarts.Parse(result.StandardOutput);
        return (programs.Select(program => ProgramRow(program, listening, NameOfStarter(program))).DistinctBy(row => row.Key).ToArray(),
            programs.Count == 0 ? $"Nothing yet in {AppUsageRow.FormatDuration(listening)}" : $"{programs.Sum(program => program.Count):N0} starts in {AppUsageRow.FormatDuration(listening)}");
    }

    public static SystemRow ProgramRow(ProgramStart program, TimeSpan listening, string starter)
    {
        double perMinute = program.Count / Math.Max(1, listening.TotalMinutes), cpu = program.CpuSeconds / Math.Max(1, listening.TotalSeconds) / Environment.ProcessorCount * 100;
        return new SystemRow($"{program.StarterId} {program.Name}", program.Name, string.Empty, starter, $"{program.Count:N0}", program.Seconds >= 1 ? $"{program.Seconds:N1} s" : $"{program.Seconds * 1000:N0} ms",
            perMinute >= 1 ? $"{perMinute:N0}/min" : string.Empty, false)
        {
            ProcessId = program.StarterId,
            Fourth = cpu >= 0.05 ? $"{cpu:N1}%" : string.Empty,
            Amounts = new Dictionary<SystemColumn, double> { [SystemColumn.Second] = program.Count, [SystemColumn.Third] = program.Seconds, [SystemColumn.Fourth] = cpu, [SystemColumn.Status] = perMinute }
        };
    }

    private string NameOfStarter(ProgramStart program)
    {
        if (_processStatsService.ReadName(program.StarterId) is { } name)
        {
            _starterNames[program.StarterId] = name;
        }

        return _starterNames.GetValueOrDefault(program.StarterId) ?? (program.StarterName.Length > 0 ? program.StarterName : "A program that has ended");
    }
}

using System.Windows.Input;
using PowerTray.Models;
using PowerTray.Services;

namespace PowerTray.ViewModels;

// "Why is it slow right now?" above the process list. It goes on looking while it is open.
public sealed partial class MainViewModel
{
    private const double FullProcessor = 90;
    private bool _isSlowCheckOpen;
    private ICommand? _toggleSlowCheckCommand;

    public IReadOnlyList<EnergyAdvice> SlowReasons { get; private set; } = [];
    public ICommand ToggleSlowCheckCommand => _toggleSlowCheckCommand ??= new RelayCommand(() => IsSlowCheckOpen = !IsSlowCheckOpen);

    public bool IsSlowCheckOpen
    {
        get => _isSlowCheckOpen;
        set
        {
            if (SetProperty(ref _isSlowCheckOpen, value))
            {
                RefreshSlowCheck();
            }
        }
    }

    private void RefreshSlowCheck()
    {
        if (!IsSlowCheckOpen || !IsLivePageVisible)
        {
            return;
        }

        IReadOnlyList<EnergyAdvice> found = SlowCheck.Find(ReadSlowness());
        if (!found.SequenceEqual(SlowReasons)) // Otherwise the text would flicker.
        {
            SlowReasons = found;
            OnPropertyChanged(nameof(SlowReasons));
        }
    }

    private SlowReadings ReadSlowness()
    {
        SensorSample[] last = _samples.Where(sample => DateTimeOffset.Now - sample.Timestamp < LimitWindow).ToArray();
        double cpu = last.Average(sample => sample.CpuUsagePercent) ?? CpuUsagePercent;
        IReadOnlyList<ProcessUsageInfo> usage = _processStatsService.Usage;
        // An idle processor is not held back.
        HashSet<int> withWindow = AppWindows.ReadProcessIds();
        string limit = cpu >= CpuLimits.BusyPercent ? DescribeCpuLimit() : string.Empty;
        return new SlowReadings
        {
            CpuPercent = cpu,
            CpuApp = Most(process => process.CpuPercent, 5, percent => $"{percent:N0}%"),
            FullProcessors = last.LastOrDefault()?.CorePercents.Count(core => core >= FullProcessor) ?? 0,
            Processors = Environment.ProcessorCount,
            IsSlowedByHeat = last.Any(sample => sample.IsCpuSlowedByHeat == true),
            HeldBackBy = limit is "Nothing" or "Unknown" ? string.Empty : limit,
            MemoryPercent = Memory.UsedPercent,
            MemoryApp = Most(process => process.MemoryBytes, 1 << 28, bytes => FormatGigabytes((ulong)bytes)),
            DiskBusyPercent = _diskAndNetwork.Disk?.BusyPercent ?? 0,
            DiskApp = Most(process => process.DiskSpeed, 0.5, speed => $"{speed:N0} MB/s"),
            GpuPercent = GpuUsagePercent ?? 0,
            GpuApp = Most(process => process.GpuPercent, 5, percent => $"{percent:N0}%"),
            NotAnswering = AppWindows.ReadNotAnswering().Select(id => _processStatsService.FindName(id)).OfType<string>().Distinct().ToArray(),
            Slowed = usage.Where(process => withWindow.Contains(process.ProcessId)).Select(process => process.Name).Distinct()
                .Where(app => _efficiencyMode.IsOn(app) || RuleOf(app).Processors > 0).ToArray()
        };

        string Most(Func<ProcessUsageInfo, double> amount, double least, Func<double, string> show) => usage.GroupBy(process => process.Name)
            .Select(app => (app.Key, Amount: app.Sum(amount))).MaxBy(app => app.Amount) is { } most && most.Amount >= least ? $"{most.Key}, {show(most.Amount)}" : string.Empty;
    }
}

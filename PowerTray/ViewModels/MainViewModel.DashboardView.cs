using PowerTray.Models;

namespace PowerTray.ViewModels;

// How the user left the window: saved when it closes, and there again after a restart.
public sealed partial class MainViewModel
{
    // The part of each tab that the graphs have; the list gets the rest.
    public double LiveGraphShare { get; set; } = 0.5;
    public double AppsGraphShare { get; set; } = 0.5;
    public double HistoryGraphShare { get; set; } = 0.5;

    private DashboardView CurrentView() => new()
    {
        LiveGraphShare = LiveGraphShare,
        AppsGraphShare = AppsGraphShare,
        HistoryGraphShare = HistoryGraphShare,
        KeepsControlsOpen = KeepsControlsOpen,
        LiveCard = _selectedCardKind,
        LiveCardPart = _selectedCardPart,
        SecondCard = _secondCard?.Kind,
        SecondCardPart = _secondCard?.Part,
        IsOverallCpu = _isOverallCpu,
        LivePeriod = _livePeriodIndex,
        ProcessSort = _processSort,
        IsProcessSortAscending = _isProcessSortAscending,
        IsProcessDetailsOpen = _isProcessDetailsOpen,
        ExpandedProcesses = [.. _expandedApps],
        UsageCard = _selectedUsageGraph,
        UsageSort = UsageTable.Sort,
        UsagePeriod = UsagePeriods.ToList().IndexOf(_selectedUsagePeriod),
        UsageList = _selectedUsageView,
        UsageOnBatteryOnly = _usageOnBatteryOnly,
        UsageAwayOnly = _usageAwayOnly,
        AppPage = _appPageView,
        HistoryCard = _historyCard,
        HistorySort = HistoryTable.Sort,
        History = _historyView,
        HistoryList = _historyList,
        System = _systemView
    };

    // Before the window exists, so nothing has to be told. The file can be changed by hand: what does not exist becomes the usual choice.
    private void RestoreView(DashboardView view)
    {
        LiveGraphShare = Share(view.LiveGraphShare);
        AppsGraphShare = Share(view.AppsGraphShare);
        HistoryGraphShare = Share(view.HistoryGraphShare);
        _isControlsOpen = _keepsControlsOpen = view.KeepsControlsOpen;
        (_selectedCardKind, _selectedCardPart) = (view.LiveCard ?? CpuCard, view.LiveCardPart ?? string.Empty);
        _secondCard = view.SecondCard is { } second ? (second, view.SecondCardPart ?? string.Empty) : null;
        _isOverallCpu = view.IsOverallCpu;
        _livePeriodIndex = Within(view.LivePeriod, LivePeriods.Length);
        _processSort = Known(view.ProcessSort, ProcessColumn.Watts);
        _isProcessSortAscending = view.IsProcessSortAscending;
        _isProcessDetailsOpen = view.IsProcessDetailsOpen;
        _expandedApps.UnionWith(view.ExpandedProcesses ?? []);
        _selectedUsageGraph = view.UsageCard ?? CpuCard;
        UsageTable.Sort = Known(view.UsageSort, AppColumn.Cpu);
        _selectedUsagePeriod = UsagePeriods[Within(view.UsagePeriod, UsagePeriods.Count)];
        _selectedUsageView = Within(view.UsageList, 5);
        _usageOnBatteryOnly = view.UsageOnBatteryOnly;
        _usageAwayOnly = view.UsageAwayOnly;
        _appPageView = Within(view.AppPage, 3);
        _historyCard = view.HistoryCard ?? BatteryCard;
        HistoryTable.Sort = Known(view.HistorySort, AppColumn.Battery);
        _historyView = Within(view.History, 5);
        _historyList = Within(view.HistoryList, 5);
        _systemView = Known(view.System, SystemView.Startup);

        static double Share(double value) => Math.Clamp(value, 0.1, 0.9);
        static int Within(int value, int count) => value >= 0 && value < count ? value : 0;
        static T Known<T>(T value, T usual) where T : struct, Enum => Enum.IsDefined(value) ? value : usual;
    }
}

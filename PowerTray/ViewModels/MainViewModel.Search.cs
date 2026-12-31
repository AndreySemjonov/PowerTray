using System.IO;
using PowerTray.Models;
using PowerTray.Services;

namespace PowerTray.ViewModels;

// One box that finds apps, services, startup items and settings, and leads to them.
public sealed partial class MainViewModel
{
    private readonly List<SearchItem> _searchItems = [];
    private string _searchText = string.Empty;
    private SearchItem? _selectedSearchResult;
    private bool _isSearchOpen;
    private bool _isReadingSearch;

    public IReadOnlyList<SearchItem> SearchResults { get; private set; } = [];

    public bool IsSearchOpen
    {
        get => _isSearchOpen;
        private set => SetProperty(ref _isSearchOpen, value);
    }

    public string SearchText
    {
        get => _searchText;
        set
        {
            if (SetProperty(ref _searchText, value))
            {
                RefreshSearch(isNewText: true);
            }
        }
    }

    public SearchItem? SelectedSearchResult
    {
        get => _selectedSearchResult;
        set => SetProperty(ref _selectedSearchResult, value);
    }

    public string SearchNote => SearchResults.Count > 0 ? string.Empty
        : SearchText.Trim().Length == 0 ? "Apps, services, startup items and settings. Enter opens the chosen one."
        : _isReadingSearch ? "Looking..." : "Nothing with these words.";

    // Everything is read anew each time; what is slow to read comes a moment later. The names of the settings: their place, and what the settings have to look for.
    public async Task OpenSearchAsync(Func<IReadOnlyList<(string Name, string Place)>> readSettings)
    {
        SearchText = string.Empty;
        IsSearchOpen = true;
        if (_isReadingSearch)
        {
            return;
        }

        _isReadingSearch = true;
        _searchItems.Clear();
        var sources = new List<Func<IEnumerable<SearchItem>>> { FindApps };
        if (ShowSystemTab)
        {
            sources.Add(() => WindowsServices.ReadAll().Select(service => new SearchItem(service.Name, "Service", $"{service.StateText}, {service.Id}", () => ShowSystemRow(SystemView.Services, service.Name))));
            sources.Add(() => StartupApps.ReadAll().Select(app => new SearchItem(app.Name, "Startup", $"{(app.IsOn ? "On" : "Off")}, {app.Source}{(app.Path.Length > 0 ? $", {Path.GetFileName(app.Path)}" : "")}", () => ShowSystemRow(SystemView.Startup, app.Name))));
        }

        try
        {
            foreach (Func<IEnumerable<SearchItem>> source in sources)
            {
                try
                {
                    _searchItems.AddRange(await Task.Run(() => source().ToArray()));
                }
                catch (Exception ex)
                {
                    LogService.Error(ex, "Could not read a list for the search.");
                }

                RefreshSearch();
            }

            _searchItems.AddRange(readSettings().Select(setting => new SearchItem(setting.Name, "Setting", setting.Place, () => OpenSettingsRequested?.Invoke(this, setting.Name))));
        }
        finally
        {
            _isReadingSearch = false;
            RefreshSearch();
        }
    }

    public void CloseSearch() => IsSearchOpen = false;

    public void OpenSearchResult()
    {
        if (SelectedSearchResult is { } chosen)
        {
            CloseSearch();
            chosen.Open();
        }
    }

    // The chosen line stays chosen while more is found.
    private void RefreshSearch(bool isNewText = false)
    {
        SearchItem? chosen = isNewText ? null : SelectedSearchResult;
        SearchResults = SearchItem.Find(_searchItems, SearchText);
        OnPropertyChanged(nameof(SearchResults));
        OnPropertyChanged(nameof(SearchNote));
        SelectedSearchResult = chosen is not null && SearchResults.Contains(chosen) ? chosen : SearchResults.FirstOrDefault();
    }

    // What runs now, and what was used in the last two weeks.
    private IEnumerable<SearchItem> FindApps()
    {
        Dictionary<string, double> running = _processStatsService.Usage.Where(process => process.Started != default).GroupBy(process => process.Name, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(app => app.Key, app => app.Sum(process => process.CpuPercent), StringComparer.OrdinalIgnoreCase);
        IEnumerable<string> used = _processStatsService.UsageHistory.GetSlices(DateTimeOffset.Now.AddDays(-AppHistory.ShownDays)).SelectMany(slice => slice.AppCpuSeconds.Keys);
        return running.Keys.Concat(used).Distinct(StringComparer.OrdinalIgnoreCase).Where(name => name != AppUsageHistoryService.OtherName)
            .Select(name => new SearchItem(name, "App", running.TryGetValue(name, out double cpu) ? $"Running, {CpuText(cpu)} CPU" : $"Used in the last {AppHistory.ShownDays} days", () => ShowFoundApp(name)));
    }

    private void ShowFoundApp(string name)
    {
        if (ShowAppsTab)
        {
            ShowAppUsage(name);
            return;
        }

        ShowPage(DashboardPage.Live);
        ProcessFilter = name;
    }

    private void ShowSystemRow(SystemView view, string name)
    {
        SystemViewIndex = (int)view;
        SystemFilter = name;
        ShowPage(DashboardPage.System);
    }
}

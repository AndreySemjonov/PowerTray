using System.IO;
using PowerTray.Models;
using PowerTray.Services;

namespace PowerTray.ViewModels;

// One box that finds apps, services, startup items and settings, and leads to them. With the path of a file in it: who uses that file.
public sealed partial class MainViewModel
{
    private readonly List<SearchItem> _searchItems = [];
    private string _searchText = string.Empty;
    private SearchItem? _selectedSearchResult;
    private bool _isSearchOpen;
    private bool _isReadingSearch;
    private string? _fileNote;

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

    public string SearchNote => _fileNote ?? (SearchResults.Count > 0 ? string.Empty
        : SearchText.Trim().Length == 0 ? "Apps, services, startup items and settings. Enter opens the chosen one. Or paste the path of a file, or drop it on this window, to see which app uses it."
        : _isReadingSearch ? "Looking..." : "Nothing with these words.");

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
        _searchItems.Add(new SearchItem("Why is it slow right now?", "Check", "What holds this PC back, and which app", () =>
        {
            ShowLiveCommand.Execute(null);
            IsSlowCheckOpen = true;
        }));
        var sources = new List<Func<IEnumerable<SearchItem>>> { FindApps };
        if (IsListOn(SystemView.Services))
        {
            sources.Add(() => WindowsServices.ReadAll().Select(service => new SearchItem(service.Name, "Service", $"{service.StateText}, {service.Id}", () => ShowSystemRow(SystemView.Services, service.Name))));
        }

        if (IsListOn(SystemView.Startup))
        {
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
        if (FileUsers.PathIn(SearchText) is { } path)
        {
            if (isNewText)
            {
                _ = FindFileUsersAsync(path);
            }

            return;
        }

        _fileNote = null;
        SearchItem? chosen = isNewText ? null : SelectedSearchResult;
        SearchResults = SearchItem.Find(_searchItems, SearchText);
        OnPropertyChanged(nameof(SearchResults));
        OnPropertyChanged(nameof(SearchNote));
        SelectedSearchResult = chosen is not null && SearchResults.Contains(chosen) ? chosen : SearchResults.FirstOrDefault();
    }

    private async Task FindFileUsersAsync(string path)
    {
        string text = SearchText, name = Path.GetFileName(path.TrimEnd('\\'));
        Show($"Looking who uses {name}...", []);
        await Task.Delay(300); // Not at every letter somebody types.
        if (text != SearchText)
        {
            return;
        }

        string note;
        SearchItem[] users = [];
        try
        {
            IReadOnlyList<(int ProcessId, string Name)>? found = await Task.Run(() => FileUsers.Find(path));
            users = (found ?? []).Select(user => new SearchItem(_processStatsService.ReadName(user.ProcessId) ?? user.Name, "Uses it", $"Process {user.ProcessId}. Enter shows it in the list, where you can close or end it.", () => ShowProcess(user.ProcessId))).ToArray();
            note = found is null ? "There is no such file or folder." : users.Length > 0 ? $"{name} is used by:" : $"No app uses {name} now. What another user or Windows itself holds open, Windows may not tell.";
        }
        catch (Exception ex)
        {
            LogService.Info($"Could not find out who uses a file: {ex.Message}");
            note = $"Windows does not tell who uses {name}: {ex.Message}";
        }

        if (text == SearchText)
        {
            Show(note, users);
        }

        void Show(string message, IReadOnlyList<SearchItem> results)
        {
            (_fileNote, SearchResults) = (message, results);
            OnPropertyChanged(nameof(SearchResults));
            OnPropertyChanged(nameof(SearchNote));
            SelectedSearchResult = results.FirstOrDefault();
        }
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

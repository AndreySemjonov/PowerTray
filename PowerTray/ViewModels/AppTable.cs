using System.Collections.ObjectModel;
using System.Windows.Input;
using PowerTray.Models;

namespace PowerTray.ViewModels;

// The colored list of apps on the Apps and History pages. Its page builds the rows again when another column is chosen.
public sealed class AppTable(ICommand openCommand, Action refresh) : ObservableObject
{
    private AppColumn _sort = AppColumn.Cpu;
    private string _emptyText = string.Empty;
    private bool _hasGain, _hasBattery, _hasNetwork;

    public ObservableCollection<RowItem<AppUsageRow>> Rows { get; } = [];
    public ICommand OpenCommand { get; } = openCommand;
    public ICommand SortCommand => field ??= new RelayCommand(parameter =>
    {
        if (Enum.TryParse(parameter as string, out AppColumn column))
        {
            Sort = column;
            refresh();
        }
    });

    public AppColumn Sort
    {
        get => _sort;
        set
        {
            if (SetProperty(ref _sort, value))
            {
                OnPropertyChanged(nameof(Headers));
            }
        }
    }

    public IReadOnlyDictionary<string, string> Headers => Enum.GetValues<AppColumn>().ToDictionary(column => column.ToString(), column =>
        $"{(column switch { AppColumn.Cpu => "CPU", AppColumn.Gpu => "GPU", _ => column.ToString() })}{(column == Sort ? " ↓" : "")}");

    public string EmptyText { get => _emptyText; private set => SetProperty(ref _emptyText, value); }
    // Columns without any number would only take room.
    public bool HasGain { get => _hasGain; private set => SetProperty(ref _hasGain, value); }
    public bool HasBattery { get => _hasBattery; private set => SetProperty(ref _hasBattery, value); }
    public bool HasNetwork { get => _hasNetwork; private set => SetProperty(ref _hasNetwork, value); }

    public void Show(IReadOnlyList<AppUsageRow> rows, string emptyText = "")
    {
        MainViewModel.UpdateItems(Rows, rows);
        HasGain = rows.Any(row => row.ExtraTimeText.Length > 0);
        HasBattery = rows.Any(row => row.WattHours > 0);
        HasNetwork = rows.Any(row => row.NetworkMegabytes is not null);
        EmptyText = rows.Count == 0 ? emptyText : string.Empty;
    }
}

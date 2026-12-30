using System.Windows.Input;
using PowerTray.Models;
using PowerTray.Services;

namespace PowerTray.ViewModels;

public sealed record PastAlertRow(PastAlert Alert)
{
    public string TimeText => Alert.At.LocalDateTime.Date == DateTime.Today ? $"Today {Alert.At.LocalDateTime:HH:mm}" : $"{Alert.At.LocalDateTime:ddd d MMM HH:mm}";
    public string Title => Alert.Title;
    public string Text => Alert.Text;
}

// What the History tab shows: one day, one bar per day, battery health, or past alerts.
public sealed partial class MainViewModel
{
    private int _historyView;
    private int _historyList;
    private IReadOnlyList<SleepSession> _sleeps = [];
    private string _sleepsEmptyText = string.Empty;
    private string _sleepTip = string.Empty;
    private ICommand? _openHistoryDayCommand;

    // 0 one day, 1 three months, 2 battery health, 3 past alerts.
    public int HistoryView
    {
        get => _historyView;
        set
        {
            if (value >= 0 && SetProperty(ref _historyView, value))
            {
                OnPropertyChanged(nameof(IsHistoryDay));
                OnPropertyChanged(nameof(IsHistoryMonths));
                OnPropertyChanged(nameof(IsHistoryHealth));
                OnPropertyChanged(nameof(IsHistoryAlerts));
                NotifyHistoryTitle();
            }
        }
    }

    public bool IsHistoryDay => HistoryView == 0;
    public bool IsHistoryMonths => HistoryView == 1;
    public bool IsHistoryHealth => HistoryView == 2;
    public bool IsHistoryAlerts => HistoryView == 3;
    public IReadOnlyList<PastAlertRow> PastAlerts => _alertLog.NewestFirst.Select(alert => new PastAlertRow(alert)).ToArray();
    public string PastAlertsText => PastAlerts.Count == 0 ? "PowerTray has not told you anything yet. Settings > Alerts says what it looks for." : string.Empty;

    // The list below the day: 0 apps, 1 sleep.
    public int HistoryList
    {
        get => _historyList;
        set
        {
            if (value >= 0 && SetProperty(ref _historyList, value))
            {
                OnPropertyChanged(nameof(IsHistoryApps));
                OnPropertyChanged(nameof(IsHistorySleep));
            }
        }
    }

    public bool IsHistoryApps => HistoryList == 0;
    public bool IsHistorySleep => HistoryList == 1;

    public string HistoryTitle => HistoryView switch
    {
        1 => "Battery used per day",
        2 => "Battery health",
        3 => "Past alerts",
        _ => SelectedBatteryUsageTitle
    };

    public string HistorySummary => HistoryView switch
    {
        1 => "The last three months, sleep included. Click a day to open it.",
        2 => BatteryHealthTrendText,
        3 => "What PowerTray told you by itself, newest first. The last 100 are kept.",
        _ => SelectedBatteryUsageSummary
    };

    public ICommand OpenHistoryDayCommand => _openHistoryDayCommand ??= new RelayCommand(async parameter =>
    {
        if (parameter is DateOnly date)
        {
            HistoryView = 0;
            await ShowBatteryUsageDayAsync(date.ToDateTime(TimeOnly.MinValue));
        }
    });

    public IReadOnlyList<SleepSession> Sleeps
    {
        get => _sleeps;
        private set => SetProperty(ref _sleeps, value);
    }

    public string SleepsEmptyText
    {
        get => _sleepsEmptyText;
        private set => SetProperty(ref _sleepsEmptyText, value);
    }

    public string SleepTip
    {
        get => _sleepTip;
        private set => SetProperty(ref _sleepTip, value);
    }

    private void NotifyHistoryTitle()
    {
        OnPropertyChanged(nameof(HistoryTitle));
        OnPropertyChanged(nameof(HistorySummary));
    }

    private async Task ShowBatteryUsageDayAsync(DateTime date)
    {
        SelectedBatteryUsageDate = date;
        _ = SelectWholeDayAsync();
        await RefreshSelectedBatteryUsageSnapshotAsync();
    }

    private string DescribeWholeDay(DateTime date)
    {
        if (date >= DateTime.Today.AddDays(1 - BatteryUsageService.RetentionDays))
        {
            return "Click a part of the chart to see only that time.";
        }

        BatteryDay? day = BatteryDays.FirstOrDefault(day => day.Date == DateOnly.FromDateTime(date));
        return $"The chart goes back {BatteryUsageService.RetentionDays} days.{(day is null ? "" : $" Used that day: {day.WattHours:N1} Wh in {AppUsageRow.FormatMinutes(TimeSpan.FromMinutes(day.Minutes))} on battery.")}";
    }

    // Every sleep that ended on this day.
    private async Task LoadSleepsAsync(DateTime date)
    {
        Sleeps = [];
        SleepTip = string.Empty;
        SleepsEmptyText = "Reading the sleep records of Windows...";
        IReadOnlyList<SleepSession> sleeps = await Task.Run(() => SleepReport.Read(new DateTimeOffset(date.AddDays(1 - SleepReport.TipDays)), new DateTimeOffset(date.AddDays(1))));
        if (date == SelectedBatteryUsageDate)
        {
            Sleeps = SleepReport.LongerThanAMoment(sleeps, date);
            SleepTip = SleepReport.Tip(sleeps);
            SleepsEmptyText = Sleeps.Count == 0 ? "Windows has no sleep of a minute or more that ended on this day." : string.Empty;
        }
    }
}

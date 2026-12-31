using System.Windows.Input;
using PowerTray.Models;
using PowerTray.Services;

namespace PowerTray.ViewModels;

// "What to do" on the Apps tab: up to five changes that would save the most battery, each with a button.
public sealed partial class MainViewModel
{
    private static readonly TimeSpan TipsRefreshInterval = TimeSpan.FromMinutes(5);
    private DateTimeOffset _lastTipsRefresh;
    private ICommand? _runTipCommand;

    public sealed record TipRow(string Title, string Detail, string GainText, AlertButton Button);

    public IReadOnlyList<TipRow> Tips { get; private set; } = [];
    public string TipsText { get; private set; } = "Looking at the last 7 days...";

    public ICommand RunTipCommand => _runTipCommand ??= new RelayCommand(parameter =>
    {
        ((AlertButton)parameter!).Run();
        _ = RefreshTipsAsync(force: true);
    });

    private void ShowTips()
    {
        ShowPage(DashboardPage.Apps);
        SelectedUsageView = TipsView;
    }

    private async Task RefreshTipsAsync(bool force = false)
    {
        DateTimeOffset now = DateTimeOffset.Now;
        if (!force && (now - _lastTipsRefresh).Duration() < TipsRefreshInterval)
        {
            return;
        }

        _lastTipsRefresh = now;
        AppUsageHistoryService history = _processStatsService.UsageHistory;
        string[] slowed = [.. _settingsService.Current.EfficiencyModeAppsOnBattery];
        HashSet<string> quiet = QuietApps;
        bool keepsRate = _settingsService.Current.BatteryRefreshRate == 0;
        try
        {
            (IReadOnlyList<SavingTip> tips, TimeSpan onBattery, int days) = await Task.Run(() =>
            {
                (IReadOnlyList<SavingTip> fromUse, TimeSpan used, int count) = SavingTips.FromUse(Grouped(history.GetSlices(now - SavingTips.Period)), now, history.DrainModel, slowed, quiet);
                string sleep = SleepReport.Tip(SleepReport.Read(now.AddDays(-SleepReport.TipDays), now));
                int rate = keepsRate ? ScreenRefreshRate.LowerRates().FirstOrDefault(lower => lower >= SavingRefreshRate) : 0;
                return (SavingTips.Best(
                [
                    .. fromUse,
                    sleep.Length == 0 ? null : new(SavingTipKind.Sleep, "Lose less battery in sleep", sleep),
                    rate == 0 ? null : new(SavingTipKind.RefreshRate, $"Use {rate} Hz on battery", "The screen draws fewer pictures per second, which needs less power. How much is different for every screen.", Value: rate),
                    SavingTips.FromStartup(StartupCosts.Match(StartupApps.ReadAll(), StartupCosts.Read()?.Programs ?? []))
                ]), used, count);
            });
            Tips = tips.Select(tip => new TipRow(tip.Title, tip.Detail, tip.GainText, ButtonFor(tip, slowed))).ToArray();
            TipsText = onBattery < SavingTips.MinOnBattery
                ? $"What the apps cost needs at least an hour on battery in the last 7 days{(IsBackgroundRecordingEnabled ? "" : ", and background readings (Settings > General)")}."
                : $"From {AppUsageRow.FormatMinutes(onBattery)} on battery on {days} {(days == 1 ? "day" : "days")} in the last week. The minutes are battery time per day.{(history.DrainModel.Learned() is null ? " Learn now on the Live tab makes them more exact." : "")}";
        }
        catch (Exception ex)
        {
            LogService.Error(ex, "Could not look for ways to save battery.");
            TipsText = "Could not read the last 7 days. The log says why.";
        }

        OnPropertyChanged(nameof(Tips));
        OnPropertyChanged(nameof(TipsText));
    }

    private AlertButton ButtonFor(SavingTip tip, IReadOnlyCollection<string> slowed) => tip.Kind switch
    {
        SavingTipKind.CloseWhenAway or SavingTipKind.SlowOnBattery when !slowed.Contains(tip.App, StringComparer.OrdinalIgnoreCase) =>
            new("Slow on battery", "Efficiency mode whenever the laptop is on battery: slower, and with less power", () => ToggleEfficiencyOnBatteryCommand.Execute(new AppUsageRow(tip.App, 0, 0, TimeSpan.Zero, 0, 0, true))),
        SavingTipKind.CloseWhenAway => new("Show", "Open the page of this app", () => ShowUsage(UsagePeriods[^1], tip.App)),
        SavingTipKind.Brightness => new($"Set {tip.Value}%", "Windows remembers one brightness for battery and one for the charger", () => SetTipBrightness(tip.Value)),
        SavingTipKind.RefreshRate => new($"Use {tip.Value} Hz", "Your own rate comes back with the charger. Settings > Battery turns it off again.", () =>
        {
            _settingsService.Current.BatteryRefreshRate = tip.Value;
            _settingsService.Save(_settingsService.Current);
            UpdateRefreshRate(Battery.IsPluggedIn, force: true);
            Notify($"The screen uses {tip.Value} Hz on battery.");
        }),
        SavingTipKind.Startup => new("Show", "Open the startup apps, where you can turn it off", () =>
        {
            SystemViewIndex = (int)SystemView.Startup;
            ShowPage(DashboardPage.System);
        }),
        _ => new("Show", "Open the sleeps on the History tab", () =>
        {
            HistoryView = 1;
            HistoryList = 2;
            ShowPage(DashboardPage.History);
        })
    };

    private void SetTipBrightness(int percent)
    {
        if (Battery.IsPluggedIn)
        {
            Notify("Click this again on battery: Windows remembers one brightness for the charger and one for battery.");
            return;
        }

        _ = Task.Run(() => ScreenBrightness.Set(percent));
        Notify($"Screen brightness {percent}%. Windows remembers it for battery.");
    }
}

using System.Windows.Input;
using PowerTray.Models;
using PowerTray.Services;

namespace PowerTray.ViewModels;

// "Learn now" on the Live tab: PowerTray changes the brightness and the CPU load itself to learn the watts of this PC.
public sealed partial class MainViewModel
{
    private const int LowestLessonBattery = 25;
    private readonly CpuLoad _cpuLoad = new();
    private DrainLesson? _lesson;
    private ICommand? _toggleLessonCommand;

    public bool IsLessonRunning => _lesson is not null;
    // Both need steady readings, so nothing may change by itself meanwhile.
    public bool IsMeasuring => IsAppTestRunning || IsPcTestRunning;
    // PowerTray itself makes the watts then, not the apps.
    private bool IsPcTestRunning => IsLessonRunning || IsCpuTestRunning;
    public bool IsLessonVisible => IsPcTestRunning || (RemainingWattHours > 0 && _processStatsService.UsageHistory.DrainModel.Learned() is null);
    public string LessonButtonText => IsPcTestRunning ? "Stop" : "Learn now";

    public ICommand ToggleLessonCommand => _toggleLessonCommand ??= new RelayCommand(() =>
    {
        if (IsCpuTestRunning)
        {
            _ = EndCpuTestAsync("The CPU test was stopped.");
            return;
        }

        if (IsLessonRunning)
        {
            EndLesson("Learning stopped.");
            return;
        }

        string? reason = Battery.IsPluggedIn ? "Unplug the charger first: PowerTray learns the watts on battery."
            : Battery.Percentage < LowestLessonBattery ? $"Learning needs at least {LowestLessonBattery}% battery."
            : IsAppTestRunning ? "Wait until the app test is done."
            : IsSavingBattery ? "Turn off Save battery first: learning changes the brightness."
            : ScreenBrightness.IsOff ? "The screen has to be on."
            : null;
        if (reason is not null)
        {
            Notify(reason);
            return;
        }

        _lesson = new DrainLesson(DateTimeOffset.Now);
        SaveBrightnessBeforeLesson((int?)ScreenBrightness.Percent);
        ApplyLessonStep();
        Notify($"Learning this PC for {DrainLesson.Length.TotalMinutes:N0} minutes. Leave it alone: the screen brightness and the CPU load change by themselves.");
        OnMeasuringChanged();
        RefreshProcesses();
    });

    private void ObserveLesson(bool pluggedIn, DateTimeOffset now)
    {
        if (_lesson is not { } lesson || !lesson.Observe(now, pluggedIn, _processStatsService.UsageHistory.GetSlices))
        {
            return;
        }

        if (lesson.Current is not null)
        {
            ApplyLessonStep();
        }
        else if (lesson.IsStopped)
        {
            EndLesson("Learning stopped: it needs the PC awake and on battery.");
        }
        else if (lesson.Teach(_processStatsService.UsageHistory.DrainModel) is { } model)
        {
            _processStatsService.UsageHistory.Teach(model);
            EndLesson($"Done. {model.Describe()}");
        }
        else
        {
            EndLesson("Not learned: the watts did not follow the brightness and the CPU load. Try again when the PC is quiet.");
        }
    }

    private void ApplyLessonStep()
    {
        DrainLesson.Step step = _lesson!.Current!.Value;
        _cpuLoad.Set(step.CpuLoad);
        if (_settingsService.Current.BrightnessBeforeLesson is not null)
        {
            Task.Run(() => ScreenBrightness.Set(step.Brightness));
        }
    }

    private void EndLesson(string? message)
    {
        if (!IsLessonRunning)
        {
            return;
        }

        _lesson = null;
        _cpuLoad.Dispose();
        if (_settingsService.Current.BrightnessBeforeLesson is { } brightness)
        {
            // Waits: at the end of the program nothing would put it back.
            if (Task.Run(() => ScreenBrightness.Set(brightness)).Wait(TimeSpan.FromSeconds(3)))
            {
                SaveBrightnessBeforeLesson(null);
            }
        }

        if (message is not null)
        {
            LogService.Info(message);
            Notify(message);
            OnMeasuringChanged();
            RefreshProcesses();
        }
    }

    // In the settings, so that a crash during the lesson does not leave the screen dark.
    private void SaveBrightnessBeforeLesson(int? brightness)
    {
        _settingsService.Current.BrightnessBeforeLesson = brightness;
        _settingsService.Save(_settingsService.Current);
    }

    private async Task RestoreBrightnessAfterLessonAsync()
    {
        if (_settingsService.Current.BrightnessBeforeLesson is { } brightness)
        {
            LogService.Info("The last lesson did not end properly: the screen brightness goes back.");
            await Task.Run(() => ScreenBrightness.Set(brightness));
            SaveBrightnessBeforeLesson(null);
        }
    }

    // Once ever: without it the watts of the apps stay a rule of thumb.
    private void RemindToLearn()
    {
        if (_settingsService.Current.LearnReminderShown || !IsLessonVisible || IsMeasuring || Battery.Percentage < LowestLessonBattery)
        {
            return;
        }

        _settingsService.Current.LearnReminderShown = true;
        _settingsService.Save(_settingsService.Current);
        ShowAlert(new Alert(
            "Better numbers on battery",
            $"PowerTray does not know yet what the apps really cost on this PC. Learning takes {DrainLesson.Length.TotalMinutes:N0} minutes on battery without you: the screen brightness and the CPU load change by themselves.",
            TimeSpan.FromMinutes(1),
            [new("Learn now", "Start it now and leave the PC alone. Later you find it on the Live tab.", () => ToggleLessonCommand.Execute(null)), new("Not now", "Later you find it on the Live tab", () => { })]));
    }
}

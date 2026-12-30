using System.Windows.Input;
using PowerTray.Services;

namespace PowerTray.ViewModels;

// "Learn now" on the Now tab: PowerTray changes the brightness and the CPU load itself to learn the watts of this PC.
public sealed partial class MainViewModel
{
    private const int LowestLessonBattery = 25;
    private readonly CpuLoad _cpuLoad = new();
    private DrainLesson? _lesson;
    // shortcut: a crash during the lesson leaves the brightness changed, save it in the settings if that ever happens.
    private int? _brightnessBeforeLesson;
    private ICommand? _toggleLessonCommand;

    public bool IsLessonRunning => _lesson is not null;
    // Both need steady readings, so nothing may change by itself meanwhile.
    public bool IsMeasuring => IsAppTestRunning || IsLessonRunning;
    public bool IsLessonVisible => IsLessonRunning || (RemainingWattHours > 0 && _processStatsService.UsageHistory.DrainModel.Learned() is null);
    public string LessonButtonText => IsLessonRunning ? "Stop" : "Learn now";

    public ICommand ToggleLessonCommand => _toggleLessonCommand ??= new RelayCommand(() =>
    {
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
        _brightnessBeforeLesson = (int?)ScreenBrightness.Percent;
        ApplyLessonStep();
        Notify($"Learning this PC for {DrainLesson.Length.TotalMinutes:N0} minutes. Leave it alone: the screen brightness and the CPU load change by themselves.");
        OnMeasuringChanged();
        RefreshNowApps(DateTimeOffset.Now);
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
        if (_brightnessBeforeLesson is not null)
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
        if (_brightnessBeforeLesson is { } brightness)
        {
            // Waits: at the end of the program nothing would put it back.
            Task.Run(() => ScreenBrightness.Set(brightness)).Wait(TimeSpan.FromSeconds(3));
        }

        if (message is not null)
        {
            LogService.Info(message);
            Notify(message);
            OnMeasuringChanged();
            RefreshNowApps(DateTimeOffset.Now);
        }
    }
}

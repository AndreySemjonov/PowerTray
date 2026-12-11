using System.Reflection;
using System.Collections;
using System.IO;
using System.Text.Json;
using System.Windows.Threading;
using PowerTray.Models;
using PowerTray.Services;
using PowerTray.ViewModels;

internal static class Program
{
    [STAThread]
    private static int Main()
    {
        string fixtureRoot = Path.Combine(Path.GetTempPath(), "PowerTrayMonitoringChecks-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(fixtureRoot);
        try
        {
            return RunChecks(Path.Combine(fixtureRoot, "settings.json"));
        }
        finally
        {
            File.Delete(Path.Combine(fixtureRoot, "settings.json"));
            Directory.Delete(fixtureRoot);
        }
    }

    private static int RunChecks(string settingsPath)
    {
        int failures = 0;
        var settings = new SettingsService(settingsPath);
        settings.Current.CctkPath = Path.Combine(Path.GetDirectoryName(settingsPath)!, "no-cctk.exe");
        using var dimmer = new ScreenDimmerService(settings);
        using var themes = new WindowsThemeAutomationService(settings);
        var sensors = new SensorService(settings);
        var processes = new ProcessStatsService();
        var history = new BatteryUsageService();
        var viewModel = new MainViewModel(settings, new CctkService(settings), new BatteryService(),
            sensors, processes, new WindowsPowerModeService(), history, null!, dimmer, themes);

        try
        {
            Check("new and existing settings default background readings to off",
                !settings.Current.EnableBackgroundReadings && !JsonSerializer.Deserialize<AppSettings>("{}")!.EnableBackgroundReadings);
            SetBusy(true);
            viewModel.Start(allowStartupElevation: false);
            var timer = (DispatcherTimer)Field(viewModel, "_timer")!;
            Check("hidden dashboard with background readings off has no polling timer", !timer.IsEnabled && viewModel.IsMonitoringPaused);

            SetBusy(false);
            Task pausedRefresh = (Task)typeof(MainViewModel).GetMethod("RefreshAsync", BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(viewModel, null)!;
            Check("paused refresh returns without collecting sensors, processes or history",
                pausedRefresh.IsCompletedSuccessfully && !(bool)Field(history, "_loaded")! &&
                ((ICollection)Field(viewModel, "_samples")!).Count == 0 && viewModel.StatusMessage == "Ready");

            SetBusy(true);
            viewModel.IsDashboardVisible = true;
            Check("opening dashboard starts live sampling", timer.IsEnabled && !viewModel.IsMonitoringPaused && timer.Interval == TimeSpan.FromSeconds(2));
            viewModel.ShowUsageDetailsCommand.Execute(null);
            Check("visible diagnostics use one-second sampling", timer.IsEnabled && timer.Interval == TimeSpan.FromSeconds(1));
            viewModel.IsDashboardVisible = false;
            Check("closing diagnostics stops polling when background is off", !timer.IsEnabled);

            viewModel.ToggleBackgroundRecordingCommand.Execute(null);
            Check("enabling background readings starts hidden sampling", timer.IsEnabled && viewModel.IsBackgroundRecordingEnabled && timer.Interval == TimeSpan.FromSeconds(2));
            Check("tray toggle saves enabled preference", new SettingsService(settingsPath).Load().EnableBackgroundReadings);
            viewModel.IsDashboardVisible = true;
            viewModel.ToggleBackgroundRecordingCommand.Execute(null);
            Check("turning background off preserves visible live readings", timer.IsEnabled && !viewModel.IsBackgroundRecordingEnabled);

            // These real resources are unopened; releasing them must also reset their sampling baselines.
            SetField(history, "_lastRecordTime", DateTimeOffset.Now.AddMinutes(-5));
            var provider = Field(sensors, "_libreHardwareMonitorProvider")!;
            SetField(provider, "_computer", new LibreHardwareMonitor.Hardware.Computer());
            var counters = (IDictionary)Field(processes, "_gpuCounters")!;
            counters.Add("fixture", new System.Diagnostics.PerformanceCounter());
            SetBusy(false);
            viewModel.IsDashboardVisible = false;
            Check("pause releases sensor connection and GPU counters", Field(provider, "_computer") is null && counters.Count == 0);
            Check("pause clears battery activity baseline", Field(history, "_lastRecordTime") is null);
            Check("deliberate pause is marked as missing data instead of sleep", PausedGapIsMissing());
            Check("disabled preference survives restart", !new SettingsService(settingsPath).Load().EnableBackgroundReadings);

            // Saving from Settings uses the same live timer configuration.
            SetBusy(true);
            settings.Current.EnableBackgroundReadings = true;
            settings.Save(settings.Current);
            viewModel.ReloadSettings();
            Check("saved settings resume background sampling", timer.IsEnabled && viewModel.IsBackgroundRecordingEnabled);
            viewModel.Stop();
            Check("stopping app stops timer even with background enabled", !timer.IsEnabled);
            viewModel.Start(allowStartupElevation: false);
            Check("starting with enabled preference resumes sampling", timer.IsEnabled);
        }
        finally
        {
            SetBusy(false);
            viewModel.Stop();
        }

        return failures == 0 ? 0 : 1;

        void SetBusy(bool busy) => SetField(viewModel, "_isRefreshing", busy);
        void Check(string name, bool passed)
        {
            Console.WriteLine($"{(passed ? "PASS" : "FAIL")} {name}");
            if (!passed) failures++;
        }
    }

    private static object? Field(object target, string name) => target.GetType().GetField(name, BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(target);
    private static void SetField(object target, string name, object value) => target.GetType().GetField(name, BindingFlags.Instance | BindingFlags.NonPublic)!.SetValue(target, value);

    private static bool PausedGapIsMissing()
    {
        Type sampleType = typeof(BatteryUsageService).GetNestedType("BatteryUsageSample", BindingFlags.NonPublic)!;
        Array samples = Array.CreateInstance(sampleType, 2);
        DateTimeOffset start = DateTimeOffset.Now.Date.AddHours(1);
        for (int index = 0; index < 2; index++)
        {
            object sample = Activator.CreateInstance(sampleType)!;
            sampleType.GetProperty("Timestamp")!.SetValue(sample, start.AddHours(index));
            sampleType.GetProperty("BatteryPercent")!.SetValue(sample, 80 - index);
            sampleType.GetProperty("FollowsMonitoringPause")!.SetValue(sample, index == 1);
            samples.SetValue(sample, index);
        }

        var result = ((BatteryUsageBucketKind Kind, int Percent))typeof(BatteryUsageService)
            .GetMethod("InferGapBucket", BindingFlags.Static | BindingFlags.NonPublic)!
            .Invoke(null, [samples, start.AddMinutes(15), start.AddMinutes(30)])!;
        return result.Kind == BatteryUsageBucketKind.Missing;
    }
}

using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using PowerTray.Models;
using PowerTray.Services;
using PowerTray.ViewModels;
using PowerTray.Views;

namespace PowerTray;

public partial class App : System.Windows.Application
{
    private const string SingleInstanceMutexName = @"Local\PowerTray.SingleInstance";
    private const string ShowDashboardEventName = @"Local\PowerTray.ShowDashboard";

    private TrayIconManager? _trayIconManager;
    private MainViewModel? _mainViewModel;
    private ScreenDimmerService? _screenDimmerService;
    private WindowsThemeAutomationService? _windowsThemeAutomationService;
    private Mutex? _singleInstanceMutex;
    private EventWaitHandle? _showDashboardEvent;
    private RegisteredWaitHandle? _showDashboardWaitHandle;

    protected override async void OnStartup(StartupEventArgs e)
    {
        if (e.Args.FirstOrDefault() == "--run-cctk")
        {
            int exitCode = await CctkService.RunElevatedCommandChildAsync(e.Args);
            Shutdown(exitCode);
            return;
        }

        if (e.Args.FirstOrDefault() == "--apply-charge-range")
        {
            Shutdown(await CctkService.RunElevatedChargeRangeChildAsync(e.Args));
            return;
        }

        bool forceMinimized = e.Args.Contains("--minimized", StringComparer.OrdinalIgnoreCase);
        if (!TryAcquireSingleInstance())
        {
            if (!forceMinimized)
            {
                SignalExistingInstance();
            }

            _singleInstanceMutex?.Dispose();
            _singleInstanceMutex = null;
            Shutdown();
            return;
        }

        CrashRestart.Register();
        ShutdownMode = ShutdownMode.OnExplicitShutdown;
        // The graphics card costs about 80 MB more memory, so only the dashboard with its moving graphs uses it, while it is open.
        RenderOptions.ProcessRenderMode = RenderMode.SoftwareOnly;
        base.OnStartup(e);
        AppDomain.CurrentDomain.UnhandledException += (_, args) => LogService.Error($"PowerTray crashed.{Environment.NewLine}{args.ExceptionObject}");
        DispatcherUnhandledException += (_, args) =>
        {
            // Before the tray icon exists there is nothing to keep running: let startup fail.
            if (_trayIconManager is not null)
            {
                LogService.Error(args.Exception, "Unexpected error.");
                args.Handled = true;
            }
        };

        var settingsService = new SettingsService();
        settingsService.Load();
        ThemeService.Apply(settingsService.Current.Theme);
        var startupService = new StartupService();
        RefreshStartupRegistration(startupService);
        var cctkService = new CctkService(settingsService);
        var batteryService = new BatteryService();
        var processStatsService = new ProcessStatsService();
        var sensorService = new SensorService(settingsService);
        var windowsPowerModeService = new WindowsPowerModeService();
        var batteryUsageService = new BatteryUsageService();
        var windowsBatteryUsageService = new ElevatedWindowsBatteryUsageService();
        _screenDimmerService = new ScreenDimmerService(settingsService, () => ScreenBrightness.IsOff ? null : ScreenBrightness.Percent, ScreenBrightness.Set, showPicture: ScreenColorEffect.Show, readIdle: () => PcSleep.IsScreenNeeded ? TimeSpan.Zero : PcSleep.Idle);
        _screenDimmerService.ApplySettings();
        _windowsThemeAutomationService = new WindowsThemeAutomationService(settingsService);

        _mainViewModel = new MainViewModel(settingsService, cctkService, batteryService, sensorService, processStatsService, windowsPowerModeService, batteryUsageService, windowsBatteryUsageService, _screenDimmerService, _windowsThemeAutomationService);
        SettingsViewModel CreateSettings()
        {
            var settingsViewModel = new SettingsViewModel(settingsService, startupService, async () =>
            {
                await _windowsThemeAutomationService.RefreshCurrentWifiAsync();
                return _windowsThemeAutomationService.CurrentWifiSsid;
            });
            settingsViewModel.Saved += (_, _) =>
            {
                ThemeService.Apply(settingsService.Current.Theme);
                _screenDimmerService.ApplySettings();
                _mainViewModel.ReloadSettings();
            };
            return settingsViewModel;
        }

        GuideWindow CreateGuide(SettingsViewModel settings) => new(settings, () => _mainViewModel.ToggleLessonCommand.Execute(null));

        _trayIconManager = new TrayIconManager(_mainViewModel, () =>
        {
            SettingsViewModel settingsViewModel = CreateSettings();
            var window = new SettingsWindow(settingsViewModel);
            window.GuideRequested += (_, _) =>
            {
                GuideWindow guide = CreateGuide(settingsViewModel);
                guide.Owner = window;
                guide.ShowDialog();
            };
            window.CpuTestRequested += (_, _) => _mainViewModel.StartCpuTestCommand.Execute(null);
            return window;
        }, () => new DimmerWindow(new DimmerViewModel(_screenDimmerService)), () =>
        {
            var viewModel = new WindowsThemeSettingsViewModel(settingsService, _windowsThemeAutomationService!);
            var window = new WindowsThemeSettingsWindow(viewModel);
            viewModel.Saved += (_, _) =>
            {
                ThemeService.Apply(settingsService.Current.Theme);
                _mainViewModel.ReloadSettings();
            };
            return window;
        });

        _trayIconManager.Show();
        _windowsThemeAutomationService.Start();
        RegisterSingleInstanceSignal();

        bool isBackgroundLaunch = forceMinimized || settingsService.Current.StartMinimized;
        _mainViewModel.Start(allowStartupElevation: !isBackgroundLaunch);
        processStatsService.Sites.Update(settingsService.Current.ShowBrowserSites);
        if (settingsService.Current.IsOn(Feature.StartupCosts))
        {
            _ = Task.Run(StartupCosts.WatchAsync);
        }

        if (e.Args.Contains(CrashRestart.Argument))
        {
            _mainViewModel.TellRestarted();
        }

        if (settingsService.IsNew)
        {
            SettingsViewModel firstSettings = CreateSettings();
            firstSettings.EnableBackgroundReadings = true;
            GuideWindow guide = CreateGuide(firstSettings);
            guide.Closed += (_, _) =>
            {
                settingsService.Save(settingsService.Current); // Also when it was skipped: it comes only once.
                _trayIconManager?.ShowDashboard();
            };
            guide.Show();
        }
        else if (!settingsService.Current.StartMinimized && !forceMinimized)
        {
            _trayIconManager.ShowDashboard();
        }
    }

    protected override void OnExit(ExitEventArgs e)
    {
        _showDashboardWaitHandle?.Unregister(null);
        _showDashboardEvent?.Dispose();
        _mainViewModel?.Stop();
        _trayIconManager?.Dispose();
        _screenDimmerService?.Dispose();
        _windowsThemeAutomationService?.Dispose();
        _singleInstanceMutex?.ReleaseMutex();
        _singleInstanceMutex?.Dispose();
        base.OnExit(e);
    }

    private bool TryAcquireSingleInstance()
    {
        _singleInstanceMutex = new Mutex(initiallyOwned: true, SingleInstanceMutexName, out bool createdNew);
        return createdNew;
    }

    private void RegisterSingleInstanceSignal()
    {
        _showDashboardEvent = new EventWaitHandle(initialState: false, EventResetMode.AutoReset, ShowDashboardEventName);
        _showDashboardWaitHandle = ThreadPool.RegisterWaitForSingleObject(
            _showDashboardEvent,
            (_, _) => Dispatcher.BeginInvoke(() => _trayIconManager?.ShowDashboard()),
            state: null,
            millisecondsTimeOutInterval: -1,
            executeOnlyOnce: false);
    }

    private static void SignalExistingInstance()
    {
        try
        {
            using EventWaitHandle showDashboardEvent = EventWaitHandle.OpenExisting(ShowDashboardEventName);
            showDashboardEvent.Set();
        }
        catch (WaitHandleCannotBeOpenedException)
        {
        }
        catch (Exception ex)
        {
            LogService.Error(ex, "Failed to signal existing PowerTray instance.");
        }
    }

    private static void RefreshStartupRegistration(StartupService startupService)
    {
        try
        {
            startupService.RefreshEnabledRegistration();
        }
        catch (Exception ex)
        {
            LogService.Error(ex, "Failed to refresh startup registration.");
        }
    }
}

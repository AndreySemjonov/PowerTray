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
        LogService.AppDataRoot = fixtureRoot; // Not the user's real log and history.
        try
        {
            return RunChecks(Path.Combine(fixtureRoot, "settings.json"));
        }
        finally
        {
            Directory.Delete(fixtureRoot, recursive: true);
        }
    }

    private static int RunChecks(string settingsPath)
    {
        // By way of the file, like a real restart.
        DashboardView AfterRestart(DashboardView left)
        {
            string path = Path.Combine(Path.GetDirectoryName(settingsPath)!, "view.json");
            var before = new SettingsService(path);
            before.Current.DashboardView = left;
            before.Save(before.Current);
            var after = new SettingsService(path);
            after.Load();
            using var ownDimmer = new ScreenDimmerService(after);
            using var ownThemes = new WindowsThemeAutomationService(after);
            var restarted = new MainViewModel(after, new CctkService(after), new BatteryService(), new SensorService(after), new ProcessStatsService(Path.GetDirectoryName(path)),
                new WindowsPowerModeService(), new BatteryUsageService(Path.GetDirectoryName(path)), null!, ownDimmer, ownThemes);
            restarted.RememberDashboard(new WindowPlace(1, 2, 3, 4, false));
            return new SettingsService(path).Load().DashboardView!;
        }

        int failures = 0;
        var settings = new SettingsService(settingsPath);
        settings.Current.CctkPath = Path.Combine(Path.GetDirectoryName(settingsPath)!, "no-cctk.exe");
        using var dimmer = new ScreenDimmerService(settings);
        using var themes = new WindowsThemeAutomationService(settings);
        var sensors = new SensorService(settings);
        var processes = new ProcessStatsService(Path.GetDirectoryName(settingsPath));
        var history = new BatteryUsageService(Path.GetDirectoryName(settingsPath));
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
            Check("opening dashboard starts live sampling", timer.IsEnabled && !viewModel.IsMonitoringPaused && timer.Interval == TimeSpan.FromSeconds(viewModel.Battery.IsPluggedIn ? 1 : 2));
            viewModel.ShowUsageDetailsCommand.Execute(null);
            Check("visible diagnostics use one-second sampling", timer.IsEnabled && timer.Interval == TimeSpan.FromSeconds(1));
            viewModel.IsDashboardVisible = false;
            Check("closing diagnostics stops polling when background is off", !timer.IsEnabled);

            SetField(viewModel, "_appTest", new AppTest("fixture", DateTimeOffset.Now));
            viewModel.IsDashboardVisible = true;
            viewModel.ShowUsageDetailsCommand.Execute(null);
            Check("an app test reads at one steady speed, whatever is open", timer.IsEnabled && timer.Interval == TimeSpan.FromSeconds(2));
            viewModel.IsDashboardVisible = false;
            Check("an app test goes on with the dashboard closed", timer.IsEnabled && !viewModel.IsMonitoringPaused);
            viewModel.ToggleAppTestCommand.Execute(null);
            Check("stopping the test stops the readings again", !timer.IsEnabled && viewModel.IsMonitoringPaused);

            viewModel.ToggleBackgroundRecordingCommand.Execute(null);
            Check("enabling background readings starts hidden sampling", timer.IsEnabled && viewModel.IsBackgroundRecordingEnabled && timer.Interval == TimeSpan.FromSeconds(2));
            Check("tray toggle saves enabled preference", new SettingsService(settingsPath).Load().EnableBackgroundReadings);
            viewModel.IsDashboardVisible = true;
            viewModel.ToggleBackgroundRecordingCommand.Execute(null);
            Check("turning background off preserves visible live readings", timer.IsEnabled && !viewModel.IsBackgroundRecordingEnabled);

            // Pausing must reset the sampling baselines.
            var provider = Field(sensors, "_builtInProvider")!;
            SetField(provider, "_previousEnergy", (1L, 1L));
#pragma warning disable CS0618 // The public way to get one reads live GPU counters, which CI machines may not have.
            SetField(processes, "_previousGpuSamples", new System.Diagnostics.InstanceDataCollection("fixture"));
#pragma warning restore CS0618
            SetBusy(false);
            viewModel.IsDashboardVisible = false;
            Check("a minimized window keeps its tab", viewModel.IsUsageDetailsVisible && !viewModel.IsLivePageVisible);
            Check("pause clears sensor and GPU baselines", Field(provider, "_previousEnergy") is null && Field(processes, "_previousGpuSamples") is null);
            Check("deliberate pause is marked as missing data instead of sleep", PausedGapIsMissing());
            Check("disabled preference survives restart", !new SettingsService(settingsPath).Load().EnableBackgroundReadings);

            var left = new DashboardView
            {
                LiveGraphShare = 0.7, AppsGraphShare = 0.6, HistoryGraphShare = 0.4, LiveCard = "Disk", LiveCardPart = "D:", SecondCard = "CPU", SecondCardPart = "", IsOverallCpu = true, LivePeriod = 1, ProcessSort = ProcessColumn.Memory, IsProcessSortAscending = true,
                IsProcessDetailsOpen = true, ExpandedProcesses = [ProcessRows.BackgroundKey], UsageCard = "GPU", UsageSort = AppColumn.Busy, UsagePeriod = 3, UsageList = 1, UsageOnBatteryOnly = true,
                UsageAwayOnly = true, AppPage = 2, HistoryCard = "CPU", HistorySort = AppColumn.Memory, History = 1, HistoryList = 4, System = SystemView.Programs
            };
            Check("the pages look the same after a restart", JsonSerializer.Serialize(AfterRestart(left)) == JsonSerializer.Serialize(left));
            Check("a view changed by hand falls back to what exists", AfterRestart(new DashboardView { LiveGraphShare = 7, LivePeriod = 9, UsagePeriod = -1, History = 9, ProcessSort = (ProcessColumn)99 })
                is { LiveGraphShare: 0.9, LivePeriod: 0, UsagePeriod: 0, History: 0, ProcessSort: ProcessColumn.Watts });

            CommandResult notConfigured = viewModel.ApplyBatteryPresetAsync(BatteryPreset.Health).Result;
            Check("a failed battery mode change is reported as a failure", !notConfigured.Success && notConfigured.Message.Contains("not configured"));
            Check("Windows battery report: names, decimal commas, thousands and invalid rows", BatteryReportIsParsed());
            var wifi = new WindowsThemeSettingsViewModel(settings, themes);
            wifi.WifiRules.Add(new WindowsThemeWifiRuleViewModel("unsaved", null, null, null, WifiDellThermalAction.DoNotChange, WifiDellThermalAction.DoNotChange));
            themes.ApplySettings();
            Check("a network or charger change keeps unsaved Wi-Fi rules", wifi.WifiRules.Any(rule => rule.Ssid == "unsaved"));
            wifi.WifiRules.Clear();
            settings.Current.WindowsThemeWifiRules.Add(new WindowsThemeWifiRule { Ssid = "saved elsewhere" });
            themes.ApplySettings();
            Check("without edits the Wi-Fi window follows rules saved elsewhere", wifi.WifiRules.Any(rule => rule.Ssid == "saved elsewhere"));
            wifi.Detach();
            settings.Current.WindowsThemeWifiRules.Clear();

            Check("saving from Settings keeps every setting", SettingsSurviveSave());
            Check("Settings saves what was changed in it, and only that", OnlyChangesAreSaved());
            Check("the Settings window can be opened", SettingsWindowOpens());
            foreach ((string name, bool passed) in FeaturePageChecks())
            {
                Check(name, passed);
            }

            foreach ((string name, bool passed) in SaveBatteryChecks().Concat(DimmerByItselfChecks()))
            {
                Check(name, passed);
            }

            settings.Current.ShowAppsTab = settings.Current.ShowTopDrain = settings.Current.EnableScreenDimmer = false;
            viewModel.ShowUsageDetailsCommand.Execute(null);
            viewModel.ReloadSettings();
            Check("hiding the open tab goes back to Live", !viewModel.ShowAppsTab && viewModel.IsLivePageVisible);
            settings.Current.ShowAppsTab = settings.Current.ShowTopDrain = true;
            object? Do(string method, params object?[] arguments) => typeof(MainViewModel).GetMethod(method, BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(viewModel, arguments);
            viewModel.ShowUsageDetailsCommand.Execute(null);
            object? graph = viewModel.UsageGraph;
            Do("RefreshUsagePeriod", false);
            var waited = System.Diagnostics.Stopwatch.StartNew();
            while (ReferenceEquals(graph, viewModel.UsageGraph) && waited.Elapsed < TimeSpan.FromSeconds(10))
            {
                Dispatcher.CurrentDispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle);
                Thread.Sleep(10);
            }

            Check("the Apps tab refreshes by itself, away from the window's thread", graph is not null && !ReferenceEquals(graph, viewModel.UsageGraph));
            SetField(viewModel, "_historyToday", DateTime.Today.AddDays(-1));
            SetField(viewModel, "_historyDate", DateTime.Today.AddDays(-1));
            Do("RefreshHistoryAsync", false);
            bool followsToday = viewModel.HistoryDateText == "Today";
            SetField(viewModel, "_historyToday", DateTime.Today.AddDays(-1));
            SetField(viewModel, "_historyDate", DateTime.Today.AddDays(-3));
            Do("RefreshHistoryAsync", false);
            Check("after midnight Today moves on, another chosen day stays", followsToday && viewModel.HistoryDateText == DateTime.Today.AddDays(-3).ToString("ddd d MMM"));
            SetField(viewModel, "_historyDate", DateTime.Today);
            viewModel.ShowSystemCommand.Execute(null);
            bool wasOnSystem = viewModel.IsSystemPageVisible;
            settings.Current.ShowSystemTab = false;
            viewModel.ReloadSettings();
            Check("hiding the System tab goes back to Live too", wasOnSystem && !viewModel.IsSystemPageVisible && viewModel.IsLivePageVisible);
            settings.Current.ShowSystemTab = true;

            void Keep(string app, double watts, bool byItself) => typeof(MainViewModel).GetMethod("KeepMeasurement", BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(viewModel, [new AppTestResult(app, DateTime.Today, "", watts, byItself)]);
            Keep("A", 1, true);
            Keep("A", 2, true);
            Keep("B", 3, false);
            Keep("B", 9, true);
            Check("measured apps: the newest of each, but a test wins", new SettingsService(settingsPath).Load().AppTestResults.Select(result => result.Watts).SequenceEqual([2.0, 3.0])
                && System.Text.Json.JsonSerializer.Deserialize<AppTestResult>("{\"App\":\"C\",\"Date\":\"2026-12-30\",\"Text\":\"old\"}")!.WattsText == "" && viewModel.MeasuredApps[0].App == "B");
            Check("the tray text fits in what Windows shows", viewModel.TrayText.StartsWith("PowerTray: ") && viewModel.TrayText.Length <= 127);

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

    // Gives every simple setting another value than its default, then lets the Settings window build what it would save.
    private static bool SettingsSurviveSave()
    {
        var service = new SettingsService(Path.Combine(LogService.AppDataRoot, "all-settings.json"));
        foreach (PropertyInfo property in typeof(AppSettings).GetProperties())
        {
            object? changed = property.GetValue(service.Current) switch
            {
                bool value => !value,
                int value => value + 1,
                double value => value + 1,
                string value => value + "x",
                Enum value => Enum.GetValues(value.GetType()).Cast<object>().First(other => !other.Equals(value)),
                _ => null
            };
            if (changed is not null)
            {
                property.SetValue(service.Current, changed);
            }
        }

        service.Current.EnableScreenDimmer = service.Current.ExtendBrightnessKeysWithDimmer = true; // The second needs the first.
        service.Current.DashboardPlace = new WindowPlace(1, 2, 3, 4, true);
        service.Current.DashboardView = new DashboardView { LiveGraphShare = 0.7 };
        service.Current.SmallWindowPlace = new WindowPlace(5, 6, 7, 8, false);
        service.Current.AppRules = [new AppRule("App", 2, WindowsPowerMode.BestPerformance, Priority: 0x4000)];
        service.Current.BeforeAppPlan = new BeforeAppPlan("App", WindowsPowerMode.BestPerformance, WindowsPowerMode.Balanced, true);
        service.Current.LastWeeklyReport = DateTimeOffset.Now;
        service.Current.FullChargeBy = DateTimeOffset.Now;
        service.Current.DimmerLevelBeforeEvening = 10;
        service.Current.CardOrder = ["CPU", "Battery"];
        service.Current.BeforeSavingBattery = new BeforeSavingBattery(WindowsPowerMode.Balanced, 80, 40);
        service.Current.Modes = [new WorkMode("Desk", WindowsPowerMode.BestPerformance, 30, 60, "App, Other", "Some network", "Ctrl+Alt+T", CpuBoost: false, DevicesOff: LaptopDevices.Wifi | LaptopDevices.Camera), new WorkMode("Nothing", DevicesOff: LaptopDevices.Bluetooth | LaptopDevices.TouchScreen)];
        service.Current.BeforeMode = new BeforeMode(service.Current.Modes[0], WindowsPowerMode.Balanced, null, 10, true);
        service.Current.Shortcuts = [new AppShortcut(ShortcutAction.NextPowerPlan, "Ctrl+Shift+F5")];
        service.Current.AppTestResults = [new AppTestResult("App", new DateTime(2026, 12, 30), "Without App: 3 W less.", 3)];
        service.Current.StartWithWindows = false; // Read from Windows, not from the file.
        service.Current.FeaturesOff = [Feature.ServiceList, Feature.TrayWifi];
        service.Current.PowerChoices = [new PowerChoice(PowerControl.ScreenOff, false, 300), new PowerChoice(PowerControl.CpuSpeed, true, 2200)]; // The second is not in the list of the window.
        service.Current.HeldPower = new() { ["a setting"] = [new HeldValue(false, 0, 300, Guid.Empty)] };
        var window = new SettingsViewModel(service, new StartupService());
        AppSettings saved = (AppSettings)typeof(SettingsViewModel).GetMethod("BuildSettings", BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(window, [service.Current.EncryptedBiosSetupPassword])!;
        saved.StartWithWindows = false;
        string[] lost = typeof(AppSettings).GetProperties()
            .Where(property => JsonSerializer.Serialize(property.GetValue(saved)) != JsonSerializer.Serialize(property.GetValue(service.Current)))
            .Select(property => property.Name).ToArray();
        Console.WriteLine(lost.Length == 0 ? "All settings kept." : "Lost: " + string.Join(", ", lost));
        return lost.Length == 0;
    }

    // A wrong name in its XAML builds without an error, and is only found when it is opened.
    private static bool SettingsWindowOpens()
    {
        try
        {
            var app = new System.Windows.Application { ShutdownMode = System.Windows.ShutdownMode.OnExplicitShutdown };
            app.Resources.MergedDictionaries.Add(new System.Windows.ResourceDictionary { Source = new Uri("pack://application:,,,/PowerTray;component/Styles.xaml") });
            new PowerTray.Views.SettingsWindow(new SettingsViewModel(new SettingsService(Path.Combine(LogService.AppDataRoot, "window-settings.json")), new StartupService())).Close();
            return true;
        }
        catch (System.Windows.Markup.XamlParseException ex)
        {
            Console.WriteLine(ex.InnerException?.Message ?? ex.Message);
            return false;
        }
    }

    private static IEnumerable<(string, bool)> FeaturePageChecks()
    {
        var service = new SettingsService(Path.Combine(LogService.AppDataRoot, "features.json"));
        var window = new SettingsViewModel(service, new StartupService());
        AppSettings Choose(string choice)
        {
            window.ChooseFeaturesCommand.Execute(choice);
            return (AppSettings)typeof(SettingsViewModel).GetMethod("BuildSettings", BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(window, [string.Empty])!;
        }

        string Shown(AppSettings settings) => string.Join(", ", typeof(AppSettings).GetProperties().Where(property => property.Name.StartsWith("Show") && property.GetValue(settings) is false).Select(property => property.Name));
        string usual = Shown(new AppSettings());
        AppSettings simple = Choose("Simple");
        yield return ("features: Simple keeps the watts and the app list, and leaves the dimmer and Dell alone", simple is { ShowTopDrain: true, ShowWattsColumn: true, ShowSystemTab: false, ShowDiskCard: false, ShowDellControls: true, FeaturesOff.Count: > 15 }
            && simple.EnableScreenDimmer == service.Current.EnableScreenDimmer && !simple.IsOn(Feature.AppRuns) && simple.IsOn(Feature.TrayPowerPlan));
        AppSettings everything = Choose("Everything");
        yield return ("features: Everything turns on all but the sites, which need an extension", Shown(everything) == nameof(AppSettings.ShowBrowserSites) && everything.FeaturesOff.Count == 0);
        yield return ("features: Normal is what a new user has", Shown(Choose("Normal")) == usual);
        yield return ("features: nothing is saved before Save", Shown(service.Current) == usual && service.Current.FeaturesOff.Count == 0);
        yield return ("features: each one is there once, and the lists are in the order of the System tab", FeatureInfo.All.Select(info => info.Feature).SequenceEqual(Enum.GetValues<Feature>())
            && Enum.GetNames<SystemView>().Length == (int)Feature.StartupCosts);

        // Before, a hidden tile went on working by itself.
        string old = Path.Combine(LogService.AppDataRoot, "old-settings.json");
        File.WriteAllText(old, """{"ShowModes":false,"ShowSaveBattery":false,"ShowCpuBoost":false,"NoCpuBoostOnBattery":true,"SaveBatteryBelowPercent":0,"Modes":[{"Name":"Desk","Keys":"Ctrl+Alt+T"}],"FeaturesOff":[3,999]}""");
        var updated = new SettingsService(old);
        updated.Load();
        bool isShownAgain = updated.Current is { ShowModes: true, ShowSaveBattery: false, ShowCpuBoost: true } && updated.Current.FeaturesOff is [Feature.ComputerList];
        updated.Current.ShowModes = false;
        updated.Save(updated.Current);
        updated.Load();
        yield return ("features: after an update what was in use stays on, but only once", isShownAgain && !updated.Current.ShowModes);

        using var menu = new System.Windows.Forms.ContextMenuStrip();
        menu.Items.AddRange([new System.Windows.Forms.ToolStripSeparator(), new System.Windows.Forms.ToolStripMenuItem("A"), new System.Windows.Forms.ToolStripSeparator(), new System.Windows.Forms.ToolStripMenuItem("B") { Available = false }, new System.Windows.Forms.ToolStripSeparator(), new System.Windows.Forms.ToolStripMenuItem("C")]);
        PowerTray.TrayIconManager.TidySeparators(menu.Items);
        yield return ("features: no two lines after each other in the tray menu", menu.Items.Cast<System.Windows.Forms.ToolStripItem>().Select(item => item.Available).SequenceEqual([false, true, true, false, false, true]));
    }

    // Changes every setting of the window, with another one changed elsewhere while it was open.
    private static bool OnlyChangesAreSaved()
    {
        var service = new SettingsService(Path.Combine(LogService.AppDataRoot, "changed-settings.json"));
        service.Current.EnableScreenDimmer = service.Current.ExtendBrightnessKeysWithDimmer = true;
        var window = new SettingsViewModel(service, new StartupService());
        AppSettings Build() => (AppSettings)typeof(SettingsViewModel).GetMethod("BuildSettings", BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(window, [service.Current.EncryptedBiosSetupPassword])!;
        service.Current.ShowSystemTab = !service.Current.ShowSystemTab;
        service.Current.DashboardWindowBehavior = DashboardWindowBehavior.StayOnTop;
        service.Current.EfficiencyModeAppsOnBattery.Add("Added elsewhere");
        AppSettings untouched = Build();
        bool keepsOthers = untouched.ShowSystemTab == service.Current.ShowSystemTab && untouched.DashboardWindowBehavior == DashboardWindowBehavior.StayOnTop && untouched.EfficiencyModeAppsOnBattery.Contains("Added elsewhere");

        var notSaved = new List<string>();
        foreach (PropertyInfo setting in typeof(AppSettings).GetProperties())
        {
            // The dimmer comes first, because its keys need it.
            if (typeof(SettingsViewModel).GetProperty(setting.Name) is not { CanWrite: true } shown || shown.PropertyType != setting.PropertyType || setting.Name == nameof(AppSettings.EnableScreenDimmer))
            {
                continue;
            }

            object? before = shown.GetValue(window);
            object? changed = before switch
            {
                bool value => !value,
                int value => value + 1,
                double value => value + 1,
                string value => value + "x",
                Enum value => Enum.GetValues(value.GetType()).Cast<object>().First(other => !other.Equals(value)),
                _ => null
            };
            if (changed is null)
            {
                continue;
            }

            shown.SetValue(window, changed);
            if (!Equals(setting.GetValue(Build()), changed))
            {
                notSaved.Add(setting.Name);
            }

            shown.SetValue(window, before);
        }

        Console.WriteLine(notSaved.Count == 0 ? "Every change is saved." : "Not saved: " + string.Join(", ", notSaved));
        return keepsOthers && notSaved.Count == 0;
    }

    // The evening and the dark when nobody is there, with a clock, a screen and a user that exist only here.
    private static IEnumerable<(string, bool)> DimmerByItselfChecks()
    {
        var service = new SettingsService(Path.Combine(LogService.AppDataRoot, "dimmer", "settings.json"));
        AppSettings settings = service.Current;
        (settings.EnableScreenDimmer, settings.EnableDimmerSchedule, settings.DimmerEveningColors, settings.DimmerEveningLevel) = (true, true, DimmerColors.Warm, 50);
        double? brightness = 80;
        bool pluggedIn = false;
        TimeSpan idle = TimeSpan.FromSeconds(1);
        float[] picture = ScreenColorEffect.None;
        var clock = new DateTime(2027, 1, 1, 19, 59, 0);
        var dimmer = new ScreenDimmerService(service, () => brightness, percent =>
        {
            brightness = percent;
            return true;
        }, () => pluggedIn, shown =>
        {
            picture = shown;
            return true;
        }, () => idle);
        SetField(dimmer, "_now", () => clock);
        dimmer.ApplySettings();
        yield return ("dimmer: starts at the brightness of the screen", Wait(() => dimmer.LowersScreen && dimmer.DimLevel == 10));
        clock = clock.AddMinutes(1);
        Tick("FollowSchedule");
        bool startsSlowly = Math.Abs(dimmer.DimLevel - 10) < 0.1;
        for (int i = 0; i < 15; i++)
        {
            clock = clock.AddMinutes(1);
            Tick("FollowSchedule");
        }

        yield return ("evening: half dark and half warm after half of the time", startsSlowly && Math.Abs(dimmer.DimLevel - 30) < 0.1 && Wait(() => brightness == 40 && Math.Abs(picture[12] - 0.775) < 0.01));
        dimmer.SetDimLevel(20);
        clock = clock.AddMinutes(20);
        Tick("FollowSchedule");
        yield return ("evening: a level the user chooses meanwhile stays, the colors go on", dimmer.DimLevel == 20 && Wait(() => brightness == 60 && Math.Abs(picture[12] - 0.55) < 0.01));
        clock = clock.AddHours(11);
        Tick("FollowSchedule");
        yield return ("evening: the morning brings back the level and the colors", dimmer.DimLevel == 10 && dimmer.Colors == DimmerColors.Normal && Wait(() => brightness == 80 && picture[12] == 1));
        clock = clock.Date.AddHours(23);
        Tick("FollowSchedule");
        yield return ("evening: a PC started later is dark at once", dimmer.DimLevel == 50 && dimmer.Colors == DimmerColors.Warm && Wait(() => brightness == 0));
        clock = clock.Date.AddDays(1).AddHours(8);
        Tick("FollowSchedule");
        Wait(() => brightness == 80);

        SetField(dimmer, "_neededAt", DateTime.UtcNow.AddHours(-1));
        idle = TimeSpan.FromSeconds(119);
        Tick("CheckAway");
        bool waits = !dimmer.IsAway;
        idle = TimeSpan.FromSeconds(121);
        Tick("CheckAway");
        yield return ("away: very dark after the time, and the level stays as it was", waits && dimmer.IsAway && Wait(() => brightness == 0 && Math.Abs(picture[0] - 0.55) < 0.01)
            && dimmer.DimLevel == 10 && dimmer.BrightnessAfterAway == 80 && new SettingsService(service.SettingsPath).Load().IsDimmerAway);
        dimmer.AcceptBrightness(60); // "Save battery" lowers it meanwhile.
        brightness = 60;
        dimmer.FollowScreen();
        yield return ("away: a brightness that PowerTray sets meanwhile is for later", Wait(() => dimmer.DimLevel == 20 && brightness == 0));
        idle = TimeSpan.Zero;
        Tick("CheckAway");
        yield return ("away: the first touch brings it back", !dimmer.IsAway && Wait(() => brightness == 60 && picture[0] == 1) && dimmer.BrightnessAfterAway is null);
        idle = TimeSpan.FromHours(1);
        Tick("CheckAway");
        bool waitsAfterFilm = !dimmer.IsAway;
        SetField(dimmer, "_neededAt", DateTime.UtcNow.AddHours(-1));
        pluggedIn = true;
        Tick("CheckAway");
        yield return ("away: not right after a film and not on the charger", waitsAfterFilm && !dimmer.IsAway);
        pluggedIn = false;
        SetField(dimmer, "_neededAt", DateTime.UtcNow.AddHours(-1));
        Tick("CheckAway");
        bool isDark = dimmer.IsAway && Wait(() => brightness == 0);
        dimmer.ComeBack();
        yield return ("away: a screen that turns on again is bright", isDark && !dimmer.IsAway && Wait(() => brightness == 60));
        SetField(dimmer, "_neededAt", DateTime.UtcNow.AddHours(-1));
        Tick("CheckAway");
        Wait(() => brightness == 0);
        dimmer.Dispose();
        yield return ("away: closing PowerTray leaves the screen bright", brightness == 60 && picture[0] == 1 && !new SettingsService(service.SettingsPath).Load().IsDimmerAway);

        // As after a crash in the dark.
        (settings.IsDimmerAway, brightness) = (true, 0);
        using var restarted = new ScreenDimmerService(service, () => brightness, percent =>
        {
            brightness = percent;
            return true;
        }, () => pluggedIn);
        SetField(restarted, "_now", () => clock);
        restarted.PausedFor = "this test";
        restarted.ApplySettings();
        yield return ("away: so does the next start after a crash", Wait(() => brightness == 60) && restarted.DimLevel == 20 && !settings.IsDimmerAway);

        void Tick(string method) => typeof(ScreenDimmerService).GetMethod(method, BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(dimmer, null);

        // Lets the timers of the dimmer run.
        static bool Wait(Func<bool> isDone)
        {
            var frame = new DispatcherFrame();
            var end = DateTime.UtcNow.AddSeconds(4);
            var timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(20) };
            timer.Tick += (_, _) => frame.Continue = !isDone() && DateTime.UtcNow < end;
            timer.Start();
            Dispatcher.PushFrame(frame);
            timer.Stop();
            return isDone();
        }
    }

    // The whole on and off of "Save battery", with a screen and power plans that exist only here.
    private static IEnumerable<(string, bool)> SaveBatteryChecks()
    {
        string folder = Path.Combine(LogService.AppDataRoot, "save-battery");
        var service = new SettingsService(Path.Combine(folder, "settings.json"));
        service.Current.CctkPath = Path.Combine(folder, "no-cctk.exe");
        using var dimmer = new ScreenDimmerService(service);
        using var themes = new WindowsThemeAutomationService(service);
        var plans = new FakePlans();
        var viewModel = new MainViewModel(service, new CctkService(service), new BatteryService(), new SensorService(service), new ProcessStatsService(folder), plans, new BatteryUsageService(folder), null!, dimmer, themes);
        double? brightness = 80;
        bool pluggedIn = false;
        bool? lastRateReset = null;
        SetField(viewModel, "_readBrightness", () => brightness);
        SetField(viewModel, "_readPluggedIn", () => pluggedIn);
        SetField(viewModel, "_applyRefreshRate", (bool _, int _, bool wasLowered) => { lastRateReset = wasLowered; });
        // What the user does while the screen is getting darker.
        Action? meanwhile = null;
        SetField(viewModel, "_setBrightness", (int percent) => { brightness = percent; Action? act = meanwhile; meanwhile = null; act?.Invoke(); });
        Plug(false);

        Run("StartSavingBatteryAsync");
        yield return ("save battery: on lowers the screen and the power plan, and remembers both", viewModel.IsSavingBattery && brightness == 40 && plans.OnBattery == WindowsPowerMode.BestPowerEfficiency
            && new SettingsService(service.SettingsPath).Load().BeforeSavingBattery is { Brightness: 80, PowerMode: WindowsPowerMode.BestPerformance });
        Run("StopSavingBatteryAsync", false);
        SpinWait.SpinUntil(() => lastRateReset == true, 2000);
        yield return ("save battery: off puts the screen, its refresh rate and the power plan back", !viewModel.IsSavingBattery && brightness == 80 && plans.OnBattery == WindowsPowerMode.BestPerformance && lastRateReset == true && service.Current.BrightnessToPutBack is null);

        // It is called on this thread; the answer comes when the brightness is set.
        meanwhile = () => { Plug(true); _ = Call("StopSavingBatteryAsync", true); };
        Run("StartSavingBatteryAsync");
        yield return ("save battery: the charger that comes while it switches on turns it off again", !viewModel.IsSavingBattery && plans.OnBattery == WindowsPowerMode.BestPerformance);

        // Windows shows the brightness for the charger, and later the one for the battery again.
        Plug(false);
        service.Current.BrightnessToPutBack = null;
        brightness = 80;
        Run("StartSavingBatteryAsync");
        Run("StopSavingBatteryAsync", false, () => brightness = null);
        yield return ("save battery: with the screen off the old brightness is kept", brightness is null && service.Current.BrightnessToPutBack is { Before: 80, Lowered: 40 });
        (brightness, pluggedIn) = (100, true);
        Run("PutBrightnessBackAsync", true);
        yield return ("save battery: another brightness on the charger is left alone, and the old one still kept", brightness == 100 && service.Current.BrightnessToPutBack is not null);
        (brightness, pluggedIn) = (40, false);
        Run("StartSavingBatteryAsync");
        yield return ("save battery: on again before it came back keeps the real brightness", service.Current.BeforeSavingBattery is { Brightness: 80, LoweredBrightness: 40 } && service.Current.BrightnessToPutBack is null);
        Run("StopSavingBatteryAsync", false);
        yield return ("save battery: and then it comes back", brightness == 80);
        var darker = new BrightnessToPutBack(80, 40);
        yield return ("save battery: a brightness the user chose on battery stays", MainViewModel.ShouldPutBack(darker, 70, pluggedIn: false) == false && MainViewModel.ShouldPutBack(darker, 41, pluggedIn: false) == true);

        service.Current.AppRules = [new AppRule("Some app", Processors: 2, Plan: WindowsPowerMode.Balanced, IsQuiet: true, Priority: 0x4000)];
        service.Current.EfficiencyModeAppsOnBattery = ["Other app"];
        Run("StartSavingBatteryAsync");
        var listed = ((IReadOnlyList<SystemRow>, string))typeof(MainViewModel).GetMethod("ReadChanges", BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(viewModel, [])!;
        yield return ("what PowerTray changes: everything is listed", listed.Item1.Count == 5 && listed.Item1.Count(row => row.IsOn) == 1 && listed.Item1.All(row => row.Action.Length > 0));
        RunTask(viewModel.PutEverythingBackAsync());
        yield return ("what PowerTray changes: all of it goes back, other rules stay", !viewModel.IsSavingBattery && plans.OnBattery == WindowsPowerMode.BestPerformance && brightness == 80
            && service.Current.EfficiencyModeAppsOnBattery.Count == 0 && service.Current.AppRules is [{ App: "Some app", IsQuiet: true, Processors: 0, Plan: null, Priority: 0 }]);

        // A mode, with the same screen and plans.
        var rates = new System.Collections.Concurrent.ConcurrentQueue<(bool PluggedIn, int Rate)>();
        SetField(viewModel, "_applyRefreshRate", (bool isIn, int rate, bool _) => rates.Enqueue((isIn, rate)));
        service.Current.EnableScreenDimmer = true;
        dimmer.PausedFor = "this test"; // No dark screen for whoever sits here.
        dimmer.SetDimLevel(20);
        plans.PluggedIn = WindowsPowerMode.Balanced;
        var travel = new WorkMode("Travel", WindowsPowerMode.BestPowerEfficiency, 40, 60, "Slow app.exe, Other app", Colors: DimmerColors.Grey);
        Run("StartModeAsync", travel, second: false);
        SpinWait.SpinUntil(() => rates.Contains((false, 60)), 2000);
        yield return ("mode: on sets both power plans, the dimmer and the refresh rate, and remembers them", viewModel.HasMode && dimmer.DimLevel == 40 && dimmer.Colors == DimmerColors.Grey && plans is { OnBattery: WindowsPowerMode.BestPowerEfficiency, PluggedIn: WindowsPowerMode.BestPowerEfficiency }
            && rates.Contains((false, 60)) && new SettingsService(service.SettingsPath).Load().BeforeMode is { Dimmer: 20, BatteryPlan: WindowsPowerMode.BestPerformance, PluggedInPlan: WindowsPowerMode.Balanced });
        yield return ("mode: its apps are named as in the lists", travel.Slowed is ["Slow app", "Other app"]);
        Run("StartModeAsync", new WorkMode("Meeting", WindowsPowerMode.Balanced, 0), second: false);
        yield return ("mode: another one starts from what was there before the first", viewModel.CurrentMode?.Name == "Meeting" && dimmer.Colors == DimmerColors.Normal && service.Current.BeforeMode is { Dimmer: 20, BatteryPlan: WindowsPowerMode.BestPerformance });
        dimmer.SetDimLevel(70);
        Run("StopModeAsync");
        yield return ("mode: off puts the plans back, and keeps the level the user chose meanwhile", !viewModel.HasMode && dimmer.DimLevel == 70 && plans is { OnBattery: WindowsPowerMode.BestPerformance, PluggedIn: WindowsPowerMode.Balanced });
        Run("StartModeAsync", travel, second: false);
        Run("StartSavingBatteryAsync");
        yield return ("mode: Save battery ends it first", !viewModel.HasMode && service.Current.BeforeSavingBattery?.PowerMode == WindowsPowerMode.BestPerformance);
        Run("StartModeAsync", travel, second: false);
        yield return ("mode: and a mode ends Save battery", viewModel.HasMode && !viewModel.IsSavingBattery && service.Current.BeforeMode?.BatteryPlan == WindowsPowerMode.BestPerformance);
        Run("StopModeAsync");
        yield return ("shortcut: the power plans follow each other", MainViewModel.NextPlan(WindowsPowerMode.BestPerformance) == WindowsPowerMode.BestPowerEfficiency && MainViewModel.NextPlan(WindowsPowerMode.Balanced) == WindowsPowerMode.BestPerformance);

        // What the window shows.
        void View(string part) => viewModel.ChangeViewCommand.Execute(part);
        (bool Cards, bool Graph, bool List) Shown() => (viewModel.AreLiveCardsVisible, viewModel.IsLiveGraphVisible, viewModel.ShowTopDrain);
        View("Graph");
        bool isGraphHidden = Shown() == (true, false, true) && viewModel is { IsLivePartHidden: true, CanHideLivePart: true, IsLiveSplitterVisible: false };
        AppSettings later = new SettingsService(service.SettingsPath).Load();
        yield return ("view: a hidden part stays hidden after a restart", isGraphHidden && later is { ShowLiveGraph: false, ShowLiveCards: true, ShowTopDrain: true });
        View("Cards");
        View("List");
        yield return ("view: the last part cannot be hidden", Shown() == (false, false, true) && !viewModel.CanHideLivePart);
        View("OnlyGraphs");
        bool isOnlyGraphs = Shown() == (true, true, false);
        service.Current.ShowLiveCards = service.Current.ShowLiveGraph = false;
        yield return ("view: with everything turned off in Settings the list is there", isOnlyGraphs && Shown() == (false, false, true));
        View("Everything");
        View("Modes");
        yield return ("view: everything back, and a tile of the top bar hidden", Shown() == (true, true, true) && !viewModel.IsLivePartHidden && !viewModel.ShowModes);
        View("Modes");

        // CPU boost, with a power plan that exists only here.
        var boost = new Dictionary<bool, int> { [false] = 2, [true] = 2 };
        SetField(viewModel, "_cpuBoost", new HeldSetting((isIn, _) => boost[isIn], (isIn, _, value) => boost[isIn] = value, _ => [Guid.Empty], () => service.Current.HeldCpuBoost, () => service.Save(service.Current)));
        Run("ToggleCpuBoostAsync");
        yield return ("boost: a click turns it off for the battery only", viewModel.IsCpuBoostOff && viewModel.HasCpuBoost && boost is { Count: 2 } && boost[false] == 0 && boost[true] == 2 && service.Current is { NoCpuBoostOnBattery: true, NoCpuBoostOnCharger: false });
        Run("StartModeAsync", travel with { CpuBoost = true }, second: false);
        bool wasOnInMode = boost[false] == 2;
        Run("StopModeAsync");
        yield return ("boost: a mode has its own choice, and the user's one comes back", wasOnInMode && boost[false] == 0);
        Run("ToggleCpuBoostAsync");
        Run("StartModeAsync", travel with { CpuBoost = false }, second: false);
        bool wasOffInMode = boost[false] == 0 && boost[true] == 0;
        Run("ToggleCpuBoostAsync");
        yield return ("boost: a click counts more than the mode", wasOffInMode && boost[false] == 2 && viewModel is { HasMode: true, IsCpuBoostOff: false });
        Run("StopModeAsync");
        Run("ToggleCpuBoostAsync");
        RunTask(viewModel.PutEverythingBackAsync());
        yield return ("boost: everything put back turns it on again", boost[false] == 2 && !service.Current.NoCpuBoostOnBattery);
        Run("ToggleCpuBoostAsync");
        service.Current.Shortcuts = [new AppShortcut(ShortcutAction.DimmerDarker, "Ctrl+Alt+D"), new AppShortcut(ShortcutAction.SaveBattery, "")];
        service.Current.Modes = [travel with { Keys = "Ctrl+Alt+T" }, new WorkMode("No keys")];
        var shortcuts = viewModel.Shortcuts().ToArray();
        shortcuts[0].Run();
        yield return ("shortcut: only those with keys, and the dimmer moves", shortcuts.Length == 2 && shortcuts[1].Name == "Travel" && dimmer.DimLevel == 75);
        dimmer.SetDimLevel(0);

        // Screen, sleep and CPU, in a plan that exists only here.
        var inPlan = new Dictionary<bool, int> { [false] = 0, [true] = 0 };
        SetField(viewModel, "_powerControls", new (PowerControl, HeldSetting)[] { (PowerControl.ScreenOff, new HeldSetting((isIn, _) => inPlan[isIn], (isIn, _, value) => inPlan[isIn] = value, _ => [Guid.Empty], () => service.Current.HeldPower.TryGetValue("screen", out var held) ? held : service.Current.HeldPower["screen"] = [], () => service.Save(service.Current))) });
        bool isCharging = false;
        int? stronger = null;
        double topSpeed = 2;
        var told = new List<string>();
        void Hear(object? sender, string message) => told.Add(message);
        void HearAlert(object? sender, Alert alert) => told.Add(alert.Message);
        viewModel.NotificationRequested += Hear;
        viewModel.AlertRequested += HearAlert;
        SetField(viewModel, "_powerCheckWait", TimeSpan.Zero);
        SetField(viewModel, "_readPluggedIn", (Func<bool>)(() => isCharging));
        SetField(viewModel, "_readPowerInEffect", (Func<PowerControl, IReadOnlyList<int>>)(control => [stronger ?? (control == PowerControl.CpuSpeed ? 2000 : inPlan[isCharging])]));
        SetField(viewModel, "_readTopGigahertz", (Func<Task<double?>>)(() => Task.FromResult<double?>(topSpeed)));
        Run("CheckPowerAsync");
        service.Current.PowerChoices = [new PowerChoice(PowerControl.ScreenOff, false, 300)];
        Run("UpdatePowerSettingsAsync");
        yield return ("power: the screen turns off on battery only, and the old time is remembered", inPlan is { Count: 2 } && inPlan[false] == 300 && inPlan[true] == 0 && new SettingsService(service.SettingsPath).Load().HeldPower["screen"] is [{ PluggedIn: false, Before: 0, Now: 300 }]);
        RunTask(Task.Delay(500)); // The change looks by itself.
        Run("CheckPowerAsync");
        yield return ("power check: a new choice that works is told once", told is [var works] && works.StartsWith("Checked: Windows uses what you chose on battery."));
        stronger = 600;
        service.Current.PowerChoices.Add(new PowerChoice(PowerControl.CpuSpeed, true, 2000));
        Run("CheckPowerAsync");
        yield return ("power check: a value that something else set is told", told.Count == 2 && told[1].StartsWith("\"Turn the screen off after\" is \"10 minutes\", not \"5 minutes\"."));
        isCharging = true;
        stronger = null;
        topSpeed = 3.1;
        Run("CheckPowerAsync");
        yield return ("power check: a CPU that runs faster than it may", told.Count == 3 && told[2].StartsWith("The CPU still runs at ") && told[2].Contains("not at most 2 GHz"));
        isCharging = false;
        Run("CheckPowerAsync");
        yield return ("power check: the charger alone tells nothing while all is well", told.Count == 3);
        RunTask(viewModel.PutEverythingBackAsync());
        yield return ("power: put back from the list of changes", inPlan[false] == 0 && service.Current.PowerChoices.Count == 0);

        // Keep awake, with a sleep time that exists only here.
        HeldSetting inScreen = (((PowerControl, HeldSetting Setting)[])Field(viewModel, "_powerControls")!)[0].Setting;
        SetField(viewModel, "_powerControls", new (PowerControl, HeldSetting)[] { (PowerControl.Sleep, inScreen) });
        inPlan[false] = inPlan[true] = 900;
        Run("KeepAwakeAsync", new AwakeChoice(2));
        bool isAwake = viewModel.IsKeptAwake && inPlan[false] == 0 && inPlan[true] == 0 && viewModel.IsAwakeChoice(new AwakeChoice(2)) && viewModel.KeepAwakeToolTip.Contains("Until");
        RunTask(viewModel.PutEverythingBackAsync());
        yield return ("keep awake: no sleep time meanwhile, and the old one comes back", isAwake && !viewModel.IsKeptAwake && inPlan[false] == 900 && inPlan[true] == 900);
        Run("KeepAwakeAsync", new AwakeChoice(0));
        service.Current.FeaturesOff = [Feature.KeepAwake];
        Call("ApplyFeatures");
        RunTask(Task.Delay(500));
        yield return ("keep awake: turning the feature off ends it", viewModel is { IsKeptAwake: false, HasKeepAwake: false } && inPlan[false] == 900);
        service.Current.FeaturesOff = [];

        // The CPU test, with a CPU setting that exists only here.
        SetField(viewModel, "_powerControls", new (PowerControl, HeldSetting)[] { (PowerControl.CpuPreference, inScreen) });
        inPlan[false] = inPlan[true] = 50;
        var start = DateTimeOffset.Now;
        var cpuTest = new CpuTest([75], start);
        SetField(viewModel, "_cpuTest", cpuTest);
        for (int i = 1; i <= 40; i++)
        {
            cpuTest.Observe(start.AddSeconds(i * 2), false, "me", _ => Enumerable.Range(0, i).Select(second => new UsageSlice(start.AddSeconds(second * 2), 2, true, 10, 0, 7 * 2 / 3600d, [], null, 60)).ToArray(), _ => 40);
        }

        Run("UpdatePowerSettingsAsync");
        bool isTesting = viewModel.IsCpuTestRunning && viewModel.IsMeasuring && inPlan[false] == 75 && inPlan[true] == 50;
        Run("EndCpuTestAsync", "stopped");
        yield return ("CPU test: sets its values on battery only, and the old one comes back", isTesting && !viewModel.IsMeasuring && inPlan[false] == 50);
        Run("UseCpuPreferenceAsync", 75);
        yield return ("CPU test: the one it found is kept", inPlan[false] == 75 && service.Current.PowerChoices is [{ Control: PowerControl.CpuPreference, PluggedIn: false, Value: 75 }]);

        // The Controls panel: its slider goes from saving to speed, Windows counts the other way.
        bool startsThere = viewModel is { CpuSlider: 25, HasCpuSlider: true, CpuSliderBackText: "Undo", HasCpuSpeed: false };
        viewModel.CpuSlider = 100;
        RunTask(Task.Delay(300));
        bool isMoved = inPlan[false] == 0 && inPlan[true] == 50 && viewModel.CpuSliderText == "Most speed";
        viewModel.UseWindowsCpuPreferenceCommand.Execute(null);
        RunTask(Task.Delay(300));
        yield return ("controls: the CPU slider changes the battery only, and can be undone", startsThere && isMoved && inPlan[false] == 50 && viewModel is { CpuSlider: 50, CpuSliderNote: "As in Windows", CpuSliderBackText: "" });
        service.Current.PowerChoices = [new PowerChoice(PowerControl.CpuSpeed, false, 2000)];
        service.Current.DevicesOff = LaptopDevices.Camera;
        yield return ("controls: the button tells what is not as usual", viewModel.HasControlsNote && viewModel.ControlsToolTip.Contains("at most at 2 GHz") && viewModel.ControlsToolTip.Contains("Camera is off"));
        service.Current.PowerChoices = [];
        service.Current.DevicesOff = LaptopDevices.None;
        RunTask(viewModel.PutEverythingBackAsync());
        viewModel.NotificationRequested -= Hear;
        viewModel.AlertRequested -= HearAlert;
        SetField(viewModel, "_powerControls", new (PowerControl, HeldSetting)[] { (PowerControl.ScreenOff, inScreen) });
        inPlan[false] = inPlan[true] = 0;
        service.Current.PowerChoices = [new PowerChoice(PowerControl.ScreenOff, true, 600)];
        Run("UpdatePowerSettingsAsync");
        Run("ToggleCpuBoostAsync");

        // Devices that exist only here. This PC has no touch screen.
        const LaptopDevices there = LaptopDevices.Wifi | LaptopDevices.Bluetooth | LaptopDevices.Camera;
        LaptopDevices on = LaptopDevices.Wifi | LaptopDevices.Camera;
        SetField(viewModel, "_readDevices", (Func<Task<(LaptopDevices, LaptopDevices)>>)(() => Task.FromResult((there, on))));
        SetField(viewModel, "_switchDevice", (Func<LaptopDevices, bool, Task<string?>>)((device, isOn) =>
        {
            on = isOn ? on | device : on & ~device;
            return Task.FromResult<string?>(null);
        }));
        WorkMode offline = new("Offline", DevicesOff: LaptopDevices.Wifi | LaptopDevices.Bluetooth | LaptopDevices.TouchScreen | LaptopDevices.Camera);
        Run("StartModeAsync", offline, second: false);
        bool isAllOff = on == LaptopDevices.None && service.Current.BeforeMode?.DevicesOff == (LaptopDevices.Wifi | LaptopDevices.Camera);
        Run("StopModeAsync");
        yield return ("devices: a mode turns them off, and only what was on comes back", isAllOff && on == (LaptopDevices.Wifi | LaptopDevices.Camera));
        Run("StartModeAsync", offline, second: true);
        yield return ("devices: a mode that the Wi-Fi started leaves the Wi-Fi on", on == LaptopDevices.Wifi);
        Run("SwitchByHandAsync", LaptopDevices.Camera, second: true);
        Run("SwitchByHandAsync", LaptopDevices.Camera, second: false);
        Run("StopModeAsync");
        yield return ("devices: a click counts more than the mode", on == LaptopDevices.Wifi && service.Current.DevicesOff == LaptopDevices.Camera);
        on |= LaptopDevices.Camera;
        Run("KeepDevicesOffAsync");
        yield return ("devices: after a restart of the PC it is turned off again", on == LaptopDevices.Wifi);
        Run("SwitchByHandAsync", LaptopDevices.Wifi, second: false);
        yield return ("devices: Windows remembers the Wi-Fi itself", on == LaptopDevices.None && service.Current.DevicesOff == LaptopDevices.Camera);
        service.Current.FeaturesOff = [Feature.Devices];
        Run("StartModeAsync", offline, second: false);
        Run("StopModeAsync");
        Run("TurnDevicesOnAsync");
        yield return ("devices: without the switches the camera is on again", on == LaptopDevices.Camera && service.Current.DevicesOff == LaptopDevices.None);
        service.Current.FeaturesOff = [];

        // Features that are off.
        service.Current.ShowCpuBoost = false;
        Run("UpdatePowerSettingsAsync");
        bool isBoostBack = boost[false] == 2 && service.Current.NoCpuBoostOnBattery;
        service.Current.ShowCpuBoost = true;
        Run("UpdatePowerSettingsAsync");
        yield return ("features: without the CPU boost switch boost is as in Windows, and the choice is kept", isBoostBack && boost[false] == 0);
        Run("StartModeAsync", travel, second: false);
        service.Current.ShowModes = false;
        service.Current.FeaturesOff = [Feature.StartupList, Feature.ServiceList, Feature.AppRuns];
        viewModel.SystemViewIndex = (int)SystemView.Services;
        typeof(MainViewModel).GetMethod("ApplyFeatures", BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(viewModel, null);
        SpinWait.SpinUntil(() => { Dispatcher.CurrentDispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle); return !viewModel.HasMode; }, 2000);
        yield return ("features: turning modes off ends the one that is on, and its keys", !viewModel.HasMode && viewModel.Shortcuts().Count() == 1);
        yield return ("features: a list that is off gives way to the next one", viewModel.SystemViewIndex == (int)SystemView.Connections && viewModel.SystemLists.Count(isOn => isOn) == 8 && !viewModel.HasAppRuns);
        service.Current.FeaturesOff = [.. Enum.GetValues<Feature>().Where(feature => feature < Feature.StartupCosts)];
        yield return ("features: without any list there is no System tab", !viewModel.ShowSystemTab);
        service.Current.FeaturesOff = [];
        viewModel.Stop();
        yield return ("power: back when PowerTray closes, and the choice stays", inPlan[true] == 0 && service.Current is { PowerChoices.Count: 1 } && service.Current.HeldPower["screen"].Count == 0);
        yield return ("boost: back when PowerTray closes, and the choice stays for the next start", boost[false] == 2 && service.Current is { NoCpuBoostOnBattery: true, HeldCpuBoost.Count: 0 });

        void Plug(bool isIn)
        {
            pluggedIn = isIn;
            typeof(MainViewModel).GetProperty("Battery")!.GetSetMethod(nonPublic: true)!.Invoke(viewModel, [new BatteryStatus { Percentage = 50, IsPluggedIn = isIn }]);
        }

        Task Call(string method, params object[] arguments) => (Task)typeof(MainViewModel).GetMethod(method, BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(viewModel, arguments)!;

        void Run(string method, object? argument = null, Action? first = null, object? second = null)
        {
            first?.Invoke();
            RunTask(argument is null ? Call(method) : second is null ? Call(method, argument) : Call(method, argument, second));
        }

        void RunTask(Task task)
        {
            // The steps after an await run on this thread.
            var frame = new DispatcherFrame();
            task.ContinueWith(_ => frame.Continue = false, TaskScheduler.Default);
            if (!task.IsCompleted)
            {
                Dispatcher.PushFrame(frame);
            }

            task.GetAwaiter().GetResult();
        }
    }

    private sealed class FakePlans : WindowsPowerModeService
    {
        public WindowsPowerMode OnBattery = WindowsPowerMode.BestPerformance, PluggedIn = WindowsPowerMode.Balanced;

        public override WindowsPowerMode? GetConfiguredMode(bool pluggedIn) => pluggedIn ? PluggedIn : OnBattery;

        public override string SetConfiguredMode(bool pluggedIn, WindowsPowerMode mode)
        {
            _ = pluggedIn ? PluggedIn = mode : OnBattery = mode;
            return "";
        }
    }

    private static bool BatteryReportIsParsed()
    {
        const string Csv = "AppId;TimeStamp;ForegroundDurationSeconds;TotalEnergyConsumption;TimeInMSec\r\n" +
            "\\Device\\HarddiskVolume3\\Windows\\explorer.exe;2026-12-01 10:00:00;60;12,5;60000\r\n" +
            "\"C:\\Apps\\Tool; one.exe\";2026-12-01 10:00:00;0;1,234;60000\r\n" +
            "Unknown;2026-12-01 10:00:00;0;99;60000\r\n";
        object result = typeof(WindowsBatteryUsageService).GetMethod("ParseCsvRecords", BindingFlags.Static | BindingFlags.NonPublic)!.Invoke(null, [Csv])!;
        object[] rows = ((IEnumerable)result.GetType().GetProperty("Records")!.GetValue(result)!).Cast<object>().ToArray();
        T Get<T>(int row, string name) => (T)rows[row].GetType().GetProperty(name)!.GetValue(rows[row])!;
        return rows.Length == 2 &&
            Get<string>(0, "Name") == "File Explorer" && Get<double>(0, "EnergyMilliJoules") == 12.5 && Get<double>(0, "ForegroundMinutes") == 1 &&
            Get<string>(1, "Name") == "Tool; one" && Get<double>(1, "EnergyMilliJoules") == 1234;
    }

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

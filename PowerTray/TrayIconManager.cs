using System.ComponentModel;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Forms;
using System.Windows.Interop;
using System.Windows.Resources;
using System.Windows.Threading;
using PowerTray.Models;
using PowerTray.Services;
using PowerTray.ViewModels;
using PowerTray.Views;
using Application = System.Windows.Application;

namespace PowerTray;

public sealed class TrayIconManager : IDisposable
{
    private const string AppDisplayName = "PowerTray";
    private const int WmHotKey = 0x0312, FirstShortcutId = 5201;
    private const uint ModNoRepeat = 0x4000;
    private const string OpenKeys = "Ctrl+Alt+P";

    private readonly MainViewModel _viewModel;
    private readonly Func<SettingsWindow> _settingsWindowFactory;
    private readonly Func<DimmerWindow> _dimmerWindowFactory;
    private readonly Func<WindowsThemeSettingsWindow> _windowsThemeSettingsWindowFactory;
    private readonly NotifyIcon _notifyIcon;
    private readonly Icon _appIcon;
    private static readonly TimeSpan DashboardKeptReady = TimeSpan.FromMinutes(10);
    private static readonly TimeSpan PrepareAfter = TimeSpan.FromSeconds(20);
    private DashboardWindow? _dashboardWindow;
    private SettingsWindow? _settingsWindow;
    private DimmerWindow? _dimmerWindow;
    private WindowsThemeSettingsWindow? _windowsThemeSettingsWindow;
    private AppAlertWindow? _appAlertWindow;
    private readonly List<(DateTime At, Alert Alert)> _heldAlerts = [];
    private readonly DispatcherTimer _heldAlertsTimer = new() { Interval = TimeSpan.FromSeconds(5) };
    private SmallWindow? _smallWindow;
    // What Windows calls PowerTray for now, by id from the first one on.
    private readonly List<Action> _shortcuts = [];
    private string _shortcutsNow = string.Empty;
    private bool _disposed;

    public TrayIconManager(MainViewModel viewModel, Func<SettingsWindow> settingsWindowFactory, Func<DimmerWindow> dimmerWindowFactory, Func<WindowsThemeSettingsWindow> windowsThemeSettingsWindowFactory)
    {
        _viewModel = viewModel;
        _settingsWindowFactory = settingsWindowFactory;
        _dimmerWindowFactory = dimmerWindowFactory;
        _windowsThemeSettingsWindowFactory = windowsThemeSettingsWindowFactory;
        _viewModel.OpenSettingsRequested += (_, search) => ShowSettings(search);
        _viewModel.OpenWindowsThemeSettingsRequested += (_, _) => ShowWindowsThemeSettings();
        _viewModel.SmallWindowRequested += (_, _) => ToggleSmallWindow();
        _viewModel.PropertyChanged += ViewModel_PropertyChanged;
        _viewModel.NotificationRequested += ViewModel_NotificationRequested;
        _viewModel.AlertRequested += ViewModel_AlertRequested;
        _heldAlertsTimer.Tick += (_, _) => ShowHeldAlerts();
        _appIcon = LoadTrayIcon();
        _notifyIcon = CreateNotifyIcon();
        UpdateTrayStatus();
        ComponentDispatcher.ThreadFilterMessage += OnThreadMessage;
    }

    public void Show()
    {
        _notifyIcon.Visible = true;
        UpdateShortcuts(); // After the icon, which has to tell when the keys are taken.
        // Later: right after the sign-in everything else starts too.
        var prepareTimer = new DispatcherTimer(DispatcherPriority.ApplicationIdle) { Interval = PrepareAfter };
        prepareTimer.Tick += (_, _) =>
        {
            prepareTimer.Stop();
            PrepareDashboard();
            GiveMemoryBack(); // Reading the history leaves about 40 MB behind.
        };
        prepareTimer.Start();
        if (_viewModel.WasSmallWindowOpen)
        {
            ToggleSmallWindow();
        }
    }

    private void ToggleSmallWindow()
    {
        if (_smallWindow is { } open)
        {
            open.CloseForGood();
            return;
        }

        var window = new SmallWindow(_viewModel, ShowDashboard);
        _smallWindow = window;
        window.Closed += (_, _) => _smallWindow = null;
        // Its height is only known once it is laid out, so the first place is the top right corner.
        Rect place = FitScreen(new Rect(_viewModel.SmallWindowPlace?.Left ?? SystemParameters.WorkArea.Right - window.Width - 12, _viewModel.SmallWindowPlace?.Top ?? SystemParameters.WorkArea.Top + 12, window.Width, _viewModel.SmallWindowPlace?.Height ?? 0), AllScreens);
        window.Left = place.Left;
        window.Top = place.Top;
        window.Show();
        window.Remember(isOpen: true);
    }

    public void ShowDashboard()
    {
        Application.Current.Dispatcher.Invoke(() =>
        {
            _dashboardWindow ??= CreateDashboardWindow();
            if (_dashboardWindow.WindowState == WindowState.Minimized)
            {
                _dashboardWindow.WindowState = WindowState.Normal;
            }

            if (!_dashboardWindow.IsVisible)
            {
                PlaceDashboard(_dashboardWindow, _viewModel.DashboardPlace);
                _dashboardWindow.Show();
            }

            _dashboardWindow.Activate();
        });
    }

    // Does everything for the window that does not need it on the screen.
    private void PrepareDashboard()
    {
        if (_disposed || _dashboardWindow is not null || !_viewModel.KeepsWindowReady)
        {
            return;
        }

        DashboardWindow window = _dashboardWindow = CreateDashboardWindow();
        PlaceDashboard(window, _viewModel.DashboardPlace);
        new WindowInteropHelper(window).EnsureHandle();
        var content = (UIElement)window.Content;
        content.Measure(new System.Windows.Size(window.Width, window.Height));
        content.Arrange(new Rect(content.DesiredSize));
        content.UpdateLayout();
    }

    private static void GiveMemoryBack() => GC.Collect(2, GCCollectionMode.Aggressive, blocking: true, compacting: true);

    private DashboardWindow CreateDashboardWindow()
    {
        var window = new DashboardWindow(_viewModel);
        // Kept ready it takes about 65 MB, so not all day without being asked to.
        var discardTimer = new DispatcherTimer { Interval = DashboardKeptReady };
        discardTimer.Tick += (_, _) =>
        {
            discardTimer.Stop();
            if (_viewModel.KeepsWindowReady)
            {
                GiveMemoryBack();
            }
            else
            {
                window.Discard();
            }
        };
        window.IsVisibleChanged += (_, _) => discardTimer.IsEnabled = !window.IsVisible;
        window.Closed += (_, _) =>
        {
            discardTimer.Stop();
            if (ReferenceEquals(_dashboardWindow, window))
            {
                _dashboardWindow = null;
            }

            window.Dispatcher.BeginInvoke(GiveMemoryBack, DispatcherPriority.ApplicationIdle);
        };

        return window;
    }

    public void ShowSettings(string search = "")
    {
        Application.Current.Dispatcher.Invoke(() =>
        {
            if (_settingsWindow is not { IsVisible: true })
            {
                _settingsWindow = _settingsWindowFactory();
                _settingsWindow.Owner = _dashboardWindow is { IsVisible: true } ? _dashboardWindow : null;
                _settingsWindow.Show();
            }

            if (search.Length > 0)
            {
                _settingsWindow.Find(search);
            }

            _settingsWindow.Activate();
        });
    }

    public void ShowDimmer()
    {
        Application.Current.Dispatcher.Invoke(() =>
        {
            if (!_viewModel.IsScreenDimmerEnabled)
            {
                ShowSettings();
                return;
            }

            if (_dimmerWindow is { IsVisible: true })
            {
                _dimmerWindow.Activate();
                return;
            }

            var window = _dimmerWindowFactory();
            _dimmerWindow = window;
            window.Owner = _dashboardWindow is { IsVisible: true } ? _dashboardWindow : null;
            window.Closed += (_, _) =>
            {
                if (ReferenceEquals(_dimmerWindow, window))
                {
                    _dimmerWindow = null;
                }
            };
            window.Show();
            window.Activate();
        });
    }

    public void ShowWindowsThemeSettings()
    {
        Application.Current.Dispatcher.Invoke(() =>
        {
            if (_windowsThemeSettingsWindow is { IsVisible: true })
            {
                _windowsThemeSettingsWindow.Activate();
                return;
            }

            var window = _windowsThemeSettingsWindowFactory();
            _windowsThemeSettingsWindow = window;
            window.Owner = _dashboardWindow is { IsVisible: true } ? _dashboardWindow : null;
            window.Closed += (_, _) =>
            {
                if (ReferenceEquals(_windowsThemeSettingsWindow, window))
                {
                    _windowsThemeSettingsWindow = null;
                }
            };
            window.Show();
            window.Activate();
        });
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        ComponentDispatcher.ThreadFilterMessage -= OnThreadMessage;
        ReleaseShortcuts();
        _viewModel.PropertyChanged -= ViewModel_PropertyChanged;
        _viewModel.NotificationRequested -= ViewModel_NotificationRequested;
        _viewModel.AlertRequested -= ViewModel_AlertRequested;
        _heldAlertsTimer.Stop();
        _appAlertWindow?.Close();
        _notifyIcon.Visible = false;
        _notifyIcon.Dispose();
        _appIcon.Dispose();
    }

    private NotifyIcon CreateNotifyIcon()
    {
        var contextMenu = new ContextMenuStrip();
        contextMenu.Items.Add("Open Dashboard", null, (_, _) => ShowDashboard());
        var ticks = new List<(ToolStripMenuItem Item, Func<bool> IsActive)>();
        ToolStripMenuItem AddItem(ToolStripItemCollection items, string text, Func<bool> isActive, Action click)
        {
            var item = new ToolStripMenuItem(text, null, (_, _) => click());
            items.Add(item);
            ticks.Add((item, isActive));
            return item;
        }

        ToolStripMenuItem AddPreset(string text, BatteryPreset preset) =>
            AddItem(contextMenu.Items, text, () => _viewModel.IsBatteryPresetActive(preset), () => RunAndReport(() => _viewModel.ApplyBatteryPresetAsync(preset), "Changing the battery mode..."));

        ToolStripMenuItem readingsItem = AddItem(contextMenu.Items, "Background readings", () => _viewModel.IsBackgroundRecordingEnabled, ToggleBackgroundRecording);
        contextMenu.Items.Add(new ToolStripSeparator());
        int firstCharging = contextMenu.Items.Count;
        ToolStripMenuItem healthItem = AddPreset(_viewModel.HealthBatteryPresetMenuText, BatteryPreset.Health);
        ToolStripMenuItem balancedItem = AddPreset(_viewModel.BalancedBatteryPresetMenuText, BatteryPreset.Balanced);
        AddPreset("Charge to Full: Standard", BatteryPreset.Standard);
        AddItem(contextMenu.Items, "Charge to Full Once", () => _viewModel.IsChargeTopUpActive, () => RunAndReport(() => _viewModel.ChargeToFullOnceAsync(), "Changing the battery mode..."));
        ToolStripMenuItem fullByItem = AddItem(contextMenu.Items, "Charge to Full by a Time...", () => _viewModel.IsFullBySet, () =>
        {
            ShowDashboard();
            _viewModel.ShowFullByCommand.Execute(null);
        });
        AddPreset("Primarily AC Use", BatteryPreset.PrimarilyAcUse);
        AddPreset("Adaptive", BatteryPreset.Adaptive);
        contextMenu.Items.Add("Show Current Dell Charge Setting", null, (_, _) => RunAndReport(_viewModel.RefreshDellChargeAsync));
        ToolStripItem[] chargingItems = contextMenu.Items.Cast<ToolStripItem>().Skip(firstCharging).ToArray();
        contextMenu.Items.Add(new ToolStripSeparator());
        var powerModeMenu = new ToolStripMenuItem("Windows Power Mode");
        foreach (WindowsPowerMode mode in new[] { WindowsPowerMode.BestPowerEfficiency, WindowsPowerMode.Balanced, WindowsPowerMode.BestPerformance })
        {
            AddItem(powerModeMenu.DropDownItems, WindowsPowerModeService.ToDisplayName(mode), () => _viewModel.CurrentWindowsPowerMode == mode, () => RunAndReport(() => _viewModel.ApplyWindowsPowerModeAsync(mode)));
        }

        contextMenu.Items.Add(powerModeMenu);
        ToolStripMenuItem saveBatteryItem = AddItem(contextMenu.Items, "Save battery", () => _viewModel.IsSavingBattery, () => _viewModel.ToggleSaveBatteryCommand.Execute(null));
        ToolStripMenuItem boostItem = AddItem(contextMenu.Items, "CPU boost", () => !_viewModel.IsCpuBoostOff, () => _viewModel.ToggleCpuBoostCommand.Execute(null));
        var modesMenu = new ToolStripMenuItem("Modes");
        contextMenu.Items.Add(modesMenu);
        var devicesMenu = new ToolStripMenuItem("Devices") { ToolTipText = "Wi-Fi, Bluetooth, touch screen and camera" };
        contextMenu.Items.Add(devicesMenu);
        var awakeMenu = new ToolStripMenuItem("Keep Awake");
        foreach (AwakeChoice choice in MainViewModel.AwakeChoices)
        {
            AddItem(awakeMenu.DropDownItems, choice.Name, () => _viewModel.IsAwakeChoice(choice), () => _viewModel.KeepAwakeCommand.Execute(choice)); // Clicking the one that is on ends it.
        }

        contextMenu.Items.Add(awakeMenu);
        var thermalMenu = new ToolStripMenuItem();
        foreach (DellThermalProfile profile in Enum.GetValues<DellThermalProfile>())
        {
            // With power plan sync the pick is temporary, so it must not become the rule for this Wi-Fi network.
            AddItem(thermalMenu.DropDownItems, DellThermalRules.DisplayName(profile), () => _viewModel.IsDellThermalProfileActive(profile),
                () => RunAndReport(() => _viewModel.ApplyDellThermalProfileAsync(profile, saveWifiRule: _viewModel.IsDellThermalManualVisible), "Changing the Dell thermal profile..."));
        }

        contextMenu.Items.Add(thermalMenu);
        contextMenu.Items.Add(new ToolStripSeparator());
        ToolStripMenuItem smallWindowItem = AddItem(contextMenu.Items, "Small Window", () => _viewModel.IsSmallWindowOpen, ToggleSmallWindow);
        ToolStripItem dimmerItem = contextMenu.Items.Add("Screen Dimmer", null, (_, _) => ShowDimmer());
        ToolStripItem wifiItem = contextMenu.Items.Add("Wi-Fi Profiles", null, (_, _) => ShowWindowsThemeSettings());
        contextMenu.Items.Add("Settings", null, (_, _) => ShowSettings());
        contextMenu.Items.Add(new ToolStripSeparator());
        contextMenu.Items.Add("Exit", null, (_, _) => ExitApplication());
        contextMenu.Opening += (_, _) =>
        {
            _viewModel.RefreshCurrentWindowsPowerMode();
            healthItem.Text = _viewModel.HealthBatteryPresetMenuText;
            balancedItem.Text = _viewModel.BalancedBatteryPresetMenuText;
            readingsItem.Available = _viewModel.IsOn(Feature.TrayReadings);
            powerModeMenu.Available = _viewModel.IsOn(Feature.TrayPowerPlan);
            smallWindowItem.Available = _viewModel.IsOn(Feature.TraySmallWindow);
            dimmerItem.Available = _viewModel.IsScreenDimmerEnabled && _viewModel.IsOn(Feature.TrayDimmer);
            wifiItem.Available = _viewModel.IsOn(Feature.TrayWifi);
            bool isCharging = _viewModel.IsOn(Feature.TrayCharging) && _viewModel.WantsDellControls;
            Array.ForEach(chargingItems, item => item.Available = isCharging);
            (fullByItem.Text, fullByItem.Available) = (_viewModel.FullByMenuText.TrimStart('✓', ' '), isCharging && _viewModel.CanSetFullBy);
            saveBatteryItem.Available = _viewModel.IsSaveBatteryVisible && _viewModel.IsOn(Feature.TraySaveBattery);
            boostItem.Available = _viewModel.IsCpuBoostVisible && _viewModel.IsOn(Feature.TrayCpuBoost);
            modesMenu.Available = _viewModel.ShowModes && _viewModel.IsOn(Feature.TrayModes) && _viewModel.Modes.Count > 0;
            modesMenu.DropDownItems.Clear(); // The user can change them at any time.
            modesMenu.DropDownItems.AddRange([.. _viewModel.Modes.Select(mode => new ToolStripMenuItem(mode.Name, null, (_, _) => _viewModel.ToggleModeCommand.Execute(mode)) { Checked = mode.Name == _viewModel.CurrentMode?.Name, ToolTipText = MainViewModel.TextOf(mode) })]);
            awakeMenu.Available = _viewModel.HasKeepAwake && _viewModel.IsOn(Feature.TrayKeepAwake);
            (awakeMenu.Checked, awakeMenu.ToolTipText) = (_viewModel.IsKeptAwake, _viewModel.KeepAwakeToolTip);
            devicesMenu.Available = _viewModel.HasDeviceSwitches && _viewModel.IsOn(Feature.TrayDevices);
            if (devicesMenu.Available)
            {
                FillDevices(devicesMenu);
            }

            thermalMenu.Available = _viewModel.IsDellThermalControlVisible && _viewModel.IsOn(Feature.TrayThermal);
            thermalMenu.Text = _viewModel.IsDellThermalSyncVisible ? "Dell Thermal Profile (until next power change)" : "Dell Thermal Profile";
            ticks.ForEach(tick => tick.Item.Checked = tick.IsActive());
            TidySeparators(contextMenu.Items);
        };

        var icon = new NotifyIcon
        {
            Icon = _appIcon,
            Text = AppDisplayName,
            ContextMenuStrip = contextMenu,
            Visible = false
        };

        icon.MouseClick += (_, args) =>
        {
            if (args.Button == MouseButtons.Left)
            {
                ShowDashboard();
            }
        };

        return icon;
    }

    // Windows needs a moment to tell it: until then the menu shows what it was the last time.
    private async void FillDevices(ToolStripMenuItem menu)
    {
        ToolStripItem[] items = (await _viewModel.ReadDevicesAsync())
            .Select(device => new ToolStripMenuItem(device.Name, null, (_, _) => _viewModel.ToggleDeviceCommand.Execute(device)) { Checked = device.IsOn, ToolTipText = device.ToolTip }).ToArray();
        if (!_disposed)
        {
            menu.DropDownItems.Clear();
            menu.DropDownItems.AddRange(items);
        }
    }

    // A line only between two items that are there.
    public static void TidySeparators(ToolStripItemCollection items)
    {
        bool isNeeded = false;
        foreach (ToolStripItem item in items)
        {
            if (item is ToolStripSeparator)
            {
                item.Available = isNeeded;
                isNeeded = false;
            }
            else
            {
                isNeeded |= item.Available;
            }
        }
    }

    private void ViewModel_PropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (_disposed)
        {
            return;
        }

        if (e.PropertyName is nameof(MainViewModel.IsOpenShortcutEnabled) or nameof(MainViewModel.Modes))
        {
            UpdateShortcuts();
        }
        else if (e.PropertyName == nameof(MainViewModel.KeepsWindowReady))
        {
            if (_viewModel.KeepsWindowReady)
            {
                PrepareDashboard();
            }
            else if (_dashboardWindow is { IsVisible: false } window)
            {
                window.Discard();
            }
        }
        else if (e.PropertyName is nameof(MainViewModel.TrayText)
            or nameof(MainViewModel.IsMonitoringPaused)
            or nameof(MainViewModel.CpuTemperatureCelsius)
            or nameof(MainViewModel.PowerModeText))
        {
            UpdateTrayStatus();
        }
    }

    private void ViewModel_NotificationRequested(object? sender, string message)
    {
        if (!_disposed)
        {
            _notifyIcon.ShowBalloonTip(6000, AppDisplayName, message, ToolTipIcon.Info);
        }
    }

    private void ViewModel_AlertRequested(object? sender, Alert alert)
    {
        if (_disposed)
        {
            return;
        }

        bool isFullScreen = AppAlertWindow.IsFullScreen();
        if (isFullScreen && !alert.IsUrgent && _viewModel.HoldsAlertsInFullScreen)
        {
            _heldAlerts.Add((DateTime.Now, alert));
            _heldAlertsTimer.Start();
        }
        else if (isFullScreen ? alert.IsUrgent : alert.Buttons.Count > 0 && AppAlertWindow.CanShowNow())
        {
            _appAlertWindow?.Close();
            _appAlertWindow = new AppAlertWindow(alert, ShowDashboard);
            _appAlertWindow.Show();
        }
        else
        {
            // Windows decides what happens with the balloon, for example while the PC is locked.
            ViewModel_NotificationRequested(sender, alert.PlainText);
        }
    }

    private void ShowHeldAlerts()
    {
        if (AppAlertWindow.IsFullScreen())
        {
            return;
        }

        _heldAlertsTimer.Stop();
        Alert alert = Alert.Combine(_heldAlerts, _viewModel.ShowPastAlertsButton);
        _heldAlerts.Clear();
        ViewModel_AlertRequested(this, alert);
    }

    private void UpdateShortcuts()
    {
        var wanted = _viewModel.Shortcuts().ToList();
        if (_viewModel.IsOpenShortcutEnabled)
        {
            wanted.Insert(0, ("Open PowerTray", OpenKeys, false, ToggleDashboard));
        }

        string now = string.Join("|", wanted.Select(shortcut => $"{shortcut.Name}={shortcut.Keys}"));
        if (now == _shortcutsNow)
        {
            return;
        }

        _shortcutsNow = now;
        ReleaseShortcuts();
        var taken = new List<string>();
        foreach (var shortcut in wanted)
        {
            _shortcuts.Add(shortcut.Run);
            if (!HotKey.TryParse(shortcut.Keys, out uint modifiers, out uint key) || !RegisterHotKey(0, FirstShortcutId + _shortcuts.Count - 1, modifiers | (shortcut.Repeats ? 0 : ModNoRepeat), key))
            {
                taken.Add($"{shortcut.Keys} ({shortcut.Name})");
            }
        }

        if (taken.Count > 0)
        {
            ViewModel_NotificationRequested(this, $"Another program or shortcut already uses {string.Join(", ", taken)}. Choose other keys in Settings.");
        }
    }

    private void ReleaseShortcuts()
    {
        for (int i = 0; i < _shortcuts.Count; i++)
        {
            UnregisterHotKey(0, FirstShortcutId + i);
        }

        _shortcuts.Clear();
    }

    private void OnThreadMessage(ref MSG message, ref bool handled)
    {
        int index = message.message == WmHotKey && message.hwnd == 0 ? (int)message.wParam - FirstShortcutId : -1;
        if (index >= 0 && index < _shortcuts.Count)
        {
            handled = true;
            _shortcuts[index]();
        }
    }

    private void ToggleDashboard()
    {
        if (_dashboardWindow is { IsVisible: true, IsActive: true } window)
        {
            window.Close();
        }
        else
        {
            ShowDashboard();
        }
    }

    [DllImport("user32.dll")]
    private static extern bool RegisterHotKey(nint window, int id, uint modifiers, uint key);

    [DllImport("user32.dll")]
    private static extern bool UnregisterHotKey(nint window, int id);

    private void UpdateTrayStatus()
    {
        try
        {
            _notifyIcon.Icon = _appIcon;
            _notifyIcon.Text = TruncateTooltip(_viewModel.TrayText, 127); // Windows shows no more.
        }
        catch (Exception ex)
        {
            LogService.Error(ex, "Failed to update tray icon state.");
        }
    }

    private static string TruncateTooltip(string text, int maxLength) =>
        text.Length <= maxLength ? text : text[..Math.Max(0, maxLength - 1)] + "…";

    private static Icon LoadTrayIcon()
    {
        try
        {
            StreamResourceInfo? resource = Application.GetResourceStream(new Uri("pack://application:,,,/Assets/AppIcon.ico", UriKind.Absolute));
            if (resource?.Stream is null)
            {
                return SystemIcons.Application;
            }

            using Stream stream = resource.Stream;
            return new Icon(stream);
        }
        catch (Exception ex)
        {
            LogService.Error(ex, "Failed to load tray icon.");
            return SystemIcons.Application;
        }
    }

    private void RunAndReport(Func<Task<CommandResult>> action, string? progress = null) =>
        Application.Current.Dispatcher.InvokeAsync(async () =>
        {
            if (progress is not null)
            {
                _notifyIcon.ShowBalloonTip(2500, AppDisplayName, progress, ToolTipIcon.Info);
            }

            CommandResult result;
            try
            {
                result = await action();
            }
            catch (Exception ex)
            {
                LogService.Error(ex, "Tray menu action failed.");
                result = new CommandResult { Success = false, Message = ex.Message };
            }

            if (!_disposed)
            {
                _notifyIcon.ShowBalloonTip(6000, AppDisplayName, result.Message, result.Success ? ToolTipIcon.Info : ToolTipIcon.Warning);
            }
        });

    private void ToggleBackgroundRecording()
    {
        Application.Current.Dispatcher.Invoke(() => _viewModel.ToggleBackgroundRecordingCommand.Execute(null));
        _notifyIcon.ShowBalloonTip(2000, AppDisplayName, _viewModel.BackgroundRecordingStatusText, ToolTipIcon.Info);
    }

    // Where it was the last time, or next to the tray.
    private static void PlaceDashboard(Window window, WindowPlace? place)
    {
        Rect workArea = SystemParameters.WorkArea;
        double width = Math.Min(window.Width, workArea.Width - 24), height = Math.Min(window.Height, workArea.Height - 24);
        Rect bounds = place is null ? new Rect(workArea.Right - width - 12, workArea.Bottom - height - 12, width, height)
            : FitScreen(new Rect(place.Left, place.Top, place.Width, place.Height), AllScreens);
        window.Left = bounds.Left;
        window.Top = bounds.Top;
        window.Width = bounds.Width;
        window.Height = bounds.Height;
        window.WindowState = place is { IsMaximized: true } ? WindowState.Maximized : WindowState.Normal;
    }

    private static Rect AllScreens => new(SystemParameters.VirtualScreenLeft, SystemParameters.VirtualScreenTop, SystemParameters.VirtualScreenWidth, SystemParameters.VirtualScreenHeight);

    // A screen may be gone since. shortcut: all screens as one rectangle, look at each one if a window ever opens in a corner without a screen.
    public static Rect FitScreen(Rect window, Rect screens)
    {
        double width = Math.Min(window.Width, screens.Width), height = Math.Min(window.Height, screens.Height);
        return new Rect(Math.Clamp(window.Left, screens.Left, screens.Right - width), Math.Clamp(window.Top, screens.Top, screens.Bottom - height), width, height);
    }

    private void ExitApplication()
    {
        Dispose();
        Application.Current.Shutdown();
    }

}

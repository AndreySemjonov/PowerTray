using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using PowerTray.Models;
using PowerTray.ViewModels;
using ContextMenu = System.Windows.Controls.ContextMenu;
using MenuItem = System.Windows.Controls.MenuItem;

namespace PowerTray.Views;

public partial class DashboardWindow : Window
{
    private readonly MainViewModel _viewModel;
    // A menu or a question of this window is open, so an auto-hiding window stays.
    private bool _keepsOpen;
    private bool _isDiscarded;

    public DashboardWindow(MainViewModel viewModel)
    {
        InitializeComponent();
        _viewModel = viewModel;
        DataContext = viewModel;
        IsVisibleChanged += (_, _) => UpdateDashboardVisible();
        StateChanged += (_, _) => UpdateDashboardVisible();
        _viewModel.AppTestStarted += ViewModel_AppTestStarted;
        UpdateDashboardVisible();
    }

    // Closes for good and gives its memory back.
    public void Discard()
    {
        _isDiscarded = true;
        Close();
    }

    protected override void OnClosed(EventArgs e)
    {
        _viewModel.AppTestStarted -= ViewModel_AppTestStarted;
        base.OnClosed(e);
    }

    // Closed by somebody it is only hidden: the same window opens again in a fifth of the time. When the app ends, it closes all the same.
    protected override void OnClosing(CancelEventArgs e)
    {
        base.OnClosing(e);
        if (_isDiscarded)
        {
            return;
        }

        Rect bounds = WindowState == WindowState.Normal ? new Rect(Left, Top, ActualWidth, ActualHeight) : RestoreBounds;
        if (!e.Cancel && !bounds.IsEmpty)
        {
            _viewModel.RememberDashboardPlace(new WindowPlace(bounds.Left, bounds.Top, bounds.Width, bounds.Height, WindowState == WindowState.Maximized));
        }

        e.Cancel = true;
        Dispatcher.BeginInvoke(() =>
        {
            foreach (Window owned in OwnedWindows.Cast<Window>().ToArray())
            {
                owned.Close();
            }

            Hide(); // Not possible before the closing is over.
            _viewModel.ShowLiveCommand.Execute(null); // The next time it opens there.
        });
    }

    protected override void OnDeactivated(EventArgs e)
    {
        base.OnDeactivated(e);
        CloseIfFocusMovedOutsidePowerTray();
    }

    // Minimized nobody sees it, so the graphs and the quick readings stop.
    private void UpdateDashboardVisible()
    {
        bool isVisible = IsVisible && WindowState != WindowState.Minimized;
        // Without the graphics card the moving graphs take half a processor core.
        RenderOptions.ProcessRenderMode = isVisible ? RenderMode.Default : RenderMode.SoftwareOnly;
        _viewModel.IsDashboardVisible = isVisible;
    }

    private void ViewModel_AppTestStarted(object? sender, EventArgs e)
    {
        if (_viewModel.ShouldAutoHideDashboard)
        {
            Close();
        }
    }

    private void MinimizeButton_Click(object sender, RoutedEventArgs e) => WindowState = WindowState.Minimized;

    private void MaximizeButton_Click(object sender, RoutedEventArgs e) =>
        WindowState = WindowState == WindowState.Maximized ? WindowState.Normal : WindowState.Maximized;

    private void CloseButton_Click(object sender, RoutedEventArgs e) => Close();

    private void ContextMenuButton_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not FrameworkElement element || element.ContextMenu is null)
        {
            return;
        }

        OpenContextMenu(element);
    }

    // Keeps an auto-hiding window open while the right-click menu is.
    private void ContextMenu_Opening(object sender, ContextMenuEventArgs e)
    {
        e.Handled = true;
        OpenContextMenu((FrameworkElement)sender);
    }

    private void UsageApp_ContextMenuOpening(object sender, ContextMenuEventArgs e)
    {
        e.Handled = true;
        object? data = (sender as FrameworkElement)?.DataContext;
        ProcessRow? process = (data as RowItem<ProcessRow>)?.Row;
        AppUsageRow? app = process?.ToApp() ?? data as AppUsageRow ?? (data as RowItem<AppUsageRow>)?.Row;
        if (app is not { CanSlow: true } || sender is not FrameworkElement element)
        {
            return;
        }

        element.ContextMenu ??= new ContextMenu();

        // The menu keeps the app it was opened for, also when the list changes order below it.
        element.ContextMenu.Items.Clear();
        bool onBattery = _viewModel.IsSlowedOnBattery(app.Name);
        if (!onBattery)
        {
            element.ContextMenu.Items.Add(new MenuItem
            {
                Header = app.IsEfficient ? $"Turn off Efficiency mode for {app.Name}" : $"Efficiency mode for {app.Name}",
                ToolTip = "Runs the app slower to save battery, until it closes or PowerTray closes.",
                Command = _viewModel.ToggleEfficiencyModeCommand,
                CommandParameter = app
            });
        }

        element.ContextMenu.Items.Add(new MenuItem
        {
            Header = $"{(onBattery ? "✓ " : "")}Always use Efficiency mode on battery for {app.Name}",
            ToolTip = "Slows the app down when the laptop is unplugged and restores it when the charger is back. Needs background readings while the dashboard is closed.",
            Command = _viewModel.ToggleEfficiencyOnBatteryCommand,
            CommandParameter = app
        });
        AppRule rule = _viewModel.RuleOf(app.Name);
        MenuItem processors = AddMenu("Processors", MainViewModel.ProcessorsToolTip);
        foreach (int count in MainViewModel.ProcessorChoices)
        {
            AddChoice(processors, count == Environment.ProcessorCount ? $"All {count}" : $"{count} of {Environment.ProcessorCount}", (rule.Processors == 0 ? Environment.ProcessorCount : rule.Processors) == count, () => _viewModel.LimitProcessors(app.Name, count));
        }

        MenuItem plans = AddMenu("Power plan while it runs", MainViewModel.AppPlanToolTip);
        foreach (WindowsPowerMode? plan in new WindowsPowerMode?[] { null, WindowsPowerMode.BestPowerEfficiency, WindowsPowerMode.Balanced, WindowsPowerMode.BestPerformance })
        {
            AddChoice(plans, plan is { } mode ? Services.WindowsPowerModeService.ToDisplayName(mode) : "Do not change", rule.Plan == plan, () => _viewModel.SetPlanWhileRunning(app.Name, plan));
        }

        var tell = new MenuItem
        {
            Header = $"{(_viewModel.IsWatched(app.Name, process) ? "✓ " : "")}Tell me when {(process is { IsProcess: true } ? $"process {process.ProcessId}" : app.Name)} is done",
            ToolTip = "A message when it closes: how long it ran, and how much battery it used."
        };
        tell.Click += (_, _) => _viewModel.ToggleTellWhenDone(app.Name, process);
        element.ContextMenu.Items.Add(tell);
        if (process is not null && (process.IsPaused || MainViewModel.CanPause(process)))
        {
            element.ContextMenu.Items.Add(new MenuItem
            {
                Header = $"{(process.IsPaused ? "Continue" : "Pause")} {(process.IsProcess ? $"process {process.ProcessId}" : process.Name)}",
                ToolTip = _viewModel.PauseToolTip,
                Command = _viewModel.PauseProcessCommand,
                CommandParameter = process
            });
        }

        if (process is { CanEnd: true })
        {
            var end = new MenuItem { Header = process.IsProcess ? $"End process {process.ProcessId}" : $"End {process.Name}" };
            end.Click += (_, _) => End(process);
            element.ContextMenu.Items.Add(end);
        }

        OpenContextMenu(element);

        MenuItem AddMenu(string header, string toolTip)
        {
            var menu = new MenuItem { Header = header, ToolTip = toolTip };
            element.ContextMenu.Items.Add(menu);
            return menu;
        }

        static void AddChoice(MenuItem menu, string header, bool isChosen, Action choose)
        {
            var item = new MenuItem { Header = header, IsCheckable = true, IsChecked = isChosen, MinWidth = 180 };
            item.Click += (_, _) => choose();
            menu.Items.Add(item);
        }
    }

    private void ProcessRow_DoubleClick(object sender, MouseButtonEventArgs e)
    {
        // Two quick clicks on the arrow open and close the app; they are not meant for the row.
        if (e.ChangedButton == MouseButton.Left && e.OriginalSource is not FrameworkElement { TemplatedParent: System.Windows.Controls.Button })
        {
            _viewModel.ShowAppCommand.Execute(null);
        }
    }

    // The line above a group opens and closes it; its arrow does that by itself.
    private void ProcessRow_Click(object sender, MouseButtonEventArgs e)
    {
        if ((sender as FrameworkElement)?.DataContext is RowItem<ProcessRow> { Row: { IsGroup: true } group } && e.OriginalSource is not FrameworkElement { TemplatedParent: System.Windows.Controls.Button })
        {
            _viewModel.ExpandProcessCommand.Execute(group);
        }
    }

    private void ProcessList_KeyDown(object sender, System.Windows.Input.KeyEventArgs e)
    {
        if (_viewModel.SelectedProcess?.Row is not { } row)
        {
            return;
        }

        switch (e.Key)
        {
            case Key.Delete:
                End(row);
                break;
            case Key.Enter when row.IsGroup:
                _viewModel.ExpandProcessCommand.Execute(row);
                break;
            case Key.Enter:
                _viewModel.ShowAppCommand.Execute(null);
                break;
            case Key.Right when !row.IsExpanded:
            case Key.Left when row.IsExpanded:
                _viewModel.ExpandProcessCommand.Execute(row);
                break;
            default:
                return;
        }

        e.Handled = true;
    }

    private void OpenProcessFolder_Click(object sender, RoutedEventArgs e)
    {
        if (_viewModel.ProcessFile is { } file)
        {
            ShowInFolder(file);
        }
    }

    // explorer.exe does not take the path as one argument of its own.
    private static void ShowInFolder(string file) => System.Diagnostics.Process.Start("explorer.exe", $"/select,\"{file}\"").Dispose();

    private void EndProcess_Click(object sender, RoutedEventArgs e)
    {
        if (_viewModel.SelectedProcess?.Row is { } row)
        {
            End(row);
        }
    }

    private void End(ProcessRow row)
    {
        if (!row.CanEnd)
        {
            return;
        }

        string what = row.IsProcess ? $"process {row.ProcessId} of {row.Name}" : row.Count > 1 ? $"{row.Name} with its {row.Count} processes{(row.ScriptCount > 0 ? $", {row.ScriptCount} of them scripts started in it" : "")}" : row.Name;
        _keepsOpen = true;
        MessageBoxResult answer = System.Windows.MessageBox.Show(this, $"End {what}?\n\nWork that is not saved will be lost.", "PowerTray", MessageBoxButton.OKCancel, MessageBoxImage.Warning, MessageBoxResult.Cancel);
        _keepsOpen = false;
        if (answer == MessageBoxResult.OK)
        {
            _viewModel.EndProcesses(row);
        }
    }

    private void SystemRow_ContextMenuOpening(object sender, ContextMenuEventArgs e)
    {
        e.Handled = true;
        if (sender is not FrameworkElement { DataContext: RowItem<SystemRow> { Row: var row } } element)
        {
            return;
        }

        var menu = new ContextMenu();
        if (_viewModel.CanShowProcess(row.ProcessId))
        {
            Add("Show its process", () => _viewModel.ShowProcess(row.ProcessId));
        }

        if (MainViewModel.FindFile(row) is { } file)
        {
            Add("Open file location", () => ShowInFolder(file));
        }

        bool isConnection = row.First.Length > 0 && _viewModel.SystemViewIndex == (int)SystemView.Connections;
        Add(isConnection ? $"Copy {row.First}" : "Copy name", () => System.Windows.Clipboard.SetDataObject(isConnection ? row.First : row.Name, copy: true));
        element.ContextMenu = menu;
        OpenContextMenu(element);

        void Add(string header, Action run)
        {
            var item = new MenuItem { Header = header };
            item.Click += (_, _) =>
            {
                try
                {
                    run();
                }
                catch (Exception ex) // Another program can hold the clipboard.
                {
                    Services.LogService.Error(ex, $"{header} failed.");
                }
            };
            menu.Items.Add(item);
        }
    }

    private async void SwitchSystemRow_Click(object sender, RoutedEventArgs e)
    {
        if (_viewModel.SelectedSystemRow?.Row is not { } row)
        {
            return;
        }

        // Also while Windows asks for an administrator.
        _keepsOpen = true;
        try
        {
            if (row.Action != "Stop" || System.Windows.MessageBox.Show(this, $"Stop the service {row.Name}?\n\nWhat needs it stops working until it starts again.", "PowerTray", MessageBoxButton.OKCancel, MessageBoxImage.Warning, MessageBoxResult.Cancel) == MessageBoxResult.OK)
            {
                await _viewModel.SwitchSystemRowAsync(row);
            }
        }
        catch (Exception ex)
        {
            Services.LogService.Error(ex, $"Could not switch {row.Name}.");
            System.Windows.MessageBox.Show(this, ex.Message, "PowerTray", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
        finally
        {
            _keepsOpen = false;
        }
    }

    private void OpenContextMenu(FrameworkElement owner)
    {
        if (owner.ContextMenu is null)
        {
            return;
        }

        _keepsOpen = true;
        owner.ContextMenu.Closed -= ContextMenu_Closed;
        owner.ContextMenu.Closed += ContextMenu_Closed;
        owner.ContextMenu.PlacementTarget = owner;
        owner.ContextMenu.IsOpen = true;
    }

    private void ContextMenu_Closed(object? sender, RoutedEventArgs e)
    {
        if (sender is ContextMenu menu)
        {
            menu.Closed -= ContextMenu_Closed;
        }

        _keepsOpen = false;
        CloseIfFocusMovedOutsidePowerTray();
    }

    private void CloseIfFocusMovedOutsidePowerTray()
    {
        if (!_viewModel.ShouldAutoHideDashboard || !IsVisible || IsActive || _keepsOpen || OwnedWindows.Cast<Window>().Any(window => window.IsActive))
        {
            return;
        }

        Dispatcher.BeginInvoke(() =>
        {
            if (IsVisible && !IsActive && !_keepsOpen && !OwnedWindows.Cast<Window>().Any(window => window.IsActive))
            {
                Close();
            }
        });
    }
}

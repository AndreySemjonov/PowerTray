using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using PowerTray.Models;
using PowerTray.ViewModels;
using ContextMenu = System.Windows.Controls.ContextMenu;
using MenuItem = System.Windows.Controls.MenuItem;

namespace PowerTray.Views;

public partial class DashboardWindow : Window
{
    private readonly MainViewModel _viewModel;
    private bool _isContextMenuOpen;

    public DashboardWindow(MainViewModel viewModel)
    {
        InitializeComponent();
        _viewModel = viewModel;
        DataContext = viewModel;
        IsVisibleChanged += OnDashboardIsVisibleChanged;
        SizeChanged += OnDashboardSizeChanged;
        _viewModel.PropertyChanged += ViewModel_PropertyChanged;
        _viewModel.AppTestStarted += ViewModel_AppTestStarted;
        ApplyDashboardWindowHeight();
        UpdateDashboardClip();
        _viewModel.IsDashboardVisible = IsVisible;
    }

    protected override void OnClosed(EventArgs e)
    {
        _viewModel.PropertyChanged -= ViewModel_PropertyChanged;
        _viewModel.AppTestStarted -= ViewModel_AppTestStarted;
        base.OnClosed(e);
    }

    protected override void OnDeactivated(EventArgs e)
    {
        base.OnDeactivated(e);
        CloseIfFocusMovedOutsidePowerTray();
    }

    private void OnDashboardIsVisibleChanged(object sender, DependencyPropertyChangedEventArgs e) =>
        _viewModel.IsDashboardVisible = IsVisible;

    private void ViewModel_PropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(MainViewModel.DashboardWindowHeight))
        {
            ApplyDashboardWindowHeight();
        }
    }

    private void ViewModel_AppTestStarted(object? sender, EventArgs e)
    {
        if (_viewModel.ShouldAutoHideDashboard)
        {
            Close();
        }
    }

    private void ApplyDashboardWindowHeight()
    {
        double targetHeight = Math.Clamp(_viewModel.DashboardWindowHeight, MinHeight, Math.Max(MinHeight, Math.Min(MaxHeight, SystemParameters.WorkArea.Height - 24))); // The quick bar stays on small screens too.
        if (Math.Abs(Height - targetHeight) < 0.5)
        {
            return;
        }

        double previousHeight = ActualHeight > 0 ? ActualHeight : Height;
        Height = targetHeight;
        RepositionAfterHeightChange(previousHeight);
    }

    private void OnDashboardSizeChanged(object sender, SizeChangedEventArgs e)
    {
        UpdateDashboardClip();
        RepositionAfterHeightChange(e.PreviousSize.Height);
    }

    private void UpdateDashboardClip()
    {
        if (ActualWidth <= 0 || ActualHeight <= 0)
        {
            return;
        }

        var bounds = new Rect(0, 0, ActualWidth, ActualHeight);
        DashboardRoot.Clip = new RectangleGeometry(bounds, 12, 12);
        DashboardContent.Clip = new RectangleGeometry(bounds, 12, 12);
    }

    private void RepositionAfterHeightChange(double previousHeight)
    {
        if (!IsVisible)
        {
            return;
        }

        Rect workArea = SystemParameters.WorkArea;
        double previousBottom = Top + previousHeight;
        double trayAlignedBottom = workArea.Bottom - 12;
        bool wasBottomAligned = previousHeight > 0 && Math.Abs(previousBottom - trayAlignedBottom) <= 24;

        if (wasBottomAligned)
        {
            Top = Math.Max(workArea.Top, trayAlignedBottom - ActualHeight);
        }
        else
        {
            Top = Math.Min(Math.Max(workArea.Top, Top), Math.Max(workArea.Top, workArea.Bottom - ActualHeight - 12));
        }

        Left = Math.Min(Math.Max(workArea.Left, Left), Math.Max(workArea.Left, workArea.Right - ActualWidth - 12));
    }

    private void TitleBar_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (e.ClickCount == 2)
        {
            WindowState = WindowState == WindowState.Maximized ? WindowState.Normal : WindowState.Maximized;
            return;
        }

        DragMove();
    }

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
        AppUsageRow? app = data as AppUsageRow ?? (data as RowItem<AppUsageRow>)?.Row;
        if (app is not { CanSlow: true } || sender is not FrameworkElement { ContextMenu: not null } element)
        {
            return;
        }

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
        OpenContextMenu(element);
    }

    // The line follows the mouse; the view model finds the reading next to it.
    private void Lanes_MouseMove(object sender, System.Windows.Input.MouseEventArgs e)
    {
        double x = e.GetPosition(LaneTimes).X;
        bool isOverCharts = x >= 0 && x <= LaneTimes.ActualWidth;
        ((TranslateTransform)MomentLine.RenderTransform).X = x;
        _viewModel.NowPointer = isOverCharts ? x / LaneTimes.ActualWidth : null;
    }

    private void Lanes_MouseLeave(object sender, System.Windows.Input.MouseEventArgs e) => _viewModel.NowPointer = null;

    private void OpenContextMenu(FrameworkElement owner)
    {
        if (owner.ContextMenu is null)
        {
            return;
        }

        _isContextMenuOpen = true;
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

        _isContextMenuOpen = false;
        CloseIfFocusMovedOutsidePowerTray();
    }

    private void CloseIfFocusMovedOutsidePowerTray()
    {
        if (!_viewModel.ShouldAutoHideDashboard || !IsVisible || IsActive || _isContextMenuOpen || OwnedWindows.Cast<Window>().Any(window => window.IsActive))
        {
            return;
        }

        Dispatcher.BeginInvoke(() =>
        {
            if (IsVisible && !IsActive && !_isContextMenuOpen && !OwnedWindows.Cast<Window>().Any(window => window.IsActive))
            {
                WindowState = WindowState.Normal;
                Close();
            }
        });
    }
}

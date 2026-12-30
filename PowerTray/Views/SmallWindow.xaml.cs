using System.Windows;
using System.Windows.Input;
using PowerTray.Models;
using PowerTray.ViewModels;

namespace PowerTray.Views;

public partial class SmallWindow : Window
{
    private readonly MainViewModel _viewModel;
    private readonly Action _showDashboard;

    public SmallWindow(MainViewModel viewModel, Action showDashboard)
    {
        InitializeComponent();
        _viewModel = viewModel;
        _showDashboard = showDashboard;
        DataContext = viewModel;
        Loaded += (_, _) => viewModel.IsSmallWindowOpen = true;
        Closed += (_, _) => viewModel.IsSmallWindowOpen = false;
    }

    protected override void OnMouseLeftButtonDown(MouseButtonEventArgs e)
    {
        base.OnMouseLeftButtonDown(e);
        if (e.ClickCount == 2)
        {
            _showDashboard();
            return;
        }

        DragMove();
        Remember(isOpen: true);
    }

    // Exiting PowerTray does not come this way, so the window is there again the next time.
    private void CloseButton_Click(object sender, RoutedEventArgs e) => CloseForGood();

    public void CloseForGood()
    {
        Remember(isOpen: false);
        Close();
    }

    public void Remember(bool isOpen) => _viewModel.RememberSmallWindow(new WindowPlace(Left, Top, ActualWidth, ActualHeight, IsMaximized: false), isOpen);
}

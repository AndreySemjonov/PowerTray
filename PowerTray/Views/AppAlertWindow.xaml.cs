using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Threading;
using PowerTray.Models;

namespace PowerTray.Views;

// A notification with buttons. It never takes the keyboard focus and closes by itself, but not under the mouse.
public partial class AppAlertWindow : Window
{
    // A full-screen app, a full-screen game and a presentation.
    private const int FullScreen = 2, Presentation = 4;
    private const int AcceptsNotifications = 5;
    private readonly DispatcherTimer _closeTimer = new();
    private readonly Action _showDashboard;

    public AppAlertWindow(Alert alert, Action showDashboard)
    {
        InitializeComponent();
        _showDashboard = showDashboard;
        TitleText.Text = alert.Title;
        MessageText.Text = alert.Message;
        AppList.ItemsSource = alert.Apps;
        AppList.Visibility = alert.Apps is { Count: > 0 } ? Visibility.Visible : Visibility.Collapsed;
        ButtonList.ItemsSource = alert.Buttons;
        _closeTimer.Interval = alert.ShownFor;
        SizeChanged += (_, _) =>
        {
            Rect workArea = SystemParameters.WorkArea;
            Left = workArea.Right - ActualWidth - 12;
            Top = workArea.Bottom - ActualHeight - 12;
        };
        // It stays while somebody points at it, or is in it with the keyboard.
        MouseEnter += (_, _) => _closeTimer.Stop();
        MouseLeave += (_, _) => _closeTimer.IsEnabled = !IsKeyboardFocusWithin;
        IsKeyboardFocusWithinChanged += (_, _) => _closeTimer.IsEnabled = !IsKeyboardFocusWithin && !IsMouseOver;
        Closed += (_, _) => _closeTimer.Stop();
        _closeTimer.Tick += (_, _) => Close();
        _closeTimer.Start();
    }

    public static bool CanShowNow() => SHQueryUserNotificationState(out int state) != 0 || state == AcceptsNotifications;

    public static bool IsFullScreen() => SHQueryUserNotificationState(out int state) == 0 && state is >= FullScreen and <= Presentation;

    private void Button_Click(object sender, RoutedEventArgs e)
    {
        var button = (AlertButton)((FrameworkElement)sender).DataContext;
        Close();
        if (button.Question is not null && System.Windows.MessageBox.Show(button.Question, "PowerTray", MessageBoxButton.OKCancel, MessageBoxImage.Warning, MessageBoxResult.Cancel) != MessageBoxResult.OK)
        {
            return;
        }

        if (button.OpensDashboard)
        {
            _showDashboard();
        }

        button.Run();
    }

    // The window stays: the next app may need the same.
    private void AppButton_Click(object sender, RoutedEventArgs e)
    {
        var button = (System.Windows.Controls.Button)sender;
        ((AlertApp)button.DataContext).Button?.Run();
        button.IsEnabled = false;
        button.Content = "Done";
    }

    private void CloseButton_Click(object sender, RoutedEventArgs e) => Close();

    [DllImport("shell32.dll")]
    private static extern int SHQueryUserNotificationState(out int state);
}

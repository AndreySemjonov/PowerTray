using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Threading;

namespace PowerTray.Views;

// A notification with buttons. It never takes the keyboard focus and closes by itself, but not under the mouse.
public partial class AppAlertWindow : Window
{
    private const int AcceptsNotifications = 5;
    private readonly DispatcherTimer _closeTimer = new();
    private readonly Action? _slowDown;
    private readonly Action _show;

    public AppAlertWindow(string title, string message, Action? slowDown, Action show, TimeSpan shownFor)
    {
        InitializeComponent();
        _slowDown = slowDown;
        _show = show;
        TitleText.Text = title;
        MessageText.Text = message;
        _closeTimer.Interval = shownFor;
        SlowDownButton.Visibility = slowDown is null ? Visibility.Collapsed : Visibility.Visible;
        SizeChanged += (_, _) =>
        {
            Rect workArea = SystemParameters.WorkArea;
            Left = workArea.Right - ActualWidth - 12;
            Top = workArea.Bottom - ActualHeight - 12;
        };
        MouseEnter += (_, _) => _closeTimer.Stop();
        MouseLeave += (_, _) => _closeTimer.Start();
        Closed += (_, _) => _closeTimer.Stop();
        _closeTimer.Tick += (_, _) => Close();
        _closeTimer.Start();
    }

    public static bool CanShowNow() => SHQueryUserNotificationState(out int state) != 0 || state == AcceptsNotifications;

    private void SlowDownButton_Click(object sender, RoutedEventArgs e)
    {
        Close();
        _slowDown?.Invoke();
    }

    private void ShowButton_Click(object sender, RoutedEventArgs e)
    {
        Close();
        _show();
    }

    private void CloseButton_Click(object sender, RoutedEventArgs e) => Close();

    [DllImport("shell32.dll")]
    private static extern int SHQueryUserNotificationState(out int state);
}

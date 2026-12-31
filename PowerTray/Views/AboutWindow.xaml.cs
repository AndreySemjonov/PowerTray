using System.Diagnostics;
using System.Reflection;
using System.Windows;
using System.Windows.Input;
using PowerTray.Services;

namespace PowerTray.Views;

public partial class AboutWindow : Window
{
    private const string GitHubUrl = "https://github.com/AndreySemjonov/PowerTray";

    private NewVersion? _newVersion;

    public AboutWindow()
    {
        InitializeComponent();
        VersionText.Text = $"Version {GetAppVersion()}";
    }

    private void CloseButton_Click(object sender, RoutedEventArgs e) => Close();

    private void TitleBar_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (e.ClickCount == 2)
        {
            return;
        }

        DragMove();
    }

    private void OpenGitHubButton_Click(object sender, RoutedEventArgs e)
    {
        Process.Start(new ProcessStartInfo(GitHubUrl)
        {
            UseShellExecute = true
        });
    }

    // The first click looks, the second one installs what was found.
    private async void UpdateButton_Click(object sender, RoutedEventArgs e)
    {
        UpdateButton.IsEnabled = false;
        try
        {
            if (_newVersion is { Setup: not null } found)
            {
                VersionText.Text = $"Downloading {found.Name}... Windows asks for an administrator, then PowerTray closes and starts again.";
                await UpdateCheck.InstallAsync(found);
                System.Windows.Application.Current.Shutdown();
                return;
            }

            VersionText.Text = "Asking GitHub...";
            _newVersion = await UpdateCheck.FindNewerAsync();
            VersionText.Text = _newVersion is null ? $"Version {GetAppVersion()}. There is no newer one."
                : _newVersion.Setup is null ? $"{_newVersion.Name} is out. Get it on GitHub." : $"{_newVersion.Name} is out, you have {GetAppVersion()}.";
            UpdateButton.Content = _newVersion?.Setup is null ? "Check for updates" : $"Install {_newVersion.Version}";
        }
        catch (Exception ex) // No network, or Windows' question was answered with No.
        {
            LogService.Error(ex, "The update did not work.");
            VersionText.Text = $"That did not work: {ex.Message}";
        }
        finally
        {
            UpdateButton.IsEnabled = true;
        }
    }

    private static string GetAppVersion()
    {
        Version? version = Assembly.GetExecutingAssembly().GetName().Version;
        return version is null
            ? "0.0.0"
            : $"{version.Major}.{version.Minor}.{version.Build}";
    }
}

using System.Windows;
using System.Windows.Input;
using PowerTray.Services;
using PowerTray.ViewModels;

namespace PowerTray.Views;

// Three steps for a new user. It changes the same settings as the Settings window, and only when it is finished.
public partial class GuideWindow : Window
{
    private readonly SettingsViewModel _settings;
    private readonly Action _learnNow;
    private int _step;

    public GuideWindow(SettingsViewModel settings, Action learnNow)
    {
        InitializeComponent();
        _settings = settings;
        _learnNow = learnNow;
        DataContext = settings;
        LearnText.Text = $"To tell what each app really costs, PowerTray has to learn this PC once. It takes {DrainLesson.Length.TotalMinutes:N0} minutes on battery: the screen brightness and the CPU load change by themselves, so leave the PC alone meanwhile.";
        ShowStep();
    }

    private void ShowStep()
    {
        for (int i = 0; i < Steps.Children.Count; i++)
        {
            Steps.Children[i].Visibility = i == _step ? Visibility.Visible : Visibility.Collapsed;
        }

        // Looked at again on every step: the user may unplug in between.
        bool isOnBattery = SystemParameters.PowerLineStatus == System.Windows.PowerLineStatus.Offline;
        LearnBox.IsEnabled = isOnBattery;
        LearnLaterText.Text = isOnBattery ? "You can also do it later on the Live tab." : "This only works on battery, and the charger is plugged in now. You find it later on the Live tab.";
        StepText.Text = $"Step {_step + 1} of {Steps.Children.Count}";
        BackButton.Visibility = _step > 0 ? Visibility.Visible : Visibility.Collapsed;
        NextButton.Content = _step == Steps.Children.Count - 1 ? "Finish" : "Next";
    }

    private void NextButton_Click(object sender, RoutedEventArgs e)
    {
        if (_step < Steps.Children.Count - 1)
        {
            _step++;
            ShowStep();
            return;
        }

        Close(); // First: saving closes the Settings window it may belong to, and then ShowDialog would never return.
        _settings.SaveCommand.Execute(null);
        if (LearnBox.IsChecked == true)
        {
            _learnNow();
        }
    }

    private void BackButton_Click(object sender, RoutedEventArgs e)
    {
        _step--;
        ShowStep();
    }

    private void CloseButton_Click(object sender, RoutedEventArgs e) => Close();

    private void TitleBar_MouseLeftButtonDown(object sender, MouseButtonEventArgs e) => DragMove();
}

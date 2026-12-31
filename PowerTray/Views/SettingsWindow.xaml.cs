using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using PowerTray.ViewModels;

namespace PowerTray.Views;

public partial class SettingsWindow : Window
{
    public SettingsWindow(SettingsViewModel viewModel)
    {
        InitializeComponent();
        MaxHeight = SystemParameters.WorkArea.Height;
        DataContext = viewModel;
        viewModel.Saved += (_, _) => Close();
        PreviewKeyDown += (_, e) =>
        {
            if (e.Key == Key.F && Keyboard.Modifiers == ModifierKeys.Control)
            {
                SearchBox.Focus();
                e.Handled = true;
            }
        };
    }

    public event EventHandler? GuideRequested;

    private void GuideButton_Click(object sender, RoutedEventArgs e) => GuideRequested?.Invoke(this, EventArgs.Empty);

    // Leaves only the lines with these words, on all tabs. A match in the title of a group shows the whole group.
    private void SearchBox_TextChanged(object sender, TextChangedEventArgs e)
    {
        string text = SearchBox.Text.Trim();
        foreach (TabItem tab in Tabs.Items)
        {
            TextBlock? title = null;
            bool isTitleMatch = false, isAnyShown = false;
            foreach (FrameworkElement line in ((StackPanel)((ScrollViewer)tab.Content).Content).Children)
            {
                bool isMatch = text.Length == 0 || Contains(line, text);
                if (line is TextBlock block && block.Style == Resources["GroupTitle"])
                {
                    (title, isTitleMatch) = (block, isMatch);
                }

                bool isShown = isMatch || isTitleMatch;
                Show(line, isShown);
                isAnyShown |= isShown;
                if (isShown && title is not null)
                {
                    Show(title, true);
                }
            }

            Show(tab, isAnyShown);
        }

        TabItem? first = Tabs.Items.Cast<TabItem>().FirstOrDefault(tab => tab.Visibility == Visibility.Visible);
        if (first is not null && Tabs.SelectedItem is not TabItem { Visibility: Visibility.Visible })
        {
            Tabs.SelectedItem = first;
        }

        Show(Tabs, first is not null);
        NothingFoundText.Visibility = first is null ? Visibility.Visible : Visibility.Collapsed;

        // Cleared instead of visible: the style of a note hides it while it is empty.
        static void Show(FrameworkElement element, bool isShown)
        {
            if (isShown)
            {
                element.ClearValue(VisibilityProperty);
            }
            else
            {
                element.Visibility = Visibility.Collapsed;
            }
        }
    }

    private static bool Contains(DependencyObject element, string text) =>
        new[] { (element as TextBlock)?.Text, (element as ContentControl)?.Content as string, (element as FrameworkElement)?.ToolTip as string }
            .Concat((element as ItemsControl)?.Items.Cast<object>().Select(item => item.ToString()) ?? [])
            .Any(part => part?.Contains(text, StringComparison.CurrentCultureIgnoreCase) == true)
        || LogicalTreeHelper.GetChildren(element).OfType<DependencyObject>().Any(child => Contains(child, text));

    private void AboutButton_Click(object sender, RoutedEventArgs e) => new AboutWindow { Owner = this }.ShowDialog();

    private void CloseButton_Click(object sender, RoutedEventArgs e) => Close();

    private void BiosSetupPasswordBox_PasswordChanged(object sender, RoutedEventArgs e)
    {
        if (DataContext is SettingsViewModel viewModel && sender is System.Windows.Controls.PasswordBox passwordBox)
        {
            viewModel.BiosSetupPassword = passwordBox.Password;
        }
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

    private void MinimizeButton_Click(object sender, RoutedEventArgs e) => WindowState = WindowState.Minimized;
}

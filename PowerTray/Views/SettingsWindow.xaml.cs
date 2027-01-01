using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using PowerTray.ViewModels;

namespace PowerTray.Views;

public partial class SettingsWindow : Window
{
    private static IReadOnlyList<(string Name, string Place)>? _names;

    // Only to read the names in it.
    private SettingsWindow() => InitializeComponent();

    public SettingsWindow(SettingsViewModel viewModel) : this()
    {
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

    public event EventHandler? CpuTestRequested;

    private void CpuTest_Click(object sender, RoutedEventArgs e) => CpuTestRequested?.Invoke(this, EventArgs.Empty);

    private void GuideButton_Click(object sender, RoutedEventArgs e) => GuideRequested?.Invoke(this, EventArgs.Empty);

    public void Find(string text) => SearchBox.Text = text;

    // The settings and where they are, for the search in the main window.
    public static IReadOnlyList<(string Name, string Place)> ReadNames()
    {
        if (_names is null)
        {
            var window = new SettingsWindow();
            _names = window.Tabs.Items.Cast<TabItem>().SelectMany(window.NamesOn)
                .Concat(Services.PowerControlInfo.All.Select(info => (info.Name, "Laptop"))).Concat(Models.FeatureInfo.All.Where(info => info.Text.Length > 0).Select(info => (info.Name, "Features"))).ToArray();
            window.Close();
        }

        return _names;
    }

    private static UIElementCollection LinesOf(TabItem tab) => ((StackPanel)((ScrollViewer)tab.Content).Content).Children;

    private IEnumerable<(string, string)> NamesOn(TabItem tab)
    {
        string group = string.Empty;
        foreach (FrameworkElement line in LinesOf(tab))
        {
            string name = NameOf(line);
            if (line is TextBlock { Style: { } style })
            {
                group = style == Resources["GroupTitle"] ? $", {name}" : group;
            }
            else if (name.Length > 0)
            {
                yield return (name, $"{tab.Header}{group}");
            }
        }
    }

    // The words beside or on the control.
    private static string NameOf(DependencyObject element) => element switch
    {
        TextBlock { Text: "" } link => System.Windows.Automation.AutomationProperties.GetName(link),
        TextBlock block => block.Text,
        System.Windows.Controls.CheckBox { Content: string text } => text,
        System.Windows.Controls.Panel => LogicalTreeHelper.GetChildren(element).OfType<DependencyObject>().Select(NameOf).FirstOrDefault(name => name.Length > 1) ?? string.Empty, // Not the "-" between two boxes.
        _ => string.Empty
    };

    // Leaves only the lines with these words, on all tabs. A match in the title of a group shows the whole group.
    private void SearchBox_TextChanged(object sender, TextChangedEventArgs e)
    {
        string text = SearchBox.Text.Trim();
        foreach (TabItem tab in Tabs.Items)
        {
            TextBlock? title = null;
            bool isTitleMatch = false, isAnyShown = false;
            foreach (FrameworkElement line in LinesOf(tab))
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
        new[] { (element as TextBlock)?.Text, (element as ContentControl)?.Content as string, (element as FrameworkElement)?.ToolTip as string, (element as FrameworkElement)?.Tag as string }
            .Concat((element as ItemsControl)?.Items.Cast<object>().Select(item => item.ToString()) ?? [])
            .Any(part => part?.Contains(text, StringComparison.CurrentCultureIgnoreCase) == true)
        || LogicalTreeHelper.GetChildren(element).OfType<DependencyObject>().Any(child => Contains(child, text));

    // The field shows the keys that are pressed in it.
    private void Keys_PreviewKeyDown(object sender, System.Windows.Input.KeyEventArgs e)
    {
        if (((FrameworkElement)sender).DataContext is not IHasKeys row || e.Key == Key.Tab)
        {
            return;
        }

        e.Handled = true;
        if (e.Key is Key.Delete or Key.Back && Keyboard.Modifiers == ModifierKeys.None)
        {
            row.Keys = string.Empty;
        }
        else if (Services.HotKey.ToText(Keyboard.Modifiers, e.Key == Key.System ? e.SystemKey : e.Key) is { } keys)
        {
            row.Keys = keys;
        }
    }

    private void ExtensionButton_Click(object sender, RoutedEventArgs e) =>
        System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("explorer.exe", $"\"{System.IO.Path.Combine(AppContext.BaseDirectory, "BrowserExtension")}\""))?.Dispose();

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

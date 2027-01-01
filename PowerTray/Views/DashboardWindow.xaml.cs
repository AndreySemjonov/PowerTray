using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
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
    // Below this the name of a process would have no room beside all columns.
    private const double WideWidth = 1000;
    private const double LiveGraphMinHeight = 250;

    public DashboardWindow(MainViewModel viewModel)
    {
        InitializeComponent();
        _viewModel = viewModel;
        DataContext = viewModel;
        ArrangeLive();
        Share(AppsGraphRow, AppsListRow, viewModel.AppsGraphShare);
        Share(HistoryGraphRow, HistoryListRow, viewModel.HistoryGraphShare);
        IsVisibleChanged += (_, _) => UpdateDashboardVisible();
        StateChanged += (_, _) => UpdateDashboardVisible();
        _viewModel.AppTestStarted += ViewModel_AppTestStarted;
        _viewModel.PropertyChanged += ViewModel_PropertyChanged;
        SizeChanged += (_, e) =>
        {
            _viewModel.IsDashboardWide = e.NewSize.Width >= WideWidth;
            ArrangeControls();
        };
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
        _viewModel.PropertyChanged -= ViewModel_PropertyChanged;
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

        if (!e.Cancel)
        {
            Remember();
        }

        e.Cancel = true;
        Dispatcher.BeginInvoke(() =>
        {
            foreach (Window owned in OwnedWindows.Cast<Window>().ToArray())
            {
                owned.Close();
            }

            Hide(); // Not possible before the closing is over.
            _viewModel.CloseSearch();
            _viewModel.IsControlsOpen = _viewModel.KeepsControlsOpen;
            _viewModel.ShowLiveCommand.Execute(null); // The next time it opens there.
        });
    }

    private void Remember()
    {
        Rect bounds = WindowState == WindowState.Normal ? new Rect(Left, Top, ActualWidth, ActualHeight) : RestoreBounds;
        if (!bounds.IsEmpty)
        {
            KeepLiveShare();
            _viewModel.AppsGraphShare = ShareOf(AppsGraphRow, AppsListRow);
            _viewModel.HistoryGraphShare = ShareOf(HistoryGraphRow, HistoryListRow);
            _viewModel.RememberDashboard(new WindowPlace(bounds.Left, bounds.Top, bounds.Width, bounds.Height, WindowState == WindowState.Maximized));
        }
    }

    // The bar between them leaves both heights as stars.
    private static void Share(RowDefinition graph, RowDefinition list, double share) => (graph.Height, list.Height) = (new GridLength(share, GridUnitType.Star), new GridLength(1 - share, GridUnitType.Star));

    private static double ShareOf(RowDefinition graph, RowDefinition list) => graph.Height.Value / (graph.Height.Value + list.Height.Value);

    private void ViewModel_PropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(MainViewModel.IsLiveGraphVisible))
        {
            KeepLiveShare();
            ArrangeLive();
        }
        else if (e.PropertyName == nameof(MainViewModel.KeepsControlsOpen))
        {
            ArrangeControls();
        }
    }

    // Without the graph, the cards take only the height they need, and the list has the rest.
    private void ArrangeLive()
    {
        LiveGraphRow.MinHeight = _viewModel.IsLiveGraphVisible ? LiveGraphMinHeight : 0;
        if (_viewModel.IsLiveGraphVisible)
        {
            Share(LiveGraphRow, LiveListRow, _viewModel.LiveGraphShare);
        }
        else
        {
            LiveGraphRow.Height = GridLength.Auto;
        }
    }

    private void KeepLiveShare()
    {
        if (LiveGraphRow.Height.IsStar)
        {
            _viewModel.LiveGraphShare = ShareOf(LiveGraphRow, LiveListRow);
        }
    }

    // A window that stays open for days would lose it in a power cut.
    private void Splitter_DragCompleted(object sender, System.Windows.Controls.Primitives.DragCompletedEventArgs e) => Remember();

    protected override void OnDeactivated(EventArgs e)
    {
        base.OnDeactivated(e);
        CloseIfFocusMovedOutsidePowerTray();
    }

    private void SearchButton_Click(object sender, RoutedEventArgs e) => OpenSearch();

    private void OpenSearch(string text = "")
    {
        _ = _viewModel.OpenSearchAsync(SettingsWindow.ReadNames);
        _viewModel.SearchText = text;
        UpdateLayout(); // A hidden box takes no keys.
        SearchAllBox.Focus();
    }

    // A file dropped anywhere on the window: which app uses it? Before the text boxes, which would say no to a file.
    protected override void OnPreviewDragOver(System.Windows.DragEventArgs e)
    {
        base.OnPreviewDragOver(e);
        if (e.Data.GetDataPresent(System.Windows.DataFormats.FileDrop))
        {
            e.Effects = System.Windows.DragDropEffects.Link;
            e.Handled = true;
        }
    }

    protected override void OnPreviewDrop(System.Windows.DragEventArgs e)
    {
        base.OnPreviewDrop(e);
        if (e.Data.GetData(System.Windows.DataFormats.FileDrop) is string[] { Length: > 0 } files)
        {
            e.Handled = true;
            Activate();
            OpenSearch(files[0]);
        }
    }

    private void Target_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        // Windows then tells about the mouse outside of this window too.
        if (((UIElement)sender).CaptureMouse())
        {
            e.Handled = true;
            _keepsOpen = true;
            _viewModel.PointAtWindow();
        }
    }

    private void Target_MouseMove(object sender, System.Windows.Input.MouseEventArgs e)
    {
        if (((UIElement)sender).IsMouseCaptured)
        {
            _viewModel.PointAtWindow();
        }
    }

    private void Target_MouseLeftButtonUp(object sender, MouseButtonEventArgs e)
    {
        if (((UIElement)sender).IsMouseCaptured)
        {
            _viewModel.StopPointing(isChosen: true);
            ((UIElement)sender).ReleaseMouseCapture();
        }
    }

    // Also when Windows or another program takes the mouse away.
    private void Target_LostMouseCapture(object sender, System.Windows.Input.MouseEventArgs e)
    {
        _keepsOpen = false;
        _viewModel.StopPointing(isChosen: false);
    }

    // The keys work on the list while the box keeps them.
    private void SearchAllBox_PreviewKeyDown(object sender, System.Windows.Input.KeyEventArgs e)
    {
        switch (e.Key)
        {
            case Key.Down or Key.Up when SearchList.Items.Count > 0:
                SearchList.SelectedIndex = Math.Clamp(SearchList.SelectedIndex + (e.Key == Key.Down ? 1 : -1), 0, SearchList.Items.Count - 1);
                SearchList.ScrollIntoView(SearchList.SelectedItem);
                break;
            case Key.Enter:
                _viewModel.OpenSearchResult();
                break;
            case Key.Escape:
                _viewModel.CloseSearch();
                break;
            default:
                return;
        }

        e.Handled = true;
    }

    private void SearchList_MouseLeftButtonUp(object sender, MouseButtonEventArgs e)
    {
        // Not the scroll bar.
        if ((e.OriginalSource as FrameworkElement)?.DataContext is SearchItem)
        {
            _viewModel.OpenSearchResult();
        }
    }

    private void SearchShade_MouseLeftButtonDown(object sender, MouseButtonEventArgs e) => _viewModel.CloseSearch();

    // Ctrl+1 to 4: the pages. Ctrl+F: the filter of the list. Ctrl+K: search everything.
    protected override void OnPreviewKeyDown(System.Windows.Input.KeyEventArgs e)
    {
        base.OnPreviewKeyDown(e);
        if (e.Key == Key.Escape && _viewModel is { IsControlsOpen: true, KeepsControlsOpen: false, IsSearchOpen: false })
        {
            _viewModel.IsControlsOpen = false;
            ControlsButton.Focus();
            e.Handled = true;
            return;
        }

        if (e.KeyboardDevice.Modifiers != ModifierKeys.Control)
        {
            return;
        }

        ICommand? page = e.Key switch
        {
            Key.D1 or Key.NumPad1 => _viewModel.ShowLiveCommand,
            Key.D2 or Key.NumPad2 when _viewModel.ShowAppsTab => _viewModel.ShowUsageDetailsCommand,
            Key.D3 or Key.NumPad3 when _viewModel.ShowHistoryTab => _viewModel.ShowHistoryCommand,
            Key.D4 or Key.NumPad4 when _viewModel.ShowSystemTab => _viewModel.ShowSystemCommand,
            _ => null
        };
        if (page is not null)
        {
            _viewModel.CloseSearch();
            page.Execute(null);
            e.Handled = true;
        }
        else if (e.Key == Key.K && _viewModel.IsSearchOn)
        {
            OpenSearch();
            e.Handled = true;
        }
        else if (e.Key == Key.F)
        {
            _viewModel.CloseSearch();
            FocusFilter();
            e.Handled = true;
        }
    }

    // Pages without a filter lead to the process list.
    private void FocusFilter()
    {
        bool isSystem = _viewModel.IsSystemPageVisible && _viewModel.IsSystemListVisible;
        if (!isSystem)
        {
            _viewModel.ShowLiveCommand.Execute(null);
            UpdateLayout(); // A hidden box takes no keys.
        }

        System.Windows.Controls.TextBox box = isSystem ? SystemFilterBox : ProcessFilterBox;
        box.Focus();
        box.SelectAll();
    }

    // From the filter into its list, so that a process can be found and ended without the mouse.
    private void FilterBox_PreviewKeyDown(object sender, System.Windows.Input.KeyEventArgs e)
    {
        System.Windows.Controls.ListBox list = sender == SystemFilterBox ? SystemList : ProcessList;
        if (e.Key != Key.Down || list.Items.Count == 0)
        {
            return;
        }

        // The first line can be the title of a group.
        list.SelectedIndex = list.Items.Count > 1 && list.Items[0] is RowItem<ProcessRow> { Row.IsGroup: true } ? 1 : 0;
        list.ScrollIntoView(list.SelectedItem);
        list.UpdateLayout();
        (list.ItemContainerGenerator.ContainerFromIndex(list.SelectedIndex) as UIElement)?.Focus();
        e.Handled = true;
    }

    private (string Kind, System.Windows.Point From)? _draggedCard;
    private string? _draggedOver;

    private static string? CardAt(object? source) => RowAt(source)?.Kind;

    private static LiveCard? RowAt(object? source)
    {
        var element = source as DependencyObject;
        while (element is not null and not ListBoxItem)
        {
            element = element is Visual ? VisualTreeHelper.GetParent(element) : LogicalTreeHelper.GetParent(element);
        }

        return ((element as ListBoxItem)?.DataContext as RowItem<LiveCard>)?.Row;
    }

    private void Cards_PreviewMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (Keyboard.Modifiers == ModifierKeys.Control)
        {
            // Otherwise the list would take the choice back.
            e.Handled = true;
            ToggleSecondCard(sender, e.OriginalSource);
            return;
        }

        _draggedCard = CardAt(e.OriginalSource) is { } kind ? (kind, e.GetPosition(this)) : null;
        _draggedOver = _draggedCard?.Kind;
    }

    // The cards make room while one is dragged over them.
    private void Cards_PreviewMouseMove(object sender, System.Windows.Input.MouseEventArgs e)
    {
        if (e.LeftButton != MouseButtonState.Pressed || _draggedCard is not { } card)
        {
            _draggedCard = null;
            return;
        }

        System.Windows.Vector moved = e.GetPosition(this) - card.From;
        if (Math.Abs(moved.Y) < SystemParameters.MinimumVerticalDragDistance && Math.Abs(moved.X) < SystemParameters.MinimumHorizontalDragDistance)
        {
            return;
        }

        // The list has the mouse since the click, and would choose every card on the way.
        Mouse.Capture(null);
        string? over = CardAt(((UIElement)sender).InputHitTest(e.GetPosition((UIElement)sender)));
        // Only once per card: two disks have two cards that move together.
        if (over is not null && over != _draggedOver)
        {
            _draggedOver = over;
            _viewModel.MoveCard(card.Kind, over);
        }

        e.Handled = true;
    }

    // Only the Live page has room for two graphs.
    private void ToggleSecondCard(object list, object source)
    {
        if (list == LiveCardList && RowAt(source) is { } card)
        {
            _viewModel.ToggleSecondCard(card);
        }
    }

    private void Cards_PreviewKeyDown(object sender, System.Windows.Input.KeyEventArgs e)
    {
        if (e.KeyboardDevice.Modifiers == ModifierKeys.Control && e.Key is Key.Enter or Key.Space)
        {
            e.Handled = true;
            ToggleSecondCard(sender, e.OriginalSource);
            return;
        }

        if (e.KeyboardDevice.Modifiers != ModifierKeys.Control || e.Key is not (Key.Up or Key.Down) || CardAt(e.OriginalSource) is not { } kind)
        {
            return;
        }

        e.Handled = true;
        var list = (System.Windows.Controls.ListBox)sender;
        string[] kinds = list.Items.Cast<RowItem<LiveCard>>().Select(item => item.Row.Kind).Distinct().ToArray();
        if (kinds.ElementAtOrDefault(Array.IndexOf(kinds, kind) + (e.Key == Key.Up ? -1 : 1)) is { } target)
        {
            _viewModel.MoveCard(kind, target);
            (list.ItemContainerGenerator.ContainerFromItem(list.SelectedItem) as UIElement)?.Focus();
        }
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

    private void ModesButton_Click(object sender, RoutedEventArgs e)
    {
        var button = (FrameworkElement)sender;
        button.ContextMenu.Items.Clear();
        foreach (Models.WorkMode mode in _viewModel.Modes)
        {
            bool isOn = mode.Name == _viewModel.CurrentMode?.Name;
            button.ContextMenu.Items.Add(new MenuItem
            {
                Header = new TextBlock { Text = $"{mode.Name}: {MainViewModel.TextOf(mode)}" }, // As text: an underscore in a name would become an access key.
                InputGestureText = mode.Keys, IsCheckable = true, IsChecked = isOn, Command = _viewModel.ToggleModeCommand, CommandParameter = mode
            });
        }

        button.ContextMenu.Items.Add(new Separator());
        button.ContextMenu.Items.Add(new MenuItem { Header = "Save how it is now as a mode...", Command = _viewModel.SaveModeCommand });
        button.ContextMenu.Items.Add(new MenuItem { Header = "Change modes and shortcuts...", Command = _viewModel.OpenModeSettingsCommand });
        OpenContextMenu(button);
    }

    private void AwakeButton_Click(object sender, RoutedEventArgs e)
    {
        var button = (FrameworkElement)sender;
        button.ContextMenu.Items.Clear();
        foreach (AwakeChoice choice in MainViewModel.AwakeChoices)
        {
            button.ContextMenu.Items.Add(new MenuItem { Header = choice.Name, IsCheckable = true, IsChecked = _viewModel.IsAwakeChoice(choice), Command = _viewModel.KeepAwakeCommand, CommandParameter = choice });
        }

        if (_viewModel.IsKeptAwake)
        {
            button.ContextMenu.Items.Add(new Separator());
            button.ContextMenu.Items.Add(new MenuItem { Header = "Turn off", ToolTip = _viewModel.KeepAwakeToolTip, Command = _viewModel.KeepAwakeCommand });
        }

        OpenContextMenu(button);
    }

    private void CpuSpeedButton_Click(object sender, RoutedEventArgs e)
    {
        var button = (FrameworkElement)sender;
        var info = Services.PowerControlInfo.Of(Models.PowerControl.CpuSpeed);
        button.ContextMenu.Items.Clear();
        foreach (int speed in info.Values)
        {
            button.ContextMenu.Items.Add(new MenuItem { Header = info.NameOf(speed), IsCheckable = true, IsChecked = _viewModel.IsCpuSpeed(speed), Command = _viewModel.ChooseCpuSpeedCommand, CommandParameter = speed });
        }

        button.ContextMenu.Items.Add(new Separator());
        button.ContextMenu.Items.Add(new MenuItem { Header = "As in Windows", IsCheckable = true, IsChecked = _viewModel.IsCpuSpeed(null), Command = _viewModel.ChooseCpuSpeedCommand });
        OpenContextMenu(button);
    }

    private void ControlsButton_Click(object sender, RoutedEventArgs e)
    {
        _viewModel.IsControlsOpen = !_viewModel.IsControlsOpen;
        if (_viewModel.IsControlsOpen)
        {
            ControlsPanel.UpdateLayout();
            ControlsPanel.MoveFocus(new TraversalRequest(FocusNavigationDirection.First));
        }
    }

    // A click beside the panel closes it, and does what it would do without the panel too.
    protected override void OnPreviewMouseDown(MouseButtonEventArgs e)
    {
        base.OnPreviewMouseDown(e);
        if (!_viewModel.KeepsControlsOpen && !ControlsPanel.IsMouseOver && !ControlsButton.IsMouseOver)
        {
            _viewModel.IsControlsOpen = false;
        }
    }

    // Wi-Fi and the others may have been switched elsewhere meanwhile.
    protected override void OnActivated(EventArgs e)
    {
        base.OnActivated(e);
        if (_viewModel.IsControlsOpen)
        {
            _ = _viewModel.RefreshDevicesAsync();
        }
    }

    // With the pin it stands beside the page where there is room for both, so that it hides nothing.
    private void ArrangeControls()
    {
        bool isBeside = _viewModel.KeepsControlsOpen && ActualWidth >= WideWidth + ControlsPanel.Width;
        Grid.SetColumn(ControlsPanel, isBeside ? 1 : 0);
        Grid.SetColumnSpan(ControlsPanel, isBeside ? 1 : 2);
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

        MenuItem priorities = AddMenu("Priority", MainViewModel.PriorityToolTipOfRule);
        foreach (PriorityChoice choice in MainViewModel.Priorities.Prepend(new PriorityChoice(0, "Do not change")))
        {
            AddChoice(priorities, choice.Name, rule.Priority == choice.Value, () => _viewModel.KeepPriority(app.Name, choice.Value));
        }

        MenuItem plans = AddMenu("Power plan while it runs", MainViewModel.AppPlanToolTip);
        foreach (WindowsPowerMode? plan in new WindowsPowerMode?[] { null, WindowsPowerMode.BestPowerEfficiency, WindowsPowerMode.Balanced, WindowsPowerMode.BestPerformance })
        {
            AddChoice(plans, plan is { } mode ? Services.WindowsPowerModeService.ToDisplayName(mode) : "Do not change", rule.Plan == plan, () => _viewModel.SetPlanWhileRunning(app.Name, plan));
        }

        if (_viewModel.GraphicsFilesOf(app.Name) is { Count: > 0 } files)
        {
            int chosen = Services.GraphicsChoice.Read(files[0]);
            MenuItem graphics = AddMenu("Graphics chip", "This PC has two. The power-saving one makes the battery last longer, the fast one is for games and 3D. Windows keeps the choice, also without PowerTray.");
            foreach (int choice in new[] { Services.GraphicsChoice.Automatic, Services.GraphicsChoice.PowerSaving, Services.GraphicsChoice.Fast })
            {
                AddChoice(graphics, MainViewModel.GraphicsText(choice), choice == chosen, () => _viewModel.ChooseGraphics(app.Name, files, choice));
            }
        }

        MenuItem budget = AddMenu("Battery budget a day", _viewModel.BudgetToolTip(app.Name));
        foreach (int wattHours in MainViewModel.BudgetChoices.Prepend(0))
        {
            AddChoice(budget, wattHours == 0 ? "None" : _viewModel.BudgetText(wattHours), rule.Budget == wattHours, () => _viewModel.SetBudget(app.Name, wattHours, rule.SlowsOverBudget));
        }

        budget.Items.Add(new Separator());
        AddChoice(budget, "Slow it down from then on", rule.SlowsOverBudget, () => _viewModel.SetBudget(app.Name, rule.Budget, !rule.SlowsOverBudget));
        ((MenuItem)budget.Items[^1]!).IsEnabled = rule.Budget > 0;
        AddSwitch("Don't warn me about it", "No alerts that this app is busy, was left running, heats the CPU or got worse with an update.", rule.IsQuiet, () => _viewModel.SetQuiet(app.Name, !rule.IsQuiet));
        if (_viewModel.IsScreenDimmerEnabled || rule.HasNoDimmer)
        {
            AddSwitch("No screen dimmer while it is in front", "For photos and films: the dimmer comes back when you go to another window.", rule.HasNoDimmer, () => _viewModel.SetNoDimmer(app.Name, !rule.HasNoDimmer));
        }

        DoneAction? whenDone = _viewModel.WhenDone(app.Name, process);
        MenuItem done = AddMenu($"{(whenDone is null ? "" : "✓ ")}When {(process is { IsProcess: true } ? $"process {process.ProcessId}" : app.Name)} is done", "For long jobs: a message with how long it ran and how much battery it used, and the PC stays awake for it.");
        foreach ((DoneAction? action, string text) in new (DoneAction?, string)[] { (null, "Nothing"), (DoneAction.Tell, "Tell me"), (DoneAction.StayAwake, "Tell me, and keep the PC awake until then"), (DoneAction.ThenSleep, "Keep the PC awake until then, then let it sleep") })
        {
            AddChoice(done, text, whenDone == action, () => _viewModel.SetWhenDone(app.Name, process, action));
        }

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

        if (process is not null && _viewModel.CanRestart(process))
        {
            var restart = new MenuItem { Header = $"Restart {process.Name}", ToolTip = "Closes it and starts it again." };
            restart.Click += (_, _) => Restart(process);
            element.ContextMenu.Items.Add(restart);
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

        void AddSwitch(string header, string toolTip, bool isOn, Action toggle)
        {
            var item = new MenuItem { Header = $"{(isOn ? "✓ " : "")}{header}", ToolTip = toolTip };
            item.Click += (_, _) => toggle();
            element.ContextMenu.Items.Add(item);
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
        if (Ask($"End {what}?\n\nWork that is not saved will be lost."))
        {
            _viewModel.EndProcesses(row);
        }
    }

    private async void Restart(ProcessRow row)
    {
        if (Ask($"Restart {row.Name}?\n\nIt is asked to close first, so it can offer to save your work. Then it starts again."))
        {
            await _viewModel.RestartAppAsync(row, () => Ask($"{row.Name} is still open. Maybe it asks you something.\n\nEnd it anyway? Work that is not saved will be lost."));
        }
    }

    private bool Ask(string question)
    {
        _keepsOpen = true;
        MessageBoxResult answer = System.Windows.MessageBox.Show(this, question, "PowerTray", MessageBoxButton.OKCancel, MessageBoxImage.Warning, MessageBoxResult.Cancel);
        _keepsOpen = false;
        return answer == MessageBoxResult.OK;
    }

    // After the menu is closed, which allows an auto-hiding window to close again.
    private void SaveHistory_Click(object sender, RoutedEventArgs e) =>
        Dispatcher.BeginInvoke(System.Windows.Threading.DispatcherPriority.Background, () => SaveHistory((string)((MenuItem)sender).Tag));

    private void SaveHistory(string what)
    {
        (string extension, string filter) = what switch { "Picture" => (".png", "Picture|*.png"), "Report" => (".html", "Page for the browser|*.html"), _ => (".csv", "Table for Excel|*.csv") };
        var dialog = new Microsoft.Win32.SaveFileDialog
        {
            FileName = $"{_viewModel.HistoryFileName}{(what == "Picture" ? "" : $" {what.ToLowerInvariant()}")}",
            DefaultExt = extension,
            Filter = filter
        };
        _keepsOpen = true;
        try
        {
            if (dialog.ShowDialog(this) == true)
            {
                if (what == "Picture")
                {
                    SavePicture(HistoryPage, dialog.FileName);
                }
                else if (what == "Report")
                {
                    System.IO.File.WriteAllText(dialog.FileName, _viewModel.HistoryReport());
                    // They chose to make it, so they want to see it.
                    System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(dialog.FileName) { UseShellExecute = true })?.Dispose();
                }
                else
                {
                    Services.CsvTable.Save(dialog.FileName, what == "Apps" ? _viewModel.HistoryAppsTable() : _viewModel.HistoryReadingsTable());
                }
            }
        }
        catch (Exception ex) when (ex is System.IO.IOException or UnauthorizedAccessException or System.ComponentModel.Win32Exception) // Mostly: still open in Excel.
        {
            System.Windows.MessageBox.Show(this, ex.Message, "PowerTray", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
        finally
        {
            _keepsOpen = false;
        }
    }

    // Sharper than on the screen, with the color of the window behind it.
    private void SavePicture(FrameworkElement page, string file)
    {
        const double scale = 2, margin = 12;
        var picture = new DrawingVisual();
        using (DrawingContext context = picture.RenderOpen())
        {
            context.DrawRectangle(Background, null, new Rect(0, 0, page.ActualWidth + 2 * margin, page.ActualHeight + 2 * margin));
            context.DrawRectangle(new VisualBrush(page) { Stretch = Stretch.None }, null, new Rect(margin, margin, page.ActualWidth, page.ActualHeight));
        }

        var bitmap = new RenderTargetBitmap((int)((page.ActualWidth + 2 * margin) * scale), (int)((page.ActualHeight + 2 * margin) * scale), 96 * scale, 96 * scale, PixelFormats.Pbgra32);
        bitmap.Render(picture);
        var png = new PngBitmapEncoder { Frames = { BitmapFrame.Create(bitmap) } };
        using System.IO.FileStream stream = System.IO.File.Create(file);
        png.Save(stream);
    }

    private void SystemRow_ContextMenuOpening(object sender, ContextMenuEventArgs e)
    {
        e.Handled = true;
        if (sender is not FrameworkElement { DataContext: RowItem<SystemRow> { Row: var row } } element)
        {
            return;
        }

        bool isProgram = _viewModel.SystemViewIndex == (int)SystemView.Programs;
        var menu = new ContextMenu();
        if (_viewModel.CanShowProcess(row.ProcessId))
        {
            Add(isProgram ? $"Show {row.First}" : "Show its process", () => _viewModel.ShowProcess(row.ProcessId));
        }

        // There the process is the one that starts it.
        if (!isProgram && MainViewModel.FindFile(row) is { } file)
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

    private async void PutEverythingBack_Click(object sender, RoutedEventArgs e)
    {
        if (!Ask("Put everything in this list back?\n\nWhat you set for single apps here is deleted too: processors, priority, power plan and Efficiency mode on battery."))
        {
            return;
        }

        try
        {
            await _viewModel.PutEverythingBackAsync();
        }
        catch (Exception ex)
        {
            Services.LogService.Error(ex, "Could not put everything back.");
            System.Windows.MessageBox.Show(this, ex.Message, "PowerTray", MessageBoxButton.OK, MessageBoxImage.Warning);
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

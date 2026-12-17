using System.ComponentModel;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Threading;
using ProtoSim.App.Services;
using ProtoSim.App.ViewModels;

namespace ProtoSim.App;

public partial class MainWindow : Window
{
    private readonly DispatcherTimer _placementSaveTimer;
    private bool _shutdownStarted;
    private bool _shutdownComplete;
    private bool _closePromptOpen;

    public MainWindow()
    {
        InitializeComponent();
        // On macOS the Dock shows the app bundle's icon (sized to Apple's grid); a window icon would replace it.
        if (!OperatingSystem.IsMacOS())
            Icon = new WindowIcon(Avalonia.Platform.AssetLoader.Open(new Uri("avares://ProtoSim/icon.ico")));
        _placementSaveTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(400) };
        _placementSaveTimer.Tick += (_, _) =>
        {
            _placementSaveTimer.Stop();
            SavePlacement();
        };
        PositionChanged += (_, _) => SchedulePlacementSave();
        SizeChanged += (_, _) => SchedulePlacementSave();
        DataContextChanged += OnDataContextChanged;
        NavSplitter.DragCompleted += (_, _) =>
        {
            if (DataContext is MainViewModel { LeftPanelCollapsed: false }) RememberNavWidth(NavColumn.ActualWidth);
        };

        // Shortcuts use Command on macOS and Ctrl elsewhere.
        if (OperatingSystem.IsMacOS())
        {
            foreach (var binding in KeyBindings.ToList())
                if (binding.Gesture is { } g && g.KeyModifiers.HasFlag(KeyModifiers.Control))
                    binding.Gesture = new KeyGesture(g.Key, (g.KeyModifiers & ~KeyModifiers.Control) | KeyModifiers.Meta);
        }
    }

    private ColumnDefinition NavColumn => ContentGrid.ColumnDefinitions[0];

    private MainViewModel? _vm;

    private void OnDataContextChanged(object? sender, EventArgs e)
    {
        if (_vm != null) _vm.PropertyChanged -= OnViewModelChanged;
        _vm = DataContext as MainViewModel;
        if (_vm != null) _vm.PropertyChanged += OnViewModelChanged;
        ApplyPanels();
    }

    private void OnViewModelChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(MainViewModel.ShowLinksPanel) or nameof(MainViewModel.LeftPanelCollapsed))
            ApplyPanels();
    }

    /// <summary>Sizes the left panel and its lists from the view settings (hidden lists give their space to the others).</summary>
    private void ApplyPanels()
    {
        if (_vm is not { } vm) return;
        NavGrid.RowDefinitions[3].Height = vm.ShowLinksPanel ? new GridLength(2, GridUnitType.Star) : new GridLength(0);
        if (vm.LeftPanelCollapsed)
        {
            if (NavColumn.Width.IsAbsolute && NavColumn.ActualWidth > 0) RememberNavWidth(NavColumn.ActualWidth);
            NavColumn.MinWidth = 0;
            NavColumn.Width = new GridLength(0);
        }
        else
        {
            NavColumn.MinWidth = 220;
            NavColumn.Width = new GridLength(Math.Clamp(UiLayout.Current.LeftPanelWidth, 220, 900));
        }
    }

    private static void RememberNavWidth(double width)
    {
        if (Math.Abs(UiLayout.Current.LeftPanelWidth - width) < 0.5) return;
        UiLayout.Current.LeftPanelWidth = width;
        UiLayout.Save();
    }

    private void SchedulePlacementSave()
    {
        if (!IsLoaded || _shutdownComplete) return;
        _placementSaveTimer.Stop();
        _placementSaveTimer.Start();
    }

    private void SavePlacement()
    {
        if (WindowState == WindowState.Minimized) return;
        UiLayout.Current.MainWindow = WindowPlacement.From(this);
        UiLayout.Save();
    }

    protected override async void OnClosing(WindowClosingEventArgs e)
    {
        base.OnClosing(e);

        if (_shutdownComplete || DataContext is not MainViewModel vm)
            return;

        if (_shutdownStarted || _closePromptOpen)
        {
            e.Cancel = true;
            return;
        }

        // Unsaved changes: Save, Discard or Cancel. Cancel (or cancelling the save dialog) keeps the app open.
        e.Cancel = true;
        _closePromptOpen = true;
        bool close;
        try { close = await vm.ConfirmCloseAsync(); }
        finally { _closePromptOpen = false; }
        if (!close) return;

        _shutdownStarted = true;
        IsEnabled = false;
        _placementSaveTimer.Stop();
        SavePlacement();

        try
        {
            await vm.ShutdownAsync();
        }
        catch (Exception)
        {
            // exiting anyway
        }
        finally
        {
            _shutdownComplete = true;
        }

        // Close after the current closing event has exited.
        Dispatcher.UIThread.Post(Close);
    }

    // ---- Device groups ----

    /// <summary>Right-click on a device: start/stop it and move it to a group.</summary>
    private void OnDeviceMenuOpening(object? sender, CancelEventArgs e)
    {
        if (sender is not ContextMenu menu || menu.DataContext is not DeviceViewModel device || _vm is not { } vm) return;
        vm.SelectedDevice = device;
        var move = new MenuItem { Header = "_Move to group" };
        foreach (var item in GroupMenuItems(vm, device)) move.Items.Add(item);
        menu.Items.Clear();
        menu.Items.Add(new MenuItem { Header = "_Start", Command = device.StartCommand });
        menu.Items.Add(new MenuItem { Header = "S_top", Command = device.StopCommand });
        menu.Items.Add(new Separator());
        menu.Items.Add(move);
        menu.Items.Add(new MenuItem { Header = "D_uplicate", Command = vm.DuplicateSelectedCommand });
        menu.Items.Add(new MenuItem { Header = "_Remove…", Command = vm.RemoveSelectedCommand });
    }

    /// <summary>Simulation › Move device to group, for the selected device.</summary>
    private void OnMoveToGroupMenuOpened(object? sender, Avalonia.Interactivity.RoutedEventArgs e)
    {
        if (!ReferenceEquals(e.Source, MoveToGroupMenu) || _vm is not { SelectedDevice: { } device } vm) return;
        MoveToGroupMenu.Items.Clear();
        foreach (var item in GroupMenuItems(vm, device)) MoveToGroupMenu.Items.Add(item);
    }

    /// <summary>The existing groups (current one checked), "New group…" and "No group".</summary>
    private static IEnumerable<Control> GroupMenuItems(MainViewModel vm, DeviceViewModel device)
    {
        foreach (var name in vm.DeviceGroupNames)
        {
            var item = new MenuItem
            {
                Header = name,
                ToggleType = MenuItemToggleType.Radio,
                IsChecked = string.Equals(device.Group, name, StringComparison.OrdinalIgnoreCase),
            };
            item.Click += (_, _) => vm.MoveToGroup(device, name);
            yield return item;
        }
        var add = new MenuItem { Header = "_New group…" };
        add.Click += (_, _) =>
        {
            var name = Views.TextPromptDialog.Ask("New group", $"Group name for {device.Name}. Devices in a group are listed together and the group can be collapsed.");
            if (!string.IsNullOrEmpty(name)) vm.MoveToGroup(device, name);
        };
        yield return add;
        if (device.IsInGroup)
        {
            yield return new Separator();
            var none = new MenuItem { Header = "N_o group" };
            none.Click += (_, _) => vm.MoveToGroup(device, null);
            yield return none;
        }
    }

    private void OnStartGroup(object? sender, Avalonia.Interactivity.RoutedEventArgs e)
    {
        if ((sender as Control)?.DataContext is DeviceGroupViewModel group && _vm is { } vm && vm.StartGroupCommand.CanExecute(group))
            vm.StartGroupCommand.Execute(group);
    }

    private void OnStopGroup(object? sender, Avalonia.Interactivity.RoutedEventArgs e)
    {
        if ((sender as Control)?.DataContext is DeviceGroupViewModel group && _vm is { } vm && vm.StopGroupCommand.CanExecute(group))
            vm.StopGroupCommand.Execute(group);
    }

    private void OnRenameGroup(object? sender, Avalonia.Interactivity.RoutedEventArgs e)
    {
        if ((sender as Control)?.DataContext is not DeviceGroupViewModel group || _vm is not { } vm) return;
        var name = Views.TextPromptDialog.Ask("Rename group", "New name for the group. Using the name of another group merges the two.", group.Name);
        if (!string.IsNullOrEmpty(name)) vm.RenameGroup(group.Name, name);
    }

    private void OnUngroup(object? sender, Avalonia.Interactivity.RoutedEventArgs e)
    {
        if ((sender as Control)?.DataContext is DeviceGroupViewModel group && _vm is { } vm) vm.RenameGroup(group.Name, null);
    }
}

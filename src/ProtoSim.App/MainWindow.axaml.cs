using System.ComponentModel;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Threading;
using Avalonia.VisualTree;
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
        Opened += OnNavigationOpened;
        ClientList.AddHandler(PointerPressedEvent, OnClientListPointerPressed, Avalonia.Interactivity.RoutingStrategies.Tunnel);
        ClientList.AddHandler(PointerMovedEvent, OnClientListPointerMoved, Avalonia.Interactivity.RoutingStrategies.Tunnel);
        ClientList.AddHandler(PointerReleasedEvent, OnClientListPointerReleased, Avalonia.Interactivity.RoutingStrategies.Tunnel);
        ClientList.PointerCaptureLost += (_, _) => EndClientDrag();
        NavPanelSplitter.DragCompleted += (_, _) => SavePanelRatio();
        DeviceList.AddHandler(PointerPressedEvent, OnDeviceListPointerPressed, Avalonia.Interactivity.RoutingStrategies.Tunnel);
        DeviceList.AddHandler(PointerMovedEvent, OnDeviceListPointerMoved, Avalonia.Interactivity.RoutingStrategies.Tunnel);
        DeviceList.AddHandler(PointerReleasedEvent, OnDeviceListPointerReleased, Avalonia.Interactivity.RoutingStrategies.Tunnel);
        DeviceList.PointerCaptureLost += (_, _) => EndDeviceDrag();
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
        else if (e.PropertyName == nameof(MainViewModel.Selected))
            Dispatcher.UIThread.Post(BringSelectedTabIntoView, DispatcherPriority.Loaded);
    }

    /// <summary>Keeps the selected page tab in view when there are more tabs than fit (the web UI scrolls it into view too).</summary>
    private void BringSelectedTabIntoView()
    {
        if (_vm is not { } vm) return;
        var index = vm.Tabs.IndexOf(vm.Tabs.FirstOrDefault(t => t.IsSelected)!);
        if (index >= 0) PageTabList.ContainerFromIndex(index)?.BringIntoView();
    }

    /// <summary>Sizes the left panel and its lists from the view settings (hidden lists give their space to the others).</summary>
    private void ApplyPanels()
    {
        if (_vm is not { } vm) return;
        UpdateNavigationPanels();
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
        CloseNavigationWindowsForShutdown();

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
        var move = new MenuItem { Header = "_Move to Group" };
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

    /// <summary>The existing groups (current one checked), "New Group…" and "No Group".</summary>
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
        var add = new MenuItem { Header = "_New Group…" };
        add.Click += (_, _) =>
        {
            var name = Views.TextPromptDialog.Ask("New Group", $"Group name for {device.Name}. Devices in a group are listed together and the group can be collapsed.");
            if (!string.IsNullOrEmpty(name)) vm.MoveToGroup(device, name);
        };
        yield return add;
        if (device.IsInGroup)
        {
            yield return new Separator();
            var none = new MenuItem { Header = "N_o Group" };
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
        var name = Views.TextPromptDialog.Ask("Rename Group", "New name for the group. Using the name of another group merges the two.", group.Name);
        if (!string.IsNullOrEmpty(name)) vm.RenameGroup(group.Name, name);
    }

    private void OnUngroup(object? sender, Avalonia.Interactivity.RoutedEventArgs e)
    {
        if ((sender as Control)?.DataContext is DeviceGroupViewModel group && _vm is { } vm) vm.RenameGroup(group.Name, null);
    }

    // ---- Drag and drop in the device list ----
    // Drag a device between others to reorder it, onto a group header to add it to the group, onto another device to
    // make a new group of the two, or below the list to take it out of its group. Uses pointer capture, not OS drag
    // and drop, so it behaves the same on every platform.

    private DeviceViewModel? _dragDevice;
    private Avalonia.Point _dragStart;
    private bool _dragging;
    private (MainViewModel.DeviceDrop Where, DeviceViewModel? Target, string? Group)? _drop;

    private void OnDeviceListPointerPressed(object? sender, PointerPressedEventArgs e)
    {
        var point = e.GetCurrentPoint(DeviceList);
        if (!point.Properties.IsLeftButtonPressed) return;
        var item = ItemAt(e.GetPosition(DeviceList));
        if (item?.DataContext is DeviceGroupViewModel group)
        {
            // A header isn't selectable: a click just collapses or expands its group.
            group.IsExpanded = !group.IsExpanded;
            e.Handled = true;
            return;
        }
        _dragDevice = item?.DataContext as DeviceViewModel;
        _dragStart = point.Position;
        _dragging = false;
    }

    private void OnDeviceListPointerMoved(object? sender, PointerEventArgs e)
    {
        if (_dragDevice == null) return;
        var pos = e.GetPosition(DeviceList);
        if (!_dragging)
        {
            if (!e.GetCurrentPoint(DeviceList).Properties.IsLeftButtonPressed) { _dragDevice = null; return; }
            if (Math.Abs(pos.X - _dragStart.X) < 6 && Math.Abs(pos.Y - _dragStart.Y) < 6) return;
            _dragging = true;
            e.Pointer.Capture(DeviceList);
        }
        UpdateDropTarget(pos);
        e.Handled = true;
    }

    private void OnDeviceListPointerReleased(object? sender, PointerReleasedEventArgs e)
    {
        if (!_dragging || _dragDevice is not { } device || _vm is not { } vm)
        {
            _dragDevice = null;
            return;
        }
        var drop = _drop;
        e.Pointer.Capture(null);
        EndDeviceDrag();
        e.Handled = true;
        if (drop is not { } d) return;
        // After the release finishes, so a name prompt doesn't run inside the input event.
        Dispatcher.UIThread.Post(() => vm.DropDevice(device, d.Where, d.Target, d.Group,
            suggestion => Views.TextPromptDialog.Ask("New Group",
                $"Name the group for {d.Target?.Name} and {device.Name}. Devices in a group are listed together and the group can be collapsed.", suggestion)));
    }

    private void EndDeviceDrag()
    {
        _dragging = false;
        _dragDevice = null;
        _drop = null;
        DropLine.IsVisible = DropBox.IsVisible = DropHint.IsVisible = false;
    }

    private ListBoxItem? ItemAt(Avalonia.Point position) =>
        (DeviceList.InputHitTest(position) as Avalonia.Visual)?.FindAncestorOfType<ListBoxItem>(includeSelf: true);

    private void UpdateDropTarget(Avalonia.Point pos)
    {
        DropLine.IsVisible = DropBox.IsVisible = DropHint.IsVisible = false;
        _drop = null;
        var item = ItemAt(pos);
        if (item == null)
        {
            // Below the last item: out of any group, to the end.
            var last = DeviceList.GetVisualDescendants().OfType<ListBoxItem>().LastOrDefault();
            if (last?.TranslatePoint(new Avalonia.Point(0, last.Bounds.Height), DragOverlay) is { } bottom && pos.Y >= bottom.Y - 2)
            {
                _drop = (MainViewModel.DeviceDrop.End, null, null);
                ShowLine(bottom.Y, last.Bounds.Width);
                ShowHint(_dragDevice!.IsInGroup ? "Move out of group, to the end" : "Move to the end", bottom.Y + 4);
            }
            return;
        }
        if (item.TranslatePoint(new Avalonia.Point(0, 0), DragOverlay) is not { } top) return;
        double h = item.Bounds.Height, w = item.Bounds.Width, y = pos.Y - top.Y;
        switch (item.DataContext)
        {
            case DeviceViewModel target when ReferenceEquals(target, _dragDevice):
                return;
            case DeviceViewModel target when y < h * 0.3:
                _drop = (MainViewModel.DeviceDrop.Before, target, null);
                ShowLine(top.Y, w);
                break;
            case DeviceViewModel target when y > h * 0.7:
                _drop = (MainViewModel.DeviceDrop.After, target, null);
                ShowLine(top.Y + h, w);
                break;
            case DeviceViewModel target:
                _drop = (MainViewModel.DeviceDrop.Onto, target, null);
                ShowBox(top, w, h);
                ShowHint(target.IsInGroup ? $"Add to group {target.Group}" : $"Group with {target.Name}…", top.Y + h + 2);
                break;
            case DeviceGroupViewModel group when y < h * 0.3:
                _drop = (MainViewModel.DeviceDrop.BeforeGroup, null, group.Name);
                ShowLine(top.Y, w);
                break;
            case DeviceGroupViewModel group:
                _drop = (MainViewModel.DeviceDrop.IntoGroup, null, group.Name);
                ShowBox(top, w, h);
                ShowHint($"Add to group {group.Name}", top.Y + h + 2);
                break;
        }
    }

    private void ShowLine(double y, double width)
    {
        Canvas.SetLeft(DropLine, 4);
        Canvas.SetTop(DropLine, Math.Max(0, y - 1.5));
        DropLine.Width = Math.Max(0, width - 8);
        DropLine.IsVisible = true;
    }

    private void ShowBox(Avalonia.Point topLeft, double width, double height)
    {
        Canvas.SetLeft(DropBox, topLeft.X + 2);
        Canvas.SetTop(DropBox, topLeft.Y + 1);
        DropBox.Width = Math.Max(0, width - 4);
        DropBox.Height = Math.Max(0, height - 2);
        DropBox.IsVisible = true;
    }

    private void ShowHint(string text, double y)
    {
        DropHintText.Text = text;
        Canvas.SetLeft(DropHint, 10);
        Canvas.SetTop(DropHint, Math.Min(y, Math.Max(0, DragOverlay.Bounds.Height - 26)));
        DropHint.IsVisible = true;
    }
}

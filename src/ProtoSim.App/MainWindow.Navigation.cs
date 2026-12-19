using System.ComponentModel;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.Threading;
using ProtoSim.App.Services;
using ProtoSim.App.ViewModels;

namespace ProtoSim.App;

public partial class MainWindow
{
    private Window? _localNavWindow;
    private Window? _remoteNavWindow;
    private bool _navigationOpened;
    private bool _closingNavigation;
    private readonly DispatcherTimer _navWindowSaveTimer = new() { Interval = TimeSpan.FromMilliseconds(400) };

    private void OnNavigationOpened(object? sender, EventArgs e)
    {
        _navigationOpened = true;
        _navWindowSaveTimer.Tick += (_, _) => { _navWindowSaveTimer.Stop(); SaveNavigationPlacements(); };
        AttachNavigationDrag(true);
        AttachNavigationDrag(false);
        if (UiLayout.Current.LocalEndpointsUndocked) UndockNavigation(true);
        if (UiLayout.Current.RemoteEndpointsUndocked) UndockNavigation(false);
        UpdateNavigationPanels();
    }

    private static PathIcon DockIcon(bool dock) => new()
    {
        Data = Geometry.Parse(dock
            ? "M2 2h12v12H2z M4 4v8h8V4z M8 5L5 8l3 3V9h3V7H8z"
            : "M8 2h6v6h-2V5.4l-6 6L4.6 10l6-6H8z M2 4h4v2H4v6h6v-2h2v4H2z")
    };

    private void OnLocalDockClick(object? sender, RoutedEventArgs e) => ToggleNavigation(true);
    private void OnRemoteDockClick(object? sender, RoutedEventArgs e) => ToggleNavigation(false);

    private static int NavRow(bool local) => local == UiLayout.Current.RemoteEndpointsOnTop ? 2 : 0;

    private void AttachNavigationDrag(bool local) => DockDrag.Attach(local ? LocalNavHeader : RemoteNavHeader, new DockDragOptions
    {
        FloatingWindow = () => local ? _localNavWindow : _remoteNavWindow,
        Undock = () => { UndockNavigation(local, activate: false); return local ? _localNavWindow : _remoteNavWindow; },
        Redock = () => (local ? _localNavWindow : _remoteNavWindow)?.Close(),
        Zones = () => NavigationZones(local),
    });

    /// <summary>Above or below the other panel when it is docked, otherwise the whole left panel.</summary>
    internal IEnumerable<DockZone> NavigationZones(bool local)
    {
        if (!NavGrid.IsVisible) yield break;
        var size = NavGrid.Bounds.Size;
        bool otherDocked = local ? _remoteNavWindow == null && _vm?.ShowLinksPanel == true : _localNavWindow == null;
        string other = local ? "remote endpoints" : "local endpoints";
        if (!otherDocked)
        {
            yield return new DockZone(NavGrid, new Rect(size), "Dock in the left panel", () => DockNavigation(local, local != UiLayout.Current.RemoteEndpointsOnTop));
            yield break;
        }
        double half = size.Height / 2;
        yield return new DockZone(NavGrid, new Rect(0, 0, size.Width, half), $"Dock above {other}", () => DockNavigation(local, true));
        yield return new DockZone(NavGrid, new Rect(0, half, size.Width, size.Height - half), $"Dock below {other}", () => DockNavigation(local, false));
    }

    /// <summary>Docks a panel above (<paramref name="top"/>) or below the other one.</summary>
    internal void DockNavigation(bool local, bool top)
    {
        bool remoteOnTop = local ? !top : top;
        UiLayout.Current.RemoteEndpointsOnTop = remoteOnTop;
        var window = local ? _localNavWindow : _remoteNavWindow;
        if (window != null) window.Close();
        else UiLayout.Save();
        UpdateNavigationPanels();
        Activate();
    }

    private void ToggleNavigation(bool local)
    {
        var window = local ? _localNavWindow : _remoteNavWindow;
        if (window != null) window.Close();
        else UndockNavigation(local);
    }

    private void UndockNavigation(bool local, bool activate = true)
    {
        var panel = local ? LocalNavPanel : RemoteNavPanel;
        var button = local ? LocalDockButton : RemoteDockButton;
        NavGrid.Children.Remove(panel);
        panel.DataContext = DataContext;
        panel.Margin = new Thickness(12);
        var window = new Window
        {
            Title = local ? "Local endpoints" : "Remote endpoints",
            Width = 340, Height = 560, MinWidth = 250, MinHeight = 200,
            WindowStartupLocation = WindowStartupLocation.CenterOwner, ShowActivated = activate,
            Icon = Icon, DataContext = DataContext, Content = panel,
        };
        if (local) _localNavWindow = window; else _remoteNavWindow = window;
        (local ? UiLayout.Current.LocalEndpointsWindow : UiLayout.Current.RemoteEndpointsWindow)?.ApplyTo(window);
        window.PositionChanged += (_, _) => ScheduleNavigationPlacement();
        window.SizeChanged += (_, _) => ScheduleNavigationPlacement();
        window.Closing += (_, _) =>
        {
            SaveNavigationPlacements();
            window.Content = null;
            if (local) _localNavWindow = null; else _remoteNavWindow = null;
            if (_closingNavigation) return;
            panel.Margin = new Thickness(0);
            panel.ClearValue(DataContextProperty);
            Grid.SetRow(panel, NavRow(local));
            NavGrid.Children.Add(panel);
            button.Content = DockIcon(false);
            ToolTip.SetTip(button, local ? "Undock local endpoints" : "Undock remote endpoints");
            if (local) UiLayout.Current.LocalEndpointsUndocked = false;
            else UiLayout.Current.RemoteEndpointsUndocked = false;
            UiLayout.Save();
            UpdateNavigationPanels();
        };
        button.Content = DockIcon(true);
        ToolTip.SetTip(button, local ? "Dock local endpoints" : "Dock remote endpoints");
        if (local) UiLayout.Current.LocalEndpointsUndocked = true;
        else UiLayout.Current.RemoteEndpointsUndocked = true;
        window.Show(this);
        UpdateNavigationPanels();
        UiLayout.Save();
    }

    private void UpdateNavigationPanels()
    {
        if (_vm == null) return;
        if (_localNavWindow != null) { _localNavWindow.DataContext = DataContext; LocalNavPanel.DataContext = DataContext; }
        if (_remoteNavWindow != null)
        {
            _remoteNavWindow.DataContext = DataContext;
            RemoteNavPanel.DataContext = DataContext;
            if (_navigationOpened)
            {
                if (_vm.ShowLinksPanel && !_remoteNavWindow.IsVisible) _remoteNavWindow.Show();
                else if (!_vm.ShowLinksPanel && _remoteNavWindow.IsVisible) _remoteNavWindow.Hide();
            }
        }
        bool localDocked = _localNavWindow == null;
        bool remoteDocked = _remoteNavWindow == null && _vm.ShowLinksPanel;
        LocalNavPanel.IsVisible = true;
        RemoteNavPanel.IsVisible = _remoteNavWindow != null || _vm.ShowLinksPanel;
        NavPanelSplitter.IsVisible = localDocked && remoteDocked;
        Grid.SetRow(LocalNavPanel, NavRow(true));
        Grid.SetRow(RemoteNavPanel, NavRow(false));
        bool remoteOnTop = UiLayout.Current.RemoteEndpointsOnTop;
        bool topDocked = remoteOnTop ? remoteDocked : localDocked, bottomDocked = remoteOnTop ? localDocked : remoteDocked;
        var ratio = double.IsFinite(UiLayout.Current.LocalEndpointsRatio) ? Math.Clamp(UiLayout.Current.LocalEndpointsRatio, 0.1, 0.9) : 0.6;
        if (remoteOnTop) ratio = 1 - ratio;
        NavGrid.RowDefinitions[0].Height = new GridLength(topDocked ? (bottomDocked ? ratio : 1) : 0, GridUnitType.Star);
        NavGrid.RowDefinitions[1].Height = new GridLength(topDocked && bottomDocked ? 5 : 0);
        NavGrid.RowDefinitions[2].Height = new GridLength(bottomDocked ? (topDocked ? 1 - ratio : 1) : 0, GridUnitType.Star);
    }

    private void SavePanelRatio()
    {
        if (_localNavWindow != null || _remoteNavWindow != null || _vm?.ShowLinksPanel != true) return;
        double local = NavGrid.RowDefinitions[NavRow(true)].ActualHeight, remote = NavGrid.RowDefinitions[NavRow(false)].ActualHeight;
        if (local + remote <= 0) return;
        UiLayout.Current.LocalEndpointsRatio = Math.Clamp(local / (local + remote), 0.1, 0.9);
        UiLayout.Save();
    }

    private void ScheduleNavigationPlacement()
    {
        if (!_navigationOpened || _closingNavigation) return;
        _navWindowSaveTimer.Stop();
        _navWindowSaveTimer.Start();
    }

    private void SaveNavigationPlacements()
    {
        if (_localNavWindow is { WindowState: not WindowState.Minimized } local) UiLayout.Current.LocalEndpointsWindow = WindowPlacement.From(local);
        if (_remoteNavWindow is { WindowState: not WindowState.Minimized } remote) UiLayout.Current.RemoteEndpointsWindow = WindowPlacement.From(remote);
        UiLayout.Save();
    }

    private void CloseNavigationWindowsForShutdown()
    {
        _navWindowSaveTimer.Stop();
        SaveNavigationPlacements();
        _closingNavigation = true;
        _localNavWindow?.Close();
        _remoteNavWindow?.Close();
    }

    private void OnClientMenuOpening(object? sender, CancelEventArgs e)
    {
        if (sender is not ContextMenu menu || menu.DataContext is not ClientViewModel client || _vm is not { } vm) return;
        vm.SelectedClient = client;
        var move = new MenuItem { Header = "_Move to group" };
        foreach (var name in vm.ClientGroupNames)
        {
            var item = new MenuItem { Header = name, ToggleType = MenuItemToggleType.Radio, IsChecked = string.Equals(client.Group, name, StringComparison.OrdinalIgnoreCase) };
            item.Click += (_, _) => vm.MoveClientToGroup(client, name);
            move.Items.Add(item);
        }
        var add = new MenuItem { Header = "_New group…" };
        add.Click += (_, _) =>
        {
            var name = Views.TextPromptDialog.Ask("New group", $"Group name for {client.Name}. Endpoints in a group are listed together and the group can be collapsed.");
            if (!string.IsNullOrWhiteSpace(name)) vm.MoveClientToGroup(client, name);
        };
        move.Items.Add(add);
        if (client.Group.Length > 0)
        {
            move.Items.Add(new Separator());
            var none = new MenuItem { Header = "N_o group" };
            none.Click += (_, _) => vm.MoveClientToGroup(client, null);
            move.Items.Add(none);
        }
        menu.Items.Clear();
        menu.Items.Add(new MenuItem { Header = "_Start", Command = client.StartCommand });
        menu.Items.Add(new MenuItem { Header = "S_top", Command = client.StopCommand });
        menu.Items.Add(new Separator());
        menu.Items.Add(move);
        menu.Items.Add(new MenuItem { Header = "_Remove…", Command = vm.RemoveSelectedCommand });
    }

    private void OnStartClientGroup(object? sender, RoutedEventArgs e)
    {
        if ((sender as Control)?.DataContext is DeviceGroupViewModel group && _vm is { } vm)
            foreach (var client in vm.ClientsIn(group.Name).Where(c => c.StartCommand.CanExecute(null)).ToArray()) client.Start();
    }

    private async void OnStopClientGroup(object? sender, RoutedEventArgs e)
    {
        if ((sender as Control)?.DataContext is DeviceGroupViewModel group && _vm is { } vm)
            foreach (var client in vm.ClientsIn(group.Name).Where(c => c.StopCommand.CanExecute(null)).ToArray()) await client.StopAsync();
    }

    private void OnRenameClientGroup(object? sender, RoutedEventArgs e)
    {
        if ((sender as Control)?.DataContext is not DeviceGroupViewModel group || _vm is not { } vm) return;
        var name = Views.TextPromptDialog.Ask("Rename group", "New name for the group. Using the name of another group merges the two.", group.Name);
        if (!string.IsNullOrWhiteSpace(name)) vm.RenameClientGroup(group.Name, name);
    }

    private void OnUngroupClients(object? sender, RoutedEventArgs e)
    {
        if ((sender as Control)?.DataContext is DeviceGroupViewModel group && _vm is { } vm) vm.RenameClientGroup(group.Name, null);
    }
}

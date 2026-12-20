using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using ProtoSim.App.ViewModels;

namespace ProtoSim.App.Views;

/// <summary>
/// The Equipment and dashboards page. A node dragged from the equipment tree onto the dashboard adds its simulation
/// panel there, before the panel it is dropped on (or at the end). Mirrored by the web UI's dashboard.js.
/// </summary>
public partial class DashboardView : UserControl
{
    private EquipmentNodeViewModel? _dragNode;
    private Point _dragStart;
    private bool _dragging;
    private Cursor? _dropCursor;
    private Cursor? _noDropCursor;

    public DashboardView()
    {
        InitializeComponent();
        AddHandler(PointerMovedEvent, OnDragMoved, RoutingStrategies.Tunnel | RoutingStrategies.Bubble, handledEventsToo: true);
        AddHandler(PointerReleasedEvent, OnDragReleased, RoutingStrategies.Tunnel | RoutingStrategies.Bubble, handledEventsToo: true);
        AddHandler(KeyDownEvent, OnDragKeyDown, RoutingStrategies.Tunnel);
        // Leaving the page (another project, or the app closing) leaves full screen too.
        DetachedFromVisualTree += (_, _) => _fullScreen?.Close();
    }

    private EquipmentViewModel? Model => DataContext as EquipmentViewModel;

    // ---- Dragging a node onto the dashboard ----

    private void OnNodePressed(object? sender, PointerPressedEventArgs e)
    {
        if (sender is not Control { DataContext: EquipmentNodeViewModel node } source || !e.GetCurrentPoint(source).Properties.IsLeftButtonPressed) return;
        // The tree still selects the node; the drag starts once the pointer moves a few pixels.
        _dragNode = node;
        _dragStart = e.GetPosition(this);
        _dragging = false;
    }

    private void OnDragMoved(object? sender, PointerEventArgs e)
    {
        if (_dragNode is not { } node) return;
        if (!e.GetCurrentPoint(this).Properties.IsLeftButtonPressed) { EndDrag(); return; }
        var at = e.GetPosition(this);
        if (!_dragging)
        {
            if (Math.Abs(at.X - _dragStart.X) < 4 && Math.Abs(at.Y - _dragStart.Y) < 4) return;
            _dragging = true;
            DragGhostText.Text = node.Name;
            DragGhost.IsVisible = true;
            e.Pointer.Capture(this);
        }
        Canvas.SetLeft(DragGhost, at.X + 12);
        Canvas.SetTop(DragGhost, at.Y + 8);
        bool over = IsOverSurface(e);
        DragGhost.Opacity = over ? 0.95 : 0.55;
        DropBox.IsVisible = over;
        Cursor = over ? _dropCursor ??= new Cursor(StandardCursorType.DragCopy) : _noDropCursor ??= new Cursor(StandardCursorType.No);
    }

    private void OnDragReleased(object? sender, PointerReleasedEventArgs e)
    {
        if (_dragNode is not { } node) return;
        bool drop = _dragging && IsOverSurface(e);
        int index = drop ? PanelIndexAt(e) : -1;
        bool wasDragging = _dragging;
        EndDrag();
        if (wasDragging) e.Pointer.Capture(null);
        if (drop) Model?.AddPanel(node, index);
    }

    private void OnDragKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Key != Key.Escape || !_dragging) return;
        EndDrag();
        e.Handled = true;
    }

    private void EndDrag()
    {
        _dragNode = null;
        _dragging = false;
        DragGhost.IsVisible = false;
        DropBox.IsVisible = false;
        Cursor = null;
    }

    private bool IsOverSurface(PointerEventArgs e)
    {
        var p = e.GetPosition(Surface);
        return p.X >= 0 && p.Y >= 0 && p.X < Surface.Bounds.Width && p.Y < Surface.Bounds.Height;
    }

    /// <summary>The index of the panel under the pointer (the drop goes before it), or -1 for the end.</summary>
    private int PanelIndexAt(PointerEventArgs e)
    {
        var panels = PanelList.GetRealizedContainers().ToList();
        for (int i = 0; i < panels.Count; i++)
        {
            var p = e.GetPosition(panels[i]);
            if (p.X >= 0 && p.Y >= 0 && p.X < panels[i].Bounds.Width && p.Y < panels[i].Bounds.Height)
                return PanelList.IndexFromContainer(panels[i]);
        }
        return -1;
    }

    // ---- Full screen ----

    /// <summary>The full-screen window this view opened, if any.</summary>
    private Window? _fullScreen;

    /// <summary>Set on the view shown in a full-screen window: Exit full screen closes it.</summary>
    private Window? _host;

    /// <summary>
    /// Full screen / Exit full screen: shows the dashboard alone in a full-screen window, with the dashboard's name and
    /// an Exit full screen button above it. Esc leaves full screen. The web UI does the same with the browser's
    /// full-screen mode.
    /// </summary>
    private void OnFullScreenClick(object? sender, RoutedEventArgs e)
    {
        if (_host != null) _host.Close();
        else if (_fullScreen != null) _fullScreen.Close();
        else EnterFullScreen();
    }

    private void EnterFullScreen()
    {
        if (Model is not { } vm) return;
        // A second view of the same dashboard, laid out for full screen: no toolbar and no equipment model.
        var view = new DashboardView { DataContext = vm };
        view.Toolbar.IsVisible = view.Side.IsVisible = view.SideSplitter.IsVisible = false;
        view.Body.ColumnDefinitions[0].Width = view.Body.ColumnDefinitions[1].Width = new GridLength(0);
        view.Body.Margin = new Thickness(12);
        view.FullScreenBar.IsVisible = true;
        var window = new Window
        {
            Title = "ProtoSim",
            Content = view,
            WindowState = WindowState.FullScreen,
            ShowInTaskbar = false,
            Background = this.FindResource("ApplicationWindowBackgroundBrush") as Avalonia.Media.IBrush,
        };
        view._host = window;
        window.KeyDown += (_, k) => { if (k.Key == Key.Escape) { k.Handled = true; window.Close(); } };
        window.Closed += (_, _) => _fullScreen = null;
        _fullScreen = window;
        if (TopLevel.GetTopLevel(this) is Window owner)
        {
            // Full screen on the screen the app is on.
            window.Position = owner.Position;
            window.Show(owner);
        }
        else window.Show();
        window.Activate();
    }

    // ---- Logic attached to a node ----

    /// <summary>The Attach logic menu: every program (a template), then New program….</summary>
    private void OnAttachLogicClick(object? sender, RoutedEventArgs e)
    {
        if (Model is not { } vm || sender is not Control button) return;
        var menu = new MenuFlyout { Placement = PlacementMode.BottomEdgeAlignedLeft };
        // The menu closes before the name prompt or the values window opens over it.
        MenuItem Item(string header, ProgramViewModel? program)
        {
            var item = new MenuItem { Header = header };
            item.Click += (_, _) =>
            {
                menu.Hide();
                Avalonia.Threading.Dispatcher.UIThread.Post(() => vm.AttachLogicCommand.Execute(program), Avalonia.Threading.DispatcherPriority.Background);
            };
            return item;
        }
        foreach (var program in vm.Programs) menu.Items.Add(Item(program.Name, program));
        if (vm.Programs.Count > 0) menu.Items.Add(new Separator());
        menu.Items.Add(Item("New program…", null));
        menu.ShowAt(button);
    }

    private void OnLogicDoubleTapped(object? sender, TappedEventArgs e)
    {
        if ((sender as Control)?.DataContext is InstanceViewModel i) Model?.EditLogicValuesCommand.Execute(i);
    }

    // ---- Number and text fields: Enter or leaving the field writes the value ----

    private void OnFieldGotFocus(object? sender, FocusChangedEventArgs e)
    {
        if ((sender as Control)?.DataContext is PanelControlViewModel c) c.IsEditing = true;
    }

    private void OnFieldLostFocus(object? sender, RoutedEventArgs e)
    {
        if ((sender as Control)?.DataContext is PanelControlViewModel c) c.IsEditing = false;
    }

    private void OnFieldKeyDown(object? sender, KeyEventArgs e)
    {
        if (sender is not TextBox box || box.DataContext is not PanelControlViewModel c) return;
        if (e.Key == Key.Enter)
        {
            c.Text = box.Text ?? string.Empty;
            box.SelectAll();
            e.Handled = true;
        }
        else if (e.Key == Key.Escape)
        {
            box.Text = c.Text;
            box.SelectAll();
            e.Handled = true;
        }
    }
}

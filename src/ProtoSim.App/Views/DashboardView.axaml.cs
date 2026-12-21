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
/// panel there, before the panel it is dropped on (or at the end); dropped on another node in the tree it moves under
/// that node, and on the tree's empty space to the top level. Panels are selected with a click, Shift/Ctrl+click or a
/// box dragged across them, removed with Delete, and dragged to rearrange them; the items on a panel are dragged to
/// rearrange them too. Mirrored by the web UI's dashboard.js.
/// </summary>
public partial class DashboardView : UserControl
{
    private enum DragKind { None, Node, Panels, Item, Box }

    private DragKind _kind;
    private EquipmentNodeViewModel? _dragNode;
    private IReadOnlyList<DashboardPanelViewModel> _dragPanels = [];
    private DashboardPanelViewModel? _clickedPanel;
    private PanelControlViewModel? _dragItem;
    private HashSet<DashboardPanelViewModel> _boxStartSelection = [];
    private Point _dragStart;
    private bool _dragging;
    private DashboardPanelViewModel? _anchor;
    private Cursor? _dropCursor;
    private Cursor? _noDropCursor;
    private Cursor? _moveCursor;

    public DashboardView()
    {
        InitializeComponent();
        AddHandler(PointerMovedEvent, OnDragMoved, RoutingStrategies.Tunnel | RoutingStrategies.Bubble, handledEventsToo: true);
        AddHandler(PointerReleasedEvent, OnDragReleased, RoutingStrategies.Tunnel | RoutingStrategies.Bubble, handledEventsToo: true);
        AddHandler(KeyDownEvent, OnViewKeyDown, RoutingStrategies.Tunnel);
        // Leaving the page (another project, or the app closing) leaves full screen too.
        DetachedFromVisualTree += (_, _) => _fullScreen?.Close();
    }

    private EquipmentViewModel? Model => DataContext as EquipmentViewModel;

    // ---- Starting a drag ----

    private void Begin(DragKind kind, PointerPressedEventArgs e)
    {
        _kind = kind;
        _dragStart = e.GetPosition(this);
        _dragging = false;
    }

    private void OnNodePressed(object? sender, PointerPressedEventArgs e)
    {
        if (sender is not Control { DataContext: EquipmentNodeViewModel node } source || !e.GetCurrentPoint(source).Properties.IsLeftButtonPressed) return;
        // The tree still selects the node; the drag starts once the pointer moves a few pixels.
        _dragNode = node;
        Begin(DragKind.Node, e);
    }

    /// <summary>A click on a panel selects it: Ctrl+click adds or removes it, Shift+click selects a range. Dragging moves the selected panels.</summary>
    private void OnPanelPressed(object? sender, PointerPressedEventArgs e)
    {
        if (Model is not { } vm || sender is not Control { DataContext: DashboardPanelViewModel panel } source || !e.GetCurrentPoint(source).Properties.IsLeftButtonPressed) return;
        var panels = vm.SelectedDashboard?.Panels.ToList() ?? [];
        var mods = e.KeyModifiers;
        _clickedPanel = null;
        if (mods.HasFlag(KeyModifiers.Control) || mods.HasFlag(KeyModifiers.Meta))
        {
            vm.SelectPanels(panel.IsSelected ? vm.SelectedPanels().Where(p => p != panel) : vm.SelectedPanels().Append(panel));
            _anchor = panel;
        }
        else if (mods.HasFlag(KeyModifiers.Shift) && _anchor != null && panels.Contains(_anchor))
        {
            int a = panels.IndexOf(_anchor), b = panels.IndexOf(panel);
            vm.SelectPanels(panels.Skip(Math.Min(a, b)).Take(Math.Abs(a - b) + 1));
        }
        else
        {
            // A click on one of several selected panels keeps them selected for a drag; on release it selects just that one.
            if (panel.IsSelected) _clickedPanel = panel;
            else vm.SelectPanels([panel]);
            _anchor = panel;
        }
        _dragPanels = vm.SelectedPanels();
        if (_dragPanels.Count > 0) Begin(DragKind.Panels, e);
        Surface.Focus();
        e.Handled = true;
    }

    private void OnPanelCloseClick(object? sender, RoutedEventArgs e)
    {
        if ((sender as Control)?.DataContext is DashboardPanelViewModel panel) Model?.RemovePanels([panel]);
    }

    /// <summary>Pressing an item's name starts dragging it to another place on its panel.</summary>
    private void OnItemPressed(object? sender, PointerPressedEventArgs e)
    {
        if (sender is not Control { DataContext: PanelControlViewModel item } source || !e.GetCurrentPoint(source).Properties.IsLeftButtonPressed) return;
        if (e.Source is Visual v && v.FindAncestorOfType<TextBox>(includeSelf: true) is not null) return;
        if (e.Source is Visual t && t.FindAncestorOfType<ToggleSwitch>(includeSelf: true) is not null) return;
        _dragItem = item;
        Begin(DragKind.Item, e);
        e.Handled = true;
    }

    /// <summary>Pressing the dashboard's empty space starts a selection box; without Shift or Ctrl it clears the selection.</summary>
    private void OnSurfacePressed(object? sender, PointerPressedEventArgs e)
    {
        if (Model is not { } vm || !e.GetCurrentPoint(Surface).Properties.IsLeftButtonPressed) return;
        bool add = (e.KeyModifiers & (KeyModifiers.Control | KeyModifiers.Shift | KeyModifiers.Meta)) != 0;
        if (!add) vm.SelectPanels([]);
        _boxStartSelection = vm.SelectedPanels().ToHashSet();
        Begin(DragKind.Box, e);
        Surface.Focus();
    }

    // ---- Dragging ----

    private void OnDragMoved(object? sender, PointerEventArgs e)
    {
        if (_kind == DragKind.None) return;
        if (!e.GetCurrentPoint(this).Properties.IsLeftButtonPressed) { EndDrag(); return; }
        var at = e.GetPosition(this);
        if (!_dragging)
        {
            if (Math.Abs(at.X - _dragStart.X) < 4 && Math.Abs(at.Y - _dragStart.Y) < 4) return;
            _dragging = true;
            _clickedPanel = null;
            e.Pointer.Capture(this);
            string? ghost = _kind switch
            {
                DragKind.Node => _dragNode?.Name,
                DragKind.Panels => _dragPanels.Count == 1 ? _dragPanels[0].Title : $"{_dragPanels.Count} panels",
                DragKind.Item => _dragItem?.Label,
                _ => null,
            };
            if (ghost != null)
            {
                DragGhostText.Text = ghost;
                DragGhost.IsVisible = true;
            }
        }
        Canvas.SetLeft(DragGhost, at.X + 12);
        Canvas.SetTop(DragGhost, at.Y + 8);
        switch (_kind)
        {
            case DragKind.Node:
            {
                bool overSurface = IsOver(e, Surface), overTree = IsOver(e, NodeTree);
                DragGhost.Opacity = overSurface || overTree ? 0.95 : 0.55;
                DropBox.IsVisible = overSurface;
                ShowNodeTarget(overTree ? NodeContainerAt(e) : null);
                Cursor = overSurface || overTree ? _dropCursor ??= new Cursor(StandardCursorType.DragCopy) : _noDropCursor ??= new Cursor(StandardCursorType.No);
                break;
            }
            case DragKind.Panels:
                ShowPanelMark(PanelDropAt(e));
                Cursor = _moveCursor ??= new Cursor(StandardCursorType.SizeAll);
                break;
            case DragKind.Item:
                ShowItemMark(ItemDropAt(e));
                Cursor = _moveCursor ??= new Cursor(StandardCursorType.SizeAll);
                break;
            case DragKind.Box:
                UpdateBox(e);
                break;
        }
    }

    private void OnDragReleased(object? sender, PointerReleasedEventArgs e)
    {
        if (_kind == DragKind.None || Model is not { } vm) { EndDrag(); return; }
        var kind = _kind;
        bool dragged = _dragging;
        var node = _dragNode;
        var panels = _dragPanels;
        var item = _dragItem;
        var clicked = _clickedPanel;
        bool overSurface = IsOver(e, Surface), overTree = IsOver(e, NodeTree);
        int panelIndex = overSurface ? PanelIndexAt(e) : -1;
        var nodeTarget = overTree ? NodeContainerAt(e)?.DataContext as EquipmentNodeViewModel : null;
        var panelDrop = kind == DragKind.Panels && dragged ? PanelDropAt(e) : null;
        var itemDrop = kind == DragKind.Item && dragged ? ItemDropAt(e) : null;
        EndDrag();
        if (dragged) e.Pointer.Capture(null);
        switch (kind)
        {
            case DragKind.Node when dragged && node != null:
                if (overSurface) vm.AddPanel(node, panelIndex);
                else if (overTree && nodeTarget != node) vm.MoveNode(node, nodeTarget);
                break;
            case DragKind.Panels when panelDrop is { } drop:
                vm.MovePanels(panels, drop.Index);
                break;
            case DragKind.Panels when !dragged && clicked != null:
                vm.SelectPanels([clicked]);
                break;
            case DragKind.Item when itemDrop is { } target && item != null:
                vm.MoveItem(item, target.Item, target.After);
                break;
        }
    }

    /// <summary>Esc cancels a drag; Delete removes the selected panels.</summary>
    private void OnViewKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape && _dragging)
        {
            EndDrag();
            e.Handled = true;
        }
        else if (e.Key == Key.Delete && e.KeyModifiers == KeyModifiers.None && e.Source is not TextBox && Model is { } vm && vm.SelectedPanels() is { Count: > 0 } selected)
        {
            vm.RemovePanels(selected);
            e.Handled = true;
        }
    }

    private void EndDrag()
    {
        _kind = DragKind.None;
        _dragNode = null;
        _dragItem = null;
        _dragPanels = [];
        _clickedPanel = null;
        _dragging = false;
        DragGhost.IsVisible = false;
        DropBox.IsVisible = false;
        DropMark.IsVisible = false;
        NodeDropBox.IsVisible = false;
        SelectBox.IsVisible = false;
        Cursor = null;
    }

    // ---- Hit testing ----

    private static bool IsOver(PointerEventArgs e, Control control)
    {
        var p = e.GetPosition(control);
        return control.IsEffectivelyVisible && p.X >= 0 && p.Y >= 0 && p.X < control.Bounds.Width && p.Y < control.Bounds.Height;
    }

    private Rect BoundsIn(Visual v, Visual relativeTo) =>
        v.TranslatePoint(default, relativeTo) is { } p ? new Rect(p, v.Bounds.Size) : default;

    /// <summary>The index of the panel under the pointer (the drop goes before it), or -1 for the end.</summary>
    private int PanelIndexAt(PointerEventArgs e)
    {
        foreach (var c in PanelList.GetRealizedContainers())
            if (IsOver(e, c)) return PanelList.IndexFromContainer(c);
        return -1;
    }

    private sealed record PanelDrop(int Index, Rect Mark);

    /// <summary>Where dragged panels go: before the panel under the pointer, or after it past its middle; else at the end.</summary>
    private PanelDrop? PanelDropAt(PointerEventArgs e)
    {
        if (!IsOver(e, Surface)) return null;
        var containers = PanelList.GetRealizedContainers().ToList();
        foreach (var c in containers)
        {
            if (!IsOver(e, c)) continue;
            bool after = e.GetPosition(c).X > c.Bounds.Width / 2;
            var r = BoundsIn(c, this);
            double x = after ? r.Right - 4 : r.Left - 8;
            return new PanelDrop(PanelList.IndexFromContainer(c) + (after ? 1 : 0), new Rect(x, r.Top, 3, r.Height - 12));
        }
        if (containers.Count == 0) return new PanelDrop(0, default);
        var last = BoundsIn(containers[^1], this);
        return new PanelDrop(containers.Count, new Rect(last.Right - 4, last.Top, 3, last.Height - 12));
    }

    private void ShowPanelMark(PanelDrop? drop) => ShowMark(drop?.Mark);

    private sealed record ItemDrop(PanelControlViewModel Item, bool After, Rect Mark);

    /// <summary>Where a dragged item goes: before or after the item of the same panel under the pointer.</summary>
    private ItemDrop? ItemDropAt(PointerEventArgs e)
    {
        if (_dragItem is not { } item) return null;
        var hit = this.InputHitTest(e.GetPosition(this)) as Visual;
        for (var v = hit; v != null && v != this; v = v.GetVisualParent())
        {
            if (v is not StackPanel { DataContext: PanelControlViewModel target } row || target.Panel != item.Panel) continue;
            bool after = e.GetPosition(row).Y > row.Bounds.Height / 2;
            var r = BoundsIn(row, this);
            return new ItemDrop(target, after, new Rect(r.Left, after ? r.Bottom + 1 : r.Top - 4, r.Width, 3));
        }
        return null;
    }

    private void ShowItemMark(ItemDrop? drop) => ShowMark(drop?.Mark);

    private void ShowMark(Rect? mark)
    {
        DropMark.IsVisible = mark is { Width: > 0 };
        if (mark is not { } r) return;
        Canvas.SetLeft(DropMark, r.X);
        Canvas.SetTop(DropMark, r.Y);
        DropMark.Width = r.Width;
        DropMark.Height = r.Height;
    }

    /// <summary>The tree item under the pointer (a dragged node goes under it), or null for the tree's empty space.</summary>
    private TreeViewItem? NodeContainerAt(PointerEventArgs e)
    {
        var hit = NodeTree.InputHitTest(e.GetPosition(NodeTree)) as Visual;
        // The innermost item: its header row, not a parent item around its children.
        for (var v = hit; v != null && v != NodeTree; v = v.GetVisualParent())
            if (v is TreeViewItem item) return item;
        return null;
    }

    private void ShowNodeTarget(TreeViewItem? item)
    {
        bool show = item != null && item.DataContext != _dragNode;
        NodeDropBox.IsVisible = show;
        if (!show) return;
        // The item's own row: its header, without the children below it.
        var header = item!.GetVisualDescendants().OfType<Control>().FirstOrDefault(c => c.Name == "PART_Header") ?? item;
        var r = BoundsIn(header, this);
        var tree = BoundsIn(NodeTree, this);
        Canvas.SetLeft(NodeDropBox, tree.Left + 2);
        Canvas.SetTop(NodeDropBox, r.Top);
        NodeDropBox.Width = Math.Max(0, tree.Width - 4);
        NodeDropBox.Height = r.Height;
    }

    /// <summary>The selection box: every panel it touches is selected, with the panels selected when it started.</summary>
    private void UpdateBox(PointerEventArgs e)
    {
        if (Model is not { } vm) return;
        var a = this.TranslatePoint(_dragStart, BoxLayer) ?? default;
        var b = e.GetPosition(BoxLayer);
        var box = new Rect(new Point(Math.Min(a.X, b.X), Math.Min(a.Y, b.Y)), new Point(Math.Max(a.X, b.X), Math.Max(a.Y, b.Y)));
        SelectBox.IsVisible = true;
        Canvas.SetLeft(SelectBox, box.X);
        Canvas.SetTop(SelectBox, box.Y);
        SelectBox.Width = box.Width;
        SelectBox.Height = box.Height;
        var touched = PanelList.GetRealizedContainers().Where(c => BoundsIn(c, BoxLayer).Intersects(box))
            .Select(c => c.DataContext).OfType<DashboardPanelViewModel>();
        vm.SelectPanels(_boxStartSelection.Concat(touched));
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
        menu.Items.Add(Item("New Program…", null));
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

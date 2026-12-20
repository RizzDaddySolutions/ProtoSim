using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using Avalonia.VisualTree;
using ProtoSim.App.Platform;
using ProtoSim.App.Services;
using ProtoSim.App.ViewModels;
using ProtoSim.Core.Logic;

namespace ProtoSim.App.Views;

/// <summary>
/// Function block designer: palette drag/drop, moving blocks, drawing wires, selection and zoom.
/// Palette and project-tag panels can be shown or hidden; the choice is saved per user in <see cref="UiLayout"/>.
/// </summary>
public partial class LogicView : UserControl
{
    private const string ProjectTagsId = "Project tags";
    private static readonly List<WeakReference<LogicView>> Instances = [];

    private readonly Dictionary<string, Expander> _panels = [];
    private bool _palettePanelsCreated;
    private LogicViewModel? _hintVm;
    private bool _changingProgram;
    private Window? _projectTagsWindow;
    private bool _closingForDetach;
    private Control? _paletteCapture;

    private Point _paletteDown;
    private PaletteItemViewModel? _dragItem;
    private bool _isPaletteDragging;
    private Cursor? _dropCursor;
    private Cursor? _noDropCursor;
    private BlockViewModel? _dragBlock;
    private Vector _dragOffset;
    private BlockViewModel? _resizeBlock;
    private Point _resizeStart;
    private double _resizeX;
    private double _resizeY;
    private double _resizeWidth;
    private double _resizeHeight;
    private string _resizeEdges = string.Empty;
    private PortViewModel? _wireFrom;
    private double _zoom = 1;

    public LogicView()
    {
        InitializeComponent();
        lock (Instances) Instances.Add(new WeakReference<LogicView>(this));
        _panels[ProjectTagsId] = ProjectTagsPanel;
        if (OperatingSystem.IsMacOS())
        {
            DropHint.Text = "Drop = Tag in · ⌘+drop = Tag out";
            ZoomHint.Text = "⌘ + wheel to zoom · Delete removes the selection";
        }
        var width = Math.Clamp(UiLayout.Current.LogicPanelWidth, 160, 600);
        Body.ColumnDefinitions[0].Width = new GridLength(width);
        CanvasColumn.RowDefinitions[2].Height = new GridLength(Math.Clamp(UiLayout.Current.LogicBottomPanelHeight, 80, 800));
        SetSidePanel(!UiLayout.Current.LogicSidePanelHidden);
        DataContextChanged += (_, _) => OnViewModelChanged();
        AttachedToVisualTree += (_, _) => Avalonia.Threading.Dispatcher.UIThread.Post(() =>
        {
            if (this.IsAttachedToVisualTree() && UiLayout.Current.ProjectTagsUndocked && _projectTagsWindow == null) UndockProjectTags();
        });
        DetachedFromVisualTree += (_, _) =>
        {
            SaveLayout();
            _closingForDetach = true;
            _projectTagsWindow?.Close();
            _closingForDetach = false;
        };
        // Palette drags stay inside the app (pointer capture), so they behave the same on every OS.
        AddHandler(PointerMovedEvent, OnPaletteDragMoved, RoutingStrategies.Bubble, handledEventsToo: true);
        AddHandler(PointerReleasedEvent, OnPaletteDragReleased, RoutingStrategies.Bubble, handledEventsToo: true);
        AddHandler(PointerCaptureLostEvent, (_, _) => EndPaletteDrag(), RoutingStrategies.Direct | RoutingStrategies.Bubble, handledEventsToo: true);
        AddHandler(KeyDownEvent, OnPaletteDragKeyDown, RoutingStrategies.Tunnel);
        Scroller.AddHandler(PointerWheelChangedEvent, OnCanvasWheel, RoutingStrategies.Tunnel);
        AttachDockDrag();
        BuildPanelsMenu();
        ApplyHiddenPanels();
    }

    /// <summary>Saves the panel layout of every open designer (called at shutdown).</summary>
    public static void SaveOpenLayouts()
    {
        lock (Instances)
            foreach (var r in Instances)
                if (r.TryGetTarget(out var view) && view.IsAttachedToVisualTree()) view.SaveLayout();
    }

    private LogicViewModel? Vm => DataContext as LogicViewModel;

    private void OnViewModelChanged()
    {
        if (_hintVm != null) _hintVm.PropertyChanged -= OnVmPropertyChanged;
        _hintVm = Vm;
        if (_hintVm != null) _hintVm.PropertyChanged += OnVmPropertyChanged;
        if (_projectTagsWindow != null) ProjectTagsPanel.DataContext = DataContext;
        CreatePalettePanels();
        UpdateEmptyHint();
    }

    private void OnVmPropertyChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(LogicViewModel.SelectedProgram)) WatchProgram();
    }

    private System.Collections.Specialized.INotifyCollectionChanged? _watchedBlocks;

    private void WatchProgram()
    {
        if (_watchedBlocks != null) _watchedBlocks.CollectionChanged -= OnBlocksChanged;
        _watchedBlocks = Vm?.SelectedProgram?.Blocks;
        if (_watchedBlocks != null) _watchedBlocks.CollectionChanged += OnBlocksChanged;
        UpdateEmptyHint();
    }

    private void OnBlocksChanged(object? sender, System.Collections.Specialized.NotifyCollectionChangedEventArgs e) => UpdateEmptyHint();

    private void UpdateEmptyHint() => EmptyHint.IsVisible = Vm?.SelectedProgram is not { Blocks.Count: > 0 };

    // ---- Panels ----

    /// <summary>One collapsible panel per block category, above the project tags.</summary>
    private void CreatePalettePanels()
    {
        if (Vm == null || _palettePanelsCreated) return;
        _palettePanelsCreated = true;
        var template = (Avalonia.Controls.Templates.IDataTemplate)Resources["PaletteItemTemplate"]!;
        for (int i = 0; i < Vm.Palette.Count; i++)
        {
            var group = Vm.Palette[i];
            var panel = new Expander
            {
                Header = group.Name,
                IsExpanded = false,
                HorizontalAlignment = HorizontalAlignment.Stretch,
                HorizontalContentAlignment = HorizontalAlignment.Stretch,
                Content = new ItemsControl { ItemsSource = group.Items, ItemTemplate = template },
            };
            _panels[group.Name] = panel;
            PanelStack.Children.Insert(i, panel);
        }
        WatchProgram();
        BuildPanelsMenu();
        ApplyHiddenPanels();
    }

    private void BuildPanelsMenu()
    {
        PanelsMenu.Items.Clear();
        foreach (var (id, panel) in _panels.OrderBy(p => p.Key))
        {
            var item = new MenuItem { Header = id, ToggleType = MenuItemToggleType.CheckBox, IsChecked = panel.IsVisible };
            item.Click += (_, _) =>
            {
                panel.IsVisible = !panel.IsVisible;
                item.IsChecked = panel.IsVisible;
                if (id == ProjectTagsId)
                {
                    if (_projectTagsWindow is { } window)
                    {
                        if (panel.IsVisible) window.Show();
                        else window.Hide();
                    }
                    UpdateProjectTagsLayout();
                }
                SaveLayout();
            };
            PanelsMenu.Items.Add(item);
        }
    }

    private void ApplyHiddenPanels()
    {
        var hidden = UiLayout.Current.LogicHiddenPanels;
        foreach (var (id, panel) in _panels) panel.IsVisible = !hidden.Contains(id);
        if (_projectTagsWindow is { } window)
        {
            if (ProjectTagsPanel.IsVisible) window.Show();
            else window.Hide();
        }
        UpdateProjectTagsLayout();
        foreach (var item in PanelsMenu.Items.OfType<MenuItem>())
            if (item.Header is string id && _panels.TryGetValue(id, out var panel)) item.IsChecked = panel.IsVisible;
    }

    private void SaveLayout()
    {
        if (!_palettePanelsCreated) return;
        UiLayout.Current.LogicHiddenPanels = _panels.Where(p => !p.Value.IsVisible).Select(p => p.Key).ToList();
        if (PanelColumn.IsVisible)
            UiLayout.Current.LogicPanelWidth = Body.ColumnDefinitions[0].ActualWidth > 0 ? Body.ColumnDefinitions[0].ActualWidth : UiLayout.Current.LogicPanelWidth;
        UiLayout.Current.LogicBottomPanelHeight = CanvasColumn.RowDefinitions[2].ActualHeight > 0 ? CanvasColumn.RowDefinitions[2].ActualHeight : UiLayout.Current.LogicBottomPanelHeight;
        UiLayout.Save();
    }

    private void UpdateProjectTagsLayout()
    {
        bool visible = ProjectTagsPanel.IsVisible && _projectTagsWindow == null;
        double ratio = double.IsFinite(UiLayout.Current.LogicPaletteRatio) ? Math.Clamp(UiLayout.Current.LogicPaletteRatio, 0.1, 0.9) : 0.6;
        PanelColumn.RowDefinitions[0].Height = new GridLength(visible ? ratio : 1, GridUnitType.Star);
        PanelColumn.RowDefinitions[1].Height = new GridLength(visible ? 5 : 0);
        PanelColumn.RowDefinitions[2].Height = new GridLength(visible ? 1 - ratio : 0, GridUnitType.Star);
        ProjectTagsSplitter.IsVisible = visible;
    }

    private void OnProjectTagsDockClick(object? sender, RoutedEventArgs e)
    {
        e.Handled = true;
        if (_projectTagsWindow != null) _projectTagsWindow.Close();
        else UndockProjectTags();
    }

    private static MainViewModel? Main => Modal.MainWindow?.DataContext as MainViewModel;

    /// <summary>The designer grip docks into the main window; the Project tags header docks under the block panels.</summary>
    private void AttachDockDrag()
    {
        DockDrag.Attach(DesignerGrip, new DockDragOptions
        {
            FloatingWindow = () => TopLevel.GetTopLevel(this) as LogicWindow,
            Undock = () => Main?.UndockLogicForDrag(),
            Redock = () => Main?.DockLogic(),
            Zones = () => Modal.MainWindow is MainWindow { MainContent: { } host }
                ? [new DockZone(host, new Rect(host.Bounds.Size), "Dock the designer in the main window", () => Main?.DockLogic())]
                : [],
        });
        if (ProjectTagsPanel.Header is Control header)
            DockDrag.Attach(header, new DockDragOptions
            {
                FloatingWindow = () => _projectTagsWindow,
                Undock = () => { UndockProjectTags(activate: false); return _projectTagsWindow; },
                Redock = () => _projectTagsWindow?.Close(),
                Zones = () => PanelColumn.IsEffectivelyVisible
                    ? [new DockZone(PanelColumn, new Rect(PanelColumn.Bounds.Size), "Dock Project tags under the blocks", () => _projectTagsWindow?.Close())]
                    : [],
            });
    }

    private void UndockProjectTags(bool activate = true)
    {
        if (_projectTagsWindow != null || TopLevel.GetTopLevel(this) is not Window owner) return;
        PanelColumn.Children.Remove(ProjectTagsPanel);
        ProjectTagsPanel.DataContext = DataContext;
        var window = new Window
        {
            Title = "Project tags", Width = 340, Height = 560, MinWidth = 240, MinHeight = 200, ShowActivated = activate,
            WindowStartupLocation = WindowStartupLocation.CenterOwner, Content = ProjectTagsPanel, Icon = owner.Icon,
        };
        _projectTagsWindow = window;
        UiLayout.Current.ProjectTagsWindow?.ApplyTo(window);
        window.AddHandler(PointerMovedEvent, OnPaletteDragMoved, RoutingStrategies.Bubble, handledEventsToo: true);
        window.AddHandler(PointerReleasedEvent, OnPaletteDragReleased, RoutingStrategies.Bubble, handledEventsToo: true);
        window.AddHandler(KeyDownEvent, OnPaletteDragKeyDown, RoutingStrategies.Tunnel);
        window.PointerCaptureLost += (_, _) => EndPaletteDrag();
        window.Closing += (_, _) =>
        {
            if (window.WindowState != WindowState.Minimized) UiLayout.Current.ProjectTagsWindow = WindowPlacement.From(window);
            window.Content = null;
            _projectTagsWindow = null;
            ProjectTagsPanel.ClearValue(DataContextProperty);
            PanelColumn.Children.Add(ProjectTagsPanel);
            if (!_closingForDetach) UiLayout.Current.ProjectTagsUndocked = false;
            UpdateProjectTagsLayout();
            UiLayout.Save();
        };
        UiLayout.Current.ProjectTagsUndocked = true;
        window.Show(owner);
        if (!ProjectTagsPanel.IsVisible) window.Hide();
        UpdateProjectTagsLayout();
        UiLayout.Save();
    }

    private void OnProjectTagsSplitterDragCompleted(object? sender, Avalonia.Input.VectorEventArgs e)
    {
        double palette = PanelColumn.RowDefinitions[0].ActualHeight, tags = PanelColumn.RowDefinitions[2].ActualHeight;
        if (palette + tags > 0) UiLayout.Current.LogicPaletteRatio = Math.Clamp(palette / (palette + tags), 0.1, 0.9);
        SaveLayout();
    }

    private void OnPanelSplitterDragCompleted(object? sender, Avalonia.Input.VectorEventArgs e) => SaveLayout();

    private void OnBottomSplitterDragCompleted(object? sender, Avalonia.Input.VectorEventArgs e) => SaveLayout();

    private void OnProgramSelectionChanged(object? sender, SelectionChangedEventArgs e)
    {
        if (_changingProgram || Vm is not { } vm || ProgramSelector.SelectedItem is not ProgramViewModel next ||
            ReferenceEquals(next, vm.SelectedProgram)) return;
        _changingProgram = true;
        try
        {
            if (vm.SelectedProgram != null && vm.Programs.Contains(vm.SelectedProgram) && !vm.ConfirmProgramChange())
                ProgramSelector.SelectedItem = vm.SelectedProgram;
            else if (vm.Programs.Contains(next))
                vm.SelectedProgram = next;
        }
        finally { _changingProgram = false; }
    }

    private void OnInstanceDoubleTapped(object? sender, TappedEventArgs e)
    {
        // Double-clicking the name box edits the name; elsewhere on the row opens the values table.
        if (e.Source is Control c && c.FindAncestorOfType<TextBox>(includeSelf: true) != null) return;
        ((sender as Control)?.DataContext as InstanceViewModel)?.EditValues();
    }

    private void OnPickBlockTag(object? sender, RoutedEventArgs e)
    {
        if ((sender as Control)?.DataContext is ParamViewModel p) p.PickTag();
    }

    private void OnToggleSidePanel(object? sender, RoutedEventArgs e)
    {
        SetSidePanel(UiLayout.Current.LogicSidePanelHidden);
        SaveLayout();
    }

    /// <summary>Shows or hides the whole blocks-and-tags column, giving the canvas the full width.</summary>
    private void SetSidePanel(bool visible)
    {
        UiLayout.Current.LogicSidePanelHidden = !visible;
        PanelColumn.IsVisible = visible;
        PanelSplitter.IsVisible = visible;
        Body.ColumnDefinitions[0].Width = visible ? new GridLength(Math.Clamp(UiLayout.Current.LogicPanelWidth, 160, 600)) : new GridLength(0);
        Body.ColumnDefinitions[1].Width = new GridLength(visible ? 5 : 0);
        SidePanelMenuItem.IsChecked = visible;
    }

    private void OnResetLayout(object? sender, RoutedEventArgs e)
    {
        UiLayout.Current.LogicHiddenPanels = [];
        UiLayout.Current.LogicPanelWidth = 250;
        UiLayout.Current.LogicPaletteRatio = 0.6;
        SetSidePanel(true);
        CanvasColumn.RowDefinitions[2].Height = new GridLength(220);
        ApplyHiddenPanels();
        SaveLayout();
    }

    private void OnSelectionEditorToggled(object? sender, RoutedEventArgs e) => SetSelectionEditor(!SelectionEditor.IsVisible);

    private void OnSelectionEditorClose(object? sender, RoutedEventArgs e) => SetSelectionEditor(false);

    private void SetSelectionEditor(bool open)
    {
        SelectionEditor.IsVisible = open;
        EditSelectionMenuItem.IsChecked = open;
    }

    private void OnDeleteSelection(object? sender, RoutedEventArgs e) => Vm?.SelectedProgram?.DeleteSelection();

    private void OnBlockContextMenuOpening(object? sender, System.ComponentModel.CancelEventArgs e)
    {
        if (sender is not ContextMenu { DataContext: BlockViewModel block } || Vm is not { } vm) return;
        vm.SelectedProgram = block.Program;
        block.Program.Selected = block;
    }

    private void OnEditBlock(object? sender, RoutedEventArgs e)
    {
        if (sender is not MenuItem { DataContext: BlockViewModel block } || Vm is not { } vm) return;
        vm.SelectedProgram = block.Program;
        block.Program.Selected = block;
        SetSelectionEditor(true);
    }

    private void OnDeleteBlock(object? sender, RoutedEventArgs e)
    {
        if (sender is not MenuItem { DataContext: BlockViewModel block }) return;
        block.Program.Selected = block;
        block.Program.DeleteSelection();
    }

    private async void OnTagValueDoubleTapped(object? sender, TappedEventArgs e)
    {
        if (sender is not Control { DataContext: PortViewModel port }) return;
        var block = port.Block;
        if (block.Def.Type != "TAG_IN" && (block.Def.Type != "TAG_OUT" || port.Index != 0)) return;
        e.Handled = true;
        string value;
        try { value = block.EditableTagValue(); }
        catch (Exception ex)
        {
            MessageDialog.Show(RemoteSession.Describe(ex), "Cannot change tag value", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }
        while (TextPromptDialog.Ask("Change tag value", block.HoverToolTip, value) is { } entered)
        {
            value = entered;
            try
            {
                await block.WriteTagValueAsync(entered);
                return;
            }
            catch (Exception ex)
            {
                MessageDialog.Show(RemoteSession.Describe(ex), "Cannot change tag value", MessageBoxButton.OK, MessageBoxImage.Error);
            }
        }
    }

    private void OnBlockDoubleTapped(object? sender, TappedEventArgs e)
    {
        if ((sender as Control)?.DataContext is not BlockViewModel block || Vm is not { } vm) return;
        vm.SelectedProgram = block.Program;
        block.Program.Selected = block;
        SetSelectionEditor(true);
        e.Handled = true;
    }

    /// <summary>The selected program; with none, asks for a name and adds one. Null when that is cancelled.</summary>
    private ProgramViewModel? EnsureProgram()
    {
        var vm = Vm!;
        if (vm.SelectedProgram == null) vm.AddProgramCommand.Execute(null);
        return vm.SelectedProgram;
    }

    /// <summary>The middle of the visible part of the canvas, in canvas coordinates.</summary>
    private Point VisibleCenter() => new(
        (Scroller.Offset.X + Scroller.Viewport.Width / 2) / _zoom,
        (Scroller.Offset.Y + Scroller.Viewport.Height / 2) / _zoom);

    /// <summary>Adds a block in the middle of the visible canvas (double-click in a panel, or the Comment button).</summary>
    private BlockViewModel? AddAtCenter(BlockDef def, string? tagReference = null)
    {
        if (Vm == null || EnsureProgram() is not { } program) return null;
        var c = VisibleCenter();
        var width = def.IsComment ? BlockViewModel.CommentWidth : BlockViewModel.Width;
        var block = program.AddBlock(def, new Point(c.X - width / 2, c.Y - 40), tagReference);
        UpdateEmptyHint();
        Surface.Focus();
        return block;
    }

    /// <summary>Adds a comment and opens the selection editor with the cursor in its text, ready to type.</summary>
    private void OnAddComment(object? sender, RoutedEventArgs e)
    {
        if (AddAtCenter(BlockLibrary.Find(BlockLibrary.CommentType)!) is not { } block) return;
        SetSelectionEditor(true);
        Dispatcher.UIThread.Post(() =>
        {
            var box = SelectionEditor.GetVisualDescendants().OfType<TextBox>().FirstOrDefault(t => t.AcceptsReturn && t.IsEffectivelyVisible && t.DataContext is ParamViewModel { IsMultiline: true });
            box?.Focus();
        }, DispatcherPriority.Loaded);
    }

    /// <summary>Ctrl on Windows and Linux, Command on macOS.</summary>
    private static bool HasCommandKey(KeyModifiers m) => (m & (OperatingSystem.IsMacOS() ? KeyModifiers.Meta : KeyModifiers.Control)) != 0;

    // ---- Palette → canvas ----

    private void OnPalettePressed(object? sender, PointerPressedEventArgs e)
    {
        if (sender is not Control { DataContext: PaletteItemViewModel item } source || !e.GetCurrentPoint(source).Properties.IsLeftButtonPressed) return;
        if (e.ClickCount >= 2)
        {
            // Double-click adds the block in the middle of the canvas, as in the web UI.
            EndPaletteDrag();
            AddAtCenter(item.Def, item.TagReference);
            e.Handled = true;
            return;
        }
        _paletteCapture = TopLevel.GetTopLevel(source) == _projectTagsWindow ? _projectTagsWindow : this;
        _paletteDown = e.GetPosition(_paletteCapture);
        _dragItem = item;
        _isPaletteDragging = false;
        e.Pointer.Capture(_paletteCapture);
        e.Handled = true;
    }

    private void OnPaletteDragMoved(object? sender, PointerEventArgs e)
    {
        if (_dragItem is not { } item) return;
        if (!_isPaletteDragging)
        {
            var delta = e.GetPosition(_paletteCapture!) - _paletteDown;
            if (Math.Abs(delta.X) < 4 && Math.Abs(delta.Y) < 4) return;
            _isPaletteDragging = true;
            DragGhostText.Text = item.Title;
            DragGhost.IsVisible = true;
        }
        var at = PositionIn(e, DragLayer);
        Canvas.SetLeft(DragGhost, at.X + 12);
        Canvas.SetTop(DragGhost, at.Y + 8);
        bool over = IsOverCanvas(e);
        DragGhost.Opacity = over ? 0.95 : 0.55;
        Cursor = over
            ? _dropCursor ??= new Cursor(StandardCursorType.DragCopy)
            : _noDropCursor ??= new Cursor(StandardCursorType.No);
    }

    private void OnPaletteDragReleased(object? sender, PointerReleasedEventArgs e)
    {
        if (_dragItem is not { } item) return;
        bool drop = _isPaletteDragging && IsOverCanvas(e);
        var at = PositionIn(e, Surface);
        var modifiers = e.KeyModifiers;
        EndPaletteDrag();
        e.Pointer.Capture(null);
        if (drop) DropOnCanvas(item, at, modifiers);
    }

    private void OnPaletteDragKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Key != Key.Escape || _dragItem == null) return;
        EndPaletteDrag();
        e.Handled = true;
    }

    private void EndPaletteDrag()
    {
        _dragItem = null;
        _isPaletteDragging = false;
        _paletteCapture = null;
        DragGhost.IsVisible = false;
        Cursor = null;
    }

    private Point PositionIn(PointerEventArgs e, Visual target)
    {
        if (_paletteCapture == null || TopLevel.GetTopLevel(_paletteCapture) is not { } source || TopLevel.GetTopLevel(target) is not { } destination)
            return e.GetPosition(target);
        if (ReferenceEquals(source, destination)) return e.GetPosition(target);
        var screen = source.PointToScreen(e.GetPosition(source));
        var point = destination.PointToClient(screen);
        return destination.TranslatePoint(point, target) ?? new Point(double.NegativeInfinity, double.NegativeInfinity);
    }

    private bool IsOverCanvas(PointerEventArgs e) => new Rect(Scroller.Bounds.Size).Contains(PositionIn(e, Scroller));

    private void DropOnCanvas(PaletteItemViewModel item, Point at, KeyModifiers modifiers)
    {
        if (Vm == null) return;
        if (EnsureProgram() is not { } program) return;
        var def = item.Def;
        if (item.TagReference != null && HasCommandKey(modifiers)) def = BlockLibrary.Find("TAG_OUT")!;
        program.AddBlock(def, new Point(at.X - 30, at.Y - 12), item.TagReference);
        UpdateEmptyHint();
        Surface.Focus();
    }

    // ---- Moving blocks ----

    private void OnBlockPressed(object? sender, PointerPressedEventArgs e)
    {
        if (sender is not Control { DataContext: BlockViewModel block } || !e.GetCurrentPoint(this).Properties.IsLeftButtonPressed) return;
        block.Program.Selected = block;
        if (block.IsComment && e.ClickCount >= 2)
        {
            // A comment is dragged by its whole body, so its double-click arrives here rather than as DoubleTapped.
            Vm!.SelectedProgram = block.Program;
            SetSelectionEditor(true);
            e.Handled = true;
            return;
        }
        _dragBlock = block;
        _dragOffset = e.GetPosition(Surface) - new Point(block.X, block.Y);
        e.Pointer.Capture(Surface);
        Surface.Focus();
        e.Handled = true;
    }

    // ---- Wiring ----

    private void OnResizePressed(object? sender, PointerPressedEventArgs e)
    {
        if (sender is not Control { DataContext: BlockViewModel block, Tag: string edges } handle || !e.GetCurrentPoint(this).Properties.IsLeftButtonPressed) return;
        _resizeBlock = block;
        _resizeEdges = edges;
        _resizeStart = e.GetPosition(Surface);
        _resizeX = block.X;
        _resizeY = block.Y;
        _resizeWidth = block.BlockWidth;
        _resizeHeight = block.Height;
        e.Pointer.Capture(handle);
        e.Handled = true;
    }

    private void OnResizeMoved(object? sender, PointerEventArgs e)
    {
        if (_resizeBlock == null) return;
        var delta = e.GetPosition(Surface) - _resizeStart;
        bool left = _resizeEdges.Contains("left", StringComparison.Ordinal);
        bool right = _resizeEdges.Contains("right", StringComparison.Ordinal);
        bool top = _resizeEdges.Contains("top", StringComparison.Ordinal);
        bool bottom = _resizeEdges.Contains("bottom", StringComparison.Ordinal);
        double rightEdge = _resizeX + _resizeWidth;
        double bottomEdge = _resizeY + _resizeHeight;
        double width = right ? _resizeWidth + delta.X
            : left ? rightEdge - Math.Max(0, _resizeX + delta.X) : _resizeWidth;
        double height = bottom ? _resizeHeight + delta.Y
            : top ? bottomEdge - Math.Max(0, _resizeY + delta.Y) : _resizeHeight;
        width = Math.Clamp(width, _resizeBlock.MinimumWidth, left ? Math.Min(800, rightEdge) : 800);
        height = Math.Max(_resizeBlock.MinimumHeight, height);
        _resizeBlock.Resize(width, height);
        if (left) _resizeBlock.X = rightEdge - width;
        if (top) _resizeBlock.Y = bottomEdge - height;
        e.Handled = true;
    }

    private void OnResizeReleased(object? sender, PointerReleasedEventArgs e)
    {
        if (_resizeBlock == null) return;
        _resizeBlock = null;
        e.Pointer.Capture(null);
        e.Handled = true;
    }

    private void OnPortPressed(object? sender, PointerPressedEventArgs e)
    {
        if (sender is not Control { DataContext: PortViewModel port } || !e.GetCurrentPoint(this).Properties.IsLeftButtonPressed) return;
        _wireFrom = port;
        TempWire.Data = WireViewModel.Curve(port.Anchor, port.Anchor);
        TempWire.IsVisible = true;
        e.Pointer.Capture(Surface);
        Surface.Focus();
        e.Handled = true;
    }

    private void OnWirePressed(object? sender, PointerPressedEventArgs e)
    {
        if (sender is not Control { DataContext: WireViewModel wire }) return;
        wire.Program.Selected = wire;
        Surface.Focus();
        e.Handled = true;
    }

    // ---- Surface ----

    private void OnSurfacePressed(object? sender, PointerPressedEventArgs e)
    {
        if (!e.GetCurrentPoint(this).Properties.IsLeftButtonPressed) return;
        if (Vm?.SelectedProgram is { } p)
        {
            // A click on a block's body (not its header or a port) selects it; empty canvas clears the selection.
            p.Selected = (e.Source as StyledElement)?.DataContext switch
            {
                BlockViewModel b => b,
                PortViewModel port => port.Block,
                _ => null,
            };
        }
        Surface.Focus();
    }

    private void OnSurfaceMoved(object? sender, PointerEventArgs e)
    {
        var pos = e.GetPosition(Surface);
        if (_dragBlock != null)
        {
            _dragBlock.X = Math.Max(0, pos.X - _dragOffset.X);
            _dragBlock.Y = Math.Max(0, pos.Y - _dragOffset.Y);
        }
        else if (_wireFrom != null)
        {
            TempWire.Data = _wireFrom.IsInput ? WireViewModel.Curve(pos, _wireFrom.Anchor) : WireViewModel.Curve(_wireFrom.Anchor, pos);
        }
    }

    private void OnSurfaceReleased(object? sender, PointerReleasedEventArgs e)
    {
        if (_dragBlock != null)
        {
            _dragBlock.X = ProgramViewModel.Snap(_dragBlock.X);
            _dragBlock.Y = ProgramViewModel.Snap(_dragBlock.Y);
            _dragBlock = null;
        }
        else if (_wireFrom != null)
        {
            var from = _wireFrom;
            _wireFrom = null;
            TempWire.IsVisible = false;
            if (PortAt(e.GetPosition(Surface)) is { } target) from.Block.Program.Connect(from, target);
        }
        e.Pointer.Capture(null);
    }

    /// <summary>The port under a point, with a little tolerance so wires are easy to drop.</summary>
    private PortViewModel? PortAt(Point p)
    {
        const double tolerance = 8 + 5.5;
        foreach (var dot in Surface.GetVisualDescendants().OfType<Avalonia.Controls.Shapes.Ellipse>())
        {
            if (dot.Tag is not "port" || dot.DataContext is not PortViewModel port) continue;
            if (dot.TranslatePoint(new Point(dot.Bounds.Width / 2, dot.Bounds.Height / 2), Surface) is not { } centre) continue;
            var d = centre - p;
            if (d.X * d.X + d.Y * d.Y <= tolerance * tolerance) return port;
        }
        return null;
    }

    private void OnSurfaceKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Key is Key.Delete or Key.Back && Vm?.SelectedProgram?.Selected != null)
        {
            Vm.SelectedProgram.DeleteSelection();
            UpdateEmptyHint();
            e.Handled = true;
        }
        else if (e.Key == Key.Escape && _wireFrom != null)
        {
            _wireFrom = null;
            TempWire.IsVisible = false;
        }
    }

    private void OnCanvasWheel(object? sender, PointerWheelEventArgs e)
    {
        if (!HasCommandKey(e.KeyModifiers)) return;
        _zoom = Math.Clamp(_zoom * (e.Delta.Y > 0 ? 1.1 : 1 / 1.1), 0.35, 2.5);
        ZoomHost.LayoutTransform = new ScaleTransform(_zoom, _zoom);
        e.Handled = true;
    }
}

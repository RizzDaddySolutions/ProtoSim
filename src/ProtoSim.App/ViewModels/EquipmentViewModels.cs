using System.Collections.ObjectModel;
using System.Windows.Input;
using ProtoSim.App.Mvvm;
using ProtoSim.App.Platform;
using ProtoSim.Core;
using ProtoSim.Core.Data;
using ProtoSim.Core.Equipment;

namespace ProtoSim.App.ViewModels;

/// <summary>
/// The Equipment and dashboards page: the equipment model (nodes with project tags assigned to them) and dashboards
/// whose panels are generated from the inputs under a node. Mirrored by the web UI's dashboard.js.
/// </summary>
public sealed class EquipmentViewModel : ObservableObject
{
    private readonly ProjectTagDirectory _directory;
    private readonly LogicViewModel _logic;
    private EquipmentNodeViewModel? _selectedNode;
    private InstanceViewModel? _selectedLogic;
    private IReadOnlyList<InstanceViewModel> _selectedNodeLogic = [];
    private DashboardViewModel? _selectedDashboard;
    private EquipmentTagViewModel? _selectedTag;
    private int _structure;

    public EquipmentViewModel(ProjectTagDirectory directory, LogicViewModel logic)
    {
        _directory = directory;
        _logic = logic;
        AddNodeCommand = new RelayCommand(() => AddNode(null));
        AddChildNodeCommand = new RelayCommand(() => AddNode(SelectedNode), () => SelectedNode != null);
        RenameNodeCommand = new RelayCommand(RenameNode, () => SelectedNode != null);
        RemoveNodeCommand = new RelayCommand(RemoveNode, () => SelectedNode != null);
        AddToDashboardCommand = new RelayCommand(() => { if (SelectedNode is { } n) AddPanel(n, -1); }, () => SelectedNode != null);
        AssignTagsCommand = new RelayCommand(AssignTags, () => SelectedNode != null);
        UnassignTagCommand = new RelayCommand(UnassignTag, () => SelectedNode != null && SelectedTag != null);
        AddDashboardCommand = new RelayCommand(AddDashboard);
        RenameDashboardCommand = new RelayCommand(RenameDashboard, () => SelectedDashboard != null);
        RemoveDashboardCommand = new RelayCommand(RemoveDashboard, () => SelectedDashboard != null);
        RemovePanelCommand = new RelayCommand(p => { if (p is DashboardPanelViewModel panel) RemovePanels(panel.IsSelected ? SelectedPanels() : [panel]); }, p => p is DashboardPanelViewModel);
        RemoveItemCommand = new RelayCommand(p => { if (p is PanelControlViewModel c) RemoveItem(c); }, p => p is PanelControlViewModel);
        ShowRemovedItemsCommand = new RelayCommand(p => { if (p is DashboardPanelViewModel panel) ShowRemovedItems(panel); }, p => p is DashboardPanelViewModel);
        ExportEquipmentCommand = new RelayCommand(p => ExportEquipment(p as string == "json"), _ => Nodes.Count > 0);
        ImportEquipmentCommand = new RelayCommand(ImportEquipment);
        ExportDashboardCommand = new RelayCommand(p => ExportDashboard(p as string == "json"), _ => SelectedDashboard != null);
        ImportDashboardCommand = new RelayCommand(ImportDashboard);
        AttachLogicCommand = new RelayCommand(p => AttachLogic(p as ProgramViewModel), _ => SelectedNode != null);
        EditLogicValuesCommand = new RelayCommand(p => (p as InstanceViewModel ?? SelectedLogic)?.EditValues(), p => p is InstanceViewModel || SelectedLogic != null);
        OpenLogicCommand = new RelayCommand(p => OpenLogic(p as InstanceViewModel ?? SelectedLogic), p => p is InstanceViewModel || SelectedLogic != null);
        DetachLogicCommand = new RelayCommand(DetachLogic, () => SelectedNode != null && SelectedLogic != null);
    }

    /// <summary>Shows a program in the logic designer; set by the main window.</summary>
    public Action<ProgramViewModel>? ShowProgram { get; set; }

    /// <summary>The programs logic can be attached from (the Attach logic menu).</summary>
    public IReadOnlyList<ProgramViewModel> Programs => _logic.Programs;

    public ProjectTagDirectory Directory => _directory;
    public ObservableCollection<EquipmentNodeViewModel> Nodes { get; } = [];
    public ObservableCollection<DashboardViewModel> Dashboards { get; } = [];
    public IReadOnlyList<EquipmentTagDirection> Directions { get; } = Enum.GetValues<EquipmentTagDirection>();

    public ICommand AddNodeCommand { get; }
    public ICommand AddChildNodeCommand { get; }
    public ICommand RenameNodeCommand { get; }
    public ICommand RemoveNodeCommand { get; }
    public ICommand AddToDashboardCommand { get; }
    public ICommand AssignTagsCommand { get; }
    public ICommand UnassignTagCommand { get; }
    public ICommand AddDashboardCommand { get; }
    public ICommand RenameDashboardCommand { get; }
    public ICommand RemoveDashboardCommand { get; }
    public ICommand RemovePanelCommand { get; }
    public ICommand RemoveItemCommand { get; }
    public ICommand ShowRemovedItemsCommand { get; }
    public ICommand ExportEquipmentCommand { get; }
    public ICommand ImportEquipmentCommand { get; }
    public ICommand ExportDashboardCommand { get; }
    public ICommand ImportDashboardCommand { get; }
    public ICommand AttachLogicCommand { get; }
    public ICommand EditLogicValuesCommand { get; }
    public ICommand OpenLogicCommand { get; }
    public ICommand DetachLogicCommand { get; }

    public EquipmentNodeViewModel? SelectedNode
    {
        get => _selectedNode;
        set
        {
            if (!SetProperty(ref _selectedNode, value)) return;
            SelectedTag = null;
            OnPropertyChanged(nameof(SelectedNodeTags));
            OnPropertyChanged(nameof(TagsHeader));
            OnPropertyChanged(nameof(TagsHint));
            OnPropertyChanged(nameof(LogicHeader));
            RefreshLogic();
            CommandManager.InvalidateRequerySuggested();
        }
    }

    public InstanceViewModel? SelectedLogic
    {
        get => _selectedLogic;
        set { if (SetProperty(ref _selectedLogic, value)) CommandManager.InvalidateRequerySuggested(); }
    }

    /// <summary>The logic attached to the selected node: instances of logic programs.</summary>
    public IReadOnlyList<InstanceViewModel> SelectedNodeLogic
    {
        get => _selectedNodeLogic;
        private set
        {
            if (!SetProperty(ref _selectedNodeLogic, value)) return;
            if (SelectedLogic != null && !value.Contains(SelectedLogic)) SelectedLogic = null;
            OnPropertyChanged(nameof(LogicHint));
        }
    }

    public string LogicHeader => SelectedNode == null ? "LOGIC" : $"LOGIC · {SelectedNode.Name.ToUpperInvariant()}";

    public string LogicHint => SelectedNode == null ? string.Empty
        : SelectedNodeLogic.Count == 0 ? "No logic attached. Attach a logic program to simulate this equipment, then fill in its parameters." : string.Empty;

    /// <summary>Looks the selected node's logic up again (after an attach, or an instance deleted in the logic designer).</summary>
    private void RefreshLogic()
    {
        var list = SelectedNode?.Logic.Select(_logic.FindInstance).OfType<InstanceViewModel>().ToList() ?? [];
        if (!list.SequenceEqual(SelectedNodeLogic)) SelectedNodeLogic = list;
    }

    public EquipmentTagViewModel? SelectedTag
    {
        get => _selectedTag;
        set { if (SetProperty(ref _selectedTag, value)) CommandManager.InvalidateRequerySuggested(); }
    }

    public ObservableCollection<EquipmentTagViewModel>? SelectedNodeTags => SelectedNode?.Tags;
    public string TagsHeader => SelectedNode == null ? "ASSIGNED TAGS" : $"ASSIGNED TAGS · {SelectedNode.Name.ToUpperInvariant()}";

    public string TagsHint => SelectedNode == null ? "Select a node to see its tags."
        : SelectedNode.Tags.Count == 0 ? "No tags assigned. Inputs become editable controls on dashboards; outputs and read-only tags are shown greyed out when a dashboard includes R/O points." : string.Empty;

    public bool HasNoNodes => Nodes.Count == 0;

    public DashboardViewModel? SelectedDashboard
    {
        get => _selectedDashboard;
        set
        {
            if (!SetProperty(ref _selectedDashboard, value)) return;
            OnPropertyChanged(nameof(ShowDashboardHint));
            CommandManager.InvalidateRequerySuggested();
            Refresh(true);
        }
    }

    public bool ShowDashboardHint => SelectedDashboard == null || SelectedDashboard.Panels.Count == 0;

    internal void RaiseDashboardHint() => OnPropertyChanged(nameof(ShowDashboardHint));

    /// <summary>After any edit: panels are generated again. The project's unsaved state (and a server) pick the edit up from the document.</summary>
    internal void OnChanged()
    {
        _structure++;
        OnPropertyChanged(nameof(HasNoNodes));
        OnPropertyChanged(nameof(TagsHeader));
        OnPropertyChanged(nameof(TagsHint));
        OnPropertyChanged(nameof(LogicHeader));
        OnPropertyChanged(nameof(ShowDashboardHint));
        RefreshLogic();
    }

    // ---- Load and save ----

    public void Load(IEnumerable<EquipmentNode> nodes, IEnumerable<Dashboard> dashboards)
    {
        // The same project reloaded (a server's, after someone else changed it) keeps the dashboard and node shown.
        var dashboardId = SelectedDashboard?.Id;
        var nodeId = SelectedNode?.Id;
        Clear();
        foreach (var n in nodes) Nodes.Add(new EquipmentNodeViewModel(n, null, this));
        foreach (var d in dashboards) Dashboards.Add(new DashboardViewModel(d, this));
        SelectedDashboard = Dashboards.FirstOrDefault(d => d.Id == dashboardId) ?? Dashboards.FirstOrDefault();
        SelectedNode = nodeId == null ? null : FindNode(nodeId);
        OnPropertyChanged(nameof(HasNoNodes));
        _structure++;
    }

    public void Clear()
    {
        SelectedNode = null;
        SelectedDashboard = null;
        Nodes.Clear();
        Dashboards.Clear();
        OnPropertyChanged(nameof(HasNoNodes));
    }

    public List<EquipmentNode> ToModels()
    {
        var models = Nodes.Select(n => n.ToModel()).ToList();
        EquipmentTree.RemoveMissingLogic(models, _logic.Programs.SelectMany(p => p.Instances).Select(i => i.Id));
        return models;
    }
    public List<Dashboard> DashboardModels() => Dashboards.Select(d => d.ToModel()).ToList();

    public EquipmentNodeViewModel? FindNode(string id) => AllNodes().FirstOrDefault(n => n.Id == id);

    public IEnumerable<EquipmentNodeViewModel> AllNodes()
    {
        IEnumerable<EquipmentNodeViewModel> Walk(IEnumerable<EquipmentNodeViewModel> list) =>
            list.SelectMany(n => new[] { n }.Concat(Walk(n.Children)));
        return Walk(Nodes);
    }

    // ---- Live values ----

    private int _shownStructure = -1;
    private int _shownTagRevision = -1;
    private string _shownWritable = string.Empty;

    /// <summary>Updates the shown dashboard (four times a second while the page is visible).</summary>
    public void Refresh(bool visible)
    {
        if (!visible) return;
        RefreshLogic();
        if (SelectedDashboard is not { } dashboard) return;
        // Without Include R/O points a tag that becomes writable, or stops being, comes onto its panel or leaves it.
        var writable = dashboard.IncludeReadOnly ? string.Empty
            : string.Concat(AllNodes().SelectMany(n => n.Tags).Select(t => IsWritable(t.ToModel()) ? '1' : '0'));
        bool rebuild = _shownStructure != _structure || _shownTagRevision != _directory.Revision || _shownWritable != writable;
        _shownStructure = _structure;
        _shownTagRevision = _directory.Revision;
        _shownWritable = writable;
        foreach (var t in AllNodes().SelectMany(n => n.Tags)) if (rebuild) t.RefreshInfo();
        foreach (var panel in dashboard.Panels)
        {
            if (rebuild) panel.Rebuild(dashboard);
            panel.Refresh();
        }
    }

    // ---- Nodes ----

    private string? AskNodeName(string title, string initial, IEnumerable<EquipmentNodeViewModel> siblings, EquipmentNodeViewModel? renaming)
    {
        string message = "";
        while (true)
        {
            var name = Views.TextPromptDialog.Ask(title, message, initial);
            if (name == null) return null;
            if (name.Length == 0) message = "A node needs a name.";
            else if (siblings.Any(n => !ReferenceEquals(n, renaming) && string.Equals(n.Name, name, StringComparison.OrdinalIgnoreCase)))
                message = $"There is already a node named '{name}' here.";
            else return name;
            initial = name;
        }
    }

    private static string UniqueName(string baseName, IEnumerable<string> used, bool keep = false)
    {
        var set = used.ToHashSet(StringComparer.OrdinalIgnoreCase);
        if (keep && !set.Contains(baseName)) return baseName;
        for (int i = keep ? 2 : 1; ; i++) if (!set.Contains($"{baseName} {i}")) return $"{baseName} {i}";
    }

    private void AddNode(EquipmentNodeViewModel? parent)
    {
        var siblings = parent?.Children ?? Nodes;
        if (AskNodeName("New Node", UniqueName("Node", siblings.Select(n => n.Name)), siblings, null) is not { } name) return;
        var node = new EquipmentNodeViewModel(new EquipmentNode { Name = name }, parent, this);
        siblings.Add(node);
        if (parent != null) parent.IsExpanded = true;
        SelectedNode = node;
        OnChanged();
    }

    private void RenameNode()
    {
        if (SelectedNode is not { } node) return;
        var siblings = node.Parent?.Children ?? Nodes;
        if (AskNodeName("Rename Node", node.Name, siblings, node) is not { } name) return;
        node.Name = name;
        OnChanged();
    }

    private void RemoveNode()
    {
        if (SelectedNode is not { } node) return;
        var all = new[] { node }.Concat(node.Descendants()).ToList();
        var logic = all.SelectMany(n => n.Logic).Select(_logic.FindInstance).OfType<InstanceViewModel>().ToList();
        if ((node.Children.Count > 0 || node.Tags.Count > 0 || logic.Count > 0) &&
            !Views.MessageDialog.Confirm($"Delete node '{node.Name}' and everything under it? Dashboard panels and logic attached to these nodes are removed too.")) return;
        var siblings = node.Parent?.Children ?? Nodes;
        int index = siblings.IndexOf(node);
        siblings.Remove(node);
        foreach (var i in logic) i.Program.RemoveInstance(i);
        var gone = all.Select(n => n.Id).ToHashSet(StringComparer.Ordinal);
        foreach (var d in Dashboards)
            foreach (var p in d.Panels.Where(p => gone.Contains(p.NodeId)).ToList()) d.Panels.Remove(p);
        SelectedNode = siblings.Count > 0 ? siblings[Math.Min(index, siblings.Count - 1)] : node.Parent;
        OnChanged();
    }

    // ---- Tags ----

    private void AssignTags()
    {
        if (SelectedNode is not { } node) return;
        var assigned = node.Tags.Select(t => _directory.DisplayReference(t.Reference)).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var choices = _directory.References.Where(r => !assigned.Contains(r)).ToList();
        var chosen = Views.TagPickerWindow.PickMany($"Assign Tags to {node.Name}", choices);
        if (chosen.Count == 0) return;
        foreach (var label in chosen)
        {
            var reference = _directory.StoredReference(label);
            node.Tags.Add(new EquipmentTagViewModel(new EquipmentTag { Reference = reference, Direction = DirectionOf(reference) }, this));
        }
        OnChanged();
    }

    /// <summary>A tag that can't be written (a read-only remote tag) is an output; everything else starts as an input.</summary>
    private EquipmentTagDirection DirectionOf(string reference) =>
        _directory.Probe(reference) is { CanEdit: false } ? EquipmentTagDirection.Output : EquipmentTagDirection.Input;

    private static string Count(int n, string noun) => n == 1 ? $"1 {noun}" : $"{n} {noun}s";

    /// <summary>
    /// Add to node… on a device's Tags tab: assigns the selected tags (Shift+click selects a range, Ctrl+click adds or
    /// removes single tags) to an equipment node the user picks. Mirrored by addTagsToNode in the web UI's dashboard.js.
    /// </summary>
    public void AddTagsToNode(IReadOnlyList<string> references)
    {
        if (references.Count == 0) return;
        var nodes = AllNodes().ToList();
        if (nodes.Count == 0)
        {
            Views.MessageDialog.Show("There are no equipment nodes yet. Add one on the Equipment page, or use Build equipment to build them from the tag names.", "Add to Node");
            return;
        }
        string PathOf(EquipmentNodeViewModel n) => n.Parent == null ? n.Name : $"{n.ParentPath} / {n.Name}";
        var paths = nodes.Select(PathOf).ToList();
        var chosen = Views.TagPickerWindow.Pick($"Add {Count(references.Count, "tag")} to a node", paths, SelectedNode == null ? "" : PathOf(SelectedNode),
            noun: "nodes", placeholder: "Filter: type part of a node name");
        if (chosen == null || nodes.ElementAtOrDefault(paths.IndexOf(chosen)) is not { } node) return;
        var assigned = node.Tags.Select(t => t.Reference).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var added = references.Where(assigned.Add).ToList();
        if (added.Count == 0)
        {
            Views.MessageDialog.Show($"The selected tags are already assigned to {node.Name}.", "Add to Node");
            return;
        }
        foreach (var reference in added)
            node.Tags.Add(new EquipmentTagViewModel(new EquipmentTag { Reference = reference, Direction = DirectionOf(reference) }, this));
        SelectedNode = node;
        OnChanged();
    }

    /// <summary>
    /// Build equipment on a device's Tags tab: builds nodes from the tag names (see <see cref="EquipmentTree.BuildFromTagNames"/>)
    /// and says what it did. Mirrored by buildEquipment in the web UI's dashboard.js.
    /// </summary>
    public void BuildFromTagNames(IReadOnlyList<(string Reference, string Name)> tags)
    {
        var models = ToModels();
        var result = EquipmentTree.BuildFromTagNames(models, tags.Select(t => new EquipmentTagSource(t.Reference, t.Name, DirectionOf(t.Reference))));
        if (result.NodesAdded > 0 || result.TagsAssigned > 0)
        {
            Load(models, DashboardModels());
            OnChanged();
        }
        Views.MessageDialog.Show(BuildMessage(result), "Build Equipment");
    }

    /// <summary>The text Build equipment shows; the web UI's buildEquipment words it the same way.</summary>
    private static string BuildMessage(EquipmentBuildResult r)
    {
        var text = r.TagsAssigned == 0
            ? "Nothing to add. Tag names need a '.' or '/' between the equipment and the attribute, for example Line1.Pump1.Speed."
            : $"Added {Count(r.NodesAdded, "node")} and assigned {Count(r.TagsAssigned, "tag")} to the equipment model.";
        if (r.WithoutPath > 0) text += $" Skipped {Count(r.WithoutPath, "tag")} with no '.' or '/' in the name.";
        if (r.AlreadyAssigned > 0) text += $" Skipped {Count(r.AlreadyAssigned, "tag")} already assigned to a node.";
        return text;
    }

    private void UnassignTag()
    {
        if (SelectedNode is not { } node || SelectedTag is not { } tag) return;
        node.Tags.Remove(tag);
        SelectedTag = null;
        OnChanged();
    }

    // ---- Logic ----

    /// <summary>
    /// Attaches an instance of <paramref name="program"/> (null: a new program) to the selected node, named after the
    /// node. A program with parameters opens the values window so they can be filled in; a new one opens in the designer.
    /// </summary>
    private void AttachLogic(ProgramViewModel? program)
    {
        if (SelectedNode is not { } node) return;
        bool created = program == null;
        program ??= _logic.NewProgram();
        if (program == null) return;
        var instance = program.AddInstance(node.Name);
        node.Logic.Add(instance.Id);
        OnChanged();
        SelectedLogic = instance;
        if (created) OpenLogic(instance);
        else if (program.HasParameters) instance.EditValues();
    }

    private void OpenLogic(InstanceViewModel? instance)
    {
        if (instance == null) return;
        instance.Program.LiveInstance = instance;
        ShowProgram?.Invoke(instance.Program);
    }

    private void DetachLogic()
    {
        if (SelectedNode is not { } node || SelectedLogic is not { } instance) return;
        if (!Views.MessageDialog.Confirm($"Remove '{instance.Name}' ({instance.Program.Name}) from {node.Name}? The instance and its values are deleted; the program stays.")) return;
        node.Logic.Remove(instance.Id);
        instance.Program.RemoveInstance(instance);
        SelectedLogic = null;
        OnChanged();
    }

    // ---- Dashboards ----

    private string? AskDashboardName(string title, string initial, DashboardViewModel? renaming)
    {
        string message = "";
        while (true)
        {
            var name = Views.TextPromptDialog.Ask(title, message, initial);
            if (name == null) return null;
            if (name.Length == 0) message = "A dashboard needs a name.";
            else if (Dashboards.Any(d => !ReferenceEquals(d, renaming) && string.Equals(d.Name, name, StringComparison.OrdinalIgnoreCase)))
                message = $"There is already a dashboard named '{name}'.";
            else return name;
            initial = name;
        }
    }

    private void AddDashboard()
    {
        if (AskDashboardName("New Dashboard", UniqueName("Dashboard", Dashboards.Select(d => d.Name)), null) is not { } name) return;
        var d = new DashboardViewModel(new Dashboard { Name = name }, this);
        Dashboards.Add(d);
        SelectedDashboard = d;
        OnChanged();
    }

    private void RenameDashboard()
    {
        if (SelectedDashboard is not { } d) return;
        if (AskDashboardName("Rename Dashboard", d.Name, d) is not { } name) return;
        d.Name = name;
        OnChanged();
    }

    private void RemoveDashboard()
    {
        if (SelectedDashboard is not { } d) return;
        if (d.Panels.Count > 0 && !Views.MessageDialog.Confirm($"Delete dashboard '{d.Name}' and its {d.Panels.Count} panel(s)?")) return;
        int index = Dashboards.IndexOf(d);
        Dashboards.Remove(d);
        SelectedDashboard = Dashboards.Count > 0 ? Dashboards[Math.Min(index, Dashboards.Count - 1)] : null;
        OnChanged();
    }

    /// <summary>
    /// Adds panels for <paramref name="node"/> to the shown dashboard, before the panel at <paramref name="index"/>
    /// (-1: at the end): one for the node and one for each node below it with tags of its own (see
    /// <see cref="EquipmentTree.PanelNodes"/>), so the node's panel keeps only the tags no child panel shows. Creates a
    /// dashboard when there is none. A node already on the dashboard isn't added twice.
    /// </summary>
    public void AddPanel(EquipmentNodeViewModel node, int index)
    {
        if (SelectedDashboard == null)
        {
            var created = new DashboardViewModel(new Dashboard { Name = UniqueName("Dashboard", Dashboards.Select(d => d.Name)) }, this);
            Dashboards.Add(created);
            SelectedDashboard = created;
        }
        var dashboard = SelectedDashboard!;
        var ids = EquipmentTree.PanelNodes(node.ToModel(), dashboard.IncludeReadOnly, IsWritable).Select(n => n.Id)
            .Where(id => dashboard.Panels.All(p => p.NodeId != id)).ToList();
        if (ids.Count == 0) return;
        if (index < 0 || index > dashboard.Panels.Count) index = dashboard.Panels.Count;
        foreach (var id in ids) dashboard.Panels.Insert(index++, new DashboardPanelViewModel(new DashboardPanel { NodeId = id }, this));
        OnChanged();
        Refresh(true);
    }

    /// <summary>
    /// Whether the point is writable: an input whose tag has Writeable checked and can be written. Anything else is an
    /// R/O point, left off panels unless the dashboard includes R/O points. A missing tag counts as writable so its
    /// panel item stays and shows the problem.
    /// </summary>
    public bool IsWritable(EquipmentTag tag) =>
        EquipmentTree.IsInput(tag) && Directory.Probe(tag.Reference) is not ({ CanEdit: false } or { Writeable: false });

    // ---- Selecting, removing and rearranging panels ----

    public IReadOnlyList<DashboardPanelViewModel> SelectedPanels() => SelectedDashboard?.Panels.Where(p => p.IsSelected).ToList() ?? [];

    /// <summary>Selects exactly <paramref name="panels"/> on the shown dashboard.</summary>
    public void SelectPanels(IEnumerable<DashboardPanelViewModel> panels)
    {
        var set = panels.ToHashSet();
        foreach (var p in SelectedDashboard?.Panels ?? []) p.IsSelected = set.Contains(p);
        foreach (var p in SelectedDashboard?.Panels ?? []) p.RaiseRemoveText();
    }

    /// <summary>Removes panels from the shown dashboard (Delete, or the panel's Remove); asks first when there is more than one.</summary>
    public void RemovePanels(IReadOnlyList<DashboardPanelViewModel> panels)
    {
        if (SelectedDashboard is not { } d || panels.Count == 0) return;
        if (panels.Count > 1 && !Views.MessageDialog.Confirm($"Remove {panels.Count} panels from '{d.Name}'?")) return;
        foreach (var p in panels) d.Panels.Remove(p);
        SelectPanels(SelectedPanels());
        OnChanged();
        Refresh(true);
    }

    /// <summary>Moves <paramref name="panels"/> before the panel at <paramref name="index"/> (the count: to the end), keeping their order.</summary>
    public void MovePanels(IReadOnlyList<DashboardPanelViewModel> panels, int index)
    {
        if (SelectedDashboard is not { } d || panels.Count == 0) return;
        var before = d.Panels.ToList();
        EquipmentTree.MoveTo(d.Panels, panels, index);
        if (before.SequenceEqual(d.Panels)) return;
        OnChanged();
        Refresh(true);
    }

    // ---- Items on a panel ----

    /// <summary>Remove from panel: the item is left out of this panel until Show removed items.</summary>
    private void RemoveItem(PanelControlViewModel item)
    {
        if (item.Panel.Hidden.Contains(item.Reference, StringComparer.OrdinalIgnoreCase)) return;
        item.Panel.Hidden.Add(item.Reference);
        OnChanged();
        Refresh(true);
    }

    private void ShowRemovedItems(DashboardPanelViewModel panel)
    {
        if (panel.Hidden.Count == 0) return;
        panel.Hidden.Clear();
        OnChanged();
        Refresh(true);
    }

    /// <summary>Moves an item before (or after) another item of the same panel.</summary>
    public void MoveItem(PanelControlViewModel item, PanelControlViewModel target, bool after)
    {
        if (item == target || item.Panel != target.Panel) return;
        var panel = item.Panel;
        var model = new DashboardPanel { Order = [.. panel.Order] };
        EquipmentTree.MoveItem(model, panel.Sections.SelectMany(s => s.Controls).Select(c => c.Reference).ToList(), item.Reference, target.Reference, after);
        if (model.Order.SequenceEqual(panel.Order)) return;
        panel.Order.Clear();
        panel.Order.AddRange(model.Order);
        OnChanged();
        Refresh(true);
    }

    // ---- Moving nodes ----

    /// <summary>
    /// Moves <paramref name="node"/> under <paramref name="parent"/> (null: to the top level), from dragging it onto
    /// another node in the equipment tree. A node can't go under itself or a node below it, nor next to a node with its name.
    /// </summary>
    public void MoveNode(EquipmentNodeViewModel node, EquipmentNodeViewModel? parent)
    {
        if (node.Parent == parent) return;
        for (var p = parent; p != null; p = p.Parent) if (p == node) return;
        var siblings = parent?.Children ?? Nodes;
        if (siblings.Any(n => string.Equals(n.Name, node.Name, StringComparison.OrdinalIgnoreCase)))
        {
            Views.MessageDialog.Show($"There is already a node named '{node.Name}' under {parent?.Name ?? "the top level"}.", "Move Node");
            return;
        }
        (node.Parent?.Children ?? Nodes).Remove(node);
        node.Parent = parent;
        siblings.Add(node);
        if (parent != null) parent.IsExpanded = true;
        SelectedNode = node;
        OnChanged();
        Refresh(true);
    }

    // ---- Export and import ----

    private static string ImportMessage(EquipmentImportResult r, string what)
    {
        var text = $"Imported {Count(r.NodesAdded, "node")} and {Count(r.TagsAssigned, "tag")} into {what}.";
        if (r.Skipped > 0) text += $" Skipped {Count(r.Skipped, "tag")} already assigned to its node.";
        return text;
    }

    private static string? SavePath(string title, string name, bool json)
    {
        var dlg = json
            ? new SaveFileDialog { Title = $"{title} as JSON", Filter = "JSON (*.json)|*.json", FileName = $"{name}.json" }
            : new SaveFileDialog { Title = $"{title} as CSV", Filter = "CSV (*.csv)|*.csv", FileName = $"{name}.csv" };
        return dlg.ShowDialog() == true ? dlg.FileName : null;
    }

    private static string? OpenPath(string title)
    {
        var dlg = new OpenFileDialog { Title = title, Filter = "CSV or JSON (*.csv, *.json)|*.csv;*.json|CSV (*.csv)|*.csv|JSON (*.json)|*.json|All files (*.*)|*.*" };
        return dlg.ShowDialog() == true ? dlg.FileName : null;
    }

    private void ExportEquipment(bool json)
    {
        if (SavePath("Export the equipment model", "equipment", json) is not { } path) return;
        try { File.WriteAllText(path, EquipmentFiles.WriteEquipment(ToModels(), json)); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { Views.MessageDialog.Show(ex.Message, "Export Equipment", MessageBoxButton.OK, MessageBoxImage.Error); }
    }

    /// <summary>Import…: adds an equipment file's nodes and tags to the model; nodes at the same path are reused.</summary>
    private void ImportEquipment()
    {
        if (OpenPath("Import Equipment") is not { } path) return;
        try
        {
            var models = ToModels();
            var result = EquipmentFiles.ReadEquipment(models, File.ReadAllText(path));
            Load(models, DashboardModels());
            OnChanged();
            Views.MessageDialog.Show(ImportMessage(result, "the equipment model"), "Import Equipment");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException or System.Text.Json.JsonException)
        {
            Views.MessageDialog.Show(ex.Message, "Import Equipment", MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }

    private void ExportDashboard(bool json)
    {
        if (SelectedDashboard is not { } d || SavePath("Export the dashboard", d.Name, json) is not { } path) return;
        try { File.WriteAllText(path, EquipmentFiles.WriteDashboard(ToModels(), d.ToModel(), json)); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { Views.MessageDialog.Show(ex.Message, "Export Dashboard", MessageBoxButton.OK, MessageBoxImage.Error); }
    }

    /// <summary>Import…: adds a dashboard from a file; its panels find their nodes by path.</summary>
    private void ImportDashboard()
    {
        if (OpenPath("Import a dashboard") is not { } path) return;
        try
        {
            var (model, skipped) = EquipmentFiles.ReadDashboard(ToModels(), File.ReadAllText(path));
            model.Name = UniqueName(model.Name, Dashboards.Select(x => x.Name), keep: true);
            var d = new DashboardViewModel(model, this);
            Dashboards.Add(d);
            SelectedDashboard = d;
            OnChanged();
            var text = $"Imported dashboard '{d.Name}' with {Count(d.Panels.Count, "panel")}.";
            if (skipped > 0) text += $" Skipped {Count(skipped, "panel")} whose node isn't in the equipment model.";
            Views.MessageDialog.Show(text, "Import Dashboard");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException or System.Text.Json.JsonException)
        {
            Views.MessageDialog.Show(ex.Message, "Import Dashboard", MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }
}

public sealed class EquipmentNodeViewModel : ObservableObject
{
    private readonly EquipmentViewModel _owner;
    private string _name;
    private bool _isExpanded = true;

    public EquipmentNodeViewModel(EquipmentNode model, EquipmentNodeViewModel? parent, EquipmentViewModel owner)
    {
        _owner = owner;
        Parent = parent;
        Id = model.Id;
        _name = model.Name;
        Description = model.Description;
        foreach (var c in model.Children) Children.Add(new EquipmentNodeViewModel(c, this, owner));
        foreach (var t in model.Tags) Tags.Add(new EquipmentTagViewModel(t, owner));
        Logic.AddRange(model.Logic);
        Tags.CollectionChanged += (_, _) => OnPropertyChanged(nameof(Summary));
    }

    public string Id { get; }
    /// <summary>The node above; changes when the node is dragged onto another parent.</summary>
    public EquipmentNodeViewModel? Parent { get; set; }
    public string Description { get; }
    public string Name { get => _name; set => SetProperty(ref _name, value); }
    public bool IsExpanded { get => _isExpanded; set => SetProperty(ref _isExpanded, value); }
    public ObservableCollection<EquipmentNodeViewModel> Children { get; } = [];
    public ObservableCollection<EquipmentTagViewModel> Tags { get; } = [];

    /// <summary>Ids of the logic instances attached to the node.</summary>
    public List<string> Logic { get; } = [];

    /// <summary>"2 in · 1 out" next to the node's name in the tree.</summary>
    public string Summary
    {
        get
        {
            int inputs = Tags.Count(t => t.Direction == EquipmentTagDirection.Input);
            int outputs = Tags.Count - inputs;
            return Tags.Count == 0 ? string.Empty : $"{inputs} in · {outputs} out";
        }
    }

    internal void RaiseSummary() => OnPropertyChanged(nameof(Summary));

    /// <summary>The names of the nodes above this one, "Plant / Line 1"; empty for a top-level node.</summary>
    public string ParentPath
    {
        get
        {
            var names = new List<string>();
            for (var p = Parent; p != null; p = p.Parent) names.Insert(0, p.Name);
            return string.Join(" / ", names);
        }
    }

    public IEnumerable<EquipmentNodeViewModel> Descendants() => Children.SelectMany(c => new[] { c }.Concat(c.Descendants()));

    public EquipmentNode ToModel() => new()
    {
        Id = Id,
        Name = Name,
        Description = Description,
        Children = Children.Select(c => c.ToModel()).ToList(),
        Tags = Tags.Select(t => t.ToModel()).ToList(),
        Logic = [.. Logic],
    };
}

/// <summary>A row of the Assigned tags grid.</summary>
public sealed class EquipmentTagViewModel : ObservableObject
{
    private readonly EquipmentViewModel _owner;
    private EquipmentTagDirection _direction;
    private string _label;
    private string _display = string.Empty;
    private string _dataType = string.Empty;
    private bool _isMissing;

    public EquipmentTagViewModel(EquipmentTag model, EquipmentViewModel owner)
    {
        _owner = owner;
        Reference = model.Reference;
        _direction = model.Direction;
        _label = model.Label;
        RefreshInfo();
    }

    public string Reference { get; }

    public EquipmentTagDirection Direction
    {
        get => _direction;
        set
        {
            if (!SetProperty(ref _direction, value)) return;
            foreach (var n in _owner.AllNodes().Where(n => n.Tags.Contains(this))) n.RaiseSummary();
            _owner.OnChanged();
        }
    }

    public string Label
    {
        get => _label;
        set { if (SetProperty(ref _label, (value ?? string.Empty).Trim())) _owner.OnChanged(); }
    }

    public string Display { get => _display; private set => SetProperty(ref _display, value); }
    public string DataType { get => _dataType; private set => SetProperty(ref _dataType, value); }
    public bool IsMissing { get => _isMissing; private set => SetProperty(ref _isMissing, value); }

    public void RefreshInfo()
    {
        var probe = _owner.Directory.Probe(Reference);
        Display = probe?.Display ?? _owner.Directory.DisplayReference(Reference);
        DataType = probe?.DataType.ToString() ?? "Missing";
        IsMissing = probe == null;
    }

    public EquipmentTag ToModel() => new() { Reference = Reference, Direction = Direction, Label = Label };
}

public sealed class DashboardViewModel : ObservableObject
{
    private readonly EquipmentViewModel _owner;
    private string _name;
    private bool _includeReadOnly;

    public DashboardViewModel(Dashboard model, EquipmentViewModel owner)
    {
        _owner = owner;
        Id = model.Id;
        _name = model.Name;
        _includeReadOnly = model.IncludeReadOnly;
        foreach (var p in model.Panels) Panels.Add(new DashboardPanelViewModel(p, owner));
        Panels.CollectionChanged += (_, _) => owner.RaiseDashboardHint();
    }

    public string Id { get; }
    public string Name { get => _name; set => SetProperty(ref _name, value); }
    public ObservableCollection<DashboardPanelViewModel> Panels { get; } = [];

    /// <summary>The Include R/O points check box: panels show the points that can't be written too, greyed out.</summary>
    public bool IncludeReadOnly
    {
        get => _includeReadOnly;
        set
        {
            if (!SetProperty(ref _includeReadOnly, value)) return;
            _owner.OnChanged();
            _owner.Refresh(true);
        }
    }

    public Dashboard ToModel() => new() { Id = Id, Name = Name, IncludeReadOnly = IncludeReadOnly, Panels = Panels.Select(p => p.ToModel()).ToList() };
}

/// <summary>A simulation panel: a control for each tag under its node, generated by <see cref="EquipmentTree.PanelSections"/>.</summary>
public sealed class DashboardPanelViewModel : ObservableObject
{
    private readonly EquipmentViewModel _owner;
    private string _title = string.Empty;
    private string _path = string.Empty;
    private IReadOnlyList<PanelSectionViewModel> _sections = [];
    private string _emptyText = string.Empty;

    private bool _isSelected;

    public DashboardPanelViewModel(DashboardPanel model, EquipmentViewModel owner)
    {
        _owner = owner;
        Id = model.Id;
        NodeId = model.NodeId;
        Order.AddRange(model.Order);
        Hidden.AddRange(model.Hidden);
    }

    public string Id { get; }
    public string NodeId { get; }

    /// <summary>Tag references in the order the items were dragged into.</summary>
    public List<string> Order { get; } = [];

    /// <summary>Tag references removed from the panel.</summary>
    public List<string> Hidden { get; } = [];

    /// <summary>Selected with a click, Shift/Ctrl+click or a box dragged across panels; Delete removes the selected panels.</summary>
    public bool IsSelected { get => _isSelected; set => SetProperty(ref _isSelected, value); }

    /// <summary>The context menu's Remove: every selected panel when this one is selected.</summary>
    public string RemoveText => IsSelected && _owner.SelectedPanels().Count is var n and > 1 ? $"Remove {n} panels" : "Remove panel";

    internal void RaiseRemoveText() => OnPropertyChanged(nameof(RemoveText));

    public string ShowRemovedText => $"Show removed items ({Hidden.Count})";
    public bool HasRemovedItems => Hidden.Count > 0;
    public ICommand ShowRemovedItemsCommand => _owner.ShowRemovedItemsCommand;
    public string Title { get => _title; private set => SetProperty(ref _title, value); }
    public string Path { get => _path; private set { if (SetProperty(ref _path, value)) OnPropertyChanged(nameof(HasPath)); } }
    public bool HasPath => Path.Length > 0;
    public IReadOnlyList<PanelSectionViewModel> Sections { get => _sections; private set { if (SetProperty(ref _sections, value)) OnPropertyChanged(nameof(IsEmpty)); } }
    public bool IsEmpty => Sections.Count == 0;
    public ICommand RemoveCommand => _owner.RemovePanelCommand;

    /// <summary>The panel's empty text: it depends on the dashboard's Include R/O points.</summary>
    public string EmptyText { get => _emptyText; private set => SetProperty(ref _emptyText, value); }

    /// <summary>
    /// Generates the controls again from the node (its tags, names or the project's tags changed). Nodes below it that
    /// have their own panel on <paramref name="dashboard"/> are left out, since that panel shows their tags.
    /// </summary>
    public void Rebuild(DashboardViewModel dashboard)
    {
        var node = _owner.FindNode(NodeId);
        Title = node?.Name ?? "Missing Node";
        Path = node?.ParentPath ?? string.Empty;
        EmptyText = dashboard.IncludeReadOnly ? "No tags. Assign tags to this node, or the nodes under it." : "No writable points. Assign tags to this node, or the nodes under it, as inputs.";
        OnPropertyChanged(nameof(ShowRemovedText));
        OnPropertyChanged(nameof(HasRemovedItems));
        if (node == null) { Sections = []; return; }
        var ownPanels = dashboard.Panels.Where(p => p != this).Select(p => p.NodeId).ToHashSet(StringComparer.Ordinal);
        Sections = EquipmentTree.PanelSections(node.ToModel(), dashboard.IncludeReadOnly, ownPanels, ToModel(), _owner.IsWritable)
            .Select(s => new PanelSectionViewModel(s.Heading, s.Inputs.Select(t => new PanelControlViewModel(t, _owner.Directory, this, _owner.RemoveItemCommand)).ToList()))
            .ToList();
    }

    public void Refresh()
    {
        foreach (var s in Sections) foreach (var c in s.Controls) c.Refresh();
    }

    public DashboardPanel ToModel() => new() { Id = Id, NodeId = NodeId, Order = [.. Order], Hidden = [.. Hidden] };
}

public sealed class PanelSectionViewModel(string heading, IReadOnlyList<PanelControlViewModel> controls)
{
    public string Heading { get; } = heading;
    public bool HasHeading => Heading.Length > 0;
    public IReadOnlyList<PanelControlViewModel> Controls { get; } = controls;
}

/// <summary>
/// One tag on a panel: a switch for a Bool tag, a text field for numbers and text. A read-only point (an output, or a tag
/// that can't be written, shown when the dashboard includes R/O points) is greyed out: it shows the value but isn't written.
/// </summary>
public sealed class PanelControlViewModel : ObservableObject
{
    private readonly ProjectTagDirectory _directory;
    private string _text = string.Empty;
    private bool _boolValue;
    private bool _canEdit;
    private string? _problem;
    private string? _writeError;
    private bool _isMissing;

    public PanelControlViewModel(EquipmentTag tag, ProjectTagDirectory directory, DashboardPanelViewModel panel, ICommand removeCommand)
    {
        _directory = directory;
        Panel = panel;
        RemoveCommand = removeCommand;
        Reference = tag.Reference;
        var probe = directory.Probe(tag.Reference);
        Display = probe?.Display ?? directory.DisplayReference(tag.Reference);
        Label = EquipmentTree.InputLabel(tag, Display);
        IsBoolean = probe?.DataType == TagDataType.Bool;
        IsOutput = tag.Direction == EquipmentTagDirection.Output;
        IsReadOnly = IsOutput || probe is { CanEdit: false } or { Writeable: false };
        ToolTip = probe == null ? $"No tag '{Display}'" : $"{Display} · {probe.DataType}{(IsReadOnly ? " · Read-only" : "")}";
        Refresh();
    }

    public DashboardPanelViewModel Panel { get; }

    /// <summary>Remove from panel (the item's context menu).</summary>
    public ICommand RemoveCommand { get; }

    public string Reference { get; }
    public string Display { get; }
    public string Label { get; }
    public string ToolTip { get; }
    public bool IsBoolean { get; }

    /// <summary>An output: never written.</summary>
    public bool IsOutput { get; }

    /// <summary>An R/O point (an output, or a tag without Writeable or that can't be written): greyed out, never written.</summary>
    public bool IsReadOnly { get; }
    public bool IsMissing { get => _isMissing; private set { if (SetProperty(ref _isMissing, value)) { OnPropertyChanged(nameof(ShowsSwitch)); OnPropertyChanged(nameof(ShowsField)); } } }
    public bool ShowsSwitch => IsBoolean && !IsMissing;
    public bool ShowsField => !IsBoolean && !IsMissing;

    /// <summary>Set by the view while the field has the keyboard focus, so live values don't overwrite typing.</summary>
    public bool IsEditing { get; set; }

    public bool CanEdit { get => _canEdit; private set => SetProperty(ref _canEdit, value); }

    /// <summary>Why the control is disabled, or the last write's error.</summary>
    public string? Problem { get => _problem; private set { if (SetProperty(ref _problem, value)) OnPropertyChanged(nameof(HasProblem)); } }
    public bool HasProblem => Problem != null;

    public string Text
    {
        get => _text;
        set
        {
            value = (value ?? string.Empty).Trim();
            if (value == _text) return;
            _text = value;
            Write(value);
        }
    }

    public bool BoolValue
    {
        get => _boolValue;
        set
        {
            if (value == _boolValue) return;
            _boolValue = value;
            Write(value ? "true" : "false");
        }
    }

    private async void Write(string value)
    {
        if (IsReadOnly) return;
        try
        {
            await _directory.SetValueAsync(Reference, value);
            _writeError = null;
        }
        catch (Exception ex) when (ex is InvalidOperationException or FormatException or InvalidCastException or OverflowException or ArgumentException
                                       or HttpRequestException or TaskCanceledException or ProtoSim.Remote.Contracts.RemoteApiException)
        {
            _writeError = ex is InvalidOperationException or FormatException or OverflowException ? ex.Message : Services.RemoteSession.Describe(ex);
        }
        Refresh(force: true);
    }

    public void Refresh(bool force = false)
    {
        var probe = _directory.Probe(Reference);
        IsMissing = probe == null;
        CanEdit = !IsReadOnly && probe is { CanEdit: true };
        // A read-only point is greyed out, which already says it can't be written.
        Problem = _writeError ?? (probe == null ? $"No tag '{Display}'" : IsReadOnly || probe.CanEdit ? null : probe.Problem ?? "The tag is read-only.");
        if (probe == null || (IsEditing && !force)) return;
        if (probe.Value != _text)
        {
            _text = probe.Value;
            OnPropertyChanged(nameof(Text));
        }
        bool b = probe.Value.Equals("true", StringComparison.OrdinalIgnoreCase) || probe.Value == "1";
        if (b != _boolValue)
        {
            _boolValue = b;
            OnPropertyChanged(nameof(BoolValue));
        }
    }
}

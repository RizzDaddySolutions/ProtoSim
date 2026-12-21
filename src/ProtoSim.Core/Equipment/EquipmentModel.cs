namespace ProtoSim.Core.Equipment;

/// <summary>Whether a tag assigned to an equipment node feeds the equipment (an input) or reports from it (an output).</summary>
public enum EquipmentTagDirection
{
    /// <summary>A value the user sets while simulating; dashboards show an editable control for it.</summary>
    Input,

    /// <summary>
    /// A value the equipment produces. It can't be written, so dashboards leave it out, or show it greyed out when the
    /// dashboard includes R/O points.
    /// </summary>
    Output,
}

/// <summary>
/// A node of the equipment model (a site, a line, a machine, a pump...). Nodes nest, and project tags are assigned
/// to them, so a dashboard can build a simulation panel for a node from the inputs under it.
/// </summary>
public sealed class EquipmentNode
{
    public string Id { get; set; } = NewId();
    public string Name { get; set; } = "Node";
    public string Description { get; set; } = string.Empty;
    public List<EquipmentNode> Children { get; set; } = [];
    public List<EquipmentTag> Tags { get; set; } = [];

    /// <summary>
    /// <see cref="Logic.LogicInstance.Id"/>s of the logic attached to the node: instances of logic programs (templates)
    /// whose parameters are filled in for this piece of equipment.
    /// </summary>
    public List<string> Logic { get; set; } = [];

    public static string NewId() => Guid.NewGuid().ToString("N")[..12];

    public EquipmentNode Clone() => new()
    {
        Id = Id,
        Name = Name,
        Description = Description,
        Children = Children.Select(c => c.Clone()).ToList(),
        Tags = Tags.Select(t => t.Clone()).ToList(),
        Logic = [.. Logic],
    };
}

/// <summary>A project tag assigned to an equipment node.</summary>
public sealed class EquipmentTag
{
    /// <summary>The tag, as the logic designer stores it: "Device/Tag", or a remote endpoint's tag reference.</summary>
    public string Reference { get; set; } = string.Empty;

    public EquipmentTagDirection Direction { get; set; } = EquipmentTagDirection.Input;

    /// <summary>Shown on dashboards instead of the tag's name; empty uses the tag's name.</summary>
    public string Label { get; set; } = string.Empty;

    public EquipmentTag Clone() => new() { Reference = Reference, Direction = Direction, Label = Label };
}

/// <summary>A page of simulation panels, one per equipment node dropped on it.</summary>
public sealed class Dashboard
{
    public string Id { get; set; } = EquipmentNode.NewId();
    public string Name { get; set; } = "Dashboard";
    public List<DashboardPanel> Panels { get; set; } = [];

    /// <summary>
    /// Include R/O points: panels show the points under their node that can't be written too (outputs, and tags that
    /// are read-only), greyed out. Without it a panel shows only the points that can be written.
    /// </summary>
    public bool IncludeReadOnly { get; set; }

    /// <summary>Reads files saved when the check box was Include outputs; never written.</summary>
    [System.Text.Json.Serialization.JsonPropertyName("includeOutputs")]
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingDefault)]
    public bool LegacyIncludeOutputs { get => false; set { if (value) IncludeReadOnly = true; } }

    public Dashboard Clone() => new() { Id = Id, Name = Name, IncludeReadOnly = IncludeReadOnly, Panels = Panels.Select(p => p.Clone()).ToList() };
}

/// <summary>A panel on a dashboard. Its controls are generated from the node's inputs each time it is shown.</summary>
public sealed class DashboardPanel
{
    public string Id { get; set; } = EquipmentNode.NewId();

    /// <summary><see cref="EquipmentNode.Id"/> of the node the panel shows.</summary>
    public string NodeId { get; set; } = string.Empty;

    /// <summary>Tag references in the order the panel shows them (items dragged to rearrange them); others follow.</summary>
    public List<string> Order { get; set; } = [];

    /// <summary>Tag references removed from the panel (Remove from panel); Show removed items brings them back.</summary>
    public List<string> Hidden { get; set; } = [];

    public DashboardPanel Clone() => new() { Id = Id, NodeId = NodeId, Order = [.. Order], Hidden = [.. Hidden] };
}

/// <summary>A group of tags on a panel: the node's own (empty heading) or one node below it.</summary>
public sealed record PanelSection(string Heading, IReadOnlyList<EquipmentTag> Inputs);

/// <summary>A tag offered to <see cref="EquipmentTree.BuildFromTagNames"/>: its reference, its name, and its direction.</summary>
public sealed record EquipmentTagSource(string Reference, string Name, EquipmentTagDirection Direction);

/// <summary>What <see cref="EquipmentTree.BuildFromTagNames"/> did.</summary>
public sealed record EquipmentBuildResult(int NodesAdded, int TagsAssigned, int WithoutPath, int AlreadyAssigned);

/// <summary>Helpers shared by the desktop app and the server (the web UI follows the same rules in dashboard.js).</summary>
public static class EquipmentTree
{
    /// <summary>Every node with its parent, depth first.</summary>
    public static IEnumerable<(EquipmentNode Node, EquipmentNode? Parent)> Walk(IEnumerable<EquipmentNode> roots, EquipmentNode? parent = null)
    {
        foreach (var node in roots)
        {
            yield return (node, parent);
            foreach (var child in Walk(node.Children, node)) yield return child;
        }
    }

    public static EquipmentNode? Find(IEnumerable<EquipmentNode> roots, string id) =>
        Walk(roots).Select(x => x.Node).FirstOrDefault(n => n.Id == id);

    /// <summary>
    /// The tags a dashboard panel for <paramref name="node"/> shows: the node's own first, then one section per node
    /// below it that has some, headed by its path from <paramref name="node"/> ("Pump 1 / Motor"). Points that can't be
    /// written (<paramref name="writable"/>; by default an output can't, an input can) are left out unless
    /// <paramref name="includeReadOnly"/> is set. Nodes in <paramref name="ownPanels"/> (they have their own panel on the
    /// dashboard) are left out with everything under them.
    /// </summary>
    public static IReadOnlyList<PanelSection> PanelSections(EquipmentNode node, bool includeReadOnly = false, IReadOnlySet<string>? ownPanels = null,
        DashboardPanel? panel = null, Func<EquipmentTag, bool>? writable = null)
    {
        // The panel's own changes: items removed from it are left out, and items dragged into an order keep it.
        var hidden = new HashSet<string>(panel?.Hidden ?? [], StringComparer.OrdinalIgnoreCase);
        var order = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        foreach (var r in panel?.Order ?? []) order.TryAdd(r, order.Count);
        var sections = new List<PanelSection>();
        void Add(EquipmentNode n, string heading)
        {
            var tags = ShownTags(n, includeReadOnly, writable).Where(t => !hidden.Contains(t.Reference))
                .Select((t, i) => (t, i)).OrderBy(x => order.TryGetValue(x.t.Reference, out int k) ? k : int.MaxValue).ThenBy(x => x.i)
                .Select(x => x.t).ToList();
            if (tags.Count > 0) sections.Add(new PanelSection(heading, tags));
            foreach (var child in n.Children)
                if (ownPanels == null || !ownPanels.Contains(child.Id))
                    Add(child, heading.Length == 0 ? child.Name : $"{heading} / {child.Name}");
        }
        Add(node, string.Empty);
        return sections;
    }

    /// <summary>
    /// Moves the item <paramref name="reference"/> before (or, with <paramref name="after"/>, after) <paramref name="target"/>
    /// in <paramref name="shown"/> (the panel's items as shown) and stores the result as the panel's order.
    /// </summary>
    public static void MoveItem(DashboardPanel panel, IReadOnlyList<string> shown, string reference, string target, bool after)
    {
        var list = shown.ToList();
        if (!list.Remove(reference)) return;
        int at = list.IndexOf(target);
        if (at < 0) return;
        list.Insert(after ? at + 1 : at, reference);
        panel.Order = list;
    }

    /// <summary>
    /// Moves <paramref name="moving"/> (in their current order) before the item at <paramref name="index"/> of
    /// <paramref name="list"/> as it is before the move (<paramref name="index"/> = Count: to the end). Panels dragged
    /// to rearrange them.
    /// </summary>
    public static void MoveTo<T>(IList<T> list, IReadOnlyCollection<T> moving, int index)
    {
        var items = list.Where(moving.Contains).ToList();
        if (items.Count == 0) return;
        int before = list.Take(Math.Clamp(index, 0, list.Count)).Count(x => !moving.Contains(x));
        foreach (var x in items) list.Remove(x);
        for (int i = 0; i < items.Count; i++) list.Insert(before + i, items[i]);
    }

    /// <summary>Whether a point can be written when nothing better is known: an input can, an output can't.</summary>
    public static bool IsInput(EquipmentTag tag) => tag.Direction == EquipmentTagDirection.Input;

    /// <summary>
    /// The node's own tags a panel shows: the points that can be written (<paramref name="writable"/>, by default the
    /// inputs), and every point when <paramref name="includeReadOnly"/> is set.
    /// </summary>
    public static IEnumerable<EquipmentTag> ShownTags(EquipmentNode node, bool includeReadOnly, Func<EquipmentTag, bool>? writable = null) =>
        node.Tags.Where(t => t.Reference.Length > 0 && (includeReadOnly || (writable ?? IsInput)(t)));

    /// <summary>
    /// The nodes that get a panel when <paramref name="node"/> is dropped on a dashboard: every node at or below it
    /// that has tags of its own to show, depth first, so each child's tags go on its own panel and the node's panel
    /// keeps only the rest. A node with nothing to show anywhere still gets its (empty) panel.
    /// </summary>
    public static IReadOnlyList<EquipmentNode> PanelNodes(EquipmentNode node, bool includeReadOnly = false, Func<EquipmentTag, bool>? writable = null)
    {
        var list = Walk([node]).Select(x => x.Node).Where(n => ShownTags(n, includeReadOnly, writable).Any()).ToList();
        return list.Count > 0 ? list : [node];
    }

    /// <summary>The parts of a tag name separated by '.' or '/': "Line1.Pump1/Speed" is Line1, Pump1 and Speed.</summary>
    public static string[] NameParts(string name) =>
        name.Split(['.', '/'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);

    /// <summary>
    /// Builds equipment nodes from tag names (Build equipment on a device's Tags tab). The parts of a name separated by
    /// '.' or '/' become nested nodes, and the tag is assigned to the deepest one; the last part is the attribute, so
    /// it becomes the tag's label rather than a node. The device's name is not part of a tag's name, so it never
    /// becomes a node. Nodes that already exist (same name, any case) are reused. Tags with no '.' or '/' in their
    /// name, and tags already assigned to a node, are skipped.
    /// </summary>
    public static EquipmentBuildResult BuildFromTagNames(List<EquipmentNode> roots, IEnumerable<EquipmentTagSource> tags)
    {
        var assigned = Walk(roots).SelectMany(x => x.Node.Tags).Select(t => t.Reference).ToHashSet(StringComparer.OrdinalIgnoreCase);
        int nodes = 0, added = 0, withoutPath = 0, already = 0;
        foreach (var tag in tags)
        {
            var parts = NameParts(tag.Name);
            if (parts.Length < 2) { withoutPath++; continue; }
            if (!assigned.Add(tag.Reference)) { already++; continue; }
            var list = roots;
            EquipmentNode? node = null;
            foreach (var part in parts[..^1])
            {
                node = list.FirstOrDefault(n => string.Equals(n.Name, part, StringComparison.OrdinalIgnoreCase));
                if (node == null)
                {
                    node = new EquipmentNode { Name = part };
                    list.Add(node);
                    nodes++;
                }
                list = node.Children;
            }
            node!.Tags.Add(new EquipmentTag { Reference = tag.Reference, Direction = tag.Direction, Label = parts[^1] });
            added++;
        }
        return new EquipmentBuildResult(nodes, added, withoutPath, already);
    }

    /// <summary>The name shown for an input: its label, else the last part of the tag's display name.</summary>
    public static string InputLabel(EquipmentTag tag, string display)
    {
        if (tag.Label.Trim().Length > 0) return tag.Label.Trim();
        int slash = display.LastIndexOf('/');
        return slash >= 0 && slash < display.Length - 1 ? display[(slash + 1)..] : display;
    }

    /// <summary>Changes tag references (after a device, client or tag is renamed); <paramref name="map"/> returns null to keep one.</summary>
    public static void RewriteReferences(IEnumerable<EquipmentNode> roots, Func<string, string?> map)
    {
        foreach (var (node, _) in Walk(roots))
            foreach (var tag in node.Tags)
                if (map(tag.Reference) is { } changed) tag.Reference = changed;
    }

    /// <summary>Drops attached logic whose instance no longer exists (it was deleted in the logic designer).</summary>
    public static void RemoveMissingLogic(IEnumerable<EquipmentNode> roots, IEnumerable<string> instanceIds)
    {
        var ids = instanceIds.ToHashSet(StringComparer.Ordinal);
        foreach (var (node, _) in Walk(roots)) node.Logic = node.Logic.Where(ids.Contains).Distinct(StringComparer.Ordinal).ToList();
    }

    /// <summary>Removes panels whose node no longer exists.</summary>
    public static void RemoveOrphanPanels(IEnumerable<EquipmentNode> roots, IEnumerable<Dashboard> dashboards)
    {
        var ids = Walk(roots).Select(x => x.Node.Id).ToHashSet(StringComparer.Ordinal);
        foreach (var d in dashboards) d.Panels.RemoveAll(p => !ids.Contains(p.NodeId));
    }
}

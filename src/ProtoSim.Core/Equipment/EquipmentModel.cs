namespace ProtoSim.Core.Equipment;

/// <summary>Whether a tag assigned to an equipment node feeds the equipment (an input) or reports from it (an output).</summary>
public enum EquipmentTagDirection
{
    /// <summary>A value the user sets while simulating; dashboards show an editable control for it.</summary>
    Input,

    /// <summary>A value the equipment produces. It can't be written, so dashboards leave it out.</summary>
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

    public Dashboard Clone() => new() { Id = Id, Name = Name, Panels = Panels.Select(p => p.Clone()).ToList() };
}

/// <summary>A panel on a dashboard. Its controls are generated from the node's inputs each time it is shown.</summary>
public sealed class DashboardPanel
{
    public string Id { get; set; } = EquipmentNode.NewId();

    /// <summary><see cref="EquipmentNode.Id"/> of the node the panel shows.</summary>
    public string NodeId { get; set; } = string.Empty;

    public DashboardPanel Clone() => new() { Id = Id, NodeId = NodeId };
}

/// <summary>A group of inputs on a panel: the node's own (empty heading) or one node below it.</summary>
public sealed record PanelSection(string Heading, IReadOnlyList<EquipmentTag> Inputs);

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
    /// The inputs a dashboard panel for <paramref name="node"/> shows: the node's own inputs first, then one section
    /// per node below it that has inputs, headed by its path from <paramref name="node"/> ("Pump 1 / Motor").
    /// Outputs are left out, since they can't be written.
    /// </summary>
    public static IReadOnlyList<PanelSection> PanelSections(EquipmentNode node)
    {
        var sections = new List<PanelSection>();
        void Add(EquipmentNode n, string heading)
        {
            var inputs = n.Tags.Where(t => t.Direction == EquipmentTagDirection.Input && t.Reference.Length > 0).ToList();
            if (inputs.Count > 0) sections.Add(new PanelSection(heading, inputs));
            foreach (var child in n.Children) Add(child, heading.Length == 0 ? child.Name : $"{heading} / {child.Name}");
        }
        Add(node, string.Empty);
        return sections;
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
